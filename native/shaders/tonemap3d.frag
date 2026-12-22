#version 450

layout(set = 0, binding = 0) uniform sampler2D u_hdr_scene;
layout(set = 0, binding = 1) uniform sampler2D u_bloom_blur;
layout(set = 0, binding = 2) uniform sampler2D u_depth_tex;

layout(push_constant) uniform TonemapPush {
    vec4 params0;    // x = exposure, y = bloom_intensity, z = ssao_radius, w = ssao_strength
    vec4 params1;    // x = near_z, y = far_z, z = ssao_enabled, w = underwater_factor
    vec4 sun_screen; // xy = sun screen UV, z = sun visibility [0..1], w = viewport aspect
    vec4 post_fx;    // x = tan(fov_y * 0.5), y = god_ray_strength, z = ssr_strength, w = rain_wetness
    vec4 sun_view;   // xyz = sun dir in view space (+X right, +Y up, +Z forward), w = contact_shadow_strength
    vec4 fsr_params; // x = mode (0=off, 1..4=FSR 1.0, -1=pre-upscaled Verglas), y = sharpness [0..1], z = scale_x, w = scale_y
    vec4 depth_jitter; // xy = jitter_px / render_size (for jittered depth alignment under temporal upscaling), zw = 0
} pc;

layout(location = 0) in vec2 in_uv;
layout(location = 0) out vec4 out_color;

// AgX saturation-preserving filmic tonemapper
// Analytical polynomial approximation and inset/outset matrices adapted from
// Benjamin Wrensch's minimal_agx_shader (https://iolite-engine.com/blog_posts/minimal_agx_implementation),
// based on Troy Sobotka's AgX color transform.
//
// MIT License
// Copyright (c) 2024 Missing Deadlines (Benjamin Wrensch)
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in
// all copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
// THE SOFTWARE.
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
    vec3 v = max(x * 1.18, vec3(0.0));
    v = agx_inset * v;
    v = clamp(log2(max(v, vec3(1e-6))), min_ev, max_ev);
    v = (v - min_ev) / (max_ev - min_ev);
    v = clamp(agx_default_contrast_approx(v), 0.0, 1.0);

    // Filmic AgX Look: crisp midtone contrast, highlight-preserving chroma, subtle cool-shadow / warm-highlight separation
    v = mix(v, v * v * (3.0 - 2.0 * v), 0.14);
    v = pow(v, vec3(1.06));
    float luma = dot(v, vec3(0.2126, 0.7152, 0.0722));
    float sat_gain = mix(1.22, 0.98, smoothstep(0.42, 0.88, luma));
    v = max(vec3(0.0), vec3(luma) + sat_gain * (v - vec3(luma)));

    v = clamp(agx_outset * v, 0.0, 1.0);
    vec3 res = pow(v, vec3(2.2));
    float res_luma = dot(res, vec3(0.2126, 0.7152, 0.0722));
    vec3 shadow_split = mix(vec3(0.982, 0.994, 1.018), vec3(1.0), smoothstep(0.02, 0.20, res_luma));
    vec3 high_split = mix(vec3(1.0), vec3(1.014, 1.002, 0.986), smoothstep(0.55, 0.95, res_luma));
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

