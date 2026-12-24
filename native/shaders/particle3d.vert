#version 450

// SPDX-License-Identifier: Apache-2.0
// 3D particle billboard vertex shader with zero-alpha vertex culling,
// world-aligned upright hydrocarbon flame tongues, stable per-particle
// fire/smoke noise seeds, clamped velocity-stretched sparks, and camera billboards.

struct GpuParticle3D {
    vec4 pos_size; // xyz = camera-relative world pos, w = current radius/size
    vec4 vel_rot;  // xyz = world velocity, w = rotation_rad (or packed mode+seed bucket)
    vec4 color;    // linear HDR rgb, a = alpha
    vec4 params;   // x = kind (0..7), y = life_t (0..1), z = stretch (<0 => horiz ring), w = depth_softness
};

layout(set = 0, binding = 0, std140) uniform FrameUBO3D {
    mat4 view_proj;
    mat4 inv_view_proj_rot;
    mat4 cascade_vp[4];
    vec4 cascade_splits;
    vec4 cam_world_time;
    vec4 sun_dir_int;
    vec4 sun_col_amb;
    vec4 amb_col_fog_start;
    vec4 fog_col_density;
    vec4 sky_zenith_exp;
    vec4 sky_horizon_cnt;
    vec4 flags;
    vec4 weather_params;
    vec4 tile_params;
    vec4 fsr_vp;
    mat4 spot_vp[4];
    vec4 skybox_params;
} ubo;

layout(set = 1, binding = 1, std430) readonly buffer ParticlesSSBO {
    GpuParticle3D particles[];
};

layout(push_constant) uniform ParticlePush {
    vec4 cam_right;
    vec4 cam_up;
    vec4 cam_fwd_time;
} pc;

layout(location = 0) out vec2 out_uv;
layout(location = 1) out vec4 out_color;
layout(location = 2) out vec4 out_params;
layout(location = 3) out vec3 out_rel_pos;
layout(location = 4) flat out uint out_seed;

const vec2 QUAD_CORNERS[6] = vec2[6](
    vec2(-1.0, -1.0),
    vec2( 1.0, -1.0),
    vec2( 1.0,  1.0),
    vec2(-1.0, -1.0),
    vec2( 1.0,  1.0),
    vec2(-1.0,  1.0)
);

