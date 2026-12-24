#version 450

// SPDX-License-Identifier: Apache-2.0
// Physically-based 3D fragment shader with multi-scattering energy-conserving
// GGX specular, geometric specular anti-aliasing, distance-LOD Vogel-disk PCF
// shadows with interleaved gradient noise, and fast tiled Forward+ culling.

struct GpuObject3D {
    mat4 model;
    vec4 base_color;
    vec4 emissive_color;
    vec4 pbr_params;
    vec4 extra_params;
};

struct GpuPointLight3D {
    vec4 pos_rad;
    vec4 col_int;
    vec4 dir_spot;
    vec4 params;
};

struct GpuLightTile3D {
    uint count;
    uint indices[63];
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
    vec4 weather_params; // x=rain_wetness, y=snow_coverage, z=shadow_bias, w=wind_speed
    vec4 tile_params;    // x=tile_cols, y=tile_rows, z=viewport_w, w=viewport_h
    vec4 fsr_vp;
    mat4 spot_vp[4];
    vec4 skybox_params;  // x=custom_enabled, y=exposure, z=rotation_rad, w=spot_shadow_count
} ubo;

layout(set = 0, binding = 1, std430) readonly buffer ObjectsSSBO {
    GpuObject3D objects[];
};

layout(set = 0, binding = 2) uniform sampler2DArray u_shadow_cascades;

layout(set = 0, binding = 4, std430) readonly buffer LightsSSBO {
    GpuPointLight3D lights[];
};

layout(set = 0, binding = 5, std430) readonly buffer LightTilesSSBO {
    GpuLightTile3D light_tiles[];
};

layout(set = 0, binding = 6) uniform sampler2DArray u_spot_shadows;
layout(set = 0, binding = 7) uniform sampler2D u_skybox_tex;

layout(set = 1, binding = 0) uniform sampler2D u_albedo_tex;
layout(set = 1, binding = 1) uniform sampler2D u_normal_tex;
layout(set = 1, binding = 2) uniform sampler2D u_mr_tex;
layout(set = 1, binding = 3) uniform sampler2D u_emissive_tex;

layout(location = 0) in vec3 in_rel_pos;
layout(location = 1) in vec3 in_normal;
layout(location = 2) in vec3 in_tangent;
layout(location = 3) in vec3 in_bitangent;
layout(location = 4) in vec2 in_uv;
layout(location = 5) flat in uint in_inst_id;
layout(location = 6) flat in uint in_uv_mode;

layout(location = 0) out vec4 out_hdr;

const float PI = 3.14159265359;
const float INV_PI = 0.31830988618;
const float GOLDEN_ANGLE = 2.39996323;

// Precomputed 4-tap Vogel disk offsets for rotated PCF shadows
const vec2 VOGEL_4[4] = vec2[4](
    vec2( 0.353553,  0.000000),
    vec2(-0.451593,  0.413598),
    vec2( 0.070204, -0.787421),
    vec2( 0.588041,  0.727602)
);

// Precomputed 2-tap opposing Vogel offsets for far cascade / distant spot PCF
const vec2 VOGEL_2[2] = vec2[2](
    vec2( 0.520000,  0.300000),
    vec2(-0.520000, -0.300000)
);

float pow5(float x) {
    float x2 = x * x;
    return x2 * x2 * x;
}

float pow4(float x) {
    float x2 = x * x;
    return x2 * x2;
}

// Fast cubic sRGB-to-linear transfer (< 0.002 max error, avoids transcendental pow)
vec3 srgb_to_linear(vec3 s) {
    vec3 c = max(s, vec3(0.0));
    return c * (c * (c * 0.305306011 + 0.682171111) + 0.012522878);
}

vec3 safe_norm3(vec3 v, vec3 fallback) {
    float len2 = dot(v, v);
    return (len2 > 1e-10) ? (v * inversesqrt(len2)) : fallback;
}

vec3 sanitize_hdr(vec3 c) {
    vec3 out_c = c;
    if (isnan(out_c.x) || isinf(out_c.x)) out_c.x = 0.0;
    if (isnan(out_c.y) || isinf(out_c.y)) out_c.y = 0.0;
    if (isnan(out_c.z) || isinf(out_c.z)) out_c.z = 0.0;
    return clamp(out_c, vec3(0.0), vec3(65000.0));
}

float hash21(vec2 p) {
    p = fract(p * vec2(127.1, 311.7));
    p += dot(p, p + 34.5);
    return fract(p.x * p.y);
}

vec2 hash22(vec2 p) {
    vec3 p3 = fract(vec3(p.xyx) * vec3(0.1031, 0.1030, 0.0973));
    p3 += dot(p3, p3.yzx + 33.33);
    return fract((p3.xx + p3.yz) * p3.zy);
}

float value_noise2(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * (3.0 - 2.0 * f);
    return mix(
        mix(hash21(i), hash21(i + vec2(1.0, 0.0)), u.x),
        mix(hash21(i + vec2(0.0, 1.0)), hash21(i + vec2(1.0, 1.0)), u.x),
        u.y
    );
}

float value_fbm2(vec2 p) {
    return value_noise2(p) * 0.64 + value_noise2(p * 2.13 + vec2(7.3, -4.1)) * 0.36;
}

vec2 eval_micro_grain_normal_xz(vec2 wxz, float floor_dist) {
    float fade = 1.0 - smoothstep(2.5, 7.5, floor_dist);
    if (fade <= 0.005) return vec2(0.0);
    const float eps = 0.015;
    vec2 p0 = wxz * 18.0;
    float h_c = value_noise2(p0);
    float h_x = value_noise2(p0 + vec2(eps * 18.0, 0.0));
    float h_z = value_noise2(p0 + vec2(0.0, eps * 18.0));
    return vec2(h_c - h_x, h_z - h_c) * (1.45 * fade);
}

// Analytical split-sum environment BRDF approximation (roughness, NdotV)
vec2 env_brdf_approx(float roughness, float ndv) {
    const vec4 c0 = vec4(-1.0, -0.0275, -0.572, 0.022);
    const vec4 c1 = vec4( 1.0,  0.0425,  1.04, -0.04);
    vec4 r = roughness * c0 + c1;
    float a004 = min(r.x * r.x, exp2(-9.28 * ndv)) * r.x + r.y;
    return clamp(vec2(-1.04, 1.04) * a004 + r.zw, vec2(0.0), vec2(1.0));
}

// Height-correlated Smith-GGX visibility term V = G / (4 * NdotL * NdotV)
float vis_smith_ggx_correlated(float ndv, float ndl, float a2) {
    float gv = ndl * sqrt(ndv * ndv * (1.0 - a2) + a2);
    float gl = ndv * sqrt(ndl * ndl * (1.0 - a2) + a2);
    return 0.5 / max(gv + gl, 1e-5);
}

float dist_ggx_a2(float ndh, float a2) {
    float denom = (ndh * ndh) * (a2 - 1.0) + 1.0;
    return a2 / max(PI * denom * denom, 1e-6);
}

vec3 fresnel_schlick(float cos_theta, vec3 F0) {
    return F0 + (1.0 - F0) * pow5(clamp(1.0 - cos_theta, 0.0, 1.0));
}

// Roughness- and view-angle-aware specular occlusion
float compute_specular_occlusion(float ndv, float ao, float roughness) {
    return clamp(pow(max(ndv + ao, 1e-4), exp2(-16.0 * roughness - 1.0)) - 1.0 + ao, 0.0, 1.0);
}

// Multi-bounce albedo-tinted ambient occlusion
vec3 multi_bounce_ao(float ao, vec3 albedo) {
    vec3 a =  2.0404 * albedo - 0.3324;
    vec3 b = -4.7951 * albedo + 0.6417;
    vec3 c =  2.7552 * albedo + 0.6903;
    return clamp(max(vec3(ao), ((ao * a + b) * ao + c) * ao), vec3(0.0), vec3(1.0));
}

float eval_relief_height(vec4 mr_s) {
    return clamp(mr_s.r * 0.72 + (1.0 - mr_s.g) * 0.28, 0.0, 1.0);
}

