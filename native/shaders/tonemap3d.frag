#version 450

// SPDX-License-Identifier: Apache-2.0
// High-performance cinematic post-process & tonemapper:
// - Saturation-preserving inset/outset log-EV filmic HDR curve
// - Distance-LOD IGN-rotated Vogel-disk SSAO (incremental rotation, zero in-loop trig)
// - Fast screen-space contact shadows, wet SSR, and crepuscular god-rays
// - 5-tap bilinear optical bloom halation and triangular anti-banding dithering

layout(set = 0, binding = 0) uniform sampler2D u_hdr_scene;
layout(set = 0, binding = 1) uniform sampler2D u_bloom_blur;
layout(set = 0, binding = 2) uniform sampler2D u_depth_tex;

layout(push_constant) uniform TonemapPush {
    vec4 params0;      // x = exposure, y = bloom_intensity, z = ssao_radius, w = ssao_strength
    vec4 params1;      // x = near_z, y = far_z, z = ssao_enabled, w = underwater_factor
    vec4 sun_screen;   // xy = sun screen UV, z = sun visibility [0..1], w = viewport aspect
    vec4 post_fx;      // x = tan(fov_y * 0.5), y = god_ray_strength, z = ssr_strength, w = rain_wetness
    vec4 sun_view;     // xyz = sun dir in view space (+X right, +Y up, +Z forward), w = contact_shadow_strength
    vec4 fsr_params;   // x = mode (0=off, 1..4=upscale, -1=pre-upscaled Verglas), y = sharpness [0..1], z = scale_x, w = scale_y
    vec4 depth_jitter; // xy = jitter_px / render_size, zw = 0
} pc;

layout(location = 0) in vec2 in_uv;
layout(location = 0) out vec4 out_color;

float pow5(float x) {
    float x2 = x * x;
    return x2 * x2 * x;
}

// Saturation-preserving filmic HDR tonemapper with primary-crosstalk inset/outset.
// High-energy neon lights and white-gold incandescent sparks roll smoothly to white
// without hue skewing or flat primary clipping, while shadows stay deep and clean.
vec3 filmic_tonemap(vec3 x) {
    if (isnan(x.x) || isinf(x.x)) x.x = 0.0;
    if (isnan(x.y) || isinf(x.y)) x.y = 0.0;
    if (isnan(x.z) || isinf(x.z)) x.z = 0.0;

    // Column-major primary crosstalk inset matrix (rows sum to 1.0 for exact neutral white)
    const mat3 M_IN = mat3(
        vec3(0.85, 0.07, 0.06),
        vec3(0.10, 0.87, 0.10),
        vec3(0.05, 0.06, 0.84)
    );
    // Exact inverse outset matrix (rows sum to 1.0)
    const mat3 M_OUT = mat3(
        vec3( 1.1915173, -0.0907447, -0.0743054),
        vec3(-0.1298701,  1.1688312, -0.1298701),
        vec3(-0.0616472, -0.0780865,  1.2041756)
    );

    const float MIN_EV = -11.5;
    const float INV_EV_SPAN = 1.0 / 16.0;
    const float SIG_K = 6.35;
    const float SIG_X0 = 0.530;
    const float SIG_LO = 0.0333915; // 1 / (1 + exp(6.35 * 0.530))
    const float INV_SIG_SPAN = 1.0 / (0.9518701 - SIG_LO);

    vec3 v = M_IN * max(x * 1.32, vec3(0.0));
    vec3 ev = clamp((log2(max(v, vec3(1e-6))) - MIN_EV) * INV_EV_SPAN, vec3(0.0), vec3(1.0));
    vec3 sig = 1.0 / (vec3(1.0) + exp(-SIG_K * (ev - SIG_X0)));
    v = clamp((sig - SIG_LO) * INV_SIG_SPAN, vec3(0.0), vec3(1.0));

    // Balanced filmic S-curve with open shadow toe, crisp midtone separation, and smooth highlight rolloff
    v = mix(v, v * v * (3.0 - 2.0 * v), 0.09);
    float luma = dot(v, vec3(0.2126, 0.7152, 0.0722));
    float sat_gain = mix(1.14, 0.94, smoothstep(0.45, 0.90, luma));
    v = max(vec3(0.0), vec3(luma) + sat_gain * (v - vec3(luma)));

    // Restore primaries in midtones while allowing extreme HDR highlights to converge cleanly
    vec3 out_v = mix(M_OUT * v, v, smoothstep(0.68, 0.98, luma) * 0.42);
    out_v = clamp(out_v, vec3(0.0), vec3(1.0));
    vec3 res = pow(max(out_v, vec3(1e-6)), vec3(2.2));

    // Subtle cool-shadow / warm-highlight filmic split grade
    float res_luma = dot(res, vec3(0.2126, 0.7152, 0.0722));
    vec3 shadow_split = mix(vec3(0.978, 0.992, 1.022), vec3(1.0), smoothstep(0.015, 0.22, res_luma));
    vec3 high_split = mix(vec3(1.0), vec3(1.016, 1.002, 0.984), smoothstep(0.55, 0.96, res_luma));
    return res * shadow_split * high_split;
}

