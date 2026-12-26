#version 450

layout(push_constant) uniform BloomPush {
    vec4 params0; // x = mode (0=extract, 1=blur, 2=composite), y = threshold, z = intensity, w = posterize_levels
    vec4 params1; // xy = texel_step (blur) or virtual_res (composite), z = crt_scanline, w = packed(crt_curv + preset*10.0)
} u_post;

layout(set = 0, binding = 0) uniform sampler2D u_tex0; // scene (extract/composite) or blur src
layout(set = 0, binding = 1) uniform sampler2D u_tex1; // bloom result (composite)

layout(location = 0) in vec2 v_uv;
layout(location = 0) out vec4 out_color;

vec3 apply_palette_preset(vec3 col, int preset) {
    float lum = dot(col, vec3(0.299, 0.587, 0.114));
    if (preset == 1) {
        // Classic 4-shade handheld green palette
        vec3 c0 = vec3(0.06, 0.22, 0.06);
        vec3 c1 = vec3(0.19, 0.38, 0.19);
        vec3 c2 = vec3(0.54, 0.67, 0.06);
        vec3 c3 = vec3(0.61, 0.74, 0.06);
        if (lum < 0.25) return c0;
        if (lum < 0.50) return c1;
        if (lum < 0.75) return c2;
        return c3;
    } else if (preset == 2) {
        // Warm retro amber/sepia grade
        return vec3(col.r * 1.08, col.g * 0.96, col.b * 0.82);
    } else if (preset == 3) {
        // Cool phosphor CRT tint
        return vec3(col.r * 0.90, col.g * 1.02, col.b * 1.10);
    }
    return col;
}

vec3 sanitize_hdr3(vec3 c) {
    if (isnan(c.x) || isinf(c.x)) c.x = 0.0;
    if (isnan(c.y) || isinf(c.y)) c.y = 0.0;
    if (isnan(c.z) || isinf(c.z)) c.z = 0.0;
    return clamp(c, vec3(0.0), vec3(64.0));
}

