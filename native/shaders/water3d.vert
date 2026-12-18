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

void main() {
    GpuObject3D obj = objects[gl_InstanceIndex];
    vec4 rel_pos = obj.model * vec4(in_pos, 1.0);
    vec2 wxz = ubo.cam_world_time.xz + rel_pos.xz;
    float t = ubo.cam_world_time.w;

    float w1 = sin(wxz.x * 0.42 + t * 1.65) * 0.085;
    float w2 = cos(wxz.y * 0.54 - t * 1.35) * 0.075;
    float w3 = sin((wxz.x * 0.35 + wxz.y * 0.48) + t * 2.15) * 0.055;
    float wave_h = w1 + w2 + w3;
    rel_pos.y += wave_h;

    gl_Position = ubo.view_proj * rel_pos;
    out_rel_pos = rel_pos.xyz;
    out_world_xz = wxz;
    out_uv = in_uv;
    out_wave_h = wave_h;
    out_inst_id = gl_InstanceIndex;
}