// AMD FidelityFX FSR 1.0 (EASU / RCAS)
// Copyright (c) 2021 Advanced Micro Devices, Inc. All rights reserved.
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in
// all copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
// THE SOFTWARE.
//
// FSR 1.0 EASU 12-tap edge-adaptive directional upscaler with local 2x2 neighborhood deringing
void fsr_easu_set(inout vec2 dir, inout float len, vec2 pp, bool biS, bool biT, bool biU, bool biV,
                  float lA, float lB, float lC, float lD, float lE) {
    float w = 0.0;
    if (biS) w = (1.0 - pp.x) * (1.0 - pp.y);
    if (biT) w = pp.x * (1.0 - pp.y);
    if (biU) w = (1.0 - pp.x) * pp.y;
    if (biV) w = pp.x * pp.y;

    float dc = lD - lC;
    float cb = lC - lB;
    float lenX = max(abs(dc), abs(cb));
    float dirX = lD - lB;
    dir.x += dirX * w;
    lenX = clamp(abs(dc + cb) / max(lenX, 1e-5), 0.0, 1.0);
    lenX *= lenX;
    len += lenX * w;

    float ec = lE - lC;
    float ca = lC - lA;
    float lenY = max(abs(ec), abs(ca));
    float dirY = lE - lA;
    dir.y += dirY * w;
    lenY = clamp(abs(ec + ca) / max(lenY, 1e-5), 0.0, 1.0);
    lenY *= lenY;
    len += lenY * w;
}

void fsr_easu_tap(inout vec3 aC, inout float aW, vec2 off, vec2 dir, vec2 len2, float lob, float clp, vec3 c) {
    vec2 v = vec2(dot(off, dir), dot(off, vec2(-dir.y, dir.x)));
    v *= len2;
    float d2 = min(dot(v, v), clp);
    float wB = 0.4 * d2 - 1.0;
    float wA = lob * d2 - 1.0;
    wB *= wB;
    wA *= wA;
    wB = (25.0 / 16.0) * wB - (25.0 / 16.0 - 1.0);
    float w = wB * wA;
    aC += c * w;
    aW += w;
}

float easu_luma(vec3 c_percep) {
    float l = max(dot(c_percep, vec3(0.25, 0.5, 0.25)), 0.0);
    return l / (1.0 + l);
}

vec3 easu_fetch_percep(ivec2 coord, ivec2 src_max) {
    return sqrt(max(texelFetch(u_hdr_scene, clamp(coord, ivec2(0), src_max), 0).rgb, vec3(0.0)));
}

