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

layout(set = 0, binding = 3, std430) readonly buffer BonesSSBO {
    mat4 bones[];
};

layout(push_constant) uniform ShadowPush {
    int cascade_idx;
    int pad0;
    int pad1;
    int pad2;
} pc;

layout(location = 0) in vec3 in_pos;
layout(location = 1) in vec3 in_normal;
layout(location = 2) in vec4 in_tangent;
layout(location = 3) in vec2 in_uv;
layout(location = 4) in uvec4 in_joints;
layout(location = 5) in vec4 in_weights;

void main() {
    GpuObject3D obj = objects[gl_InstanceIndex];
    vec4 local_pos = vec4(in_pos, 1.0);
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
        }
    }
    vec4 world_pos = obj.model * local_pos;
    if (pc.cascade_idx >= 0) {
        gl_Position = ubo.cascade_vp[clamp(pc.cascade_idx, 0, 3)] * world_pos;
    } else {
        int sidx = clamp(-pc.cascade_idx - 1, 0, 3);
        gl_Position = ubo.spot_vp[sidx] * world_pos;
    }
}