// Distance-adaptive 4-step steep parallax with linear refinement
vec2 steep_parallax_grad(vec2 uv, vec2 ray_step_uv, float depth_scale, vec2 ddx, vec2 ddy) {
    if (depth_scale <= 0.0005) return uv;
    const int kSteps = 4;
    const float layer_depth = 0.25;
    vec2 delta_uv = ray_step_uv * (depth_scale * layer_depth);

    vec2 cur_uv = uv;
    float cur_layer = 0.0;
    float h = eval_relief_height(textureGrad(u_mr_tex, cur_uv, ddx, ddy));
    float prev_h = h;

    for (int i = 0; i < kSteps; ++i) {
        if (cur_layer >= (1.0 - h)) break;
        cur_uv -= delta_uv;
        cur_layer += layer_depth;
        prev_h = h;
        h = eval_relief_height(textureGrad(u_mr_tex, cur_uv, ddx, ddy));
    }

    vec2 prev_uv = cur_uv + delta_uv;
    float after_d = (1.0 - h) - cur_layer;
    float before_d = (1.0 - prev_h) - (cur_layer - layer_depth);
    float denom = after_d - before_d;
    float weight = (abs(denom) > 1e-4) ? clamp(after_d / denom, 0.0, 1.0) : 0.5;
    return mix(cur_uv, prev_uv, weight);
}

// 2D Simplex triangle-lattice stochastic tiling for large horizontal mineral planes
void sample_mineral_floor_stochastic(
    vec2 uvy, vec2 wxz, vec2 ddx, vec2 ddy, vec2 ray_y,
    float p_depth, float floor_dist, bool need_emissive,
    out vec4 out_alb, out vec4 out_mr, out vec3 out_nxy_z, out vec3 out_em
) {
    const mat2 skew = mat2(1.0, 0.0, -0.57735027, 1.15470054);
    vec2 sp = skew * (wxz * 0.34);
    vec2 i = floor(sp);
    vec2 f = fract(sp);
    vec2 o1 = (f.x > f.y) ? vec2(1.0, 0.0) : vec2(0.0, 1.0);
    vec2 v0 = i;
    vec2 v1 = i + o1;
    vec2 v2 = i + vec2(1.0, 1.0);

    float w0 = 1.0 - max(f.x, f.y);
    float w1 = abs(f.x - f.y);
    float w2 = min(f.x, f.y);

    vec2 h0 = hash22(v0);
    vec2 h1 = hash22(v1);
    vec2 h2 = hash22(v2);

    float s0 = (hash21(v0 + vec2(17.3, 9.1)) > 0.5) ? 1.0 : -1.0;
    float s1 = (hash21(v1 + vec2(17.3, 9.1)) > 0.5) ? 1.0 : -1.0;
    float s2 = (hash21(v2 + vec2(17.3, 9.1)) > 0.5) ? 1.0 : -1.0;

    float far_blend = smoothstep(10.0, 44.0, floor_dist);
    float mip_scale = 1.0 + far_blend * 1.55;
    vec2 g_ddx = ddx * mip_scale;
    vec2 g_ddy = ddy * mip_scale;

    vec2 dom_off = h0;
    float dom_s = s0;
    if (w1 >= w0 && w1 >= w2) { dom_off = h1; dom_s = s1; }
    else if (w2 >= w0 && w2 >= w1) { dom_off = h2; dom_s = s2; }

    vec2 uv_p = uvy;
    if (p_depth > 0.0005) {
        vec2 uv_dom0 = dom_s * uvy + dom_off;
        vec2 uv_dom1 = steep_parallax_grad(uv_dom0, dom_s * ray_y, p_depth, g_ddx, g_ddy);
        uv_p = uvy + dom_s * (uv_dom1 - uv_dom0);
    }

    vec2 uv0 = s0 * uv_p + h0;
    vec2 uv1 = s1 * uv_p + h1;
    vec2 uv2 = s2 * uv_p + h2;

    vec4 alb0 = textureGrad(u_albedo_tex, uv0, g_ddx, g_ddy);
    vec4 mr0  = textureGrad(u_mr_tex, uv0, g_ddx, g_ddy);
    vec3 n0   = textureGrad(u_normal_tex, uv0, g_ddx, g_ddy).xyz * 2.0 - 1.0;
    vec3 em0  = need_emissive ? textureGrad(u_emissive_tex, uv0, g_ddx, g_ddy).rgb : vec3(0.0);
    n0.xy *= s0;

    vec4 alb1 = vec4(0.0); vec4 mr1 = vec4(0.0); vec3 n1 = vec3(0.0, 0.0, 1.0); vec3 em1 = vec3(0.0);
    if (w1 > 0.08) {
        alb1 = textureGrad(u_albedo_tex, uv1, g_ddx, g_ddy);
        mr1  = textureGrad(u_mr_tex, uv1, g_ddx, g_ddy);
        n1   = textureGrad(u_normal_tex, uv1, g_ddx, g_ddy).xyz * 2.0 - 1.0;
        if (need_emissive) em1 = textureGrad(u_emissive_tex, uv1, g_ddx, g_ddy).rgb;
        n1.xy *= s1;
    }

    vec4 alb2 = vec4(0.0); vec4 mr2 = vec4(0.0); vec3 n2 = vec3(0.0, 0.0, 1.0); vec3 em2 = vec3(0.0);
    if (w2 > 0.08) {
        alb2 = textureGrad(u_albedo_tex, uv2, g_ddx, g_ddy);
        mr2  = textureGrad(u_mr_tex, uv2, g_ddx, g_ddy);
        n2   = textureGrad(u_normal_tex, uv2, g_ddx, g_ddy).xyz * 2.0 - 1.0;
        if (need_emissive) em2 = textureGrad(u_emissive_tex, uv2, g_ddx, g_ddy).rgb;
        n2.xy *= s2;
    }

    float hb0 = w0 * w0 * (0.45 + 0.75 * mr0.r);
    float hb1 = (w1 > 0.08) ? (w1 * w1 * (0.45 + 0.75 * mr1.r)) : 0.0;
    float hb2 = (w2 > 0.08) ? (w2 * w2 * (0.45 + 0.75 * mr2.r)) : 0.0;
    float b0 = mix(hb0, w0, far_blend * 0.45);
    float b1 = mix(hb1, w1, far_blend * 0.45);
    float b2 = mix(hb2, w2, far_blend * 0.45);
    float inv_bsum = 1.0 / max(b0 + b1 + b2, 1e-4);
    b0 *= inv_bsum; b1 *= inv_bsum; b2 *= inv_bsum;

    float t0 = mix(0.93, 1.07, hash21(v0 + vec2(31.7, 5.2)));
    float t1 = mix(0.93, 1.07, hash21(v1 + vec2(31.7, 5.2)));
    float t2 = mix(0.93, 1.07, hash21(v2 + vec2(31.7, 5.2)));

    out_alb = vec4(alb0.rgb * (t0 * b0) + alb1.rgb * (t1 * b1) + alb2.rgb * (t2 * b2), alb0.a * b0 + alb1.a * b1 + alb2.a * b2);
    out_mr  = mr0 * b0 + mr1 * b1 + mr2 * b2;
    out_nxy_z = n0 * b0 + n1 * b1 + n2 * b2;
    out_nxy_z.xy *= (1.0 - far_blend * 0.55);
    if (floor_dist < 7.5) {
        out_nxy_z.xy += eval_micro_grain_normal_xz(wxz, floor_dist) * clamp(out_mr.r, 0.35, 1.0);
        out_nxy_z = safe_norm3(out_nxy_z, vec3(0.0, 0.0, 1.0));
    }
    out_em = em0 * b0 + em1 * b1 + em2 * b2;
}

