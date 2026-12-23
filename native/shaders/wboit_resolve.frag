#version 450
// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 buntatoes
//
// Weighted Blended Order-Independent Transparency (WBOIT) full-screen resolve
// and composite pass. Pairs with bloom_post.vert full-screen triangle vertex
// shader and wboit_accum.frag targets.
//
// Zero-division safe, Inf/NaN safe, and alpha-clamped over the opaque HDR scene.

layout(push_constant) uniform WboitResolvePush {
    float max_accum_rgb;  // upper clamp for finite HDR radiance (default 65504.0)
    float min_alpha_eps;  // zero-division epsilon for accum.a (default 1e-4)
    float exposure_scale; // optional radiance multiplier on resolved color (default 1.0)
    uint  mode;           // 0 = composite over u_opaque, 1 = premultiplied overlay only
} pc;

layout(set = 0, binding = 0) uniform sampler2D u_accum;
layout(set = 0, binding = 1) uniform sampler2D u_reveal;
layout(set = 0, binding = 2) uniform sampler2D u_opaque;

layout(location = 0) in vec2 v_uv;
layout(location = 0) out vec4 out_color;

vec3 sanitize_hdr(vec3 c, float limit) {
    vec3 s = vec3(
        isnan(c.r) ? 0.0 : c.r,
        isnan(c.g) ? 0.0 : c.g,
        isnan(c.b) ? 0.0 : c.b
    );
    return clamp(s, vec3(0.0), vec3(limit));
}

void main() {
    float rgb_limit = (pc.max_accum_rgb > 1.0 && !isnan(pc.max_accum_rgb) && !isinf(pc.max_accum_rgb))
        ? pc.max_accum_rgb
        : 65504.0;
    float alpha_eps = (pc.min_alpha_eps > 0.0 && !isnan(pc.min_alpha_eps) && !isinf(pc.min_alpha_eps))
        ? max(pc.min_alpha_eps, 1e-6)
        : 1e-4;
    float exp_scale = (pc.exposure_scale > 0.0 && !isnan(pc.exposure_scale) && !isinf(pc.exposure_scale))
        ? pc.exposure_scale
        : 1.0;

    ivec2 coord = ivec2(gl_FragCoord.xy);
    ivec2 accum_max = max(textureSize(u_accum, 0) - ivec2(1), ivec2(0));
    ivec2 reveal_max = max(textureSize(u_reveal, 0) - ivec2(1), ivec2(0));
    ivec2 opaque_max = max(textureSize(u_opaque, 0) - ivec2(1), ivec2(0));

    vec4 accum = texelFetch(u_accum, clamp(coord, ivec2(0), accum_max), 0);
    float reveal_raw = texelFetch(u_reveal, clamp(coord, ivec2(0), reveal_max), 0).r;
    vec3 opaque_rgb = sanitize_hdr(texelFetch(u_opaque, clamp(coord, ivec2(0), opaque_max), 0).rgb, rgb_limit);

    float transmittance = isnan(reveal_raw) ? 1.0 : clamp(reveal_raw, 0.0, 1.0);
    float out_alpha = clamp(1.0 - transmittance, 0.0, 1.0);

    // No transparent contribution at this pixel
    if (transmittance >= (1.0 - 1e-5) || isnan(accum.a) || accum.a <= 1e-6) {
        if (pc.mode == 1u) {
            out_color = vec4(0.0, 0.0, 0.0, 0.0);
        } else {
            out_color = vec4(opaque_rgb, 1.0);
        }
        return;
    }

    // Overflow guard: replace inf RGB with accum.a before dividing to prevent NaN
    float safe_a = isinf(accum.a) ? rgb_limit : clamp(accum.a, alpha_eps, rgb_limit);
    vec3 accum_rgb = accum.rgb;
    if (isinf(max(abs(accum_rgb.r), max(abs(accum_rgb.g), abs(accum_rgb.b))))) {
        accum_rgb = vec3(safe_a);
    }
    accum_rgb = sanitize_hdr(accum_rgb, rgb_limit);

    vec3 avg_color = clamp((accum_rgb / max(safe_a, alpha_eps)) * exp_scale, vec3(0.0), vec3(rgb_limit));

    if (pc.mode == 1u) {
        out_color = vec4(avg_color * out_alpha, out_alpha);
    } else {
        vec3 composed = avg_color * out_alpha + opaque_rgb * transmittance;
        out_color = vec4(clamp(composed, vec3(0.0), vec3(rgb_limit)), 1.0);
    }
}
