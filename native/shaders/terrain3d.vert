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
    mat4 unjit_view_proj;
    mat4 prev_unjit_view_proj;
    vec4 cam_delta_ibl;
} ubo;

layout(set = 0, binding = 1, std430) readonly buffer ObjectsSSBO {
    GpuObject3D objects[];
};

layout(location = 0) in vec3 in_pos;
layout(location = 1) in vec3 in_normal;
layout(location = 2) in vec4 in_tangent;
layout(location = 3) in vec2 in_uv;

layout(location = 0) out vec3 out_rel_pos;
layout(location = 1) out vec3 out_normal;
layout(location = 2) out vec2 out_uv;
layout(location = 3) out vec2 out_detail_uv;
layout(location = 4) flat out uint out_inst_id;
layout(location = 5) out vec4 out_curr_clip;
layout(location = 6) out vec4 out_prev_clip;

void main() {
    GpuObject3D obj = objects[gl_InstanceIndex];
    vec4 rel_pos = obj.model * vec4(in_pos, 1.0);
    gl_Position = ubo.view_proj * rel_pos;

    out_curr_clip = ubo.unjit_view_proj * rel_pos;
    out_prev_clip = ubo.prev_unjit_view_proj * vec4(rel_pos.xyz + ubo.cam_delta_ibl.xyz, 1.0);

    mat3 norm_mat = mat3(transpose(inverse(obj.model)));
    out_rel_pos = rel_pos.xyz;
    out_normal = normalize(norm_mat * in_normal);
    out_uv = in_uv;
    out_detail_uv = in_uv * obj.pbr_params.zw;
    out_inst_id = gl_InstanceIndex;
}
