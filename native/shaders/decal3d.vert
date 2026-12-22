#version 450

struct GpuDecal3D {
    mat4 model;
    mat4 inv_model;
    vec4 color;
    vec4 params;    // x=kind, y=fade, z=age, w=softness
    vec4 normal_up; // xyz=projection axis, w=normal_threshold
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

layout(set = 1, binding = 1, std430) readonly buffer DecalsSSBO {
    GpuDecal3D decals[];
};

layout(location = 0) in vec3 in_pos;
layout(location = 1) in vec3 in_normal;
layout(location = 2) in vec4 in_tangent;
layout(location = 3) in vec2 in_uv;
layout(location = 4) in uvec4 in_joints;
layout(location = 5) in vec4 in_weights;

layout(location = 0) flat out uint out_decal_idx;

void main() {
    GpuDecal3D dec = decals[gl_InstanceIndex];
    vec4 rel_pos = dec.model * vec4(in_pos, 1.0);
    gl_Position = ubo.view_proj * rel_pos;
    out_decal_idx = gl_InstanceIndex;
}