// Course-preserving horizontal stochastic breakup for vertical masonry/concrete walls
void sample_wall_stochastic(
    vec2 uvw, vec2 wall_coord, vec2 ddx, vec2 ddy, vec2 ray_w,
    float p_depth, bool need_emissive,
    out vec4 out_alb, out vec4 out_mr, out vec3 out_nxy_z, out vec3 out_em
) {
    vec2 p = wall_coord * 0.24;
    float row = floor(p.y);
    float cell = p.x + row * 0.5;
    float id0 = floor(cell);
    float w1 = smoothstep(0.32, 0.68, fract(cell));
    float w0 = 1.0 - w1;

    float h0 = hash21(vec2(id0, row));
    float h1 = hash21(vec2(id0 + 1.0, row));
    float flip0 = (h0 > 0.5) ? 1.0 : -1.0;
    float flip1 = (h1 > 0.5) ? 1.0 : -1.0;
    float sh0 = (fract(h0 * 7.3) > 0.5) ? 0.5 : 0.0;
    float sh1 = (fract(h1 * 7.3) > 0.5) ? 0.5 : 0.0;

    float dom_flip = (w0 >= w1) ? flip0 : flip1;
    float dom_sh = (w0 >= w1) ? sh0 : sh1;
    vec2 uv_p = uvw;
    if (p_depth > 0.0005) {
        vec2 uv_dom0 = vec2(dom_flip * uvw.x + dom_sh, uvw.y);
        vec2 uv_dom1 = steep_parallax_grad(uv_dom0, vec2(dom_flip * ray_w.x, ray_w.y), p_depth, ddx, ddy);
        uv_p = vec2(uvw.x + dom_flip * (uv_dom1.x - uv_dom0.x), uv_dom1.y);
    }

    vec2 uv0 = vec2(flip0 * uv_p.x + sh0, uv_p.y);
    vec2 uv1 = vec2(flip1 * uv_p.x + sh1, uv_p.y);

    vec4 alb0 = textureGrad(u_albedo_tex, uv0, ddx, ddy);
    vec4 mr0  = textureGrad(u_mr_tex, uv0, ddx, ddy);
    vec3 n0   = textureGrad(u_normal_tex, uv0, ddx, ddy).xyz * 2.0 - 1.0;
    vec3 em0  = need_emissive ? textureGrad(u_emissive_tex, uv0, ddx, ddy).rgb : vec3(0.0);
    n0.x *= flip0;

    if (w1 <= 0.04) {
        out_alb = alb0; out_mr = mr0; out_nxy_z = n0; out_em = em0;
        return;
    }

    vec4 alb1 = textureGrad(u_albedo_tex, uv1, ddx, ddy);
    vec4 mr1  = textureGrad(u_mr_tex, uv1, ddx, ddy);
    vec3 n1   = textureGrad(u_normal_tex, uv1, ddx, ddy).xyz * 2.0 - 1.0;
    vec3 em1  = need_emissive ? textureGrad(u_emissive_tex, uv1, ddx, ddy).rgb : vec3(0.0);
    n1.x *= flip1;

    float b0 = w0 * (0.45 + 0.75 * mr0.r);
    float b1 = w1 * (0.45 + 0.75 * mr1.r);
    float inv_sum = 1.0 / max(b0 + b1, 1e-4);
    b0 *= inv_sum; b1 *= inv_sum;

    out_alb = alb0 * b0 + alb1 * b1;
    out_mr  = mr0 * b0 + mr1 * b1;
    out_nxy_z = n0 * b0 + n1 * b1;
    out_em  = em0 * b0 + em1 * b1;
}

// Multi-scattering energy-conserving GGX BRDF (correlated Smith visibility + Turquin
// multi-scatter compensation + clearcoat + wrap subsurface & fabric sheen).
vec3 eval_brdf_aaa(
    vec3 N, vec3 V, vec3 L, vec3 radiance, vec3 albedo,
    float metallic, float roughness, float a2, vec3 F0, vec3 ms_energy,
    float ndv, float matte_w, float skin_mask, float cloth_mask, float coat_mask
) {
    float ndl_raw = dot(N, L);
    float ndl = max(ndl_raw, 0.0);
    if (ndl <= 0.0) {
        if (skin_mask < 0.01 && matte_w < 0.01) {
            return vec3(0.0);
        }
        vec3 wrap_diff = vec3(0.0);
        if (matte_w > 0.01) {
            float wrap_ndl = clamp((ndl_raw + 0.24) / 1.24, 0.0, 1.0);
            vec3 kD_back = (vec3(1.0) - F0) * (1.0 - metallic);
            wrap_diff += (kD_back * albedo * INV_PI) * (wrap_ndl * 0.16 * matte_w);
        }
        if (skin_mask > 0.01) {
            float wrap = clamp((ndl_raw + 0.48) / 1.48, 0.0, 1.0);
            vec3 sss_tint = vec3(1.0, 0.36, 0.20) * albedo;
            float bs = clamp(dot(V, -L + N * 0.35), 0.0, 1.0);
            float back_scatter = (bs * bs * bs) * 0.32;
            wrap_diff += (sss_tint * (wrap * 0.72 + back_scatter) * INV_PI) * skin_mask;
        }
        return wrap_diff * radiance;
    }

    vec3 H = safe_norm3(V + L, N);
    float ndh = max(dot(N, H), 0.0);
    float hdv = max(dot(H, V), 0.0);
    vec3 F = fresnel_schlick(hdv, F0);

    float D = dist_ggx_a2(ndh, a2);
    float Vis = vis_smith_ggx_correlated(ndv, ndl, a2);
    vec3 spec = (D * Vis) * F * ms_energy;

    // Secondary crisp clearcoat lobe (wet films, varnished wood, weapon optics, painted steel)
    if (coat_mask > 0.01) {
        float coat_r = mix(0.085, 0.032, clamp((coat_mask - 0.25) * 1.4, 0.0, 1.0));
        float coat_a2 = coat_r * coat_r;
        coat_a2 *= coat_a2;
        float D_c = dist_ggx_a2(ndh, coat_a2);
        float Vis_c = vis_smith_ggx_correlated(ndv, ndl, coat_a2);
        float F_c = 0.04 + 0.96 * pow5(1.0 - hdv);
        spec += vec3(D_c * Vis_c * F_c) * (coat_mask * 0.72);
    }

    vec3 kD = (vec3(1.0) - F) * (1.0 - metallic);
    float diff_lobe = ndl;
    if (matte_w > 0.01) {
        // Rough dielectric retroreflection + soft wrap lift on matte plaster/fabric/gloves
        float sigma2 = roughness * roughness;
        float A_on = 1.0 - 0.5 * (sigma2 / (sigma2 + 0.33));
        float B_on = 0.45 * (sigma2 / (sigma2 + 0.09));
        float s_on = max(dot(L, V) - ndl * ndv, 0.0);
        float t_on = (s_on <= 0.0) ? 1.0 : max(ndl, ndv);
        float on_ndl = ndl * (A_on + B_on * (s_on / max(t_on, 1e-4)));
        float wrap_ndl = clamp((ndl_raw + 0.24) / 1.24, 0.0, 1.0);
        float soft_band = max(wrap_ndl - ndl, 0.0) * 0.16;
        diff_lobe = mix(ndl, on_ndl + soft_band, matte_w);
    }
    vec3 diff = (kD * albedo * INV_PI) * diff_lobe;

    // Warm dual-lobe subsurface wrap for lifelike skin & fighters
    if (skin_mask > 0.01) {
        float wrap = clamp((ndl_raw + 0.48) / 1.48, 0.0, 1.0);
        float sss_band = max(wrap - ndl, 0.0);
        vec3 sss_tint = vec3(1.0, 0.36, 0.20) * albedo;
        float bs = clamp(dot(V, -L + N * 0.35), 0.0, 1.0);
        float back_scatter = (bs * bs * bs) * 0.32;
        diff += (sss_tint * (sss_band * 0.72 + back_scatter) * INV_PI) * skin_mask;
    }

    // Grazing velvet sheen for ballistic weave, fabric clothing & bright matte gloves
    if (cloth_mask > 0.01) {
        float oh = 1.0 - ndh;
        float sheen = oh * oh * oh;
        diff += mix(albedo, vec3(1.0), 0.28) * (sheen * cloth_mask * 0.20 * ndl);
    }

    return (diff + spec * ndl) * radiance;
}

// Rotated Vogel-disk PCF with aggressive distance-LOD tap counts (4 near, 2 mid-far, 1 far)
float eval_cascade_vogel(int c, vec3 rel_pos, float ndl, mat2 rot, int tap_count) {
    vec4 sc = ubo.cascade_vp[c] * vec4(rel_pos, 1.0);
    vec3 proj = sc.xyz / max(sc.w, 1e-5);
    vec2 uv = proj.xy * 0.5 + 0.5;
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0 || proj.z < 0.0 || proj.z > 1.0) {
        return 1.0;
    }
    float base_bias = max(ubo.weather_params.z, 0.0009);
    float bias = max(base_bias * (1.0 - ndl), base_bias * 0.30) * (1.0 + float(c) * 0.52);
    float depth_cmp = proj.z - bias;
    vec2 texel = (2.35 + float(c) * 0.75) / vec2(textureSize(u_shadow_cascades, 0).xy);

    if (tap_count <= 1) {
        vec2 off = (rot * vec2(0.35, 0.0)) * texel;
        float d = textureLod(u_shadow_cascades, vec3(uv + off, float(c)), 0.0).r;
        return (depth_cmp <= d) ? 1.0 : 0.0;
    }
    if (tap_count <= 2) {
        vec2 o0 = (rot * VOGEL_2[0]) * texel;
        vec2 o1 = (rot * VOGEL_2[1]) * texel;
        float d0 = textureLod(u_shadow_cascades, vec3(uv + o0, float(c)), 0.0).r;
        float d1 = textureLod(u_shadow_cascades, vec3(uv + o1, float(c)), 0.0).r;
        return ((depth_cmp <= d0 ? 1.0 : 0.0) + (depth_cmp <= d1 ? 1.0 : 0.0)) * 0.5;
    }
    float lit = 0.0;
    for (int i = 0; i < 4; ++i) {
        vec2 off = (rot * VOGEL_4[i]) * texel;
        float d = textureLod(u_shadow_cascades, vec3(uv + off, float(c)), 0.0).r;
        lit += (depth_cmp <= d) ? 1.0 : 0.0;
    }
    return lit * 0.25;
}