void main() {
    GpuParticle3D p = particles[gl_InstanceIndex];
    // Cull dead/invisible particles in vertex stage to eliminate wasted fragment fill-rate
    if (p.color.a <= 0.003 || p.pos_size.w <= 0.0005) {
        gl_Position = vec4(2.0, 2.0, 2.0, 1.0);
        out_uv = vec2(2.0);
        out_color = vec4(0.0);
        out_params = vec4(0.0);
        out_rel_pos = vec3(0.0);
        out_seed = gl_InstanceIndex;
        return;
    }

    vec2 corner = QUAD_CORNERS[gl_VertexIndex % 6];
    float half_sz = max(p.pos_size.w, 0.002) * 0.5;
    float stretch = p.params.z;
    int kind = int(p.params.x + 0.5);
    float rot_raw = p.vel_rot.w;
    float bill_rot = rot_raw;

    // Pack sub-mode into upper 16 bits and stable per-particle seed into lower 16 bits
    uint mode = 0u;
    uint seed16 = gl_InstanceIndex & 0xFFFFu;

    if (kind == 2 && stretch <= 0.001 && stretch >= -0.5) {
        if (rot_raw >= 100.0 && rot_raw < 400.0) {
            // Mode 1: Upright advected hydrocarbon flame tongue (stable seed from rot_raw)
            mode = 1u;
            seed16 = uint(fract((rot_raw - 100.0) * 0.3713) * 65535.0) & 0xFFFFu;
        } else if (rot_raw >= 400.0 && rot_raw < 800.0) {
            // Mode 2: Soot-crusted fuel-air explosion fireball (16-radian bucket keeps seed stable under spin)
            mode = 2u;
            float bucket = floor((rot_raw - 400.0) * 0.0625);
            seed16 = uint(bucket * 257.0 + 31.0) & 0xFFFFu;
            bill_rot = rot_raw - 400.0;
        } else if (abs(rot_raw) < 0.001 && p.vel_rot.y > 0.25) {
            // Legacy rising flame (e.g. Molotov wick trail) -> upright flame tongue
            mode = 1u;
        } else if (p.pos_size.w >= 0.45 && p.params.y > 0.05) {
            // Legacy large explosion flame -> soot-crusted fireball
            mode = 2u;
        }
    } else if (kind == 1 && stretch <= 0.001 && stretch >= -0.5) {
        if (rot_raw >= 800.0 && rot_raw < 1200.0) {
            // Mode 3: Fire-lit volumetric backlit smoke plume (16-radian bucket keeps seed stable under spin)
            mode = 3u;
            float bucket = floor((rot_raw - 800.0) * 0.0625);
            seed16 = uint(bucket * 271.0 + 53.0) & 0xFFFFu;
            bill_rot = rot_raw - 800.0;
        }
    }

    vec3 axis_x;
    vec3 axis_y;
    vec3 center_off = vec3(0.0);

    if (stretch < -0.5) {
        // Horizontal ground-aligned ring (shockwaves, water ripples)
        float c = cos(bill_rot);
        float s = sin(bill_rot);
        axis_x = vec3(c, 0.0, s) * half_sz;
        axis_y = vec3(-s, 0.0, c) * half_sz;
    } else if (stretch > 0.001) {
        // Velocity-stretched billboard (sparks, embers, pressurized flame jets, blood jets, tracers)
        vec3 vel = p.vel_rot.xyz;
        float pos_l2 = dot(p.pos_size.xyz, p.pos_size.xyz);
        vec3 to_cam = (pos_l2 > 1e-8) ? (-p.pos_size.xyz * inversesqrt(pos_l2)) : vec3(0.0, 0.0, 1.0);
        vec3 v_proj = vel - to_cam * dot(vel, to_cam);
        float vp2 = dot(v_proj, v_proj);
        if (vp2 > 0.0225) {
            float inv_vl = inversesqrt(vp2);
            float v_len = vp2 * inv_vl;
            vec3 v_dir = v_proj * inv_vl;
            vec3 side_raw = cross(to_cam, v_dir);
            float sl2 = dot(side_raw, side_raw);
            vec3 side = (sl2 > 1e-8) ? (side_raw * inversesqrt(sl2)) : pc.cam_right.xyz;
            // Clamp extreme stretch ratios so high-speed sparks stay razor-crisp instead of screen-tearing
            float len_ext = half_sz + min(v_len * stretch, max(half_sz * 14.0, 0.85));
            axis_x = side * half_sz;
            axis_y = v_dir * len_ext;
        } else {
            axis_x = pc.cam_right.xyz * half_sz;
            axis_y = pc.cam_up.xyz * half_sz;
        }
    } else if (mode == 1u) {
        // World-up aligned upright flame tongue with gentle turbulent lean and athletic flame aspect ratio
        float pos_l2 = dot(p.pos_size.xyz, p.pos_size.xyz);
        vec3 to_cam = (pos_l2 > 1e-8) ? (-p.pos_size.xyz * inversesqrt(pos_l2)) : vec3(0.0, 0.0, 1.0);
        vec3 w_up = vec3(0.0, 1.0, 0.0);
        vec3 up_proj = w_up - to_cam * dot(w_up, to_cam);
        float up_l2 = dot(up_proj, up_proj);
        vec3 up_dir = (up_l2 > 0.06) ? (up_proj * inversesqrt(up_l2)) : pc.cam_up.xyz;
        vec3 right_raw = cross(up_dir, to_cam);
        float rl2 = dot(right_raw, right_raw);
        vec3 right_dir = (rl2 > 1e-6) ? (right_raw * inversesqrt(rl2)) : pc.cam_right.xyz;
        if (dot(right_dir, pc.cam_right.xyz) < 0.0) {
            right_dir = -right_dir;
        }

        float ph = float(seed16 % 251u) * 1.73;
        float lean = sin(ph * 2.13) * 0.13 + sin(ubo.cam_world_time.w * 4.6 + ph) * 0.065;
        float cl = cos(lean);
        float sl = sin(lean);
        vec3 fx = right_dir * cl + up_dir * sl;
        vec3 fy = -right_dir * sl + up_dir * cl;

        axis_x = fx * (half_sz * 0.86);
        axis_y = fy * (half_sz * 1.42);
        center_off = fy * (half_sz * 0.26);
    } else {
        // Rotated camera-facing billboard
        float c = cos(bill_rot);
        float s = sin(bill_rot);
        vec3 rx = pc.cam_right.xyz * c + pc.cam_up.xyz * s;
        vec3 ry = -pc.cam_right.xyz * s + pc.cam_up.xyz * c;
        axis_x = rx * half_sz;
        axis_y = ry * half_sz;
    }

    vec3 world_rel = p.pos_size.xyz + center_off + axis_x * corner.x + axis_y * corner.y;
    gl_Position = ubo.view_proj * vec4(world_rel, 1.0);
    out_uv = corner;
    out_color = p.color;
    out_params = p.params;
    out_rel_pos = world_rel;
    out_seed = (mode << 16u) | seed16;
}