void main() {
    int mode = int(u_post.params0.x + 0.5);
    if (mode == 0) {
        vec2 src_scale = (u_post.params1.x > 0.01 && u_post.params1.y > 0.01)
            ? clamp(u_post.params1.xy, vec2(0.05), vec2(1.0))
            : vec2(1.0);
        vec2 texel0 = 1.0 / vec2(max(textureSize(u_tex0, 0), ivec2(1)));
        vec2 lo0 = 0.5 * texel0;
        vec2 hi0 = max(lo0, src_scale - 0.5 * texel0);
        vec2 uv0 = v_uv * src_scale;
        vec3 c0 = sanitize_hdr3(textureLod(u_tex0, clamp(uv0, lo0, hi0), 0.0).rgb);
        vec3 c1 = sanitize_hdr3(textureLod(u_tex0, clamp(uv0 + vec2(-1.25 * texel0.x, -1.25 * texel0.y), lo0, hi0), 0.0).rgb);
        vec3 c2 = sanitize_hdr3(textureLod(u_tex0, clamp(uv0 + vec2( 1.25 * texel0.x, -1.25 * texel0.y), lo0, hi0), 0.0).rgb);
        vec3 c3 = sanitize_hdr3(textureLod(u_tex0, clamp(uv0 + vec2(-1.25 * texel0.x,  1.25 * texel0.y), lo0, hi0), 0.0).rgb);
        vec3 c4 = sanitize_hdr3(textureLod(u_tex0, clamp(uv0 + vec2( 1.25 * texel0.x,  1.25 * texel0.y), lo0, hi0), 0.0).rgb);

        // 5-tap bilinear partial-luminance weighting suppresses sub-pixel specular fireflies
        // while relaxing compression on coherent ultra-HDR emitters (photon ring, accretion plasma, sparks)
        const vec3 luma_w = vec3(0.2126, 0.7152, 0.0722);
        float l0 = dot(c0, luma_w);
        float l1 = dot(c1, luma_w);
        float l2 = dot(c2, luma_w);
        float l3 = dot(c3, luma_w);
        float l4 = dot(c4, luma_w);
        float avg_l = (l0 + l1 + l2 + l3 + l4) * 0.2;
        float coherent_hi = smoothstep(2.4, 7.0, avg_l);
        float karis_k = mix(0.25, 0.16, coherent_hi);
        float kw0 = 0.28 / (1.0 + l0 * karis_k);
        float kw1 = 0.18 / (1.0 + l1 * karis_k);
        float kw2 = 0.18 / (1.0 + l2 * karis_k);
        float kw3 = 0.18 / (1.0 + l3 * karis_k);
        float kw4 = 0.18 / (1.0 + l4 * karis_k);
        float kw_sum = max(kw0 + kw1 + kw2 + kw3 + kw4, 1e-4);
        vec3 c = (c0 * kw0 + c1 * kw1 + c2 * kw2 + c3 * kw3 + c4 * kw4) / kw_sum;

        // Perceptual soft-knee threshold keeps overcast sky and concrete haze-free while blooming lamps, sights, and plasma
        float lum_max = max(c.r, max(c.g, c.b));
        float lum_rel = dot(c, luma_w);
        float lum = mix(lum_rel, lum_max, 0.74);
        float th = u_post.params0.y;
        float knee = clamp(th * 0.12, 0.05, 0.18);
        float rq = clamp(lum - th + knee, 0.0, 2.0 * knee);
        float w = max((rq * rq) / (4.0 * knee + 1e-5), lum - th);
        // Chromatic halation: warm copper-amber for fiery emitters, electric cyan-sapphire edge for Hawking plasma
        float hal_w = smoothstep(th * 1.55, th * 3.60, lum);
        float is_cool = smoothstep(-0.05, 0.35, c.b - c.r);
        vec3 hal_warm = vec3(1.16, 0.90, 0.78);
        vec3 hal_cool = vec3(0.86, 1.02, 1.24);
        vec3 hal_tint = mix(vec3(1.0), mix(hal_warm, hal_cool, is_cool), hal_w * 0.38);
        // Keep mid-bright daylight sky/concrete restrained while letting plasma cores keep rich chromatic glow
        float emitter_lift = mix(0.82, 1.06, smoothstep(th * 1.15, th * 2.40, lum))
                           + smoothstep(th * 3.0, th * 9.0, lum) * 0.12;
        vec3 bright = c * hal_tint * ((w * emitter_lift) / max(lum, 1e-4));
        // Preserve vibrant saturation on intense plasma cores so orange/amber/cyan glow instead of bleaching white
        float blum = dot(bright, luma_w);
        float sat_boost = 1.0 + smoothstep(th * 1.85, th * 6.5, lum) * 0.30;
        bright = max(vec3(blum) + (bright - vec3(blum)) * sat_boost, vec3(0.0));
        out_color = vec4(min(bright, vec3(22.0)), 1.0);
    } else if (mode == 1) {
        // Bilinear-paired separable Gaussian (7 taps equivalent to 15-tap kernel)
        const float offs[3] = float[3](1.4236, 3.3277, 5.2443);
        const float ws[3]   = float[3](0.28386, 0.10706, 0.01842);
        vec2 step_uv = u_post.params1.xy * 1.45;
        vec2 texel0 = 1.0 / vec2(max(textureSize(u_tex0, 0), ivec2(1)));
        vec2 lo0 = 0.5 * texel0;
        vec2 hi0 = vec2(1.0) - lo0;
        vec3 result = sanitize_hdr3(textureLod(u_tex0, clamp(v_uv, lo0, hi0), 0.0).rgb) * 0.18132;
        for (int i = 0; i < 3; ++i) {
            vec2 off = step_uv * offs[i];
            result += sanitize_hdr3(textureLod(u_tex0, clamp(v_uv + off, lo0, hi0), 0.0).rgb) * ws[i];
            result += sanitize_hdr3(textureLod(u_tex0, clamp(v_uv - off, lo0, hi0), 0.0).rgb) * ws[i];
        }
        // Subtle horizontal anamorphic streak strictly on ultra-HDR emitters; never washes out daylight or blasts
        if (abs(u_post.params1.x) > abs(u_post.params1.y)) {
            vec2 a_step = u_post.params1.xy;
            vec3 ap1 = sanitize_hdr3(textureLod(u_tex0, clamp(v_uv + a_step * 9.0, lo0, hi0), 0.0).rgb);
            vec3 am1 = sanitize_hdr3(textureLod(u_tex0, clamp(v_uv - a_step * 9.0, lo0, hi0), 0.0).rgb);
            vec3 ap2 = sanitize_hdr3(textureLod(u_tex0, clamp(v_uv + a_step * 16.5, lo0, hi0), 0.0).rgb);
            vec3 am2 = sanitize_hdr3(textureLod(u_tex0, clamp(v_uv - a_step * 16.5, lo0, hi0), 0.0).rgb);
            float e1 = max(max(ap1.r, max(ap1.g, ap1.b)), max(am1.r, max(am1.g, am1.b)));
            float e2 = max(max(ap2.r, max(ap2.g, ap2.b)), max(am2.r, max(am2.g, am2.b)));
            float g1 = smoothstep(1.30, 4.00, e1);
            float g2 = smoothstep(1.75, 5.20, e2);
            vec3 streak = (ap1 + am1) * (0.028 * g1) + (ap2 + am2) * (0.015 * g2);
            float is_cool_s = smoothstep(-0.05, 0.35, (ap1.b + am1.b) - (ap1.r + am1.r));
            vec3 s_tint = mix(vec3(1.10, 0.96, 0.84), vec3(0.88, 1.02, 1.20), is_cool_s);
            result += streak * s_tint;
        }
        out_color = vec4(max(result, vec3(0.0)), 1.0);
    } else {
        vec2 uv = v_uv;
        float preset_packed = floor(u_post.params1.w / 10.0);
        int palette_preset = int(preset_packed + 0.5);
        float crt_curv = u_post.params1.w - preset_packed * 10.0;
        float crt_scan = u_post.params1.z;

        // Optional CRT barrel curvature
        if (crt_curv > 0.001) {
            vec2 centered = uv * 2.0 - 1.0;
            vec2 offset = centered.yx * centered.yx * crt_curv;
            centered += centered * offset;
            uv = centered * 0.5 + 0.5;
            if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0) {
                out_color = vec4(0.0, 0.0, 0.0, 1.0);
                return;
            }
        }

        // Optional virtual-resolution pixel quantization
        vec2 sample_uv = uv;
        if (u_post.params1.x >= 32.0 && u_post.params1.y >= 32.0) {
            vec2 vres = u_post.params1.xy;
            sample_uv = (floor(uv * vres) + 0.5) / vres;
        }

        vec3 scene = textureLod(u_tex0, sample_uv, 0.0).rgb;
        vec3 bloom = textureLod(u_tex1, sample_uv, 0.0).rgb * u_post.params0.z;
        vec3 combined = scene + bloom;
        vec3 mapped = combined / (vec3(1.0) + max(combined - vec3(1.0), vec3(0.0)) * 0.6);
        mapped = clamp(mapped, 0.0, 1.0);

        // Optional retro color posterization & palette tint
        if (u_post.params0.w >= 2.0) {
            float levels = u_post.params0.w;
            mapped = floor(mapped * levels + 0.5) / levels;
        }
        if (palette_preset > 0) {
            mapped = apply_palette_preset(mapped, palette_preset);
        }

        // Optional CRT horizontal scanlines + phosphor edge vignette
        if (crt_scan > 0.001) {
            float rows = (u_post.params1.y >= 32.0) ? u_post.params1.y : 240.0;
            float sl = 0.5 + 0.5 * sin(uv.y * rows * 3.14159265 * 2.0);
            mapped *= mix(1.0, 0.72 + 0.28 * sl, clamp(crt_scan, 0.0, 1.0));
            vec2 vig_d = uv * 2.0 - 1.0;
            float vig = clamp(1.0 - dot(vig_d, vig_d) * 0.22 * crt_scan, 0.5, 1.0);
            mapped *= vig;
        }

        out_color = vec4(clamp(mapped, 0.0, 1.0), 1.0);
    }
}