// Exact IEC 61966-2-1 linear-to-sRGB transfer function
vec3 linear_to_srgb(vec3 c) {
    c = clamp(c, 0.0, 1.0);
    vec3 lo = c * 12.92;
    vec3 hi = 1.055 * pow(max(c, vec3(1e-6)), vec3(1.0 / 2.4)) - 0.055;
    return mix(lo, hi, step(vec3(0.0031308), c));
}

float ign_hash(vec2 p) {
    return fract(52.9829189 * fract(dot(p, vec2(0.06711056, 0.00583715))));
}

float linearize_depth(float d, float near_z, float far_z) {
    return (near_z * far_z) / max(far_z - d * (far_z - near_z), 1e-4);
}

ivec2 get_depth_ext_size() {
    return max(textureSize(u_depth_tex, 0), ivec2(1));
}

ivec2 depth_ren_size(ivec2 ext_sz, vec2 scale) {
    return clamp(ivec2(round(vec2(ext_sz) * scale)), ivec2(1), ext_sz);
}

float fetch_depth_texel(ivec2 tc, ivec2 ren_sz) {
    return texelFetch(u_depth_tex, clamp(tc, ivec2(0), ren_sz - ivec2(1)), 0).r;
}

float sample_depth_fast(vec2 logical_uv, ivec2 ren_sz) {
    vec2 ren_uv = clamp(logical_uv + pc.depth_jitter.xy, vec2(0.0), vec2(1.0));
    ivec2 tc = clamp(ivec2(floor(ren_uv * vec2(ren_sz))), ivec2(0), ren_sz - ivec2(1));
    return texelFetch(u_depth_tex, tc, 0).r;
}

// Edge-preserving bilinear depth reconstruction for scaled/jittered center pixels
float sample_depth_smooth(vec2 logical_uv, ivec2 ext_sz, ivec2 ren_sz, float near_z, float far_z) {
    vec2 ren_uv = clamp(logical_uv + pc.depth_jitter.xy, vec2(0.0), vec2(1.0));
    if (ren_sz == ext_sz && abs(pc.depth_jitter.x) < 1e-6 && abs(pc.depth_jitter.y) < 1e-6) {
        ivec2 tc = clamp(ivec2(floor(ren_uv * vec2(ren_sz))), ivec2(0), ren_sz - ivec2(1));
        return fetch_depth_texel(tc, ren_sz);
    }
    vec2 sp = ren_uv * vec2(ren_sz) - vec2(0.5);
    ivec2 p0 = ivec2(floor(sp));
    vec2 f = clamp(sp - vec2(p0), vec2(0.0), vec2(1.0));
    ivec2 near_tc = clamp(ivec2(round(sp)), ivec2(0), ren_sz - ivec2(1));

    float d_ref = fetch_depth_texel(near_tc, ren_sz);
    float z_ref = linearize_depth(d_ref, near_z, far_z);
    float z_tol = max(z_ref * 0.08, 0.15);

    float d00 = fetch_depth_texel(p0 + ivec2(0, 0), ren_sz);
    float d10 = fetch_depth_texel(p0 + ivec2(1, 0), ren_sz);
    float d01 = fetch_depth_texel(p0 + ivec2(0, 1), ren_sz);
    float d11 = fetch_depth_texel(p0 + ivec2(1, 1), ren_sz);

    float w00 = (1.0 - f.x) * (1.0 - f.y) * smoothstep(z_tol * 1.25, z_tol * 0.5, abs(linearize_depth(d00, near_z, far_z) - z_ref));
    float w10 = f.x * (1.0 - f.y) * smoothstep(z_tol * 1.25, z_tol * 0.5, abs(linearize_depth(d10, near_z, far_z) - z_ref));
    float w01 = (1.0 - f.x) * f.y * smoothstep(z_tol * 1.25, z_tol * 0.5, abs(linearize_depth(d01, near_z, far_z) - z_ref));
    float w11 = f.x * f.y * smoothstep(z_tol * 1.25, z_tol * 0.5, abs(linearize_depth(d11, near_z, far_z) - z_ref));

    float w_sum = w00 + w10 + w01 + w11;
    if (w_sum > 1e-4) {
        return (d00 * w00 + d10 * w10 + d01 * w01 + d11 * w11) / w_sum;
    }
    return d_ref;
}

vec3 view_pos_from_uv(vec2 uv, float depth_raw) {
    float near_z = max(pc.params1.x, 0.05);
    float far_z  = max(pc.params1.y, 100.0);
    float z = linearize_depth(depth_raw, near_z, far_z);
    float tan_half = max(pc.post_fx.x, 0.15);
    float aspect = max(pc.sun_screen.w, 0.5);
    vec2 ndc = vec2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
    return vec3(ndc.x * z * tan_half * aspect, ndc.y * z * tan_half, z);
}

