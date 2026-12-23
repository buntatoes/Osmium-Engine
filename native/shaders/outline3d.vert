#version 450

// SPDX-License-Identifier: Apache-2.0
// Normal-extruded inverted-hull outline vertex shader matching Osmium Engine's
// 3D Vulkan pipeline bindings and optional skeletal skinning.
// Vertex grow/extrusion outline convention adapted from Godot Engine 4's
// BaseMaterial3D grow pass (MIT License; see THIRD_PARTY_LICENSES.md).

struct GpuObject3D {
    mat4 model;
    vec4 base_color;
    vec4 emissive_color;
    vec4 pbr_params;   // x: roughness, y: metallic, z/w: uv_scale
    vec4 extra_params; // x: outline_width, y: packed_mode, z: flash_amount, w: skin_base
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

layout(set = 0, binding = 3, std430) readonly buffer BonesSSBO {
    mat4 bones[];
};

layout(location = 0) in vec3 in_pos;
layout(location = 1) in vec3 in_normal;
layout(location = 2) in vec4 in_tangent;
layout(location = 3) in vec2 in_uv;
layout(location = 4) in uvec4 in_joints;
layout(location = 5) in vec4 in_weights;

layout(location = 0) flat out uint out_inst_id;

vec3 safe_norm3(vec3 v, vec3 fallback) {
    float len2 = dot(v, v);
    return (len2 > 1e-10) ? (v * inversesqrt(len2)) : fallback;
}

void main() {
    GpuObject3D obj = objects[gl_InstanceIndex];
    vec4 local_pos = vec4(in_pos, 1.0);
    vec3 local_nrm = safe_norm3(in_normal, vec3(0.0, 1.0, 0.0));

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
            local_nrm = safe_norm3(mat3(skin_m) * local_nrm, vec3(0.0, 1.0, 0.0));
        }
    }

    float grow = clamp(obj.extra_params.x, 0.0, 0.25);
    if (grow <= 0.0) {
        grow = 0.02;
    }
    vec4 extruded = vec4(local_pos.xyz + local_nrm * grow, 1.0);
    vec4 rel_pos = obj.model * extruded;
    gl_Position = ubo.view_proj * rel_pos;
    out_inst_id = gl_InstanceIndex;
}