vec3 sample_hdr_easu(vec2 logical_uv, vec2 scale) {
    ivec2 full_sz = max(textureSize(u_hdr_scene, 0), ivec2(1));
    ivec2 src_sz = clamp(ivec2(round(vec2(full_sz) * scale)), ivec2(1), full_sz);
    ivec2 src_max = src_sz - ivec2(1);

    vec2 sp = logical_uv * vec2(src_sz) - vec2(0.5);
    vec2 fp = floor(sp);
    vec2 pp = sp - fp;
    ivec2 p = ivec2(fp);

    vec3 b = easu_fetch_percep(p + ivec2( 0, -1), src_max);
    vec3 c = easu_fetch_percep(p + ivec2( 1, -1), src_max);
    vec3 e = easu_fetch_percep(p + ivec2(-1,  0), src_max);
    vec3 f = easu_fetch_percep(p + ivec2( 0,  0), src_max);
    vec3 g = easu_fetch_percep(p + ivec2( 1,  0), src_max);
    vec3 h = easu_fetch_percep(p + ivec2( 2,  0), src_max);
    vec3 i = easu_fetch_percep(p + ivec2(-1,  1), src_max);
    vec3 j = easu_fetch_percep(p + ivec2( 0,  1), src_max);
    vec3 k = easu_fetch_percep(p + ivec2( 1,  1), src_max);
    vec3 l = easu_fetch_percep(p + ivec2( 2,  1), src_max);
    vec3 n = easu_fetch_percep(p + ivec2( 0,  2), src_max);
    vec3 o = easu_fetch_percep(p + ivec2( 1,  2), src_max);

    float bL = easu_luma(b); float cL = easu_luma(c);
    float eL = easu_luma(e); float fL = easu_luma(f);
    float gL = easu_luma(g); float hL = easu_luma(h);
    float iL = easu_luma(i); float jL = easu_luma(j);
    float kL = easu_luma(k); float lL = easu_luma(l);
    float nL = easu_luma(n); float oL = easu_luma(o);

    vec2 dir = vec2(0.0);
    float len = 0.0;
    fsr_easu_set(dir, len, pp, true,  false, false, false, bL, eL, fL, gL, jL);
    fsr_easu_set(dir, len, pp, false, true,  false, false, cL, fL, gL, hL, kL);
    fsr_easu_set(dir, len, pp, false, false, true,  false, fL, iL, jL, kL, nL);
    fsr_easu_set(dir, len, pp, false, false, false, true,  gL, jL, kL, lL, oL);

    float dirR = dot(dir, dir);
    if (dirR < (1.0 / 32768.0)) {
        dir = vec2(1.0, 0.0);
        len = 0.0;
    } else {
        dir *= inversesqrt(dirR);
    }

    len = len * 0.5;
    len *= len;
    float stretch = 1.0 / max(abs(dir.x), abs(dir.y));
    vec2 len2 = vec2(1.0 + (stretch - 1.0) * len, 1.0 - 0.5 * len);
    float lob = 0.5 + ((0.25 - 0.04) - 0.5) * len;
    float clp = 1.0 / lob;

    vec3 min4 = min(min(f, g), min(j, k));
    vec3 max4 = max(max(f, g), max(j, k));

    vec3 aC = vec3(0.0);
    float aW = 0.0;
    fsr_easu_tap(aC, aW, vec2( 0.0, -1.0) - pp, dir, len2, lob, clp, b);
    fsr_easu_tap(aC, aW, vec2( 1.0, -1.0) - pp, dir, len2, lob, clp, c);
    fsr_easu_tap(aC, aW, vec2(-1.0,  0.0) - pp, dir, len2, lob, clp, e);
    fsr_easu_tap(aC, aW, vec2( 0.0,  0.0) - pp, dir, len2, lob, clp, f);
    fsr_easu_tap(aC, aW, vec2( 1.0,  0.0) - pp, dir, len2, lob, clp, g);
    fsr_easu_tap(aC, aW, vec2( 2.0,  0.0) - pp, dir, len2, lob, clp, h);
    fsr_easu_tap(aC, aW, vec2(-1.0,  1.0) - pp, dir, len2, lob, clp, i);
    fsr_easu_tap(aC, aW, vec2( 0.0,  1.0) - pp, dir, len2, lob, clp, j);
    fsr_easu_tap(aC, aW, vec2( 1.0,  1.0) - pp, dir, len2, lob, clp, k);
    fsr_easu_tap(aC, aW, vec2( 2.0,  1.0) - pp, dir, len2, lob, clp, l);
    fsr_easu_tap(aC, aW, vec2( 0.0,  2.0) - pp, dir, len2, lob, clp, n);
    fsr_easu_tap(aC, aW, vec2( 1.0,  2.0) - pp, dir, len2, lob, clp, o);

    vec3 percep = clamp(aC / max(aW, 1e-5), min4, max4);
    return percep * percep;
}

// FSR 1.0 RCAS 5-tap contrast-adaptive sharpening in perceptual sRGB space [0..1]
vec3 fsr_rcas_apply(vec3 e, vec3 b, vec3 d, vec3 f, vec3 h, float sharpness01) {
    float s = clamp(sharpness01, 0.0, 1.0);
    if (s <= 0.001) return e;
    float sharp = s * exp2(-(1.0 - s) * 1.5);

    float bL = 0.5 * b.r + b.g + 0.5 * b.b;
    float dL = 0.5 * d.r + d.g + 0.5 * d.b;
    float eL = 0.5 * e.r + e.g + 0.5 * e.b;
    float fL = 0.5 * f.r + f.g + 0.5 * f.b;
    float hL = 0.5 * h.r + h.g + 0.5 * h.b;

    float maxL = max(max(bL, dL), max(eL, max(fL, hL)));
    float minL = min(min(bL, dL), min(eL, min(fL, hL)));
    float nz = 0.25 * (bL + dL + fL + hL) - eL;
    nz = clamp(abs(nz) / max(maxL - minL, 1e-4), 0.0, 1.0);
    nz = 1.0 - 0.5 * nz;

    vec3 mn4 = min(min(b, d), min(f, h));
    vec3 mx4 = max(max(b, d), max(f, h));
    vec3 hit_min = min(mn4, e) / max(4.0 * mx4, vec3(1e-4));
    vec3 hit_max = (vec3(1.0) - max(mx4, e)) / min(4.0 * mn4 - vec3(4.0), vec3(-1e-4));
    vec3 lobe_rgb = max(-hit_min, hit_max);
    float lobe_max = max(lobe_rgb.r, max(lobe_rgb.g, lobe_rgb.b));
    float lobe = max(-0.1875, min(lobe_max, 0.0)) * sharp * nz;

    return clamp((lobe * (b + d + f + h) + e) / max(4.0 * lobe + 1.0, 0.25), 0.0, 1.0);
}