vec3 reconstruct_view_normal(vec2 uv, float center_d, vec3 p0, ivec2 ren_sz) {
    vec2 step_uv = 1.0 / vec2(ren_sz);
    vec2 lo_uv = 0.5 * step_uv;
    vec2 hi_uv = vec2(1.0) - lo_uv;
    bool hasR = (uv.x + step_uv.x) <= hi_uv.x + 1e-5;
    bool hasL = (uv.x - step_uv.x) >= lo_uv.x - 1e-5;
    bool hasU = (uv.y - step_uv.y) >= lo_uv.y - 1e-5;
    bool hasD = (uv.y + step_uv.y) <= hi_uv.y - 1e-5;
    vec2 uvR = clamp(uv + vec2(step_uv.x, 0.0), lo_uv, hi_uv);
    vec2 uvL = clamp(uv - vec2(step_uv.x, 0.0), lo_uv, hi_uv);
    vec2 uvU = clamp(uv - vec2(0.0, step_uv.y), lo_uv, hi_uv);
    vec2 uvD = clamp(uv + vec2(0.0, step_uv.y), lo_uv, hi_uv);

    float dR = sample_depth_fast(uvR, ren_sz);
    float dL = sample_depth_fast(uvL, ren_sz);
    float dU = sample_depth_fast(uvU, ren_sz);
    float dD = sample_depth_fast(uvD, ren_sz);

    bool validR = hasR && (dR < 0.9995);
    bool validL = hasL && (dL < 0.9995);
    bool validU = hasU && (dU < 0.9995);
    bool validD = hasD && (dD < 0.9995);
    bool pickR = validR && (!validL || (abs(dR - center_d) < abs(dL - center_d)));
    bool pickU = validU && (!validD || (abs(dU - center_d) < abs(dD - center_d)));
    if (!validR && !validL) pickR = !hasL || (hasR && (abs(dR - center_d) < abs(dL - center_d)));
    if (!validU && !validD) pickU = !hasD || (hasU && (abs(dU - center_d) < abs(dD - center_d)));
    vec3 pX = pickR ? (view_pos_from_uv(uvR, dR) - p0) : (p0 - view_pos_from_uv(uvL, dL));
    vec3 pY = pickU ? (view_pos_from_uv(uvU, dU) - p0) : (p0 - view_pos_from_uv(uvD, dD));

    float inv_z = 1.0 / max(p0.z, 0.05);
    vec3 nc = cross(pX * inv_z, pY * inv_z);
    float nlen2 = dot(nc, nc);
    if (nlen2 <= 1e-14) return vec3(0.0, 0.0, -1.0);
    vec3 n = nc * inversesqrt(nlen2);
    if (dot(n, -p0) < 0.0) n = -n;
    return n;
}

vec2 project_view_to_uv(vec3 vp) {
    float tan_half = max(pc.post_fx.x, 0.15);
    float aspect = max(pc.sun_screen.w, 0.5);
    float z = max(vp.z, 0.05);
    float ndc_x = vp.x / (z * tan_half * aspect);
    float ndc_y = vp.y / (z * tan_half);
    return vec2(ndc_x * 0.5 + 0.5, 0.5 - ndc_y * 0.5);
}

vec2 fsr_scale_uv() {
    if (abs(pc.fsr_params.x) <= 0.5) return vec2(1.0);
    return clamp(pc.fsr_params.zw, vec2(0.05), vec2(1.0));
}

vec2 to_atlas_uv(vec2 logical_uv, vec2 scale, vec2 texel) {
    vec2 lo = 0.5 * texel;
    vec2 hi = max(lo, scale - 0.5 * texel);
    return clamp(logical_uv * scale, lo, hi);
}

vec2 to_depth_uv(vec2 logical_uv, vec2 scale, vec2 texel) {
    vec2 lo = 0.5 * texel;
    vec2 hi = max(lo, scale - 0.5 * texel);
    return clamp((logical_uv + pc.depth_jitter.xy) * scale, lo, hi);
}