float sample_csm_shadow(vec3 rel_pos, float dist, float ndl, float ign) {
    if (ubo.flags.x < 0.5 || ubo.sun_dir_int.w <= 0.001) return 1.0;
    if (ndl <= 0.001) return 0.0;
    if (dist > ubo.cascade_splits.w) return 1.0;

    int c = 3;
    int taps = 1;
    float split_end = ubo.cascade_splits.w;
    if (dist < ubo.cascade_splits.x)      { c = 0; taps = 4; split_end = ubo.cascade_splits.x; }
    else if (dist < ubo.cascade_splits.y) { c = 1; taps = 4; split_end = ubo.cascade_splits.y; }
    else if (dist < ubo.cascade_splits.z) { c = 2; taps = 2; split_end = ubo.cascade_splits.z; }

    float ang = ign * 6.2831853;
    float ca = cos(ang);
    float sa = sin(ang);
    mat2 rot = mat2(ca, -sa, sa, ca);

    float s0 = eval_cascade_vogel(c, rel_pos, ndl, rot, taps);

    if (c < 3) {
        float blend_zone = split_end * 0.085;
        float t = smoothstep(split_end - blend_zone, split_end, dist);
        if (t > 0.01) {
            int next_taps = (c + 1 < 3) ? 2 : 1;
            float s1 = eval_cascade_vogel(c + 1, rel_pos, ndl, rot, next_taps);
            return mix(s0, s1, t);
        }
    } else {
        float fade = smoothstep(ubo.cascade_splits.w * 0.88, ubo.cascade_splits.w, dist);
        return mix(s0, 1.0, fade);
    }
    return s0;
}

// Distance-LOD IGN-rotated Vogel-disk spot shadow (4-tap near, 2-tap far)
float sample_spot_shadow(int slot, vec3 rel_pos, float cam_dist, float ndl, float ign) {
    vec4 sc = ubo.spot_vp[slot] * vec4(rel_pos, 1.0);
    if (sc.w <= 1e-4) return 1.0;
    vec3 proj = sc.xyz / sc.w;
    vec2 uv = proj.xy * 0.5 + 0.5;
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0 || proj.z < 0.0 || proj.z > 1.0) {
        return 1.0;
    }
    float bias = max(0.0017 * (1.0 - ndl), 0.00055);
    float depth_cmp = proj.z - bias;
    vec2 texel = 1.85 / vec2(textureSize(u_spot_shadows, 0).xy);

    float ang = ign * 6.2831853;
    float ca = cos(ang);
    float sa = sin(ang);
    mat2 rot = mat2(ca, -sa, sa, ca);

    if (cam_dist > 24.0) {
        vec2 o0 = (rot * VOGEL_2[0]) * texel;
        vec2 o1 = (rot * VOGEL_2[1]) * texel;
        float d0 = textureLod(u_spot_shadows, vec3(uv + o0, float(slot)), 0.0).r;
        float d1 = textureLod(u_spot_shadows, vec3(uv + o1, float(slot)), 0.0).r;
        return ((depth_cmp <= d0 ? 1.0 : 0.0) + (depth_cmp <= d1 ? 1.0 : 0.0)) * 0.5;
    }
    float lit = 0.0;
    for (int i = 0; i < 4; ++i) {
        vec2 off = (rot * VOGEL_4[i]) * texel;
        float d = textureLod(u_spot_shadows, vec3(uv + off, float(slot)), 0.0).r;
        lit += (depth_cmp <= d) ? 1.0 : 0.0;
    }
    return lit * 0.25;
}

vec3 eval_dynamic_sky_ibl(vec3 dir, vec3 env_lin, float rain_w) {
    vec3 sun_d = safe_norm3(ubo.sun_dir_int.xyz, vec3(0.0, 1.0, 0.0));
    float cos_t = max(dot(dir, sun_d), 0.0);
    float hor_l = dot(ubo.sky_horizon_cnt.rgb, vec3(0.2126, 0.7152, 0.0722));
    float zen_l = dot(ubo.sky_zenith_exp.rgb, vec3(0.2126, 0.7152, 0.0722));
    float sun_warmth = clamp((ubo.sun_col_amb.r - ubo.sun_col_amb.b) * 1.45, 0.0, 1.0);
    float dusk_fac = smoothstep(0.08, 0.58, sun_warmth) * (1.0 - smoothstep(1.10, 1.85, ubo.sun_dir_int.w));
    float day_fac = clamp(smoothstep(0.20, 0.82, hor_l + zen_l * 1.25), 0.0, 1.0) * (1.0 - dusk_fac * 0.62);
    float night_fac = clamp(1.0 - smoothstep(0.025, 0.16, hor_l * 0.82 + zen_l * 1.40), 0.0, 1.0);

    float raw_luma = dot(env_lin, vec3(0.2126, 0.7152, 0.0722));
    float cloud_open = smoothstep(0.025, 0.50, raw_luma);
    float exp_scale = clamp(ubo.skybox_params.y, 0.1, 2.5);

    float up = clamp(dir.y, 0.0, 1.0);
    vec3 sky_grad = mix(ubo.sky_horizon_cnt.rgb, ubo.sky_zenith_exp.rgb, sqrt(up));
    vec3 belly_base = mix(ubo.sky_zenith_exp.rgb, ubo.amb_col_fog_start.rgb, 0.32);
    vec3 cloud_dark = belly_base * mix(0.32, 0.56, day_fac);
    cloud_dark = mix(cloud_dark, vec3(0.008, 0.011, 0.022), night_fac * 0.55);
    vec3 cloud_lit = sky_grad * mix(1.05, 1.72, cloud_open);

    vec3 sb = mix(cloud_dark, cloud_lit, smoothstep(0.06, 0.92, cloud_open));
    float ct2 = cos_t * cos_t;
    float ct6 = ct2 * ct2 * ct2;
    float ct24 = pow4(ct6);
    if (dusk_fac > 0.01) {
        float dir_hlen = length(dir.xz);
        float sun_hlen = length(sun_d.xz);
        float az_dot = (dir_hlen > 1e-4 && sun_hlen > 1e-4) ? max(dot(dir.xz / dir_hlen, sun_d.xz / sun_hlen), 0.0) : 0.0;
        float horizon_band = exp(-max(dir.y, 0.0) * 5.2);
        float az3 = az_dot * az_dot * az_dot;
        float sunset_glow = dusk_fac * (az3 * 0.92 + az3 * az3 * az3 * 1.18) * horizon_band;
        vec3 warm_rim = mix(ubo.sun_col_amb.rgb, vec3(1.0, 0.48, 0.24), 0.48);
        sb += ubo.sky_horizon_cnt.rgb * (dusk_fac * horizon_band * (0.28 + 0.54 * cloud_open));
        sb += warm_rim * (sunset_glow * (0.45 + 0.96 * cloud_open)) * (1.0 - rain_w * 0.38);
    }
    sb += ubo.sun_col_amb.rgb * (ct6 * 0.12 + ct24 * 0.34 * cloud_open) * day_fac * (1.0 - rain_w * 0.45) * max(ubo.sun_dir_int.w, 0.3);
    if (night_fac > 0.01) {
        float moon_corona = ct6 * ct6 * 0.26 + ct24 * ct24 * 0.42;
        vec3 moon_tint = mix(ubo.sun_col_amb.rgb, vec3(0.72, 0.84, 1.0), 0.55);
        sb += moon_tint * (night_fac * moon_corona * (1.0 - rain_w * 0.50));
    }
    sb *= mix(1.0, exp_scale, 0.72) * mix(1.0, 0.86, day_fac);

    vec3 matched_fog = mix(ubo.fog_col_density.rgb, ubo.sky_horizon_cnt.rgb, 0.38);
    sb = mix(sb, matched_fog, smoothstep(0.05, -0.05, dir.y) * 0.65);
    float ground_bounce = mix(0.28, 1.0, smoothstep(-0.55, -0.02, dir.y));
    return max(sb * ground_bounce, vec3(0.0));
}

