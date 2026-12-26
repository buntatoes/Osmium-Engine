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

layout(set = 0, binding = 3, std430) readonly buffer BonesSSBO {
    mat4 bones[];
};

layout(set = 0, binding = 11, std430) readonly buffer PrevObjectsSSBO {
    mat4 prev_models[];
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
layout(location = 6) flat out uint out_uv_mode;
layout(location = 7) out vec4 out_curr_clip;
layout(location = 8) out vec4 out_prev_clip;

vec3 safe_norm3(vec3 v, vec3 fallback) {
    float len2 = dot(v, v);
    return (len2 > 1e-10) ? (v * inversesqrt(len2)) : fallback;
}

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
            local_nrm = safe_norm3(skin_n * local_nrm, vec3(0.0, 1.0, 0.0));
            local_tan = safe_norm3(skin_n * local_tan, vec3(1.0, 0.0, 0.0));
        }
    }

    vec4 rel_pos = obj.model * local_pos;
    gl_Position = ubo.view_proj * rel_pos;

    // Exact unjittered current & previous-frame clip positions for per-object TAA + Motion Blur velocity
    out_curr_clip = ubo.unjit_view_proj * rel_pos;
    vec4 prev_rel = prev_models[gl_InstanceIndex] * local_pos;
    out_prev_clip = ubo.prev_unjit_view_proj * prev_rel;

    mat3 m3 = mat3(obj.model);
    float det = determinant(m3);
    mat3 norm_mat = (abs(det) > 1e-8) ? transpose(inverse(m3)) : m3;
    vec3 N = safe_norm3(norm_mat * local_nrm, vec3(0.0, 1.0, 0.0));
    vec3 fallback_t = (abs(N.y) < 0.99) ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
    fallback_t = safe_norm3(cross(fallback_t, N), vec3(1.0, 0.0, 0.0));
    vec3 T = safe_norm3(norm_mat * local_tan, fallback_t);
    vec3 T_ortho = T - dot(T, N) * N;
    T = safe_norm3(T_ortho, fallback_t);
    vec3 B = cross(N, T) * ((in_tangent.w < 0.0) ? -1.0 : 1.0);

    out_rel_pos = rel_pos.xyz;
    out_normal = N;
    out_tangent = T;
    out_bitangent = B;
    uint packed_mode = uint(max(obj.extra_params.y + 0.25, 0.0));
    uint uv_mode = packed_mode / 8u;
    vec2 final_uv = in_uv * obj.pbr_params.zw;
    if (uv_mode == 1u) {
        final_uv = vec2(in_uv.x, 1.0 - in_uv.y) * obj.pbr_params.zw;
    } else if (uv_mode == 2u) {
        vec3 mscl = vec3(length(obj.model[0].xyz), length(obj.model[1].xyz), length(obj.model[2].xyz));
        vec3 an = abs(local_nrm);
        vec2 span = vec2(mscl.x, mscl.y);
        if (an.x >= an.y && an.x >= an.z) {
            span = vec2(mscl.z, mscl.y);
        } else if (an.y >= an.x && an.y >= an.z) {
            span = vec2(mscl.x, mscl.z);
        }
        final_uv = vec2(in_uv.x * span.x, (1.0 - in_uv.y) * span.y) * obj.pbr_params.zw;
    }
    out_uv = final_uv;
    out_inst_id = gl_InstanceIndex;
    out_uv_mode = uv_mode;
}
