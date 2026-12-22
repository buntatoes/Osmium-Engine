#version 450

struct GpuParticle3D {
    vec4 pos_size; // xyz = camera-relative world pos, w = current radius/size
    vec4 vel_rot;  // xyz = world velocity, w = rotation_rad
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
    vec2 corner = QUAD_CORNERS[gl_VertexIndex % 6];
    float half_sz = max(p.pos_size.w, 0.002) * 0.5;
    float stretch = p.params.z;

    vec3 axis_x;
    vec3 axis_y;

    if (stretch < -0.5) {
        // Horizontal ground-aligned ring (shockwaves, water ripples, magic circles)
        float c = cos(p.vel_rot.w);
        float s = sin(p.vel_rot.w);
        axis_x = vec3(c, 0.0, s) * half_sz;
        axis_y = vec3(-s, 0.0, c) * half_sz;
    } else if (stretch > 0.001) {
        // Velocity-stretched billboard (sparks, rain, blood jets, tracers)
        vec3 vel = p.vel_rot.xyz;
        vec3 to_cam = normalize(-p.pos_size.xyz + vec3(1e-5));
        vec3 v_proj = vel - to_cam * dot(vel, to_cam);
        float v_len = length(v_proj);
        if (v_len > 0.15) {
            vec3 v_dir = v_proj / v_len;
            vec3 side = normalize(cross(to_cam, v_dir));
            float len_ext = half_sz + v_len * stretch;
            axis_x = side * half_sz;
            axis_y = v_dir * len_ext;
        } else {
            axis_x = pc.cam_right.xyz * half_sz;
            axis_y = pc.cam_up.xyz * half_sz;
        }
    } else {
        // Rotated camera-facing billboard
        float c = cos(p.vel_rot.w);
        float s = sin(p.vel_rot.w);
        vec3 rx = pc.cam_right.xyz * c + pc.cam_up.xyz * s;
        vec3 ry = -pc.cam_right.xyz * s + pc.cam_up.xyz * c;
        axis_x = rx * half_sz;
        axis_y = ry * half_sz;
    }

    vec3 world_rel = p.pos_size.xyz + axis_x * corner.x + axis_y * corner.y;
    gl_Position = ubo.view_proj * vec4(world_rel, 1.0);
    out_uv = corner;
    out_color = p.color;
    out_params = p.params;
    out_rel_pos = world_rel;
    out_seed = gl_InstanceIndex;
}