// Fast 5-tap Catmull-Rom / bicubic perceptual HDR upscaler with neighborhood anti-ringing
vec3 sample_hdr_bicubic(vec2 logical_uv, vec2 scale) {
    ivec2 full_sz = max(textureSize(u_hdr_scene, 0), ivec2(1));
    ivec2 src_sz = clamp(ivec2(round(vec2(full_sz) * scale)), ivec2(1), full_sz);
    vec2 inv_full = 1.0 / vec2(full_sz);
    vec2 lo = 0.5 * inv_full;
    vec2 hi = max(lo, (vec2(src_sz) - 0.5) * inv_full);

    vec2 tc = logical_uv * vec2(src_sz);
    vec2 t_base = floor(tc - 0.5) + 0.5;
    vec2 f = tc - t_base;
    vec2 f2 = f * f;
    vec2 f3 = f2 * f;

    vec2 w0 = f2 - 0.5 * (f3 + f);
    vec2 w1 = 1.5 * f3 - 2.5 * f2 + 1.0;
    vec2 w3 = 0.5 * (f3 - f2);
    vec2 w2 = 1.0 - w0 - w1 - w3;

    vec2 w12 = w1 + w2;
    vec2 off12 = w2 / max(w12, vec2(1e-5));
    vec2 uv0  = clamp((t_base - 1.0) * inv_full, lo, hi);
    vec2 uv12 = clamp((t_base + off12) * inv_full, lo, hi);
    vec2 uv3  = clamp((t_base + 2.0) * inv_full, lo, hi);

    vec3 c_mid = sqrt(max(textureLod(u_hdr_scene, uv12, 0.0).rgb, vec3(0.0)));
    vec3 c_n   = sqrt(max(textureLod(u_hdr_scene, vec2(uv12.x, uv0.y), 0.0).rgb, vec3(0.0)));
    vec3 c_s   = sqrt(max(textureLod(u_hdr_scene, vec2(uv12.x, uv3.y), 0.0).rgb, vec3(0.0)));
    vec3 c_w   = sqrt(max(textureLod(u_hdr_scene, vec2(uv0.x, uv12.y), 0.0).rgb, vec3(0.0)));
    vec3 c_e   = sqrt(max(textureLod(u_hdr_scene, vec2(uv3.x, uv12.y), 0.0).rgb, vec3(0.0)));

    float wt_mid = w12.x * w12.y;
    float wt_n = w12.x * w0.y;
    float wt_s = w12.x * w3.y;
    float wt_w = w0.x * w12.y;
    float wt_e = w3.x * w12.y;
    vec3 res = (c_mid * wt_mid + c_n * wt_n + c_s * wt_s + c_w * wt_w + c_e * wt_e)
             / max(wt_mid + wt_n + wt_s + wt_w + wt_e, 1e-4);

    vec3 lo_clamp = min(c_mid, min(min(c_n, c_s), min(c_w, c_e)));
    vec3 hi_clamp = max(c_mid, max(max(c_n, c_s), max(c_w, c_e)));
    res = clamp(res, lo_clamp, hi_clamp);
    return res * res;
}

// Contrast-adaptive local sharpening in sRGB space with halo clamping
vec3 contrast_sharpen(vec3 c, vec3 n, vec3 s, vec3 w, vec3 e, float sharpness01) {
    float amt = clamp(sharpness01, 0.0, 1.0);
    if (amt <= 0.001) return c;
    vec3 mn = min(c, min(min(n, s), min(w, e)));
    vec3 mx = max(c, max(max(n, s), max(w, e)));
    vec3 avg = (n + s + w + e) * 0.25;
    float local_contrast = dot(mx - mn, vec3(0.3333));
    float gain = amt * 0.55 * (1.0 - smoothstep(0.18, 0.65, local_contrast));
    return clamp(c + (c - avg) * gain, mn, mx);
}

vec3 view_pos_fast(vec2 uv, float depth_raw, float nf, float fn, float far_z, float tan_half_x, float tan_half_y) {
    float z = nf / max(far_z - depth_raw * fn, 1e-4);
    vec2 ndc = vec2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
    return vec3(ndc.x * z * tan_half_x, ndc.y * z * tan_half_y, z);
}

// Distance-LOD IGN-rotated Vogel-disk SSAO with incremental rotation (zero sin/cos inside loop!)
// Fades out beyond 28m and halves tap count beyond 14m (8 near, 4 mid).
float compute_depth_ssao(
    vec2 uv, vec3 p0, vec3 N, float noise, ivec2 ren_sz, vec2 depth_texel,
    float nf, float fn, float far_z, float tan_half_x, float tan_half_y
) {
    float z0 = p0.z;
    float dist_fade = 1.0 - smoothstep(18.0, 28.0, z0);
    if (dist_fade <= 0.01) return 1.0;

    float rad_m = clamp(pc.params0.z, 0.25, 2.5);
    float px_rad = clamp((rad_m * 28.0) / max(z0 * 0.22 + 1.0, 1.0), 3.5, 20.0);
    vec2 lo_uv = 0.5 / vec2(max(ren_sz, ivec2(1)));
    vec2 hi_uv = vec2(1.0) - lo_uv;

    int taps = (z0 < 14.0) ? 8 : 4;
    float inv_taps = 1.0 / float(taps);
    float min_vn = 0.036 + 0.003 * z0;
    float max_dist = rad_m * 1.85;
    float max_dist2 = max_dist * max_dist;

    // Incremental golden-angle rotation: 1 cos/sin total
    float base_ang = noise * 6.2831853;
    vec2 dir = vec2(cos(base_ang), sin(base_ang));
    const mat2 GOLDEN_ROT = mat2(-0.73736888, -0.67549029, 0.67549029, -0.73736888);

    float occ = 0.0;
    for (int i = 0; i < taps; ++i) {
        float fi = (float(i) + 0.5) * inv_taps;
        float r = sqrt(fi) * px_rad;
        vec2 suv = clamp(uv + dir * (r * depth_texel), lo_uv, hi_uv);
        dir = GOLDEN_ROT * dir;

        float sd = sample_depth_fast(suv, ren_sz);
        if (sd >= 0.9999) continue;
        vec3 ps = view_pos_fast(suv, sd, nf, fn, far_z, tan_half_x, tan_half_y);
        vec3 v = ps - p0;
        float d2 = dot(v, v);
        if (d2 > max_dist2 || d2 < 1e-6) continue;
        float vn = dot(v, N);
        if (vn > min_vn) {
            float inv_d = inversesqrt(d2);
            float dist = d2 * inv_d;
            float horizon_w = smoothstep(0.18, 0.58, vn * inv_d);
            float range_w = smoothstep(rad_m * 1.55, rad_m * 0.08, dist);
            occ += horizon_w * range_w;
        }
    }
    occ = clamp((occ * inv_taps) * pc.params0.w * 1.50 * dist_fade, 0.0, 0.50);
    return 1.0 - occ;
}

