#version 450
// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 buntatoes
//
// Weighted Blended Order-Independent Transparency (WBOIT) accumulation pass.
// Reference: McGuire & Bavoil (2013), "Weighted Blended Order-Independent
// Transparency", Journal of Computer Graphics Techniques.
//
// Expected pipeline state:
//   Depth test: enabled (read-only), Depth write: disabled
//   Attachment 0 (out_accum, RGBA16F): clear (0,0,0,0), blend ONE / ONE
//   Attachment 1 (out_reveal, R8 or R16F): clear (1), blend ZERO / ONE_MINUS_SRC_COLOR

layout(push_constant) uniform WboitAccumPush {
    float near_z;       // positive perspective near plane
    float far_z;        // positive perspective far plane
    float weight_scale; // tunable multiplier (default 1.0)
    uint  reversed_z;   // 0 = standard [0..1] depth, 1 = reversed-Z [1..0]
} pc;

layout(set = 0, binding = 0) uniform sampler2D u_albedo;

layout(location = 0) in vec4 v_color;
layout(location = 1) in vec2 v_uv;

layout(location = 0) out vec4 out_accum;
layout(location = 1) out float out_reveal;

vec4 sanitize_rgba(vec4 c) {
    vec4 s = vec4(
        (isnan(c.r) || isinf(c.r)) ? 0.0 : c.r,
        (isnan(c.g) || isinf(c.g)) ? 0.0 : c.g,
        (isnan(c.b) || isinf(c.b)) ? 0.0 : c.b,
        (isnan(c.a) || isinf(c.a)) ? 0.0 : c.a
    );
    return vec4(clamp(s.rgb, vec3(0.0), vec3(65504.0)), clamp(s.a, 0.0, 1.0));
}

float linearize_depth(float raw_d, float near_z, float far_z, uint reversed_z) {
    float z = clamp(raw_d, 0.0, 1.0);
    if (reversed_z != 0u) {
        z = 1.0 - z;
    }
    float n = max(near_z, 1e-4);
    float f = max(far_z, n + 1e-3);
    return (n * f) / max(f - z * (f - n), 1e-5);
}

void main() {
    vec4 tex = sanitize_rgba(texture(u_albedo, v_uv));
    vec4 base = sanitize_rgba(v_color);
    vec3 color_rgb = clamp(tex.rgb * base.rgb, vec3(0.0), vec3(65504.0));
    float alpha = clamp(tex.a * base.a, 0.0, 1.0);

    if (alpha <= 1e-4) {
        discard;
    }

    float z = linearize_depth(gl_FragCoord.z, pc.near_z, pc.far_z, pc.reversed_z);
    float z_norm_5 = z * 0.2;       // z / 5.0
    float z_norm_200 = z * 0.005;   // z / 200.0
    float z2 = z_norm_5 * z_norm_5;
    float z6 = (z_norm_200 * z_norm_200) * (z_norm_200 * z_norm_200) * (z_norm_200 * z_norm_200);

    // McGuire & Bavoil (2013) depth-based weight clamped to avoid RGBA16F overflow
    float raw_w = 10.0 / (1e-5 + z2 + z6);
    float scale = (pc.weight_scale > 0.0 && !isnan(pc.weight_scale) && !isinf(pc.weight_scale))
        ? pc.weight_scale
        : 1.0;
    float weight = clamp(alpha * clamp(raw_w, 1e-2, 3e3) * scale, 1e-2, 3e3);

    vec3 premul = color_rgb * alpha;
    out_accum = vec4(clamp(premul * weight, vec3(0.0), vec3(65504.0)), clamp(alpha * weight, 0.0, 65504.0));
    out_reveal = alpha;
}