vec3 sample_skybox_equirect(vec3 dir, float lod) {
    float rot = ubo.skybox_params.z;
    float rc = cos(rot);
    float rs = sin(rot);
    vec3 sdir = vec3(dir.x * rc - dir.z * rs, dir.y, dir.x * rs + dir.z * rc);
    vec2 eq_uv = vec2(atan(sdir.z, sdir.x) * (0.5 * INV_PI) + 0.5, acos(clamp(sdir.y, -1.0, 1.0)) * INV_PI);
    eq_uv.y = clamp(eq_uv.y, 0.001, 0.999);
    vec3 env_lin = srgb_to_linear(textureLod(u_skybox_tex, eq_uv, lod).rgb);
    return eval_dynamic_sky_ibl(dir, env_lin, clamp(ubo.weather_params.x, 0.0, 1.0));
}

vec3 sample_procedural_ibl(vec3 dir, vec3 sun_dir, vec3 sun_col, float roughness) {
    if (ubo.skybox_params.x > 0.5) {
        float lod = roughness * 4.5;
        return sample_skybox_equirect(dir, lod);
    }
    float up = clamp(dir.y, -1.0, 1.0);
    vec3 ground_col = ubo.sky_horizon_cnt.rgb * vec3(0.32, 0.30, 0.32) + ubo.amb_col_fog_start.rgb * 0.38;
    vec3 horizon_col = max(ubo.sky_horizon_cnt.rgb, ubo.amb_col_fog_start.rgb * 0.34);
    vec3 zenith_col = max(ubo.sky_zenith_exp.rgb, ubo.amb_col_fog_start.rgb * 0.24);
    vec3 env = (up >= 0.0)
        ? mix(horizon_col, zenith_col, mix(sqrt(up), up, roughness * 0.65))
        : mix(horizon_col * 0.65, ground_col, sqrt(-up));

    // Subtle interior/urban specular reflection bands so gunmetal, steel, and wet surfaces stay readable at night
    float horiz_band = exp(-abs(dir.y - 0.14) * mix(5.5, 1.8, roughness));
    float ceil_band = smoothstep(0.35, 0.96, up);
    vec3 warm_bounce = vec3(0.24, 0.19, 0.14) * mix(0.65, 0.22, roughness);
    vec3 cool_ceil = mix(ubo.amb_col_fog_start.rgb, vec3(0.42, 0.48, 0.58), 0.35) * mix(0.36, 0.14, roughness);
    env += warm_bounce * horiz_band + cool_ceil * ceil_band;

    float sun_align = max(dot(dir, sun_dir), 0.0);
    if (sun_align > 0.05) {
        float sun_exp = mix(180.0, 6.0, roughness * roughness);
        float sun_lobe = pow(sun_align, sun_exp) * mix(1.45, 0.18, roughness);
        env += sun_col * sun_lobe;
    }
    return env;
}