// Fast 6-step IGN-jittered screen-space contact shadows with early occlusion exit
float compute_contact_shadow(
    vec2 uv, vec3 p0, vec3 N, float noise, ivec2 ren_sz,
    float near_z, float far_z, float nf, float fn, float inv_tan_x, float inv_tan_y
) {
    float strength = pc.sun_view.w;
    if (strength <= 0.01 || p0.z > 18.0 || p0.z < 0.25) return 1.0;

    float slen2 = dot(pc.sun_view.xyz, pc.sun_view.xyz);
    if (slen2 <= 1e-8) return 1.0;
    vec3 ldir = pc.sun_view.xyz * inversesqrt(slen2);
    float ndl = dot(N, ldir);
    if (ndl <= 0.04) return 1.0;

    const int kSteps = 6;
    float ray_len = mix(0.28, 0.80, clamp(p0.z * 0.055, 0.0, 1.0));
    float step_len = ray_len * (1.0 / 6.0);
    vec3 cur = p0 + N * (0.02 + 0.004 * p0.z) + ldir * (step_len * (0.25 + 0.75 * noise));

    float occ = 0.0;
    for (int i = 0; i < kSteps; ++i) {
        if (cur.z <= near_z || cur.z >= far_z) break;
        float inv_cz = 1.0 / max(cur.z, 0.05);
        vec2 suv = vec2(cur.x * inv_cz * inv_tan_x * 0.5 + 0.5, 0.5 - cur.y * inv_cz * inv_tan_y * 0.5);
        if (suv.x <= 0.003 || suv.x >= 0.997 || suv.y <= 0.003 || suv.y >= 0.997) break;
        float sd = sample_depth_fast(suv, ren_sz);
        float sz = nf / max(far_z - sd * fn, 1e-4);
        float diff = cur.z - sz;
        if (diff > 0.025 && diff < 0.36) {
            float thick_w = smoothstep(0.025, 0.075, diff) * (1.0 - smoothstep(0.22, 0.36, diff));
            float step_w = 1.0 - (float(i) + 0.5) * 0.075;
            occ = max(occ, thick_w * step_w);
            if (occ > 0.92) break;
        }
        cur += ldir * step_len;
    }
    float ndl_fade = smoothstep(0.04, 0.22, ndl);
    float dist_fade = smoothstep(18.0, 11.0, p0.z);
    return 1.0 - occ * strength * ndl_fade * dist_fade * 0.32;
}