float compute_depth_ssao(vec2 uv, vec3 p0, vec3 N, float noise, vec2 scale, ivec2 ext_sz, ivec2 ren_sz, vec2 depth_texel) {
    float near_z = max(pc.params1.x, 0.05);
    float far_z = max(pc.params1.y, 100.0);
    float z0 = p0.z;
    float dist_fade = 1.0 - smoothstep(38.0, 92.0, z0);
    if (dist_fade <= 0.01) return 1.0;

    float rad_m = clamp(pc.params0.z, 0.25, 2.5);
    float px_rad = clamp((rad_m * 28.0) / max(z0 * 0.22 + 1.0, 1.0), 4.0, 24.0);
    vec2 lo_uv = 0.5 / vec2(max(ren_sz, ivec2(1)));
    vec2 hi_uv = vec2(1.0) - lo_uv;

    float occ = 0.0;
    const int kTaps = 24;
    float min_vn = 0.036 + 0.003 * z0;
    float base_ang = noise * 6.2831853;
    for (int i = 0; i < kTaps; ++i) {
        float fi = (float(i) + 0.5) / float(kTaps);
        float ang = base_ang + float(i) * 2.39996323;
        float r = sqrt(fi) * px_rad;
        vec2 suv = clamp(uv + vec2(cos(ang), sin(ang)) * r * depth_texel, lo_uv, hi_uv);
        float sd = sample_depth_smooth(suv, scale, ext_sz, ren_sz, near_z, far_z);
        if (sd >= 0.9996) continue;
        vec3 ps = view_pos_from_uv(suv, sd);
        vec3 v = ps - p0;
        float dist2 = dot(v, v);
        float dist = sqrt(max(dist2, 1e-8));
        if (dist > rad_m * 1.9) continue;
        float vn = dot(v, N);
        if (vn > min_vn) {
            float cos_h = vn / dist;
            float horizon_w = smoothstep(0.18, 0.58, cos_h);
            float range_w = smoothstep(rad_m * 1.55, rad_m * 0.08, dist);
            occ += horizon_w * range_w;
        }
    }
    occ = clamp((occ / float(kTaps)) * pc.params0.w * 2.25 * dist_fade, 0.0, 0.78);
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

    const int kSteps = 10;
    float ray_len = mix(0.28, 0.95, clamp(p0.z / 28.0, 0.0, 1.0));
    float step_len = ray_len / float(kSteps);
    vec3 p_bias = p0 + N * (0.02 + 0.004 * p0.z);
    vec3 cur = p_bias + ldir * (step_len * (0.25 + 0.75 * noise));

    float occ = 0.0;
    for (int i = 0; i < kSteps; ++i) {
        if (cur.z <= near_z || cur.z >= far_z) break;
        vec2 suv = project_view_to_uv(cur);
        if (suv.x <= 0.003 || suv.x >= 0.997 || suv.y <= 0.003 || suv.y >= 0.997) break;
        float sd = sample_depth_smooth(suv, scale, ext_sz, ren_sz, near_z, far_z);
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
    float fresnel = 0.02 + 0.98 * pow(1.0 - ndv, 5.0);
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
    const int kSteps = 22;
    for (int i = 0; i < kSteps; ++i) {
        if (ray_p.z <= near_z || ray_p.z >= far_z) break;
        vec2 suv = project_view_to_uv(ray_p);
        if (suv.x <= 0.005 || suv.x >= 0.995 || suv.y <= 0.005 || suv.y >= 0.995) break;

        float sd = sample_depth_smooth(suv, scale, ext_sz, ren_sz, near_z, far_z);
        float scene_z = linearize_depth(sd, near_z, far_z);
        float diff = ray_p.z - scene_z;
        float thick = max(0.38, step_len * 1.35);
        if (diff > 0.02 && diff < thick && sd < 0.9997) {
            vec3 lo = prev_p;
            vec3 hi = ray_p;
            for (int b = 0; b < 3; ++b) {
                vec3 mid = 0.5 * (lo + hi);
                vec2 muv = clamp(project_view_to_uv(mid), vec2(0.002), vec2(0.998));
                float md = sample_depth_smooth(muv, scale, ext_sz, ren_sz, near_z, far_z);
                float mz = linearize_depth(md, near_z, far_z);
                if (mid.z > mz) hi = mid; else lo = mid;
            }
            hit_uv = project_view_to_uv(hi);
            hit = true;
            break;
        }
        prev_p = ray_p;
        step_len *= 1.09;
        ray_p += R * step_len;
    }

    if (!hit) return vec3(0.0);
    vec2 edge = smoothstep(vec2(0.0), vec2(0.10), hit_uv) * smoothstep(vec2(0.0), vec2(0.10), vec2(1.0) - hit_uv);
    float fade = edge.x * edge.y * smoothstep(85.0, 35.0, p0.z);
    vec3 refl_hdr = min(texture(u_hdr_scene, to_atlas_uv(hit_uv, scene_scale, scene_texel)).rgb, vec3(6.0));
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

    const int kRaySamples = 24;
    vec2 step_uv = delta * (0.92 / float(kRaySamples));
    vec2 cur_uv = uv - step_uv * noise;

    float decay = 0.945;
    float weight = 1.0;
    vec3 accum = vec3(0.0);
    for (int i = 0; i < kRaySamples; ++i) {
        cur_uv -= step_uv;
        if (cur_uv.x >= 0.0 && cur_uv.x <= 1.0 && cur_uv.y >= 0.0 && cur_uv.y <= 1.0) {
            float d = texture(u_depth_tex, to_depth_uv(cur_uv, depth_scale, depth_texel)).r;
            if (d >= 0.9992) {
                vec3 sky_c = min(texture(u_hdr_scene, to_atlas_uv(cur_uv, scene_scale, scene_texel)).rgb, vec3(3.5));
                accum += sky_c * weight;
            }
        }
        weight *= decay;
    }

    float radial_falloff = exp(-dist_sun * 1.45);
    float rain_w = clamp(pc.post_fx.w, 0.0, 1.0);
    vec3 sun_tint = mix(vec3(1.00, 0.91, 0.76), vec3(0.88, 0.92, 0.97), clamp(rain_w * 1.5, 0.0, 0.75));
    return (accum / float(kRaySamples)) * sun_tint * (strength * radial_falloff * 1.35 * (1.0 - rain_w * 0.30));
}

vec3 sample_cinematic_bloom(vec2 uv) {
    vec2 texel = 1.0 / vec2(max(textureSize(u_bloom_blur, 0), ivec2(1)));
    vec2 lo = 0.5 * texel;
    vec2 hi = vec2(1.0) - lo;
    vec3 core = texture(u_bloom_blur, clamp(uv, lo, hi)).rgb;
    vec3 inner_ring =
        texture(u_bloom_blur, clamp(uv + vec2( 1.6,  0.0) * texel, lo, hi)).rgb +
        texture(u_bloom_blur, clamp(uv + vec2(-1.6,  0.0) * texel, lo, hi)).rgb +
        texture(u_bloom_blur, clamp(uv + vec2( 0.0,  1.6) * texel, lo, hi)).rgb +
        texture(u_bloom_blur, clamp(uv + vec2( 0.0, -1.6) * texel, lo, hi)).rgb;
    vec3 outer_halo =
        texture(u_bloom_blur, clamp(uv + vec2( 3.4,  3.4) * texel, lo, hi)).rgb +
        texture(u_bloom_blur, clamp(uv + vec2(-3.4,  3.4) * texel, lo, hi)).rgb +
        texture(u_bloom_blur, clamp(uv + vec2( 3.4, -3.4) * texel, lo, hi)).rgb +
        texture(u_bloom_blur, clamp(uv + vec2(-3.4, -3.4) * texel, lo, hi)).rgb;
    float halo_e = max(outer_halo.r, max(outer_halo.g, outer_halo.b)) * 0.25;
    float hal_gate = smoothstep(0.18, 0.95, halo_e);
    vec3 halation_tint = mix(vec3(1.02, 0.98, 0.96), vec3(1.18, 0.88, 0.78), hal_gate * 0.72);
    return core * 0.64 + inner_ring * 0.068 + outer_halo * 0.020 * halation_tint * mix(0.65, 1.0, hal_gate);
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
        : texture(u_depth_tex, in_uv).r;
    float noise = pixel_hash(gl_FragCoord.xy);

    vec3 raw_scene_hdr = fsr_on
        ? sample_hdr_easu(in_uv, scene_scale)
        : texture(u_hdr_scene, in_uv).rgb;

    float shade_mult = 1.0;
    vec3 scene_hdr = raw_scene_hdr;
    vec3 ssr_hdr = vec3(0.0);
    bool need_depth_fx = (center_d < 0.9997) && (
        (pc.params1.z > 0.5 && pc.params0.w > 0.01) ||
        (pc.sun_view.w > 0.01) ||
        (pc.post_fx.z > 0.01)
    );
    if (need_depth_fx) {
        vec3 p0 = view_pos_from_uv(in_uv, center_d);
        vec3 N = reconstruct_view_normal(in_uv, center_d, p0, depth_scale, depth_ext_sz, depth_ren_sz, near_z, far_z);
        if (pc.params1.z > 0.5 && pc.params0.w > 0.01) {
            shade_mult *= compute_depth_ssao(in_uv, p0, N, noise, depth_scale, depth_ext_sz, depth_ren_sz, depth_texel);
        }
        shade_mult *= compute_contact_shadow(in_uv, p0, N, noise, depth_scale, depth_ext_sz, depth_ren_sz);
        scene_hdr = raw_scene_hdr * shade_mult;
        ssr_hdr = compute_ssr(in_uv, p0, N, scene_hdr, noise, depth_scale, depth_ext_sz, depth_ren_sz, scene_scale, scene_texel);
    }

    // Subtle distance-attenuated mid-to-far air haze (scales with scene luminance so dusk/night stay crisp)
    if (center_d < 0.9997) {
        vec3 p_haze = view_pos_from_uv(in_uv, center_d);
        float z_dist = length(p_haze);
        float rain_w = clamp(pc.post_fx.w, 0.0, 1.0);
        float haze_amt = (1.0 - exp(-max(z_dist - 24.0, 0.0) * (0.00058 + 0.00052 * rain_w)));
        haze_amt = clamp(haze_amt, 0.0, 0.028 + rain_w * 0.018);
        float scene_lum = dot(scene_hdr, vec3(0.2126, 0.7152, 0.0722));
        vec3 scene_chroma = scene_hdr / max(scene_lum + 1e-4, 0.05);
        vec3 air_tint = mix(vec3(0.32, 0.37, 0.44), clamp(scene_chroma, vec3(0.18), vec3(0.85)) * 0.46, 0.22);
        vec3 air_col = air_tint * clamp(scene_lum * 1.25, 0.006, 0.95);
        scene_hdr = mix(scene_hdr, air_col, haze_amt);
    }

    vec3 rays_hdr = compute_god_rays(in_uv, noise, depth_scale, scene_scale, scene_texel, depth_texel);
    vec3 bloom_hdr = sample_cinematic_bloom(in_uv) * max(pc.params0.y, 0.0);
    // Crisp optical glare on genuine HDR fixtures while keeping buildings & sky free of milky haze
    float bloom_e = max(bloom_hdr.r, max(bloom_hdr.g, bloom_hdr.b));
    if (center_d < 0.9995) {
        float scene_e = dot(raw_scene_hdr, vec3(0.2126, 0.7152, 0.0722));
        float dark_surf = 1.0 - smoothstep(0.06, 0.38, scene_e);
        float fixture_glare = smoothstep(0.06, 0.24, bloom_e);
        bloom_hdr *= mix(1.0, fixture_glare, dark_surf * 0.90);
    } else {
        bloom_hdr *= smoothstep(0.06, 0.30, bloom_e);
    }

    float exposure = max(pc.params0.x, 0.1);
    vec3 hdr = (scene_hdr + ssr_hdr + rays_hdr + bloom_hdr) * exposure;

    if (pc.params1.w > 0.01) {
        float uw = clamp(pc.params1.w, 0.0, 1.0);
        vec3 uw_tint = vec3(0.06, 0.28, 0.40);
        float caustic = 0.04 * sin(in_uv.x * 38.0 + in_uv.y * 26.0) * sin(in_uv.y * 42.0 - in_uv.x * 19.0);
        hdr = mix(hdr, hdr * vec3(0.45, 0.82, 0.95) + uw_tint + caustic, uw * 0.65);
    }

    vec3 mapped = agx_filmic(hdr);
    float vignette = mix(1.0, 0.935, smoothstep(0.46, 1.38, length(in_uv * 2.0 - 1.0)));
    mapped *= vignette;
    vec3 srgb = linear_to_srgb(mapped);

    if (fsr_on && pc.fsr_params.y > 0.001) {
        vec3 c_ref = linear_to_srgb(agx_filmic((raw_scene_hdr * shade_mult + bloom_hdr) * exposure));
        vec2 dx = vec2(scene_texel.x, 0.0);
        vec2 dy = vec2(0.0, scene_texel.y);
        vec3 n_hdr = max(texture(u_hdr_scene, to_atlas_uv(in_uv - dy, scene_scale, scene_texel)).rgb, vec3(0.0));
        vec3 s_hdr = max(texture(u_hdr_scene, to_atlas_uv(in_uv + dy, scene_scale, scene_texel)).rgb, vec3(0.0));
        vec3 w_hdr = max(texture(u_hdr_scene, to_atlas_uv(in_uv - dx, scene_scale, scene_texel)).rgb, vec3(0.0));
        vec3 e_hdr = max(texture(u_hdr_scene, to_atlas_uv(in_uv + dx, scene_scale, scene_texel)).rgb, vec3(0.0));
        vec3 b_srgb = linear_to_srgb(agx_filmic((n_hdr * shade_mult + bloom_hdr) * exposure));
        vec3 h_srgb = linear_to_srgb(agx_filmic((s_hdr * shade_mult + bloom_hdr) * exposure));
        vec3 d_srgb = linear_to_srgb(agx_filmic((w_hdr * shade_mult + bloom_hdr) * exposure));
        vec3 f_srgb = linear_to_srgb(agx_filmic((e_hdr * shade_mult + bloom_hdr) * exposure));
        vec3 rcas_delta = fsr_rcas_apply(c_ref, b_srgb, d_srgb, f_srgb, h_srgb, pc.fsr_params.y) - c_ref;
        srgb = clamp(srgb + clamp(rcas_delta, vec3(-0.18), vec3(0.18)), 0.0, 1.0);
    }

    out_color = vec4(srgb, 1.0);
}