void main() {
    GpuObject3D obj = objects[in_inst_id];
    vec3 world_pos = ubo.cam_world_time.xyz + in_rel_pos;
    float face_sign = gl_FrontFacing ? 1.0 : -1.0;
    vec3 geom_N = safe_norm3(in_normal * face_sign, vec3(0.0, 1.0, 0.0));
    float dist2 = dot(in_rel_pos, in_rel_pos);
    float inv_dist = inversesqrt(max(dist2, 1e-8));
    float dist = dist2 * inv_dist;
    vec3 V = -in_rel_pos * inv_dist;

    bool is_dielectric = (obj.pbr_params.x < 0.25);
    bool is_mineral = is_dielectric && (obj.pbr_params.y > 0.55);
    bool need_emissive = (obj.extra_params.z > 0.001) && (dot(obj.emissive_color.rgb, vec3(1.0)) > 0.001);

    vec4 tex_col;
    vec4 mr_sample;
    vec3 n_sample = vec3(0.0, 0.0, 1.0);
    vec3 em_tex_srgb = vec3(0.0);
    vec3 tri_n_world = geom_N;
    bool used_triplanar = (in_uv_mode == 3u);

    if (used_triplanar) {
        vec3 n2_tri = geom_N * geom_N;
        vec3 tw = n2_tri * n2_tri;
        tw *= (1.0 / max(tw.x + tw.y + tw.z, 1e-4));
        vec2 uv_scale = obj.pbr_params.zw;
        vec2 uvx = vec2(world_pos.z, -world_pos.y) * uv_scale;
        vec2 uvy = vec2(world_pos.x, -world_pos.z) * uv_scale;
        vec2 uvz = vec2(world_pos.x, -world_pos.y) * uv_scale;

        vec2 ddx_x = dFdx(uvx); vec2 ddy_x = dFdy(uvx);
        vec2 ddx_y = dFdx(uvy); vec2 ddy_y = dFdy(uvy);
        vec2 ddx_z = dFdx(uvz); vec2 ddy_z = dFdy(uvz);

        float pom_fade = (1.0 - smoothstep(6.0, 12.0, dist)) * smoothstep(0.22, 0.55, abs(dot(V, geom_N)));
        float p_depth_base = (is_mineral ? 0.022 : 0.007) * pom_fade;
        float relief_boost = is_mineral ? (1.0 + 0.22 * (1.0 - smoothstep(6.0, 18.0, dist))) : 1.0;

        vec4 cx = vec4(0.0), cy = vec4(0.0), cz = vec4(0.0);
        vec4 mx = vec4(0.0), my = vec4(0.0), mz = vec4(0.0);
        vec3 nx = vec3(0.0, 0.0, 1.0), ny = vec3(0.0, 0.0, 1.0), nz = vec3(0.0, 0.0, 1.0);
        vec3 ex = vec3(0.0), ey = vec3(0.0), ez = vec3(0.0);

        if (tw.x > 0.02) {
            float pdx = p_depth_base * clamp((tw.x - 0.60) / 0.30, 0.0, 1.0);
            vec2 ray_x = vec2(V.z, -V.y) / max(abs(V.x), 0.35) * uv_scale;
            if (is_mineral) {
                sample_wall_stochastic(uvx, vec2(world_pos.z, world_pos.y), ddx_x, ddy_x, ray_x, pdx, need_emissive, cx, mx, nx, ex);
            } else {
                vec2 px_uv = steep_parallax_grad(uvx, ray_x, pdx, ddx_x, ddy_x);
                cx = textureGrad(u_albedo_tex, px_uv, ddx_x, ddy_x);
                mx = textureGrad(u_mr_tex, px_uv, ddx_x, ddy_x);
                nx = textureGrad(u_normal_tex, px_uv, ddx_x, ddy_x).xyz * 2.0 - 1.0;
                if (need_emissive) ex = textureGrad(u_emissive_tex, px_uv, ddx_x, ddy_x).rgb;
            }
        }
        if (tw.y > 0.02) {
            float pdy = p_depth_base * clamp((tw.y - 0.60) / 0.30, 0.0, 1.0);
            vec2 ray_y = vec2(V.x, -V.z) / max(abs(V.y), 0.35) * uv_scale;
            if (is_mineral && geom_N.y > 0.65) {
                sample_mineral_floor_stochastic(uvy, world_pos.xz, ddx_y, ddy_y, ray_y, pdy, dist, need_emissive, cy, my, ny, ey);
            } else {
                vec2 py_uv = steep_parallax_grad(uvy, ray_y, pdy, ddx_y, ddy_y);
                cy = textureGrad(u_albedo_tex, py_uv, ddx_y, ddy_y);
                my = textureGrad(u_mr_tex, py_uv, ddx_y, ddy_y);
                ny = textureGrad(u_normal_tex, py_uv, ddx_y, ddy_y).xyz * 2.0 - 1.0;
                if (need_emissive) ey = textureGrad(u_emissive_tex, py_uv, ddx_y, ddy_y).rgb;
            }
        }
        if (tw.z > 0.02) {
            float pdz = p_depth_base * clamp((tw.z - 0.60) / 0.30, 0.0, 1.0);
            vec2 ray_z = vec2(V.x, -V.y) / max(abs(V.z), 0.35) * uv_scale;
            if (is_mineral) {
                sample_wall_stochastic(uvz, vec2(world_pos.x, world_pos.y), ddx_z, ddy_z, ray_z, pdz, need_emissive, cz, mz, nz, ez);
            } else {
                vec2 pz_uv = steep_parallax_grad(uvz, ray_z, pdz, ddx_z, ddy_z);
                cz = textureGrad(u_albedo_tex, pz_uv, ddx_z, ddy_z);
                mz = textureGrad(u_mr_tex, pz_uv, ddx_z, ddy_z);
                nz = textureGrad(u_normal_tex, pz_uv, ddx_z, ddy_z).xyz * 2.0 - 1.0;
                if (need_emissive) ez = textureGrad(u_emissive_tex, pz_uv, ddx_z, ddy_z).rgb;
            }
        }

        tex_col = cx * tw.x + cy * tw.y + cz * tw.z;
        mr_sample = mx * tw.x + my * tw.y + mz * tw.z;
        if (need_emissive) em_tex_srgb = ex * tw.x + ey * tw.y + ez * tw.z;

        nx.xy *= relief_boost;
        ny.xy *= relief_boost;
        nz.xy *= relief_boost;
        vec3 world_xy_pert = vec3(0.0, nx.y, nx.x) * tw.x + vec3(ny.x, 0.0, ny.y) * tw.y + vec3(nz.x, nz.y, 0.0) * tw.z;
        world_xy_pert -= geom_N * dot(geom_N, world_xy_pert);
        float nz_blend = max(nx.z * tw.x + ny.z * tw.y + nz.z * tw.z, 0.05);
        tri_n_world = safe_norm3(geom_N * nz_blend + world_xy_pert, geom_N);
        n_sample = nx * tw.x + ny * tw.y + nz * tw.z;
    } else {
        vec2 p_uv = in_uv;
        vec2 ddx = dFdx(in_uv);
        vec2 ddy = dFdy(in_uv);
        if (dist < 12.0 && is_dielectric && abs(obj.pbr_params.z) < 4.0 && abs(obj.pbr_params.w) < 4.0 &&
            dot(in_tangent, in_tangent) > 1e-6 && dot(in_bitangent, in_bitangent) > 1e-6) {
            vec3 T_v = normalize(in_tangent);
            vec3 B_v = normalize(in_bitangent);
            float v_flip = (in_uv_mode == 1u || in_uv_mode == 2u) ? -1.0 : 1.0;
            vec2 uv_s = vec2((obj.pbr_params.z < 0.0) ? -1.0 : 1.0, ((obj.pbr_params.w < 0.0) ? -1.0 : 1.0) * v_flip);
            vec3 V_ts = vec3(dot(V, T_v) * uv_s.x, dot(V, B_v) * uv_s.y, dot(V, geom_N));
            float p_fade = (1.0 - smoothstep(6.0, 12.0, dist)) * smoothstep(0.22, 0.55, abs(V_ts.z));
            if (p_fade > 0.02) {
                vec2 ray_uv = V_ts.xy / max(abs(V_ts.z), 0.35);
                p_uv = steep_parallax_grad(in_uv, ray_uv, 0.016 * p_fade, ddx, ddy);
            }
        }
        tex_col = textureGrad(u_albedo_tex, p_uv, ddx, ddy);
        mr_sample = textureGrad(u_mr_tex, p_uv, ddx, ddy);
        n_sample = textureGrad(u_normal_tex, p_uv, ddx, ddy).xyz * 2.0 - 1.0;
        if (need_emissive) em_tex_srgb = textureGrad(u_emissive_tex, p_uv, ddx, ddy).rgb;

        // Lightweight dual-tap stochastic macro breakup on large world_box matte mineral surfaces
        if (in_uv_mode == 2u && obj.pbr_params.x < 0.1 && obj.pbr_params.y > 0.5 && dist > 6.5) {
            float stoch_dist = smoothstep(6.5, 20.0, dist);
            bool is_horiz = (abs(geom_N.y) > 0.75);
            vec2 coord_st = is_horiz ? world_pos.xz : vec2(world_pos.x + world_pos.z, world_pos.y);
            float n_macro_st = value_fbm2(coord_st * 0.085 + vec2(3.7, -5.2));
            float w_st = smoothstep(0.28, 0.72, n_macro_st) * stoch_dist;
            if (w_st > 0.04) {
                vec2 uv_flip = is_horiz ? vec2(-1.0, -1.0) : vec2(-1.0, 1.0);
                vec2 uv_off = is_horiz ? vec2(0.37, 0.61) : vec2(0.53, 0.0);
                vec2 p_uv2 = uv_flip * p_uv + uv_off;
                vec2 ddx2 = uv_flip * ddx;
                vec2 ddy2 = uv_flip * ddy;
                vec4 alb2 = textureGrad(u_albedo_tex, p_uv2, ddx2, ddy2);
                vec4 mr2 = textureGrad(u_mr_tex, p_uv2, ddx2, ddy2);
                vec3 n2 = textureGrad(u_normal_tex, p_uv2, ddx2, ddy2).xyz * 2.0 - 1.0;
                n2.xy *= uv_flip;
                float hb0 = (1.0 - w_st) * (1.0 - w_st) * (0.45 + 0.75 * mr_sample.r);
                float hb1 = w_st * w_st * (0.45 + 0.75 * mr2.r);
                float b1 = hb1 / max(hb0 + hb1, 1e-4);
                tex_col = mix(tex_col, alb2, b1);
                mr_sample = mix(mr_sample, mr2, b1);
                n_sample = mix(n_sample, n2, b1);
                if (need_emissive) {
                    em_tex_srgb = mix(em_tex_srgb, textureGrad(u_emissive_tex, p_uv2, ddx2, ddy2).rgb, b1);
                }
            }
        }
    }

    vec4 albedo_srgb = tex_col * obj.base_color;
    uint packed_mode = uint(max(obj.extra_params.y + 0.25, 0.0));
    uint alpha_mode = packed_mode & 7u;
    if (alpha_mode > 0u && albedo_srgb.a < obj.extra_params.x) {
        discard;
    }
    vec3 albedo = srgb_to_linear(albedo_srgb.rgb);

    float ao = mix(0.42, 1.0, mr_sample.r);
    float metallic = clamp(obj.pbr_params.x * mr_sample.b, 0.0, 1.0);
    float roughness = clamp(obj.pbr_params.y * mr_sample.g, 0.04, 1.0);

    // Streamlined 2-octave macro weathering & vertical wall runoff on rough mineral surfaces
    float mineral_mask = (1.0 - metallic) * smoothstep(0.35, 0.85, roughness);
    if (mineral_mask > 0.02) {
        float n_macro = value_fbm2(world_pos.xz * 0.052 + vec2(world_pos.y * 0.025, -world_pos.y * 0.022));
        float wall_runoff = (1.0 - abs(geom_N.y)) * smoothstep(0.46, 0.84, value_noise2(vec2((world_pos.x + world_pos.z) * 0.58, world_pos.y * 0.10)));
        float var_w = n_macro - 0.5;
        vec3 patch_tint = mix(vec3(0.955, 0.980, 1.020), vec3(1.030, 1.000, 0.955), n_macro);
        albedo *= patch_tint * (1.0 + var_w * 0.22 * mineral_mask) * (1.0 - wall_runoff * 0.13 * mineral_mask);
        float rough_w = clamp(roughness + var_w * 0.07 * mineral_mask - wall_runoff * 0.03 * mineral_mask, 0.06, 0.99);
        roughness = mix(roughness, max(rough_w, 0.56), mineral_mask);
    }

    vec3 N = geom_N;
    if (used_triplanar) {
        if (dot(n_sample, n_sample) > 0.1 && (abs(n_sample.x) + abs(n_sample.y) > 0.015)) {
            N = tri_n_world;
        }
    } else if (dot(n_sample, n_sample) > 0.1 && (abs(n_sample.x) + abs(n_sample.y) > 0.02)) {
        if (dot(in_tangent, in_tangent) > 1e-6 && dot(in_bitangent, in_bitangent) > 1e-6) {
            mat3 TBN = mat3(normalize(in_tangent) * face_sign, normalize(in_bitangent) * face_sign, N);
            N = safe_norm3(TBN * n_sample, N);
        }
    }

    // Geometric + shading-normal specular anti-aliasing (eliminates metallic/weapon/railing shimmer)
    vec3 dndu = dFdx(N);
    vec3 dndv = dFdy(N);
    float spec_aa_var = 0.22 * (dot(dndu, dndu) + dot(dndv, dndv));
    float spec_aa_kern = min(2.0 * spec_aa_var, 0.16);
    float base_alpha = roughness * roughness;
    float filtered_a2 = clamp(base_alpha * base_alpha + spec_aa_kern, 0.0002, 1.0);
    roughness = clamp(sqrt(sqrt(filtered_a2)), 0.04, 1.0);

    // Weather response (rain wet darkening + sheen, snow accumulation)
    float rain_w = clamp(ubo.weather_params.x, 0.0, 1.0);
    float snow_w = clamp(ubo.weather_params.y, 0.0, 1.0);
    float wet_coat_boost = 0.0;
    float damp_film = 0.0;
    if (rain_w > 0.01) {
        float up_mask = smoothstep(0.68, 0.95, geom_N.y);
        float porosity = (1.0 - metallic) * smoothstep(0.28, 0.85, roughness);
        float p_raw = value_fbm2(world_pos.xz * 0.14);
        float p_basin = clamp((p_raw - 0.5) * 1.45 + 0.5, 0.0, 1.0);
        float rain_pres = smoothstep(0.02, 0.22, rain_w) * (1.0 - snow_w);
        float rain_darken = clamp(rain_pres * (0.06 + 0.20 * up_mask * (0.35 + 0.65 * p_basin)), 0.0, 0.28);
        float wet_p = rain_darken * porosity;
        float alb_luma = dot(albedo, vec3(0.2126, 0.7152, 0.0722));
        vec3 wet_alb = max(mix(vec3(alb_luma), albedo, 1.14) * 0.74, vec3(0.0));
        albedo = mix(albedo, wet_alb, wet_p);

        float coat_pres = smoothstep(0.05, 0.28, rain_w) * (1.0 - snow_w);
        damp_film = coat_pres * up_mask * (0.28 + 0.72 * p_basin);
        roughness = mix(roughness, max(roughness * 0.72, 0.22), damp_film * porosity * 0.74);
        wet_coat_boost = damp_film * mix(0.22, 0.44, p_basin) * (1.0 - metallic * 0.32);
    }
    if (snow_w > 0.01) {
        float up_snow = smoothstep(0.55, 0.88, N.y) * snow_w;
        float s_noise = value_noise2(world_pos.xz * 0.35);
        float s_mask = clamp(up_snow * (0.55 + 0.65 * s_noise), 0.0, 0.92);
        albedo = mix(albedo, vec3(0.84, 0.88, 0.95), s_mask);
        roughness = mix(roughness, 0.72, s_mask);
        metallic *= (1.0 - s_mask);
    }

    float a_ggx = roughness * roughness;
    float a2 = max(a_ggx * a_ggx, 0.0002);
    float ndv = max(dot(N, V), 0.001);
    float glass_refl_mask = (1.0 - metallic) * (1.0 - smoothstep(0.10, 0.25, roughness));
    vec3 F0 = mix(vec3(mix(0.04, 0.062, glass_refl_mask)), albedo, metallic);

    // Precompute analytical split-sum BRDF & Turquin multi-scattering energy compensation once per pixel
    vec2 env_ab = env_brdf_approx(roughness, ndv);
    float Ess = max(env_ab.x + env_ab.y, 0.12);
    vec3 ms_energy = vec3(1.0) + F0 * ((1.0 / Ess) - 1.0);

    float skin_mask = (1.0 - metallic)
        * smoothstep(0.28, 0.42, roughness) * (1.0 - smoothstep(0.48, 0.56, roughness))
        * smoothstep(0.045, 0.16, albedo.r - albedo.g)
        * smoothstep(0.02, 0.10, albedo.g - albedo.b)
        * smoothstep(0.18, 0.38, albedo.r);
    float cloth_mask = (1.0 - metallic) * smoothstep(0.50, 0.84, roughness) * (1.0 - skin_mask);
    float matte_w = (1.0 - metallic) * smoothstep(0.68, 0.92, roughness) * (1.0 - skin_mask);
    float coat_mask = max((1.0 - smoothstep(0.05, 0.16, roughness)) * (1.0 - skin_mask) * 0.28, wet_coat_boost * (1.0 - skin_mask));

    float hor_l = dot(ubo.sky_horizon_cnt.rgb, vec3(0.2126, 0.7152, 0.0722));
    float zen_l = dot(ubo.sky_zenith_exp.rgb, vec3(0.2126, 0.7152, 0.0722));
    float sun_warmth = clamp((ubo.sun_col_amb.r - ubo.sun_col_amb.b) * 1.45, 0.0, 1.0);
    float dusk_fac = smoothstep(0.08, 0.58, sun_warmth) * (1.0 - smoothstep(1.10, 1.85, ubo.sun_dir_int.w));
    float night_fac = clamp(1.0 - smoothstep(0.025, 0.16, hor_l * 0.82 + zen_l * 1.40), 0.0, 1.0);

    vec3 ao_mb = multi_bounce_ao(ao, albedo);
    float sky_vis = mix(0.62, 1.0, clamp(N.y * 0.5 + 0.5, 0.0, 1.0));
    float ign = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));

    vec3 sun_L = safe_norm3(ubo.sun_dir_int.xyz, vec3(0.0, 1.0, 0.0));
    vec3 sun_rad = ubo.sun_col_amb.rgb * ubo.sun_dir_int.w;
    float sun_ndl = max(dot(N, sun_L), 0.0);
    float shadow = sample_csm_shadow(in_rel_pos, dist, sun_ndl, ign);
    float micro_occ = mix(0.58 + 0.42 * clamp(dot(N, sun_L) * 0.5 + 0.5, 0.0, 1.0), 1.0, smoothstep(0.06, 0.94, mr_sample.r));
    vec3 Lo = vec3(0.0);
    if (shadow > 0.001 && ubo.sun_dir_int.w > 0.001) {
        Lo += eval_brdf_aaa(N, V, sun_L, sun_rad, albedo, metallic, roughness, a2, F0, ms_energy, ndv, matte_w, skin_mask, cloth_mask, coat_mask) * (shadow * micro_occ);
    }

    // Shadowed multi-tone sky & warm floor bounce fill for rich warm-key vs cool-shadow separation
    if (shadow < 0.99) {
        vec3 bounce_L = normalize(vec3(-sun_L.x, 0.62, -sun_L.z));
        vec3 cool_tint = mix(ubo.sky_horizon_cnt.rgb, ubo.amb_col_fog_start.rgb, 0.72) * vec3(0.88, 0.96, 1.16);
        vec3 cool_fill = cool_tint * (0.42 * ao_mb * mix(0.78, 1.0, sky_vis));
        Lo += eval_brdf_aaa(N, V, bounce_L, cool_fill, albedo, metallic, roughness, a2, F0, ms_energy, ndv, matte_w, skin_mask, cloth_mask, 0.0) * (1.0 - shadow);

        // Soft warm floor bounce lifts ceilings, undersides, and vertical walls out of flat shadow
        float up_bounce = clamp(0.65 - N.y * 0.55, 0.15, 1.0);
        vec3 floor_fill = vec3(0.20, 0.16, 0.12) * (up_bounce * ao_mb * (1.0 - metallic));
        Lo += (albedo * INV_PI) * floor_fill * (1.0 - shadow);
    }

    // Fast Tiled Forward+ Dynamic Lighting with squared-distance, cone & backface early-outs
    uint total_lights = uint(clamp(ubo.sky_horizon_cnt.w, 0.0, 1024.0));
    uint tile_cols = uint(max(ubo.tile_params.x, 0.0));
    uint tile_rows = uint(max(ubo.tile_params.y, 0.0));
    if (total_lights > 0u && tile_cols > 0u && tile_rows > 0u) {
        uint tx = min(uint(max(gl_FragCoord.x, 0.0)) >> 5u, tile_cols - 1u);
        uint ty = min(uint(max(gl_FragCoord.y, 0.0)) >> 5u, tile_rows - 1u);
        uint tile_idx = ty * tile_cols + tx;
        uint tile_cnt = min(light_tiles[tile_idx].count, 63u);
        float light_coat = (dist < 24.0) ? coat_mask : 0.0;
        bool allow_wrap = (skin_mask > 0.01 || matte_w > 0.01);
        for (uint ti = 0u; ti < tile_cnt; ++ti) {
            uint li = light_tiles[tile_idx].indices[ti];
            if (li >= total_lights) continue;
            GpuPointLight3D lgt = lights[li];
            if (lgt.params.y < 0.5 || lgt.col_int.w <= 0.001) continue;

            vec3 to_light = lgt.pos_rad.xyz - in_rel_pos;
            float rad = max(lgt.pos_rad.w, 0.1);
            float r2 = rad * rad;
            float d2 = dot(to_light, to_light);
            if (d2 >= r2) continue;

            float inv_ld = inversesqrt(max(d2, 1e-8));
            vec3 L = to_light * inv_ld;

            float ndl_l = dot(N, L);
            if (ndl_l <= 0.0 && !allow_wrap) continue;
            if (ndl_l <= -0.24 && skin_mask < 0.01) continue;

            float att = 1.0;
            if (lgt.dir_spot.w < 1.2) {
                float cd = dot(-L, safe_norm3(lgt.dir_spot.xyz, vec3(0.0, -1.0, 0.0)));
                if (cd <= lgt.dir_spot.w) continue;
                float spot_t = clamp((cd - lgt.dir_spot.w) / max(lgt.params.x - lgt.dir_spot.w, 0.01), 0.0, 1.0);
                att = spot_t * spot_t * (3.0 - 2.0 * spot_t);
            }

            float dr2 = d2 / r2;
            float win = clamp(1.0 - dr2 * dr2, 0.0, 1.0);
            att *= (win * win) / (1.0 + d2 * 0.068);
            float eff_int = att * lgt.col_int.w;
            if (eff_int <= 0.0012) continue;

            if (lgt.params.w > 0.5 && ndl_l > 0.0) {
                int sslot = clamp(int(lgt.params.w + 0.5) - 1, 0, 3);
                att *= sample_spot_shadow(sslot, in_rel_pos, dist, ndl_l, ign);
                eff_int = att * lgt.col_int.w;
                if (eff_int <= 0.001) continue;
            }

            vec3 rad_col = lgt.col_int.rgb * eff_int;
            float lc = (eff_int > 0.04) ? light_coat : 0.0;
            Lo += eval_brdf_aaa(N, V, L, rad_col, albedo, metallic, roughness, a2, F0, ms_energy, ndv, matte_w, skin_mask, cloth_mask, lc);
        }
    }

    // Energy-conserving split-sum IBL (multi-scatter specular + multi-tone hemisphere diffuse bounce)
    vec3 spec_brdf = max(F0 * env_ab.x + env_ab.y, vec3(0.0)) * ms_energy;
    vec3 kD_env = clamp(vec3(1.0) - spec_brdf, vec3(0.0), vec3(1.0)) * (1.0 - metallic);
    vec3 irr = sample_procedural_ibl(N, sun_L, ubo.sun_col_amb.rgb * 0.34, 0.92);
    float amb_env_w = max(ubo.sun_col_amb.w, 0.34);

    // 3-band hemisphere ambient: warm floor bounce below, neutral-warm walls/characters, cool sky above
    vec3 hemi_tint = (N.y >= 0.0)
        ? mix(vec3(1.04, 1.00, 0.97), vec3(0.92, 0.98, 1.12), N.y)
        : mix(vec3(1.04, 1.00, 0.97), vec3(1.12, 0.96, 0.84), -N.y);
    vec3 hemi_floor = (N.y >= 0.0)
        ? mix(vec3(0.092, 0.098, 0.118), vec3(0.098, 0.114, 0.152), N.y)
        : mix(vec3(0.092, 0.098, 0.118), vec3(0.088, 0.076, 0.068), -N.y);
    vec3 amb_irr = max((irr * 0.92 + ubo.amb_col_fog_start.rgb * 1.12) * amb_env_w * hemi_tint, hemi_floor);
    vec3 amb = amb_irr * albedo * kD_env * ao_mb;

    float one_m_ndv = clamp(1.0 - ndv, 0.0, 1.0);
    float fres_rim2 = one_m_ndv * one_m_ndv;
    float aniso_sharp = clamp(damp_film * 0.85 + metallic * 0.50, 0.0, 1.0);
    float r_env = mix(roughness, max(roughness * 0.56, 0.03), fres_rim2 * aniso_sharp);
    vec3 R = reflect(-V, N);
    vec3 R_aniso = safe_norm3(mix(R, normalize(vec3(R.x, max(R.y * 0.72, 0.01), R.z)), aniso_sharp * smoothstep(0.6, 0.95, geom_N.y) * 0.36), R);
    float spec_ao_in = ao * mix(mix(0.64, 0.92, sky_vis), 1.0, shadow);
    float spec_ao = compute_specular_occlusion(ndv, spec_ao_in, r_env);

    float ibl_r = mix(r_env, min(r_env * 0.42, 0.06), glass_refl_mask);
    ibl_r = mix(ibl_r, max(r_env * 0.74, 0.025), metallic);
    vec3 env_refl = sample_procedural_ibl(R_aniso, sun_L, ubo.sun_col_amb.rgb * 0.58 * mix(0.28, 1.0, shadow), ibl_r);
    float glass_fresnel_boost = mix(1.0, 1.24, glass_refl_mask * fres_rim2 * one_m_ndv);
    float env_gain = mix(0.72 + 0.42 * clamp(ubo.sun_col_amb.w, 0.0, 1.2), 0.98 + 0.18 * clamp(ubo.sun_col_amb.w, 0.0, 1.2), max(metallic * 0.75, glass_refl_mask));
    env_gain *= mix(1.0, 1.26, night_fac * max(metallic * 0.68, glass_refl_mask));
    vec3 spec_ibl = env_refl * spec_brdf * (glass_fresnel_boost * env_gain * spec_ao);

    if (coat_mask > 0.01) {
        float coat_r = mix(0.105, 0.042, clamp(coat_mask, 0.0, 1.0));
        float f_coat = 0.04 + 0.96 * pow5(one_m_ndv);
        vec3 coat_ibl = sample_procedural_ibl(R_aniso, sun_L, ubo.sun_col_amb.rgb * 0.48 * mix(0.22, 1.0, shadow), coat_r);
        float coat_sao = compute_specular_occlusion(ndv, spec_ao_in, coat_r);
        spec_ibl += coat_ibl * (f_coat * coat_mask * 0.54 * env_gain * coat_sao);
    }

    // Sculptural Fresnel rim separation (keeps fighters, weapons & dark silhouettes crisp against backdrops)
    vec3 cool_rim = mix(ubo.amb_col_fog_start.rgb, ubo.sky_horizon_cnt.rgb, 0.36) * vec3(0.92, 1.00, 1.18);
    vec3 warm_rim_l = mix(ubo.sun_col_amb.rgb, vec3(1.0, 0.62, 0.32), 0.42);
    float rsa = clamp(dot(V, -sun_L + N * 0.35), 0.0, 1.0);
    vec3 rim_tint = mix(cool_rim, warm_rim_l, max(dusk_fac * (rsa * rsa) * 0.72, 0.18 * (1.0 - sky_vis)));
    float rim_sao = clamp(ao * 0.88 + 0.12, 0.0, 1.0);
    float rim_curve = fres_rim2 * one_m_ndv;
    vec3 rim_lift = max(rim_tint, vec3(0.18, 0.21, 0.26)) * rim_curve * (mix(0.055, 0.125, metallic) * rim_sao * mix(0.85, 1.15, 1.0 - abs(N.y)));

    vec3 emissive = need_emissive
        ? (obj.emissive_color.rgb * srgb_to_linear(em_tex_srgb) * obj.extra_params.z)
        : vec3(0.0);

    vec3 color = amb + spec_ibl + rim_lift + Lo + emissive;

    // Height-layered exponential atmospheric fog
    if (ubo.fog_col_density.w > 0.0001) {
        float fog_d = max(dist - ubo.amb_col_fog_start.w, 0.0);
        if (fog_d > 0.0) {
            float h_above = max(world_pos.y + 2.8, 0.0);
            float height_factor = exp(-h_above * 0.075);
            float mist_t = ubo.cam_world_time.w * 0.14;
            float mist_n = value_noise2(world_pos.xz * 0.055 + vec2(mist_t, -mist_t * 0.45));
            float low_mist = exp(-max(world_pos.y + 2.4, 0.0) * 0.36) * (0.55 + 0.45 * mist_n);
            float fog_eff = ubo.fog_col_density.w * (0.28 + 0.62 * height_factor + 0.25 * low_mist);
            float fog_amt = 1.0 - exp(-fog_d * fog_eff);
            vec3 horizon_dir = safe_norm3(vec3(in_rel_pos.x, max(in_rel_pos.y * 0.15, 0.02), in_rel_pos.z), vec3(0.0, 0.02, 1.0));
            vec3 fog_col = (ubo.skybox_params.x > 0.5)
                ? mix(ubo.fog_col_density.rgb, sample_procedural_ibl(horizon_dir, sun_L, ubo.sun_col_amb.rgb * 0.15, 0.75), 0.48)
                : ubo.fog_col_density.rgb;
            color = mix(color, fog_col, clamp(fog_amt, 0.0, 0.94));
        }
    }

    out_hdr = vec4(sanitize_hdr(color), clamp(albedo_srgb.a, 0.0, 1.0));
}