// Optimized 16-step Screen-Space Reflections for rain-wet floors
vec3 compute_ssr(vec2 uv, vec3 p0, vec3 n, vec3 base_hdr, float noise, ivec2 ren_sz, vec2 scene_scale, vec2 scene_texel) {
    float rain_w = clamp(pc.post_fx.w, 0.0, 1.0);
    if (rain_w < 0.22 || p0.z > 75.0 || p0.z < 0.35) return vec3(0.0);
    float ssr_str = pc.post_fx.z * (1.0 + rain_w * 0.72);
    if (ssr_str <= 0.01) return vec3(0.0);

    float horiz = smoothstep(0.65, 0.94, max(n.y, 0.0));
    if (horiz <= 0.01) return vec3(0.0);

    float vlen2 = dot(p0, p0);
    if (vlen2 <= 1e-10) return vec3(0.0);
    vec3 V = (-p0) * inversesqrt(vlen2);
    float ndv = clamp(dot(n, V), 0.0, 1.0);
    float fresnel = 0.02 + 0.98 * pow5(1.0 - ndv);
    float dry_wet_scale = smoothstep(0.22, 0.95, rain_w);
    float refl_weight = ssr_str * dry_wet_scale * horiz * fresnel;
    if (refl_weight < 0.015) return vec3(0.0);

    vec3 R_raw = reflect(-V, n);
    float rlen2 = dot(R_raw, R_raw);
    if (rlen2 <= 1e-10) return vec3(0.0);
    vec3 R = R_raw * inversesqrt(rlen2);
    if (R.z < -0.25 || dot(R, n) <= 0.03) return vec3(0.0);

    float near_z = max(pc.params1.x, 0.05);
    float far_z  = max(pc.params1.y, 100.0);
    float step_len = mix(0.36, 1.25, clamp(p0.z / 42.0, 0.0, 1.0));
    vec3 ray_p = p0 + n * (0.05 + 0.005 * p0.z) + R * (step_len * (0.4 + 0.6 * noise));
    vec3 prev_p = p0;

    bool hit = false;
    vec2 hit_uv = uv;
    const int kSteps = 16;
    for (int i = 0; i < kSteps; ++i) {
        if (ray_p.z <= near_z || ray_p.z >= far_z) break;
        vec2 suv = project_view_to_uv(ray_p);
        if (suv.x <= 0.005 || suv.x >= 0.995 || suv.y <= 0.005 || suv.y >= 0.995) break;

        float sd = sample_depth_fast(suv, ren_sz);
        float scene_z = linearize_depth(sd, near_z, far_z);
        float diff = ray_p.z - scene_z;
        float thick = max(0.38, step_len * 1.35);
        if (diff > 0.02 && diff < thick && sd < 0.9997) {
            vec3 lo = prev_p;
            vec3 hi = ray_p;
            for (int b = 0; b < 2; ++b) {
                vec3 mid = 0.5 * (lo + hi);
                vec2 muv = clamp(project_view_to_uv(mid), vec2(0.002), vec2(0.998));
                float md = sample_depth_fast(muv, ren_sz);
                float mz = linearize_depth(md, near_z, far_z);
                if (mid.z > mz) hi = mid; else lo = mid;
            }
            hit_uv = project_view_to_uv(hi);
            hit = true;
            break;
        }
        prev_p = ray_p;
        step_len *= 1.12;
        ray_p += R * step_len;
    }

    if (!hit) return vec3(0.0);
    vec2 edge = smoothstep(vec2(0.0), vec2(0.10), hit_uv) * smoothstep(vec2(0.0), vec2(0.10), vec2(1.0) - hit_uv);
    float fade = edge.x * edge.y * smoothstep(75.0, 32.0, p0.z);
    vec3 refl_hdr = min(textureLod(u_hdr_scene, to_atlas_uv(hit_uv, scene_scale, scene_texel), 0.0).rgb, vec3(6.0));
    float base_luma = dot(base_hdr, vec3(0.299, 0.587, 0.114));
    float dark_boost = mix(mix(0.45, 1.05, rain_w), 0.55, clamp(base_luma * 0.7, 0.0, 1.0));
    return refl_hdr * (refl_weight * fade * dark_boost);
}

// 10-tap IGN-jittered crepuscular sun god-rays
vec3 compute_god_rays(vec2 uv, float noise, vec2 depth_scale, vec2 scene_scale, vec2 scene_texel, vec2 depth_texel) {
    float strength = pc.post_fx.y * pc.sun_screen.z;
    if (strength <= 0.005) return vec3(0.0);

    vec2 delta = uv - pc.sun_screen.xy;
    float dist_sun = length(delta * vec2(max(pc.sun_screen.w, 1.0), 1.0));
    if (dist_sun > 1.55) return vec3(0.0);

    const int kRaySamples = 10;
    vec2 step_uv = delta * (0.92 / float(kRaySamples));
    vec2 cur_uv = uv - step_uv * noise;

    float decay = 0.895;
    float weight = 1.0;
    vec3 accum = vec3(0.0);
    for (int i = 0; i < kRaySamples; ++i) {
        cur_uv -= step_uv;
        if (cur_uv.x >= 0.0 && cur_uv.x <= 1.0 && cur_uv.y >= 0.0 && cur_uv.y <= 1.0) {
            float d = textureLod(u_depth_tex, to_depth_uv(cur_uv, depth_scale, depth_texel), 0.0).r;
            if (d >= 0.9992) {
                vec3 sky_c = min(textureLod(u_hdr_scene, to_atlas_uv(cur_uv, scene_scale, scene_texel), 0.0).rgb, vec3(3.5));
                accum += sky_c * weight;
            }
        }
        weight *= decay;
    }

    float radial_falloff = exp(-dist_sun * 1.45);
    float rain_w = clamp(pc.post_fx.w, 0.0, 1.0);
    vec3 sun_tint = mix(vec3(1.00, 0.91, 0.76), vec3(0.88, 0.92, 0.97), clamp(rain_w * 1.5, 0.0, 0.75));
    return (accum * (1.0 / float(kRaySamples))) * sun_tint * (strength * radial_falloff * 1.38 * (1.0 - rain_w * 0.30));
}

