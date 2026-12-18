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

layout(set = 0, binding = 3, std430) readonly buffer BonesSSBO {
    mat4 bones[];
};

layout(location = 0) in vec3 in_pos;
layout(location = 1) in vec3 in_normal;
layout(location = 2) in vec4 in_tangent;
layout(location = 3) in vec2 in_uv;
layout(location = 4) in uvec4 in_joints;
layout(location = 5) in vec4 in_weights;

layout(location = 0) out vec3 out_rel_pos;
layout(location = 1) out vec3 out_normal;
layout(location = 2) out vec3 out_tangent;
layout(location = 3) out vec3 out_bitangent;
layout(location = 4) out vec2 out_uv;
layout(location = 5) flat out uint out_inst_id;

void main() {
    GpuObject3D obj = objects[gl_InstanceIndex];
    vec4 local_pos = vec4(in_pos, 1.0);
    vec3 local_nrm = in_normal;
    vec3 local_tan = in_tangent.xyz;

    if (obj.extra_params.w > 0.5) {
        float wsum = in_weights.x + in_weights.y + in_weights.z + in_weights.w;
        if (wsum > 1e-4) {
            uint base = uint(obj.extra_params.w + 0.5) - 1u;
            vec4 w = in_weights / wsum;
            mat4 skin_m =
                bones[base + in_joints.x] * w.x +
                bones[base + in_joints.y] * w.y +
                bones[base + in_joints.z] * w.z +
                bones[base + in_joints.w] * w.w;
            local_pos = skin_m * local_pos;
            mat3 skin_n = mat3(skin_m);
            local_nrm = normalize(skin_n * local_nrm);
            local_tan = normalize(skin_n * local_tan);
        }
    }

    vec4 rel_pos = obj.model * local_pos;
    gl_Position = ubo.view_proj * rel_pos;

    mat3 norm_mat = mat3(transpose(inverse(obj.model)));
    vec3 N = normalize(norm_mat * local_nrm);
    vec3 T = normalize(norm_mat * local_tan);
    T = normalize(T - dot(T, N) * N);
    vec3 B = cross(N, T) * in_tangent.w;

    out_rel_pos = rel_pos.xyz;
    out_normal = N;
    out_tangent = T;
    out_bitangent = B;
    out_uv = in_uv * obj.pbr_params.zw;
    out_inst_id = gl_InstanceIndex;
}
