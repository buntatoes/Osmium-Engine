#version 450

// SPDX-License-Identifier: Apache-2.0
// Stylized toon diffuse/specular shading, Fresnel rim light, and hit-flash
// pass for Osmium Engine's 3D Vulkan pipeline.
// Toon diffuse/specular band shaping and rim tint formulas are adapted from
// Godot Engine 4's BaseMaterial3D shading model (MIT License; see
// THIRD_PARTY_LICENSES.md).

struct GpuObject3D {
    mat4 model;
    vec4 base_color;
    vec4 emissive_color;
    vec4 pbr_params;   // x: roughness, y: metallic, z/w: uv_scale
    vec4 extra_params; // x: rim_strength, y: packed_mode, z: flash_amount, w: skin_base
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

layout(location = 0) in vec3 in_rel_pos;
layout(location = 1) in vec3 in_normal;
layout(location = 2) in vec3 in_tangent;
layout(location = 3) in vec3 in_bitangent;
layout(location = 4) in vec2 in_uv;
layout(location = 5) flat in uint in_inst_id;
layout(location = 6) flat in uint in_uv_mode;

layout(location = 0) out vec4 out_color;

vec3 safe_norm3(vec3 v, vec3 fallback) {
    float len2 = dot(v, v);
    return (len2 > 1e-10) ? (v * inversesqrt(len2)) : fallback;
}

void main() {
    GpuObject3D obj = objects[in_inst_id];
    vec3 N = safe_norm3(in_normal, vec3(0.0, 1.0, 0.0));
    vec3 V = safe_norm3(-in_rel_pos, vec3(0.0, 0.0, 1.0));
    vec3 L = safe_norm3(-ubo.sun_dir_int.xyz, vec3(0.3, 0.8, 0.5));
    vec3 H = safe_norm3(L + V, N);

    vec3 albedo = obj.base_color.rgb;
    float roughness = clamp(obj.pbr_params.x, 0.05, 1.0);
    float rim_strength = clamp(obj.extra_params.x, 0.0, 1.5);
    float flash_amt = clamp(obj.extra_params.z, 0.0, 1.0);

    // Quantized two-band toon diffuse with smooth anti-aliased transition.
    float ndl = dot(N, L);
    float toon_diff = smoothstep(0.02, 0.09, ndl);
    float mid_band = smoothstep(0.45, 0.54, ndl) * 0.25;
    float diff_factor = clamp(toon_diff * 0.78 + mid_band, 0.0, 1.0);

    // Quantized Blinn-Phong toon specular lobe shaped by roughness.
    float ndh = max(dot(N, H), 0.0);
    float spec_exp = mix(96.0, 8.0, roughness * roughness);
    float raw_spec = pow(ndh, spec_exp);
    float toon_spec = smoothstep(0.45, 0.52, raw_spec) * (1.0 - roughness * 0.75);

    // Hemisphere ambient fill keeps shadow sides crisp and readable.
    float hemi = clamp(N.y * 0.5 + 0.5, 0.0, 1.0);
    vec3 ambient = mix(ubo.amb_col_fog_start.rgb * 0.65, ubo.sky_horizon_cnt.rgb * 0.85, hemi)
                 * max(ubo.sun_col_amb.w, 0.15);

    vec3 sun_col = ubo.sun_col_amb.rgb * max(ubo.sun_dir_int.w, 0.0);
    vec3 color = albedo * (ambient + sun_col * diff_factor) + sun_col * toon_spec * 0.55;

    // Fresnel rim lighting tinted softly toward surface albedo.
    if (rim_strength > 0.001) {
        float ndv = clamp(dot(N, V), 0.0, 1.0);
        float rim_band = smoothstep(0.55, 0.78, 1.0 - ndv) * max(ndl * 0.5 + 0.5, 0.25);
        vec3 rim_col = mix(vec3(1.0), albedo, 0.45);
        color += rim_col * rim_band * rim_strength;
    }

    // Emissive contribution and hit-flash override (blends cleanly toward flash tint).
    color += obj.emissive_color.rgb * (1.0 - flash_amt);
    vec3 flash_rgb = (dot(obj.emissive_color.rgb, obj.emissive_color.rgb) > 0.01)
                   ? obj.emissive_color.rgb
                   : vec3(1.0, 0.96, 0.92);
    color = mix(color, flash_rgb, flash_amt);

    out_color = vec4(max(color, vec3(0.0)), obj.base_color.a);
}
