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

void main() {
    int mode = int(u_post.params0.x + 0.5);
    if (mode == 0) {
        vec3 c = texture(u_tex0, v_uv).rgb;
        float lum = max(c.r, max(c.g, c.b));
        float th = u_post.params0.y;
        float soft = clamp((lum - th + 0.15) / 0.15, 0.0, 1.0);
        float w = max(lum - th, 0.0) + 0.15 * soft * soft;
        vec3 bright = c * (w / max(lum, 1e-4));
        out_color = vec4(max(bright, vec3(0.0)), 1.0);
    } else if (mode == 1) {
        const float weights[5] = float[5](0.227027, 0.1945946, 0.1216216, 0.054054, 0.016216);
        vec2 step_uv = u_post.params1.xy;
        vec3 result = texture(u_tex0, v_uv).rgb * weights[0];
        for (int i = 1; i < 5; ++i) {
            vec2 off = step_uv * float(i);
            result += texture(u_tex0, v_uv + off).rgb * weights[i];
            result += texture(u_tex0, v_uv - off).rgb * weights[i];
        }
        out_color = vec4(result, 1.0);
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
