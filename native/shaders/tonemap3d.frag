#version 450

layout(set = 0, binding = 0) uniform sampler2D u_hdr_scene;
layout(set = 0, binding = 1) uniform sampler2D u_bloom_blur;
layout(set = 0, binding = 2) uniform sampler2D u_depth_tex;
layout(set = 0, binding = 3, std430) readonly buffer AutoExposureSSBO {
    float exp_mult;
    float avg_luma;
    float target_mult;
    float pad0;
} auto_exp;

layout(push_constant) uniform TonemapPush {
    vec4 params0;    // x = exposure, y = bloom_intensity, z = ssao_radius, w = ssao_strength
    vec4 params1;    // x = near_z, y = far_z, z = ssao_enabled, w = underwater_factor
    vec4 sun_screen; // xy = sun screen UV, z = sun visibility [0..1], w = viewport aspect
    vec4 post_fx;    // x = tan(fov_y * 0.5), y = god_ray_strength, z = ssr_strength, w = rain_wetness
    vec4 sun_view;   // xyz = sun dir in view space (+X right, +Y up, +Z forward), w = contact_shadow_strength
    vec4 fsr_params; // x = mode (0=off, >0=fallback bicubic upscale, -1=pre-upscaled Verglas), y = sharpness [0..1], z = scale_x, w = scale_y
    vec4 depth_jitter; // xy = jitter_px / render_size (for jittered depth alignment under temporal upscaling), zw = 0
} pc;

layout(location = 0) in vec2 in_uv;
layout(location = 0) out vec4 out_color;

// AgX saturation-preserving filmic tonemapper (analytical polynomial fit)
vec3 agx_default_contrast_approx(vec3 x) {
    vec3 x2 = x * x;
    vec3 x4 = x2 * x2;
    return 15.5    * x4 * x2
         - 40.14   * x4 * x
         + 31.96   * x4
         - 6.868   * x2 * x
         + 0.4298  * x2
         + 0.1191  * x
         - 0.00232;
}

// Perceptual AgX contrast look with soft shadow toe and subtle split-toning
vec3 agx_filmic(vec3 x) {
    const mat3 agx_inset = mat3(
        vec3(0.842479062253094,  0.0423282422610123, 0.0423756549057051),
        vec3(0.0784335999999992, 0.878468636469772,  0.0784336),
        vec3(0.0792237451477643, 0.0791661274605434, 0.879142973793104)
    );
    const mat3 agx_outset = mat3(
        vec3( 1.19687900512017,   -0.0528968517574562, -0.0529716355144438),
        vec3(-0.0980208811401368,  1.15190312990417,   -0.0980434501171241),
        vec3(-0.0990297440797205, -0.0989611768448433,  1.15107367264116)
    );
    const float min_ev = -12.47393;
    const float max_ev = 4.026069;

    if (isnan(x.x) || isinf(x.x)) x.x = 0.0;
    if (isnan(x.y) || isinf(x.y)) x.y = 0.0;
    if (isnan(x.z) || isinf(x.z)) x.z = 0.0;
    vec3 v = max(x * 1.15, vec3(0.0));
    v = agx_inset * v;
    v = clamp(log2(max(v, vec3(1e-6))), min_ev, max_ev);
    v = (v - min_ev) / (max_ev - min_ev);
    v = clamp(agx_default_contrast_approx(v), 0.0, 1.0);

    // Midtone-centered contrast punch with restrained toe lift preserving low-end steel/brick detail without milky blacks
    v = mix(v, v * v * (3.0 - 2.0 * v), 0.14);
    float luma = dot(v, vec3(0.2126, 0.7152, 0.0722));
    float toe_lift = smoothstep(0.0, 0.16, luma) * (1.0 - smoothstep(0.14, 0.36, luma)) * 0.008;
    v = clamp(v + vec3(toe_lift), 0.0, 1.0);
    // Preserve richer color depth in shadow-to-midtone range while rolling off extreme highlights gracefully
    float sat_gain = mix(1.16, 0.94, smoothstep(0.36, 0.92, luma));
    v = max(vec3(0.0), vec3(luma) + sat_gain * (v - vec3(luma)));

    v = clamp(agx_outset * v, 0.0, 1.0);
    vec3 res = pow(max(v, vec3(1e-6)), vec3(2.2));
    float res_luma = dot(res, vec3(0.2126, 0.7152, 0.0722));
    // Cool slate-indigo shadow separation vs subtle warm golden-highlight rolloff
    vec3 shadow_split = mix(vec3(0.972, 0.992, 1.028), vec3(1.0), smoothstep(0.02, 0.24, res_luma));
    vec3 high_split = mix(vec3(1.0), vec3(1.024, 1.004, 0.976), smoothstep(0.50, 0.95, res_luma));
    return res * shadow_split * high_split;
}