// 5-tap bilinear optical bloom & subtle warm filmic halation (45% fewer fetches than 9-tap)
vec3 sample_cinematic_bloom(vec2 uv) {
    vec2 texel = 1.0 / vec2(max(textureSize(u_bloom_blur, 0), ivec2(1)));
    vec2 lo = 0.5 * texel;
    vec2 hi = vec2(1.0) - lo;
    vec3 core = textureLod(u_bloom_blur, clamp(uv, lo, hi), 0.0).rgb;
    vec2 d = texel * 1.85;
    vec3 halo =
        textureLod(u_bloom_blur, clamp(uv + vec2( d.x,  d.y), lo, hi), 0.0).rgb +
        textureLod(u_bloom_blur, clamp(uv + vec2(-d.x,  d.y), lo, hi), 0.0).rgb +
        textureLod(u_bloom_blur, clamp(uv + vec2( d.x, -d.y), lo, hi), 0.0).rgb +
        textureLod(u_bloom_blur, clamp(uv + vec2(-d.x, -d.y), lo, hi), 0.0).rgb;
    float halo_e = max(halo.r, max(halo.g, halo.b)) * 0.25;
    float hal_gate = smoothstep(0.18, 0.95, halo_e);
    vec3 halation_tint = mix(vec3(1.02, 0.99, 0.97), vec3(1.16, 0.90, 0.80), hal_gate * 0.65);
    return core * 0.62 + halo * 0.095 * halation_tint;
}

