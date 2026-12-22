#version 450

struct GpuObject3D {
    mat4 model;
    vec4 base_color;
    vec4 emissive_color;
    vec4 pbr_params;
    vec4 extra_params;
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

layout(set = 0, binding = 1, std430) readonly buffer ObjectsSSBO {
    GpuObject3D objects[];
};

layout(location = 0) in vec3 in_pos;
layout(location = 1) in vec3 in_normal;
layout(location = 2) in vec4 in_tangent;
layout(location = 3) in vec2 in_uv;

layout(location = 0) out vec3 out_rel_pos;
layout(location = 1) out vec2 out_world_xz;
layout(location = 2) out vec2 out_uv;
layout(location = 3) out float out_wave_h;
layout(location = 4) flat out uint out_inst_id;
layout(location = 5) out vec3 out_gerstner_n;
layout(location = 6) out vec3 out_gerstner_t;
layout(location = 7) out vec3 out_gerstner_b;
layout(location = 8) out float out_jacobian;

const float PI = 3.14159265359;

// 8-wave directional Gerstner (trochoidal) spectrum:
// (dir_x, dir_z, wavelength_m, amplitude_m) and (steepness_Q, phase_offset).
// Waves 0..3 stay phase-locked with physics_3d.hln buoyancy sampling so floating
// bodies ride the visual swells.
const int GERSTNER_COUNT = 8;
const vec4 WAVE_DIR_WL_AMP[8] = vec4[8](
    vec4( 0.9404,  0.3401, 15.6, 0.0150),
    vec4( 0.7828, -0.6223, 12.2, 0.0120),
    vec4( 0.5593,  0.8290,  9.8, 0.0090),
    vec4(-0.4789,  0.8779,  6.7, 0.0060),
    vec4( 0.3000, -0.9539,  7.6, 0.0056),
    vec4( 0.1700,  0.9854,  5.1, 0.0044),
    vec4(-0.1900, -0.9818,  3.8, 0.0034),
    vec4( 0.0900,  0.9959,  2.7, 0.0024)
);
const vec2 WAVE_STEEP_PHASE[8] = vec2[8](
    vec2(0.28, 0.40),
    vec2(0.26, 1.85),
    vec2(0.24, 3.10),
    vec2(0.22, 0.95),
    vec2(0.22, 4.70),
    vec2(0.20, 2.55),
    vec2(0.18, 5.15),
    vec2(0.16, 3.80)
);

void main() {
    GpuObject3D obj = objects[gl_InstanceIndex];
    vec4 rel_pos = obj.model * vec4(in_pos, 1.0);
    vec2 wxz = ubo.cam_world_time.xz + rel_pos.xz;
    float t = ubo.cam_world_time.w;

    vec2 flow_xz = (obj.extra_params.w > 0.5) ? obj.extra_params.xz : vec2(0.15, 0.0);
    float wave_sc = (obj.pbr_params.w > 0.5) ? max(obj.pbr_params.z, 0.0) : 1.0;
    float wind_boost = 1.0 + clamp(ubo.weather_params.w * 0.09 + ubo.weather_params.x * 0.34, 0.0, 0.72);
    float edge_d = min(min(in_uv.x, 1.0 - in_uv.x), min(in_uv.y, 1.0 - in_uv.y));
    float shore_damp = smoothstep(0.0, 0.075, edge_d);
    float eff_scale = wave_sc * wind_boost * shore_damp;

    vec3 disp = vec3(0.0);
    vec3 dp_dx = vec3(1.0, 0.0, 0.0);
    vec3 dp_dz = vec3(0.0, 0.0, 1.0);

    for (int i = 0; i < GERSTNER_COUNT; ++i) {
        vec2 D = normalize(WAVE_DIR_WL_AMP[i].xy);
        float wl = WAVE_DIR_WL_AMP[i].z;
        float k = (2.0 * PI) / wl;
        float amp = WAVE_DIR_WL_AMP[i].w * eff_scale;
        float steep = WAVE_STEEP_PHASE[i].x;
        // Clamp horizontal trochoidal displacement so the Jacobian stays positive (no foldover)
        float q_a = min(steep / max(k * float(GERSTNER_COUNT), 1e-4), amp * 4.2);
        float omega = sqrt(9.81 * k) * 0.52 + dot(D, flow_xz) * k;
        float theta = k * dot(D, wxz) - omega * t + WAVE_STEEP_PHASE[i].y;

        float s = sin(theta);
        float c = cos(theta);

        disp.x += q_a * D.x * c;
        disp.y += amp * s;
        disp.z += q_a * D.y * c;

        float kqa_s = k * q_a * s;
        float ka_c = k * amp * c;

        dp_dx.x -= D.x * D.x * kqa_s;
        dp_dx.y += D.x * ka_c;
        dp_dx.z -= D.x * D.y * kqa_s;

        dp_dz.x -= D.x * D.y * kqa_s;
        dp_dz.y += D.y * ka_c;
        dp_dz.z -= D.y * D.y * kqa_s;
    }

    rel_pos.xyz += disp;
    vec3 g_t = normalize(dp_dx);
    vec3 g_b = normalize(dp_dz);
    vec3 g_n = normalize(cross(dp_dz, dp_dx));
    float jacobian = dp_dx.x * dp_dz.z - dp_dx.z * dp_dz.x;

    gl_Position = ubo.view_proj * rel_pos;
    out_rel_pos = rel_pos.xyz;
    out_world_xz = ubo.cam_world_time.xz + rel_pos.xz;
    out_uv = in_uv;
    out_wave_h = disp.y;
    out_inst_id = gl_InstanceIndex;
    out_gerstner_n = g_n;
    out_gerstner_t = g_t;
    out_gerstner_b = g_b;
    out_jacobian = jacobian;
}