// Exact IEC 61966-2-1 linear-to-sRGB transfer function
vec3 linear_to_srgb(vec3 c) {
    c = clamp(c, 0.0, 1.0);
    vec3 lo = c * 12.92;
    vec3 hi = 1.055 * pow(max(c, vec3(1e-6)), vec3(1.0 / 2.4)) - 0.055;
    return mix(lo, hi, step(vec3(0.0031308), c));
}

float pixel_hash(vec2 p) {
    uvec2 v = uvec2(p) * 1664525u + 1013904223u;
    v.x += v.y * 1664525u;
    v.y += v.x * 1664525u;
    v ^= (v >> 16u);
    v.x += v.y * 1664525u;
    v.y += v.x * 1664525u;
    v ^= (v >> 16u);
    return float(v.x & 0x00FFFFFFu) * (1.0 / 16777216.0);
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

float fetch_depth_fast(vec2 logical_uv, ivec2 ren_sz) {
    vec2 ren_uv = clamp(logical_uv + pc.depth_jitter.xy, vec2(0.0), vec2(1.0));
    ivec2 tc = clamp(ivec2(floor(ren_uv * vec2(ren_sz))), ivec2(0), ren_sz - ivec2(1));
    return fetch_depth_texel(tc, ren_sz);
}

// Edge-preserving bilinear hardware-depth reconstruction for scaled or jittered depth buffers.
// Hardware depth d is affine in screen XY on planar triangles, preventing render-texel staircase grids.
float sample_depth_smooth(vec2 logical_uv, vec2 scale, ivec2 ext_sz, ivec2 ren_sz, float near_z, float far_z) {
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

vec3 reconstruct_view_normal(vec2 uv, float center_d, vec3 p0, vec2 scale, ivec2 ext_sz, ivec2 ren_sz, float near_z, float far_z) {
    vec2 step_uv = 1.0 / vec2(ren_sz);
    vec2 lo_uv = 0.5 * step_uv;
    vec2 hi_uv = vec2(1.0) - lo_uv;
    bool hasR = (uv.x + step_uv.x) <= hi_uv.x + 1e-5;
    bool hasL = (uv.x - step_uv.x) >= lo_uv.x - 1e-5;
    bool hasU = (uv.y - step_uv.y) >= lo_uv.y - 1e-5;
    bool hasD = (uv.y + step_uv.y) <= hi_uv.y + 1e-5;
    vec2 uvR = clamp(uv + vec2(step_uv.x, 0.0), lo_uv, hi_uv);
    vec2 uvL = clamp(uv - vec2(step_uv.x, 0.0), lo_uv, hi_uv);
    vec2 uvU = clamp(uv - vec2(0.0, step_uv.y), lo_uv, hi_uv);
    vec2 uvD = clamp(uv + vec2(0.0, step_uv.y), lo_uv, hi_uv);

    float dR = sample_depth_smooth(uvR, scale, ext_sz, ren_sz, near_z, far_z);
    float dL = sample_depth_smooth(uvL, scale, ext_sz, ren_sz, near_z, far_z);
    float dU = sample_depth_smooth(uvU, scale, ext_sz, ren_sz, near_z, far_z);
    float dD = sample_depth_smooth(uvD, scale, ext_sz, ren_sz, near_z, far_z);

    bool validR = hasR && (dR < 0.9995);
    bool validL = hasL && (dL < 0.9995);
    bool validU = hasU && (dU < 0.9995);
    bool validD = hasD && (dD < 0.9995);
    float zC = p0.z;
    float dzR = abs(linearize_depth(dR, near_z, far_z) - zC);
    float dzL = abs(linearize_depth(dL, near_z, far_z) - zC);
    float dzU = abs(linearize_depth(dU, near_z, far_z) - zC);
    float dzD = abs(linearize_depth(dD, near_z, far_z) - zC);
    bool pickR = validR && (!validL || (dzR < dzL));
    bool pickU = validU && (!validD || (dzU < dzD));
    if (!validR && !validL) pickR = !hasL || (hasR && (dzR < dzL));
    if (!validU && !validD) pickU = !hasD || (hasU && (dzU < dzD));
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

// Clean-room 4x4 Catmull-Rom bicubic fallback upsampler in perceptual sqrt HDR space
// with local 2x2 min/max anti-ringing clamp (used only if compute Verglas Spatial is unavailable).
float catmull_rom_w(float x) {
    float t = abs(x);
    if (t < 1.0) return (1.5 * t - 2.5) * t * t + 1.0;
    if (t < 2.0) return ((-0.5 * t + 2.5) * t - 4.0) * t + 2.0;
    return 0.0;
}

vec3 fetch_hdr_sqrt(ivec2 coord, ivec2 src_max) {
    return sqrt(max(texelFetch(u_hdr_scene, clamp(coord, ivec2(0), src_max), 0).rgb, vec3(0.0)));
}

vec3 sample_hdr_bicubic(vec2 logical_uv, vec2 scale) {
    ivec2 full_sz = max(textureSize(u_hdr_scene, 0), ivec2(1));
    ivec2 src_sz = clamp(ivec2(round(vec2(full_sz) * scale)), ivec2(1), full_sz);
    ivec2 src_max = src_sz - ivec2(1);

    vec2 sp = logical_uv * vec2(src_sz) - vec2(0.5);
    ivec2 base = ivec2(floor(sp));
    vec2 frac = clamp(sp - vec2(base), vec2(0.0), vec2(1.0));

    float wx[4];
    float wy[4];
    for (int k = 0; k < 4; ++k) {
        float off = float(k - 1);
        wx[k] = catmull_rom_w(off - frac.x);
        wy[k] = catmull_rom_w(off - frac.y);
    }

    vec3 acc = vec3(0.0);
    float wsum = 0.0;
    vec3 mn2 = vec3(1e9);
    vec3 mx2 = vec3(-1e9);
    for (int cy = 0; cy < 4; ++cy) {
        for (int cx = 0; cx < 4; ++cx) {
            vec3 s = fetch_hdr_sqrt(base + ivec2(cx - 1, cy - 1), src_max);
            float w = wx[cx] * wy[cy];
            acc += s * w;
            wsum += w;
            if ((cx == 1 || cx == 2) && (cy == 1 || cy == 2)) {
                mn2 = min(mn2, s);
                mx2 = max(mx2, s);
            }
        }
    }
    vec3 res = (abs(wsum) > 1e-5) ? clamp(acc / wsum, mn2, mx2) : fetch_hdr_sqrt(base, src_max);
    return res * res;
}

// Clean-room 5-tap contrast-damped Laplacian sharpener in perceptual sRGB space [0..1]
vec3 apply_clean_sharpen(vec3 c, vec3 n, vec3 w, vec3 e, vec3 s_px, float sharpness01) {
    float s = clamp(sharpness01, 0.0, 1.0);
    if (s <= 0.001) return c;
    vec3 mn = min(c, min(min(n, s_px), min(w, e)));
    vec3 mx = max(c, max(max(n, s_px), max(w, e)));
    float lc = dot(c, vec3(0.2126, 0.7152, 0.0722));
    float ln = dot(n, vec3(0.2126, 0.7152, 0.0722));
    float ls = dot(s_px, vec3(0.2126, 0.7152, 0.0722));
    float lw = dot(w, vec3(0.2126, 0.7152, 0.0722));
    float le = dot(e, vec3(0.2126, 0.7152, 0.0722));
    float span = max(max(lc, max(max(ln, ls), max(lw, le))) - min(lc, min(min(ln, ls), min(lw, le))), 0.0);
    float noise_gate = smoothstep(0.012, 0.055, span);
    float halo_damp = 1.0 / (1.0 + 3.2 * span);
    vec3 detail = c - 0.25 * (n + s_px + w + e);
    return clamp(c + detail * (s * 0.55 * noise_gate * halo_damp), mn, mx);
}

float ign_noise(vec2 frag_xy) {
    return fract(52.9829189 * fract(dot(frag_xy, vec2(0.06711056, 0.00583715))));
}

// Stratified 8-direction dual-radius contact occlusion (24 taps) with bilateral edge-aware anti-halo rejection
float compute_depth_ssao(vec2 uv, vec3 p0, vec3 N, float ign, vec2 scale, ivec2 ext_sz, ivec2 ren_sz, vec2 depth_texel) {
    float near_z = max(pc.params1.x, 0.05);
    float far_z = max(pc.params1.y, 100.0);
    float z0 = p0.z;
    if (z0 < 0.35 || z0 > 58.0) return 1.0;
    float viewmodel_fade = smoothstep(0.35, 1.05, z0);
    float dist_fade = (1.0 - smoothstep(28.0, 58.0, z0)) * viewmodel_fade;
    if (dist_fade <= 0.01) return 1.0;

    float rad_eff = clamp(pc.params0.z * 0.66, 0.22, 0.76);
    float proj_scale = float(ext_sz.y) / (2.0 * max(pc.post_fx.x, 0.15));
    float px_rad = clamp((rad_eff * proj_scale * 0.32) / max(z0, 0.70), 2.5, 22.0);
    vec2 lo_uv = 0.5 / vec2(max(ren_sz, ivec2(1)));
    vec2 hi_uv = vec2(1.0) - lo_uv;

    int kDirs = (z0 < 18.0) ? 6 : 4;
    const int kSteps = 2;
    float base_ang = ign * (6.2831853 / float(kDirs));
    float sin_bias = clamp(0.13 + 0.0035 * z0, 0.13, 0.26);
    float micro_occ = 0.0;
    float macro_occ = 0.0;

    for (int d = 0; d < kDirs; ++d) {
        float ang = base_ang + float(d) * (6.2831853 / float(kDirs));
        vec2 dir_uv = vec2(cos(ang), sin(ang)) * px_rad * depth_texel;
        float jitter = fract(ign * 2.71828 + float(d) * 0.381966) * 0.28;
        float max_micro = 0.0;
        float max_macro = 0.0;
        for (int s = 0; s < kSteps; ++s) {
            float t_lin = (float(s) + 0.34 + jitter) / float(kSteps);
            float t_rad = (s == 0) ? (t_lin * 0.55) : (t_lin * t_lin * 0.68 + t_lin * 0.32);
            vec2 suv = clamp(uv + dir_uv * t_rad, lo_uv, hi_uv);
            float sd = fetch_depth_fast(suv, ren_sz);
            if (sd >= 0.9996) continue;
            vec3 ps = view_pos_from_uv(suv, sd);
            vec3 v = ps - p0;
            float dist2 = dot(v, v);
            float dist = sqrt(max(dist2, 1e-8));
            if (dist < 0.015 || dist > rad_eff * 1.45) continue;

            // Bilateral foreground-step & depth-edge rejection prevents dark halos along detached silhouettes
            float fg_gap = p0.z - ps.z;
            float fg_guard = (fg_gap > 0.0) ? smoothstep(rad_eff * 0.88, rad_eff * 0.28, fg_gap) : 1.0;
            float abs_plane = abs(dot(v, N));
            float edge_guard = (s > 0) ? smoothstep(rad_eff * 1.35, rad_eff * 0.35, abs(fg_gap) - abs_plane * 0.25) : 1.0;
            float halo_guard = fg_guard * edge_guard;
            if (halo_guard <= 0.01) continue;

            float sin_h = dot(v, N) / dist;
            if (sin_h > sin_bias) {
                float horizon_w = smoothstep(sin_bias, sin_bias + 0.50, sin_h);
                float range_macro = smoothstep(rad_eff * 1.35, rad_eff * 0.08, dist);
                float range_micro = smoothstep(rad_eff * 0.52, 0.04, dist);
                max_macro = max(max_macro, horizon_w * range_macro * halo_guard);
                max_micro = max(max_micro, horizon_w * range_micro * halo_guard);
            }
        }
        macro_occ += max_macro;
        micro_occ += max_micro;
    }

    float combined = (micro_occ * 0.44 + macro_occ * 0.56) / float(kDirs);
    float occ = clamp(combined * pc.params0.w * 1.18 * dist_fade, 0.0, 0.66);
    return 1.0 - occ;
}

// Engine-Native Screen-Space Contact Shadows (10-step micro-shadow grounding toward sun)
float compute_contact_shadow(vec2 uv, vec3 p0, vec3 N, float noise, vec2 scale, ivec2 ext_sz, ivec2 ren_sz) {
    float strength = pc.sun_view.w;
    if (strength <= 0.01) return 1.0;

    float near_z = max(pc.params1.x, 0.05);
    float far_z  = max(pc.params1.y, 100.0);
    if (p0.z > 32.0 || p0.z < 0.25) return 1.0;

    float slen2 = dot(pc.sun_view.xyz, pc.sun_view.xyz);
    if (slen2 <= 1e-8) return 1.0;
    vec3 ldir = pc.sun_view.xyz * inversesqrt(slen2);
    float ndl = dot(N, ldir);
    if (ndl <= 0.04) return 1.0;

    const int kSteps = 8;
    float ray_len = mix(0.28, 0.95, clamp(p0.z / 28.0, 0.0, 1.0));
    float step_len = ray_len / float(kSteps);
    vec3 p_bias = p0 + N * (0.02 + 0.004 * p0.z);
    vec3 cur = p_bias + ldir * (step_len * (0.25 + 0.75 * noise));

    float occ = 0.0;
    for (int i = 0; i < kSteps; ++i) {
        if (cur.z <= near_z || cur.z >= far_z || occ >= 0.95) break;
        vec2 suv = project_view_to_uv(cur);
        if (suv.x <= 0.003 || suv.x >= 0.997 || suv.y <= 0.003 || suv.y >= 0.997) break;
        float sd = fetch_depth_fast(suv, ren_sz);
        float sz = linearize_depth(sd, near_z, far_z);
        float diff = cur.z - sz;
        if (diff > 0.025 && diff < 0.36) {
            float thick_w = smoothstep(0.025, 0.075, diff) * (1.0 - smoothstep(0.22, 0.36, diff));
            float step_w = 1.0 - (float(i) + 0.5) / float(kSteps) * 0.45;
            occ = max(occ, thick_w * step_w);
        }
        cur += ldir * step_len;
    }
    float ndl_fade = smoothstep(0.04, 0.22, ndl);
    float dist_fade = smoothstep(32.0, 18.0, p0.z);
    return 1.0 - occ * strength * ndl_fade * dist_fade * 0.42;
}

// Engine-Native Screen-Space Reflections (SSR) with rain-wetness horizontal mirror boost
vec3 compute_ssr(vec2 uv, vec3 p0, vec3 n, vec3 base_hdr, float noise, vec2 scale, ivec2 ext_sz, ivec2 ren_sz, vec2 scene_scale, vec2 scene_texel) {
    float rain_w = clamp(pc.post_fx.w, 0.0, 1.0);
    float ssr_str = pc.post_fx.z * (1.0 + rain_w * 0.72);
    if (ssr_str <= 0.01) return vec3(0.0);
    if (p0.z > 85.0 || p0.z < 0.35) return vec3(0.0);

    float vlen2 = dot(p0, p0);
    if (vlen2 <= 1e-10) return vec3(0.0);
    vec3 V = (-p0) * inversesqrt(vlen2);
    float ndv = clamp(dot(n, V), 0.0, 1.0);
    float fresnel = 0.02 + 0.98 * pow(max(1.0 - ndv, 1e-5), 5.0);
    float horiz = smoothstep(0.65, 0.94, max(n.y, 0.0));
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
    float step_len = mix(0.32, 1.15, clamp(p0.z / 45.0, 0.0, 1.0));
    vec3 ray_p = p0 + n * (0.05 + 0.005 * p0.z) + R * (step_len * (0.4 + 0.6 * noise));
    vec3 prev_p = p0;

    bool hit = false;
    vec2 hit_uv = uv;
    const int kSteps = 14;
    for (int i = 0; i < kSteps; ++i) {
        if (ray_p.z <= near_z || ray_p.z >= far_z) break;
        vec2 suv = project_view_to_uv(ray_p);
        if (suv.x <= 0.005 || suv.x >= 0.995 || suv.y <= 0.005 || suv.y >= 0.995) break;

        float sd = fetch_depth_fast(suv, ren_sz);
        float scene_z = linearize_depth(sd, near_z, far_z);
        float diff = ray_p.z - scene_z;
        float thick = max(0.38, step_len * 1.40);
        if (diff > 0.02 && diff < thick && sd < 0.9997) {
            vec3 lo = prev_p;
            vec3 hi = ray_p;
            for (int b = 0; b < 3; ++b) {
                vec3 mid = 0.5 * (lo + hi);
                vec2 muv = clamp(project_view_to_uv(mid), vec2(0.002), vec2(0.998));
                float md = fetch_depth_fast(muv, ren_sz);
                float mz = linearize_depth(md, near_z, far_z);
                if (mid.z > mz) hi = mid; else lo = mid;
            }
            hit_uv = project_view_to_uv(hi);
            hit = true;
            break;
        }
        prev_p = ray_p;
        step_len *= 1.14;
        ray_p += R * step_len;
    }

    if (!hit) return vec3(0.0);
    vec2 edge = smoothstep(vec2(0.0), vec2(0.10), hit_uv) * smoothstep(vec2(0.0), vec2(0.10), vec2(1.0) - hit_uv);
    float fade = edge.x * edge.y * smoothstep(85.0, 35.0, p0.z);
    vec3 refl_hdr = min(textureLod(u_hdr_scene, to_atlas_uv(hit_uv, scene_scale, scene_texel), 0.0).rgb, vec3(6.0));
    float base_luma = dot(base_hdr, vec3(0.299, 0.587, 0.114));
    float dark_boost = mix(mix(0.45, 1.05, rain_w), 0.55, clamp(base_luma * 0.7, 0.0, 1.0));
    return refl_hdr * (refl_weight * fade * dark_boost);
}

// Engine-Native Screen-Space Volumetric Sun God-Rays (Crepuscular Light Shafts)
vec3 compute_god_rays(vec2 uv, float noise, vec2 depth_scale, vec2 scene_scale, vec2 scene_texel, vec2 depth_texel) {
    float sun_vis = pc.sun_screen.z;
    float strength = pc.post_fx.y * sun_vis;
    if (strength <= 0.005) return vec3(0.0);

    vec2 sun_uv = pc.sun_screen.xy;
    vec2 delta = (uv - sun_uv);
    float dist_sun = length(delta * vec2(max(pc.sun_screen.w, 1.0), 1.0));
    if (dist_sun > 1.85) return vec3(0.0);

    const int kRaySamples = 16;
    vec2 step_uv = delta * (0.94 / float(kRaySamples));
    vec2 cur_uv = uv - step_uv * noise;

    float decay = 0.915;
    float weight = 1.0;
    vec3 accum = vec3(0.0);
    for (int i = 0; i < kRaySamples; ++i) {
        if (weight < 0.08) break;
        cur_uv -= step_uv;
        if (cur_uv.x >= 0.0 && cur_uv.x <= 1.0 && cur_uv.y >= 0.0 && cur_uv.y <= 1.0) {
            float d = textureLod(u_depth_tex, to_depth_uv(cur_uv, depth_scale, depth_texel), 0.0).r;
            if (d >= 0.9992) {
                vec3 sky_c = min(textureLod(u_hdr_scene, to_atlas_uv(cur_uv, scene_scale, scene_texel), 0.0).rgb, vec3(3.2));
                accum += sky_c * weight;
            }
        }
        weight *= decay;
    }

    float radial_falloff = exp(-dist_sun * 1.38);
    float rain_w = clamp(pc.post_fx.w, 0.0, 1.0);
    // Modulate shaft color temperature by view-space sun elevation: warm amber dusk vs crisp daylight silver-gold
    float sun_low = clamp(1.0 - max(pc.sun_view.y, 0.0) * 1.85, 0.0, 1.0);
    vec3 day_tint = vec3(0.98, 0.95, 0.88);
    vec3 dusk_tint = vec3(1.06, 0.78, 0.48);
    vec3 base_tint = mix(day_tint, dusk_tint, sun_low * 0.72);
    vec3 sun_tint = mix(base_tint, vec3(0.86, 0.92, 0.98), clamp(rain_w * 1.4, 0.0, 0.70));
    return (accum / float(kRaySamples)) * sun_tint * (strength * radial_falloff * 1.28 * (1.0 - rain_w * 0.28));
}

// Physically calibrated 5-mip dual-filter pyramid bloom composite (subtle optical glare, zero milky haze)
vec3 sample_cinematic_bloom(vec2 uv, float scene_luma) {
    vec2 texel = 1.0 / vec2(max(textureSize(u_bloom_blur, 0), ivec2(1)));
    vec2 lo = 0.5 * texel;
    vec2 hi = vec2(1.0) - lo;
    vec3 c0 = textureLod(u_bloom_blur, clamp(uv, lo, hi), 0.0).rgb;
    vec3 ring =
        textureLod(u_bloom_blur, clamp(uv + vec2( 1.0,  1.0) * texel, lo, hi), 0.0).rgb +
        textureLod(u_bloom_blur, clamp(uv + vec2(-1.0,  1.0) * texel, lo, hi), 0.0).rgb +
        textureLod(u_bloom_blur, clamp(uv + vec2( 1.0, -1.0) * texel, lo, hi), 0.0).rgb +
        textureLod(u_bloom_blur, clamp(uv + vec2(-1.0, -1.0) * texel, lo, hi), 0.0).rgb;
    vec3 pyr = c0 * 0.60 + ring * 0.10;
    float bright_bg_suppress = 1.0 - smoothstep(0.95, 2.20, scene_luma) * 0.42;
    return max(pyr, vec3(0.0)) * bright_bg_suppress;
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
        ? sample_depth_smooth(in_uv, depth_scale, depth_ext_sz, depth_ren_sz, near_z, far_z)
        : textureLod(u_depth_tex, in_uv, 0.0).r;
    float noise = ign_noise(gl_FragCoord.xy);

    vec3 raw_scene_hdr;
    if (fsr_on) {
        raw_scene_hdr = sample_hdr_bicubic(in_uv, scene_scale);
    } else {
        // Subtle optical lateral chromatic dispersion strictly at far screen corners (< 0.55 px)
        vec2 c_delta = in_uv - vec2(0.5);
        float c_r2 = dot(c_delta, c_delta);
        float ca_mask = smoothstep(0.16, 0.50, c_r2);
        if (ca_mask > 0.005) {
            vec2 ca_uv = c_delta * (ca_mask * 0.00075);
            float r_ch = textureLod(u_hdr_scene, clamp(in_uv + ca_uv, 0.5 * scene_texel, vec2(1.0) - 0.5 * scene_texel), 0.0).r;
            vec3 g_ch = textureLod(u_hdr_scene, in_uv, 0.0).rgb;
            float b_ch = textureLod(u_hdr_scene, clamp(in_uv - ca_uv, 0.5 * scene_texel, vec2(1.0) - 0.5 * scene_texel), 0.0).b;
            raw_scene_hdr = vec3(r_ch, g_ch.g, b_ch);
        } else {
            raw_scene_hdr = textureLod(u_hdr_scene, in_uv, 0.0).rgb;
        }
    }

    float raw_scene_luma = dot(raw_scene_hdr, vec3(0.2126, 0.7152, 0.0722));
    // Half-res denoised GTAO, Contact Shadows, and Hi-Z SSR are already composited pre-AA in hdr_composite.comp
    float shade_mult = 1.0;
    vec3 scene_hdr = raw_scene_hdr;

    // Gentle screen-space solar glare halo complementing 3D CSM-shadowed volumetric sun shafts
    vec3 rays_hdr = compute_god_rays(in_uv, noise, depth_scale, scene_scale, scene_texel, depth_texel) * 0.45;
    vec3 bloom_hdr = sample_cinematic_bloom(in_uv, raw_scene_luma) * max(pc.params0.y, 0.0) * 0.65;
    // Keep genuine HDR lights glowing cleanly without milky washout on architecture or overcast sky
    float bloom_e = max(bloom_hdr.r, max(bloom_hdr.g, bloom_hdr.b));
    if (center_d < 0.9995) {
        float dark_surf = 1.0 - smoothstep(0.06, 0.36, raw_scene_luma);
        float fixture_glare = smoothstep(0.04, 0.22, bloom_e);
        bloom_hdr *= mix(1.0, fixture_glare, dark_surf * 0.82);
    } else {
        bloom_hdr *= smoothstep(0.05, 0.28, bloom_e);
    }

    float ae_raw = auto_exp.exp_mult;
    float ae_mult = (isnan(ae_raw) || isinf(ae_raw) || ae_raw < 0.1) ? 1.0 : clamp(ae_raw, 0.60, 1.75);
    float exposure = max(pc.params0.x, 0.1) * ae_mult;
    vec3 hdr = (scene_hdr + rays_hdr + bloom_hdr) * exposure;

    if (pc.params1.w > 0.01) {
        float uw = clamp(pc.params1.w, 0.0, 1.0);
        vec3 uw_tint = vec3(0.06, 0.28, 0.40);
        float caustic = 0.04 * sin(in_uv.x * 38.0 + in_uv.y * 26.0) * sin(in_uv.y * 42.0 - in_uv.x * 19.0);
        hdr = mix(hdr, hdr * vec3(0.45, 0.82, 0.95) + uw_tint + caustic, uw * 0.65);
    }

    vec3 mapped = agx_filmic(hdr);
    float mapped_luma = dot(mapped, vec3(0.2126, 0.7152, 0.0722));
    // Natural cos^4 optical lens vignette (preserves dark night corners without muddying shadows)
    vec2 vig_p = (in_uv * 2.0 - 1.0) * vec2(0.54, 0.48);
    float cos_v = inversesqrt(1.0 + dot(vig_p, vig_p));
    float cos4_v = (cos_v * cos_v) * (cos_v * cos_v);
    float vig_strength = mix(0.22, 0.36, smoothstep(0.03, 0.28, mapped_luma));
    float vignette = mix(1.0, cos4_v, vig_strength);
    mapped *= vignette;
    vec3 srgb = linear_to_srgb(mapped);

    if (fsr_on && pc.fsr_params.y > 0.001) {
        vec3 c_ref = linear_to_srgb(agx_filmic((raw_scene_hdr * shade_mult + bloom_hdr) * exposure));
        vec2 dx = vec2(scene_texel.x, 0.0);
        vec2 dy = vec2(0.0, scene_texel.y);
        vec3 n_hdr = max(textureLod(u_hdr_scene, to_atlas_uv(in_uv - dy, scene_scale, scene_texel), 0.0).rgb, vec3(0.0));
        vec3 s_hdr = max(textureLod(u_hdr_scene, to_atlas_uv(in_uv + dy, scene_scale, scene_texel), 0.0).rgb, vec3(0.0));
        vec3 w_hdr = max(textureLod(u_hdr_scene, to_atlas_uv(in_uv - dx, scene_scale, scene_texel), 0.0).rgb, vec3(0.0));
        vec3 e_hdr = max(textureLod(u_hdr_scene, to_atlas_uv(in_uv + dx, scene_scale, scene_texel), 0.0).rgb, vec3(0.0));
        vec3 b_srgb = linear_to_srgb(agx_filmic((n_hdr * shade_mult + bloom_hdr) * exposure));
        vec3 h_srgb = linear_to_srgb(agx_filmic((s_hdr * shade_mult + bloom_hdr) * exposure));
        vec3 d_srgb = linear_to_srgb(agx_filmic((w_hdr * shade_mult + bloom_hdr) * exposure));
        vec3 f_srgb = linear_to_srgb(agx_filmic((e_hdr * shade_mult + bloom_hdr) * exposure));
        vec3 rcas_delta = apply_clean_sharpen(c_ref, b_srgb, d_srgb, f_srgb, h_srgb, pc.fsr_params.y) - c_ref;
        srgb = clamp(srgb + clamp(rcas_delta, vec3(-0.18), vec3(0.18)), 0.0, 1.0);
    }

    // Subtle midtone-weighted optical micro-grain + TPDF 8-bit de-banding dither
    float grain_n = (pixel_hash(gl_FragCoord.xy + vec2(3.1, 7.7)) - 0.5);
    float grain_env = smoothstep(0.03, 0.22, mapped_luma) * (1.0 - smoothstep(0.62, 0.94, mapped_luma));
    float dither_fade = smoothstep(0.0, 0.03, max(srgb.r, max(srgb.g, srgb.b)));
    float tpdf = (pixel_hash(gl_FragCoord.xy) + pixel_hash(gl_FragCoord.xy + vec2(19.7, 41.3)) - 1.0) * (0.65 / 255.0) * dither_fade;
    srgb = clamp(srgb + vec3(tpdf + grain_n * grain_env * 0.0038), 0.0, 1.0);

    out_color = vec4(srgb, 1.0);
}