void main() {
    bool fsr_on = pc.fsr_params.x > 0.5;
    bool verglas_on = pc.fsr_params.x < -0.5;
    vec2 depth_scale = fsr_scale_uv();
    vec2 scene_scale = verglas_on ? vec2(1.0) : depth_scale;
    ivec2 scene_sz = max(textureSize(u_hdr_scene, 0), ivec2(1));
    ivec2 depth_ext_sz = get_depth_ext_size();
    ivec2 depth_ren_sz = (fsr_on || verglas_on) ? depth_ren_size(depth_ext_sz, depth_scale) : depth_ext_sz;
    vec2 scene_texel = 1.0 / vec2(scene_sz);
    vec2 depth_texel = 1.0 / vec2(depth_ext_sz);

    float near_z = max(pc.params1.x, 0.05);
    float far_z  = max(pc.params1.y, 100.0);
    float center_d = (fsr_on || verglas_on)
        ? sample_depth_smooth(in_uv, depth_ext_sz, depth_ren_sz, near_z, far_z)
        : textureLod(u_depth_tex, in_uv, 0.0).r;
    float noise = ign_hash(gl_FragCoord.xy);

    vec3 raw_scene_hdr = fsr_on
        ? sample_hdr_bicubic(in_uv, scene_scale)
        : textureLod(u_hdr_scene, in_uv, 0.0).rgb;

    float shade_mult = 1.0;
    vec3 scene_hdr = raw_scene_hdr;
    vec3 ssr_hdr = vec3(0.0);
    bool is_geom = (center_d < 0.9999);
    if (is_geom) {
        float nf = near_z * far_z;
        float fn = far_z - near_z;
        float tan_half_y = max(pc.post_fx.x, 0.15);
        float tan_half_x = tan_half_y * max(pc.sun_screen.w, 0.5);
        vec3 p0 = view_pos_fast(in_uv, center_d, nf, fn, far_z, tan_half_x, tan_half_y);
        bool do_ssao = (pc.params1.z > 0.5 && pc.params0.w > 0.01 && p0.z < 28.0);
        bool do_contact = (pc.sun_view.w > 0.01 && p0.z < 18.0 && p0.z > 0.25);
        bool do_ssr = (pc.post_fx.z > 0.01 && pc.post_fx.w >= 0.22 && p0.z < 75.0 && p0.z > 0.35);
        if (do_ssao || do_contact || do_ssr) {
            vec3 N = reconstruct_view_normal(in_uv, center_d, p0, depth_ren_sz);
            if (do_ssao) {
                shade_mult *= compute_depth_ssao(in_uv, p0, N, noise, depth_ren_sz, depth_texel, nf, fn, far_z, tan_half_x, tan_half_y);
            }
            if (do_contact) {
                shade_mult *= compute_contact_shadow(in_uv, p0, N, noise, depth_ren_sz, near_z, far_z, nf, fn, 1.0 / tan_half_x, 1.0 / tan_half_y);
            }
            scene_hdr = raw_scene_hdr * shade_mult;
            if (do_ssr) {
                ssr_hdr = compute_ssr(in_uv, p0, N, scene_hdr, noise, depth_ren_sz, scene_scale, scene_texel);
            }
        }

        // Subtle distance-attenuated mid-to-far air haze (reuses p0, zero duplicate unproject)
        float z_dist2 = dot(p0, p0);
        if (z_dist2 > 576.0) {
            float z_dist = sqrt(z_dist2);
            float rain_w = clamp(pc.post_fx.w, 0.0, 1.0);
            float haze_amt = clamp(1.0 - exp(-(z_dist - 24.0) * (0.00058 + 0.00052 * rain_w)), 0.0, 0.028 + rain_w * 0.018);
            float scene_lum = dot(scene_hdr, vec3(0.2126, 0.7152, 0.0722));
            vec3 scene_chroma = scene_hdr / max(scene_lum + 1e-4, 0.05);
            vec3 air_tint = mix(vec3(0.32, 0.37, 0.44), clamp(scene_chroma, vec3(0.18), vec3(0.85)) * 0.46, 0.22);
            vec3 air_col = air_tint * clamp(scene_lum * 1.25, 0.006, 0.95);
            scene_hdr = mix(scene_hdr, air_col, haze_amt);
        }
    }

    vec3 rays_hdr = compute_god_rays(in_uv, noise, depth_scale, scene_scale, scene_texel, depth_texel);
    vec3 bloom_hdr = vec3(0.0);
    if (pc.params0.y > 0.001) {
        bloom_hdr = sample_cinematic_bloom(in_uv) * pc.params0.y;
        float bloom_e = max(bloom_hdr.r, max(bloom_hdr.g, bloom_hdr.b));
        if (center_d < 0.9995) {
            float scene_e = dot(raw_scene_hdr, vec3(0.2126, 0.7152, 0.0722));
            float dark_surf = 1.0 - smoothstep(0.06, 0.38, scene_e);
            float fixture_glare = smoothstep(0.055, 0.22, bloom_e);
            bloom_hdr *= mix(1.0, fixture_glare, dark_surf * 0.72);
        } else {
            bloom_hdr *= smoothstep(0.055, 0.28, bloom_e);
        }
    }

    float exposure = max(pc.params0.x, 0.1);
    vec3 hdr = (scene_hdr + ssr_hdr + rays_hdr + bloom_hdr) * exposure;

    if (pc.params1.w > 0.01) {
        float uw = clamp(pc.params1.w, 0.0, 1.0);
        vec3 uw_tint = vec3(0.06, 0.28, 0.40);
        float caustic = 0.04 * sin(in_uv.x * 38.0 + in_uv.y * 26.0) * sin(in_uv.y * 42.0 - in_uv.x * 19.0);
        hdr = mix(hdr, hdr * vec3(0.45, 0.82, 0.95) + uw_tint + caustic, uw * 0.65);
    }

    vec3 mapped = filmic_tonemap(hdr);
    vec2 vig_v = in_uv * 2.0 - 1.0;
    float vignette = mix(1.0, 0.968, smoothstep(0.62, 1.48, length(vig_v)));
    mapped *= vignette;
    vec3 srgb = linear_to_srgb(mapped);

    if (fsr_on && pc.fsr_params.y > 0.001) {
        vec3 c_ref = linear_to_srgb(filmic_tonemap((raw_scene_hdr * shade_mult + bloom_hdr) * exposure));
        vec2 dx = vec2(scene_texel.x, 0.0);
        vec2 dy = vec2(0.0, scene_texel.y);
        vec3 n_hdr = max(textureLod(u_hdr_scene, to_atlas_uv(in_uv - dy, scene_scale, scene_texel), 0.0).rgb, vec3(0.0));
        vec3 s_hdr = max(textureLod(u_hdr_scene, to_atlas_uv(in_uv + dy, scene_scale, scene_texel), 0.0).rgb, vec3(0.0));
        vec3 w_hdr = max(textureLod(u_hdr_scene, to_atlas_uv(in_uv - dx, scene_scale, scene_texel), 0.0).rgb, vec3(0.0));
        vec3 e_hdr = max(textureLod(u_hdr_scene, to_atlas_uv(in_uv + dx, scene_scale, scene_texel), 0.0).rgb, vec3(0.0));
        vec3 b_srgb = linear_to_srgb(filmic_tonemap((n_hdr * shade_mult + bloom_hdr) * exposure));
        vec3 h_srgb = linear_to_srgb(filmic_tonemap((s_hdr * shade_mult + bloom_hdr) * exposure));
        vec3 d_srgb = linear_to_srgb(filmic_tonemap((w_hdr * shade_mult + bloom_hdr) * exposure));
        vec3 f_srgb = linear_to_srgb(filmic_tonemap((e_hdr * shade_mult + bloom_hdr) * exposure));
        vec3 sharp_delta = contrast_sharpen(c_ref, b_srgb, h_srgb, d_srgb, f_srgb, pc.fsr_params.y) - c_ref;
        srgb = clamp(srgb + clamp(sharp_delta, vec3(-0.18), vec3(0.18)), 0.0, 1.0);
    }

    // Subtle triangular IGN dithering (+/- 0.5 LSB) eliminates 8-bit dark gradient banding
    float dither = (noise - 0.5) * (1.0 / 255.0);
    out_color = vec4(clamp(srgb + dither, 0.0, 1.0), 1.0);
}
