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
        vec3 c0 = sanitize_hdr3(texture(u_tex0, clamp(uv0, lo0, hi0)).rgb);
        vec3 c1 = sanitize_hdr3(texture(u_tex0, clamp(uv0 + vec2(-texel0.x, -texel0.y), lo0, hi0)).rgb);
        vec3 c2 = sanitize_hdr3(texture(u_tex0, clamp(uv0 + vec2( texel0.x, -texel0.y), lo0, hi0)).rgb);
        vec3 c3 = sanitize_hdr3(texture(u_tex0, clamp(uv0 + vec2(-texel0.x,  texel0.y), lo0, hi0)).rgb);
        vec3 c4 = sanitize_hdr3(texture(u_tex0, clamp(uv0 + vec2( texel0.x,  texel0.y), lo0, hi0)).rgb);

        // Karis partial-luminance weighting prevents sub-pixel specular fireflies from shimmering
        float kw0 = 0.36 / (1.0 + dot(c0, vec3(0.2126, 0.7152, 0.0722)) * 0.25);
        float kw1 = 0.16 / (1.0 + dot(c1, vec3(0.2126, 0.7152, 0.0722)) * 0.25);
        float kw2 = 0.16 / (1.0 + dot(c2, vec3(0.2126, 0.7152, 0.0722)) * 0.25);
        float kw3 = 0.16 / (1.0 + dot(c3, vec3(0.2126, 0.7152, 0.0722)) * 0.25);
        float kw4 = 0.16 / (1.0 + dot(c4, vec3(0.2126, 0.7152, 0.0722)) * 0.25);
        vec3 c = (c0 * kw0 + c1 * kw1 + c2 * kw2 + c3 * kw3 + c4 * kw4) / max(kw0 + kw1 + kw2 + kw3 + kw4, 1e-4);

        // Selective HDR threshold with tighter knee so pale overcast sky & concrete stay haze-free
        float lum = max(c.r, max(c.g, c.b));
        float th = u_post.params0.y;
        float knee = clamp(th * 0.22, 0.08, 0.30);
        float rq = clamp(lum - th + knee, 0.0, 2.0 * knee);
        float w = max((rq * rq) / (4.0 * knee + 1e-5), lum - th);
        // Gentle filmic red-orange halation bias strictly on high-intensity HDR emitters/glints
        float hal_w = smoothstep(th * 1.45, th * 3.20, lum);
        vec3 hal_tint = mix(vec3(1.0), vec3(1.12, 0.94, 0.88), hal_w * 0.55);
        vec3 bright = c * hal_tint * (w / max(lum, 1e-4));
        out_color = vec4(max(bright, vec3(0.0)), 1.0);
    } else if (mode == 1) {
        const float weights[8] = float[8](
            0.18088, 0.16323, 0.11996, 0.07181,
            0.03500, 0.01389, 0.00449, 0.00118
        );
        vec2 step_uv = u_post.params1.xy * 1.45;
        vec2 texel0 = 1.0 / vec2(max(textureSize(u_tex0, 0), ivec2(1)));
        vec2 lo0 = 0.5 * texel0;
        vec2 hi0 = vec2(1.0) - lo0;
        vec3 result = sanitize_hdr3(texture(u_tex0, clamp(v_uv, lo0, hi0)).rgb) * weights[0];
        for (int i = 1; i < 8; ++i) {
            vec2 off = step_uv * float(i);
            result += sanitize_hdr3(texture(u_tex0, clamp(v_uv + off, lo0, hi0)).rgb) * weights[i];
            result += sanitize_hdr3(texture(u_tex0, clamp(v_uv - off, lo0, hi0)).rgb) * weights[i];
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

        vec3 scene = texture(u_tex0, sample_uv).rgb;
        vec3 bloom = texture(u_tex1, sample_uv).rgb * u_post.params0.z;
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
