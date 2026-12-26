#version 450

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
    mat4 unjit_view_proj;
    mat4 prev_unjit_view_proj;
    vec4 cam_delta_ibl;  // xyz=curr_cam-prev_cam, w=ibl_ready (>0.5 uses prefiltered HDRI cubemaps)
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
layout(set = 0, binding = 8) uniform samplerCube u_ibl_prefilter;
layout(set = 0, binding = 9) uniform samplerCube u_ibl_irradiance;
layout(set = 0, binding = 10) uniform sampler2D u_ibl_brdf_lut;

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
layout(location = 7) in vec4 in_curr_clip;
layout(location = 8) in vec4 in_prev_clip;

layout(location = 0) out vec4 out_hdr;
layout(location = 1) out vec4 out_gbuf_mat;
layout(location = 2) out vec2 out_vel;
layout(location = 3) out vec4 out_gbuf_albedo;

const float PI = 3.14159265359;

const vec2 POISSON_16[16] = vec2[16](
    vec2(-0.94201624, -0.39906216), vec2( 0.94558609, -0.76890725),
    vec2(-0.09418410, -0.92938870), vec2( 0.34495938,  0.29387760),
    vec2(-0.91588581,  0.45771432), vec2(-0.81544232, -0.87912464),
    vec2(-0.38277543,  0.27676845), vec2( 0.97484398,  0.75648379),
    vec2( 0.44323325, -0.97511554), vec2( 0.53742981, -0.47373420),
    vec2(-0.26496911, -0.41893023), vec2( 0.79197514,  0.19090188),
    vec2(-0.24188840,  0.99706507), vec2(-0.81409955,  0.91437590),
    vec2( 0.19984126,  0.78641367), vec2( 0.14383161, -0.14100790)
);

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

float value_fbm3(vec2 p) {
    return value_noise2(p) * 0.54 + value_noise2(p * 2.13 + vec2(7.3, -4.1)) * 0.30 + value_noise2(p * 4.61 + vec2(-3.9, 11.7)) * 0.16;
}

vec2 eval_micro_grain_normal_xz(vec2 wxz, float floor_dist) {
    float fade = 1.0 - smoothstep(3.0, 11.5, floor_dist);
    if (fade <= 0.005) return vec2(0.0);
    const float eps = 0.014;
    float h_c = value_noise2(wxz * 17.5) * 0.60 + value_noise2(wxz * 43.0 + vec2(5.1, -3.7)) * 0.40;
    float h_x = value_noise2((wxz + vec2(eps, 0.0)) * 17.5) * 0.60 + value_noise2((wxz + vec2(eps, 0.0)) * 43.0 + vec2(5.1, -3.7)) * 0.40;
    float h_z = value_noise2((wxz + vec2(0.0, eps)) * 17.5) * 0.60 + value_noise2((wxz + vec2(0.0, eps)) * 43.0 + vec2(5.1, -3.7)) * 0.40;
    return vec2(h_c - h_x, h_z - h_c) * (1.85 * fade);
}

vec2 oct_encode(vec3 n) {
    float inv_l1 = 1.0 / max(abs(n.x) + abs(n.y) + abs(n.z), 1e-6);
    vec2 p = n.xy * inv_l1;
    if (n.z < 0.0) {
        vec2 s = vec2(p.x >= 0.0 ? 1.0 : -1.0, p.y >= 0.0 ? 1.0 : -1.0);
        p = (1.0 - abs(p.yx)) * s;
    }
    return p;
}

vec2 compute_pixel_velocity() {
    if (in_curr_clip.w <= 1e-4 || in_prev_clip.w <= 1e-4) return vec2(0.0);
    vec2 curr_uv = (in_curr_clip.xy / in_curr_clip.w) * 0.5 + 0.5;
    vec2 prev_uv = (in_prev_clip.xy / in_prev_clip.w) * 0.5 + 0.5;
    vec2 v = prev_uv - curr_uv;
    if (any(isnan(v)) || any(isinf(v))) return vec2(0.0);
    return clamp(v, vec2(-2.0), vec2(2.0));
}

float dist_ggx(float ndh, float roughness) {
    float a = roughness * roughness;
    float a2 = a * a;
    float denom = ndh * ndh * (a2 - 1.0) + 1.0;
    return a2 / max(PI * denom * denom, 1e-5);
}

// Exact Height-Correlated Smith GGX Visibility V = G2 / (4 * NdotV * NdotL) (Heitz 2014 / Filament)
float v_smith_ggx_correlated(float ndv, float ndl, float roughness) {
    float a = roughness * roughness;
    float a2 = a * a;
    float gv = ndl * sqrt(ndv * ndv * (1.0 - a2) + a2);
    float gl = ndv * sqrt(ndl * ndl * (1.0 - a2) + a2);
    return 0.5 / max(gv + gl, 1e-5);
}

float fast_pow3(float x) { return x * x * x; }
float fast_pow4(float x) { float x2 = x * x; return x2 * x2; }
float fast_pow5(float x) { float x2 = x * x; return x2 * x2 * x; }

// Roughness- and angle-aware specular occlusion (Lagarde / Frostbite)
float compute_specular_occlusion(float ndv, float ao, float roughness) {
    return clamp(pow(max(ndv + ao, 1e-4), exp2(-16.0 * roughness - 1.0)) - 1.0 + ao, 0.0, 1.0);
}

// Horizon specular occlusion suppresses sky glints when normal-mapped crevices reflect below macro plane
float compute_horizon_occlusion(vec3 R, vec3 geom_N, float roughness) {
    float horizon = min(1.0 + dot(R, geom_N) * (1.0 + (1.0 - roughness) * 0.35), 1.0);
    float h = max(horizon, 0.0);
    return h * h;
}

// Multi-bounce albedo-tinted ambient occlusion fit (Jimenez 2016)
vec3 multi_bounce_ao(float ao, vec3 albedo) {
    vec3 a =  2.0404 * albedo - 0.3324;
    vec3 b = -4.7951 * albedo + 0.6417;
    vec3 c =  2.7552 * albedo + 0.6903;
    return clamp(max(vec3(ao), ((ao * a + b) * ao + c) * ao), vec3(0.0), vec3(1.0));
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

// Height estimate from MR cavity (R=AO) and polished crown roughness (G)
float eval_relief_height(vec4 mr_s) {
    return clamp(mr_s.r * 0.72 + (1.0 - mr_s.g) * 0.28, 0.0, 1.0);
}

// Steep Parallax + 1 linear-midpoint refinement step using MR cavity-roughness signal
vec2 steep_parallax_grad(vec2 uv, vec2 ray_step_uv, float depth_scale, vec2 ddx, vec2 ddy) {
    if (depth_scale <= 0.0012) return uv;
    const int kSteps = 4;
    float layer_depth = 1.0 / float(kSteps);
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
    vec2 uvy, vec2 wxz, vec2 ddx, vec2 ddy, vec2 ray_y, float p_depth, float floor_dist, bool has_emissive,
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
    if (floor_dist > 44.0) {
        vec2 g_ddx_f = ddx * 2.65;
        vec2 g_ddy_f = ddy * 2.65;
        out_alb = textureGrad(u_albedo_tex, uvy, g_ddx_f, g_ddy_f);
        out_mr  = textureGrad(u_mr_tex, uvy, g_ddx_f, g_ddy_f);
        out_nxy_z = textureGrad(u_normal_tex, uvy, g_ddx_f, g_ddy_f).xyz * 2.0 - 1.0;
        out_nxy_z.xy *= 0.45;
        out_em  = has_emissive ? textureGrad(u_emissive_tex, uvy, g_ddx_f, g_ddy_f).rgb : vec3(0.0);
        return;
    }
    float mip_scale = 1.0 + far_blend * 1.65;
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
    vec3 em0  = has_emissive ? textureGrad(u_emissive_tex, uv0, g_ddx, g_ddy).rgb : vec3(0.0);
    n0.xy *= s0;

    vec4 alb1 = vec4(0.0); vec4 mr1 = vec4(0.0); vec3 n1 = vec3(0.0, 0.0, 1.0); vec3 em1 = vec3(0.0);
    if (w1 > 0.07) {
        alb1 = textureGrad(u_albedo_tex, uv1, g_ddx, g_ddy);
        mr1  = textureGrad(u_mr_tex, uv1, g_ddx, g_ddy);
        n1   = textureGrad(u_normal_tex, uv1, g_ddx, g_ddy).xyz * 2.0 - 1.0;
        em1  = has_emissive ? textureGrad(u_emissive_tex, uv1, g_ddx, g_ddy).rgb : vec3(0.0);
        n1.xy *= s1;
    }

    vec4 alb2 = vec4(0.0); vec4 mr2 = vec4(0.0); vec3 n2 = vec3(0.0, 0.0, 1.0); vec3 em2 = vec3(0.0);
    if (w2 > 0.07) {
        alb2 = textureGrad(u_albedo_tex, uv2, g_ddx, g_ddy);
        mr2  = textureGrad(u_mr_tex, uv2, g_ddx, g_ddy);
        n2   = textureGrad(u_normal_tex, uv2, g_ddx, g_ddy).xyz * 2.0 - 1.0;
        em2  = has_emissive ? textureGrad(u_emissive_tex, uv2, g_ddx, g_ddy).rgb : vec3(0.0);
        n2.xy *= s2;
    }

    float hb0 = w0 * w0 * (0.45 + 0.75 * mr0.r);
    float hb1 = (w1 > 0.07) ? (w1 * w1 * (0.45 + 0.75 * mr1.r)) : 0.0;
    float hb2 = (w2 > 0.07) ? (w2 * w2 * (0.45 + 0.75 * mr2.r)) : 0.0;
    float b0 = mix(hb0, w0, far_blend * 0.45);
    float b1 = mix(hb1, w1, far_blend * 0.45);
    float b2 = mix(hb2, w2, far_blend * 0.45);
    float bsum = max(b0 + b1 + b2, 1e-4);
    b0 /= bsum; b1 /= bsum; b2 /= bsum;

    float t0 = mix(0.92, 1.08, hash21(v0 + vec2(31.7, 5.2)));
    float t1 = mix(0.92, 1.08, hash21(v1 + vec2(31.7, 5.2)));
    float t2 = mix(0.92, 1.08, hash21(v2 + vec2(31.7, 5.2)));

    out_alb = vec4((alb0.rgb * t0 * b0 + alb1.rgb * t1 * b1 + alb2.rgb * t2 * b2), alb0.a * b0 + alb1.a * b1 + alb2.a * b2);
    out_mr  = mr0 * b0 + mr1 * b1 + mr2 * b2;
    out_nxy_z = n0 * b0 + n1 * b1 + n2 * b2;
    out_nxy_z.xy *= (1.0 - far_blend * 0.55);
    if (floor_dist < 8.5) {
        out_nxy_z.xy += eval_micro_grain_normal_xz(wxz, floor_dist) * clamp(out_mr.r, 0.35, 1.0);
        out_nxy_z = safe_norm3(out_nxy_z, vec3(0.0, 0.0, 1.0));
    }
    out_em  = em0 * b0 + em1 * b1 + em2 * b2;
}

void sample_wall_stochastic(
    vec2 uvw, vec2 wall_coord, vec2 ddx, vec2 ddy, vec2 ray_w, float p_depth, bool has_emissive,
    out vec4 out_alb, out vec4 out_mr, out vec3 out_nxy_z, out vec3 out_em
) {
    vec2 p = wall_coord * 0.24;
    float id0 = floor(p.x + floor(p.y) * 0.5);
    float f = fract(p.x + floor(p.y) * 0.5);
    float w1 = smoothstep(0.32, 0.68, f);
    float w0 = 1.0 - w1;

    float h0 = hash21(vec2(id0, floor(p.y)));
    float h1 = hash21(vec2(id0 + 1.0, floor(p.y)));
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
    vec3 em0  = has_emissive ? textureGrad(u_emissive_tex, uv0, ddx, ddy).rgb : vec3(0.0);
    n0.x *= flip0;

    if (w1 <= 0.07) {
        out_alb = alb0; out_mr = mr0; out_nxy_z = n0; out_em = em0;
        return;
    }

    vec4 alb1 = textureGrad(u_albedo_tex, uv1, ddx, ddy);
    vec4 mr1  = textureGrad(u_mr_tex, uv1, ddx, ddy);
    vec3 n1   = textureGrad(u_normal_tex, uv1, ddx, ddy).xyz * 2.0 - 1.0;
    vec3 em1  = has_emissive ? textureGrad(u_emissive_tex, uv1, ddx, ddy).rgb : vec3(0.0);
    n1.x *= flip1;

    float b0 = w0 * (0.45 + 0.75 * mr0.r);
    float b1 = w1 * (0.45 + 0.75 * mr1.r);
    float bsum = max(b0 + b1, 1e-4);
    b0 /= bsum; b1 /= bsum;

    out_alb = alb0 * b0 + alb1 * b1;
    out_mr  = mr0 * b0 + mr1 * b1;
    out_nxy_z = n0 * b0 + n1 * b1;
    out_em  = em0 * b0 + em1 * b1;
}

vec3 eval_brdf_aaa(vec3 N, vec3 V, vec3 L, vec3 radiance, vec3 albedo,
                   float metallic, float roughness, vec3 F0,
                   float skin_mask, float cloth_mask, float foliage_mask, float coat_mask,
                   float ems_gain, float view_scatter_base) {
    vec3 H = safe_norm3(V + L, N);
    float ndv = max(dot(N, V), 0.001);
    float ndl_raw = dot(N, L);
    float ndl = max(ndl_raw, 0.0);
    float ndh = max(dot(N, H), 0.0);
    float hdv = max(dot(H, V), 0.0);
    float omhv = clamp(1.0 - hdv, 0.0, 1.0);
    float omhv5 = fast_pow5(omhv);

    // Exact height-correlated Smith GGX specular + Turquin/Kulla-Conty multi-scattering compensation
    float D = dist_ggx(ndh, roughness);
    float Vis = v_smith_ggx_correlated(ndv, max(ndl, 0.001), roughness);
    vec3 F = F0 + (1.0 - F0) * omhv5;
    vec3 spec_base = (D * Vis) * F * (vec3(1.0) + F0 * ems_gain);

    // Energy-conserving secondary clearcoat lobe (attenuates underlying layer by 1 - F_coat * coat_mask)
    float coat_atten = 1.0;
    vec3 spec_coat = vec3(0.0);
    if (coat_mask > 0.01 && ndl > 0.0) {
        float coat_r = mix(0.09, 0.035, clamp((coat_mask - 0.3) * 1.5, 0.0, 1.0));
        float Dc = dist_ggx(ndh, coat_r);
        float Vc = v_smith_ggx_correlated(ndv, ndl, coat_r);
        float Fc = 0.04 + 0.96 * omhv5;
        spec_coat = vec3(Dc * Vc * Fc * coat_mask * 0.72);
        coat_atten = 1.0 - clamp(Fc * coat_mask * 0.72, 0.0, 0.75);
    }

    vec3 f_ms_scale = clamp(F * (vec3(1.0) + F0 * ems_gain), vec3(0.0), vec3(1.0));
    vec3 kD = (vec3(1.0) - f_ms_scale) * (1.0 - metallic);
    float ldh = max(dot(L, H), 0.0);
    float fd90_m1 = -0.5 + 2.0 * roughness * ldh * ldh;
    float light_scatter = 1.0 + fd90_m1 * fast_pow5(clamp(1.0 - ndl, 0.0, 1.0));
    float view_scatter  = 1.0 + fd90_m1 * view_scatter_base;
    float diff_lobe = ndl * mix(1.0, light_scatter * view_scatter, 0.65 * (1.0 - metallic));
    vec3 diff = (kD * albedo / PI) * diff_lobe;

    // Warm dual-lobe subsurface scattering wrap for skin
    if (skin_mask > 0.01) {
        float wrap = clamp((ndl_raw + 0.48) / 1.48, 0.0, 1.0);
        float sss_band = clamp(wrap - ndl, 0.0, 1.0);
        vec3 sss_tint = vec3(1.0, 0.36, 0.20) * albedo;
        float back_scatter = fast_pow3(clamp(dot(V, -L + N * 0.35), 0.0, 1.0)) * 0.32;
        diff += (sss_tint * (sss_band * 0.72 + back_scatter) / PI) * skin_mask;
    }

    // Two-sided translucent subsurface wrap for canal reeds & quay foliage
    if (foliage_mask > 0.01) {
        float back_ndl = max(-ndl_raw, 0.0);
        float trans = fast_pow3(clamp(dot(V, -L + N * 0.28), 0.0, 1.0)) * 0.58 + back_ndl * 0.32;
        vec3 leaf_sss = albedo * vec3(1.18, 1.28, 0.68);
        diff += (leaf_sss * trans / PI) * foliage_mask;
    }

    // Albedo-grounded grazing micro-sheen for matte fabric and leather gear
    if (cloth_mask > 0.01 && ndl > 0.0) {
        float sheen = pow(max(clamp(1.0 - ndh, 0.0, 1.0), 1e-5), 3.5);
        vec3 sheen_tint = mix(albedo, albedo * 1.35 + vec3(0.04), 0.38);
        diff += sheen_tint * sheen * cloth_mask * 0.16 * ndl;
    }

    return ((diff + spec_base * ndl) * coat_atten + spec_coat * ndl) * radiance;
}

// Contact-hardening PCSS-lite cascade shadow PCF:
// Estimates receiver-to-blocker distance on cascades 0..1 to tighten contact umbras
// and softly widen distant penumbras, plus normal-offset bias to eliminate acne & peter-panning.
float eval_cascade_pcss(int c, vec3 rel_pos, vec3 geom_N, vec3 N, vec3 sun_dir, mat2 rot, vec2 csm_inv_sz) {
    float ndl_g = max(dot(geom_N, sun_dir), 0.0);
    // Normal-offset bias prevents self-shadowing acne while keeping shadow bases pinned to contact points
    float n_off = (0.012 + float(c) * 0.018) * (1.0 - ndl_g * 0.80);
    vec4 sc = ubo.cascade_vp[c] * vec4(rel_pos + geom_N * n_off, 1.0);
    vec3 proj = sc.xyz / max(sc.w, 1e-5);
    vec2 uv = proj.xy * 0.5 + 0.5;
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0 || proj.z < 0.0 || proj.z > 1.0) {
        return 1.0;
    }

    float base_bias = max(ubo.weather_params.z, 0.00075);
    float bias = max(base_bias * (1.0 - max(dot(N, sun_dir), 0.0)), base_bias * 0.25) * (1.0 + float(c) * 0.45);
    float depth_cmp = proj.z - bias;
    float layer = float(c);

    // Blocker search on near & mid cascades (c <= 1) scales filter radius smoothly by contact gap
    float filter_rad_px = 1.65 + float(c) * 0.65;
    if (c <= 1) {
        float search_r = (c == 0) ? 5.2 : 3.6;
        float blocker_sum = 0.0;
        float blocker_cnt = 0.0;
        for (int b = 0; b < 6; ++b) {
            vec2 boff = (rot * POISSON_16[b * 2]) * (search_r * csm_inv_sz);
            float bd = textureLod(u_shadow_cascades, vec3(uv + boff, layer), 0.0).r;
            if (bd < depth_cmp) {
                blocker_sum += bd;
                blocker_cnt += 1.0;
            }
        }
        if (blocker_cnt < 0.5) {
            return 1.0; // Fast early-out: unoccluded sunlit pixel
        }
        float avg_blocker = blocker_sum / blocker_cnt;
        float gap = clamp((depth_cmp - avg_blocker) * 42.0, 0.0, 1.0);
        // Tight crisp umbra (1.15 px) right at object contact, softening smoothly up to 4.4 px further away
        filter_rad_px = mix(1.15, (c == 0) ? 4.40 : 3.55, gap);
    }

    vec2 texel = filter_rad_px * csm_inv_sz;
    int taps = (c == 0) ? 10 : ((c == 1) ? 8 : 4);
    float lit = 0.0;
    for (int i = 0; i < taps; ++i) {
        vec2 off = (rot * POISSON_16[i]) * texel;
        float d = textureLod(u_shadow_cascades, vec3(uv + off, layer), 0.0).r;
        lit += (depth_cmp <= d) ? 1.0 : 0.0;
    }
    return lit / float(taps);
}

float sample_csm_shadow(vec3 rel_pos, float dist, vec3 geom_N, vec3 N, vec3 sun_dir, vec2 csm_inv_sz) {
    if (ubo.flags.x < 0.5) return 1.0;
    if (dist > ubo.cascade_splits.w) return 1.0;

    int c = 3;
    float split_end = ubo.cascade_splits.w;
    if (dist < ubo.cascade_splits.x) { c = 0; split_end = ubo.cascade_splits.x; }
    else if (dist < ubo.cascade_splits.y) { c = 1; split_end = ubo.cascade_splits.y; }
    else if (dist < ubo.cascade_splits.z) { c = 2; split_end = ubo.cascade_splits.z; }

    float ign = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));
    float ang = ign * 6.2831853;
    float ca = cos(ang);
    float sa = sin(ang);
    mat2 rot = mat2(ca, -sa, sa, ca);

    float s0 = eval_cascade_pcss(c, rel_pos, geom_N, N, sun_dir, rot, csm_inv_sz);

    if (c < 3) {
        float blend_zone = split_end * 0.12;
        float t = smoothstep(split_end - blend_zone, split_end, dist);
        if (t > 0.01) {
            float s1 = eval_cascade_pcss(c + 1, rel_pos, geom_N, N, sun_dir, rot, csm_inv_sz);
            return mix(s0, s1, t);
        }
    } else {
        float fade = smoothstep(ubo.cascade_splits.w * 0.88, ubo.cascade_splits.w, dist);
        return mix(s0, 1.0, fade);
    }
    return s0;
}

float sample_spot_shadow(int slot, vec3 rel_pos, vec3 N, vec3 L, float cam_dist, vec2 spot_inv_sz) {
    vec4 sc = ubo.spot_vp[slot] * vec4(rel_pos, 1.0);
    if (sc.w <= 1e-4) return 1.0;
    vec3 proj = sc.xyz / sc.w;
    vec2 uv = proj.xy * 0.5 + 0.5;
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0 || proj.z < 0.0 || proj.z > 1.0) {
        return 1.0;
    }
    float bias = max(0.0016 * (1.0 - max(dot(N, L), 0.0)), 0.0005);
    float depth_cmp = proj.z - bias;
    vec2 texel = 1.55 * spot_inv_sz;
    float ign = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));
    float ang = ign * 6.2831853;
    mat2 rot = mat2(cos(ang), -sin(ang), sin(ang), cos(ang));
    int taps = (cam_dist > 20.0) ? 4 : 8;
    float lit = 0.0;
    for (int i = 0; i < taps; ++i) {
        vec2 off = (rot * POISSON_16[i]) * texel;
        float d = textureLod(u_spot_shadows, vec3(uv + off, float(slot)), 0.0).r;
        lit += (depth_cmp <= d) ? 1.0 : 0.0;
    }
    return lit / float(taps);
}

// Analytical Height-Integrated Atmospheric Depth (Rayleigh/Mie extinction + HDRI horizon in-scattering)
vec3 apply_aerial_perspective(vec3 color, vec3 rel_pos, vec3 world_pos, float dist, vec3 sun_L, float dusk_fac, float night_fac, float rain_w, bool has_ibl) {
    float fog_d = max(dist - ubo.amb_col_fog_start.w, 0.0);
    if (fog_d <= 0.0 || ubo.fog_col_density.w <= 1e-6) return color;

    vec3 rd = rel_pos / max(dist, 1e-4);
    float falloff = 0.072;
    float cam_h = max(ubo.cam_world_time.y + 2.8, 0.0);
    float ray_dy = rd.y * fog_d * falloff;
    float height_int = (abs(ray_dy) > 1e-3)
        ? (exp(-cam_h * falloff) * (1.0 - exp(-ray_dy)) / ray_dy)
        : exp(-cam_h * falloff);
    height_int = clamp(height_int, 0.08, 1.45);

    float mist_t = ubo.cam_world_time.w * 0.14;
    float mist_n = value_noise2(world_pos.xz * 0.048 + vec2(mist_t, -mist_t * 0.45));
    float low_mist = exp(-max(world_pos.y + 2.4, 0.0) * 0.36) * (0.50 + 0.50 * mist_n);
    float optical_d = fog_d * ubo.fog_col_density.w * (0.24 + 0.62 * height_int + 0.26 * low_mist);

    // Wavelength-selective Rayleigh transmittance shifts distant shadows slightly cooler/deeper
    vec3 beta_ext = mix(vec3(0.94, 0.99, 1.07), vec3(1.0), rain_w * 0.55 + night_fac * 0.45);
    vec3 transmittance = exp(-optical_d * beta_ext);
    transmittance = clamp(transmittance, vec3(0.12), vec3(1.0));

    vec3 horizon_dir = safe_norm3(vec3(rel_pos.x, max(rel_pos.y * 0.14, 0.025), rel_pos.z), vec3(0.0, 0.025, 1.0));
    vec3 rayleigh_fog = ubo.fog_col_density.rgb * mix(vec3(0.92, 0.97, 1.08), vec3(1.0), night_fac * 0.40);
    float cos_sun = max(dot(rd, sun_L), 0.0);
    float mie_f = fast_pow4(cos_sun) * 0.65 + pow(max(cos_sun, 1e-5), 16.0) * 0.45;
    vec3 mie_tint = mix(ubo.sun_col_amb.rgb, vec3(1.0, 0.58, 0.26), dusk_fac * 0.62);
    vec3 scat_fog = rayleigh_fog + mie_tint * (mie_f * mix(0.07, 0.22, dusk_fac) * (1.0 - rain_w * 0.45) * (1.0 - night_fac * 0.80));

    vec3 inscatter = has_ibl
        ? mix(scat_fog, textureLod(u_ibl_prefilter, horizon_dir, 4.0).rgb, 0.48)
        : scat_fog;
    return color * transmittance + inscatter * (vec3(1.0) - transmittance);
}

void main() {
    GpuObject3D obj = objects[in_inst_id];
    vec3 world_pos = ubo.cam_world_time.xyz + in_rel_pos;
    vec3 geom_N = safe_norm3(in_normal, vec3(0.0, 1.0, 0.0));
    if (!gl_FrontFacing) geom_N = -geom_N;
    float dist = length(in_rel_pos);
    float inv_dist = (dist > 1e-5) ? (1.0 / dist) : 0.0;
    vec3 V = (dist > 1e-5) ? (-in_rel_pos * inv_dist) : vec3(0.0, 0.0, 1.0);

    bool is_dielectric = (obj.pbr_params.x < 0.25);
    bool is_mineral = is_dielectric && (obj.pbr_params.y > 0.55);
    bool has_emissive = (obj.extra_params.z > 0.0005);
    uint render_bits = uint(max(ubo.cam_delta_ibl.w, 0.0) + 0.5);
    bool has_ibl = (render_bits & 1u) != 0u;
    bool rt_active = (render_bits & 2u) != 0u;
    bool taa_sharp_mip = (render_bits & 4u) != 0u;
    bool rt_shadows = (render_bits & 8u) != 0u;
    bool rt_reflections = (render_bits & 16u) != 0u;
    bool rt_gi = (render_bits & 32u) != 0u;
    if (rt_active && !rt_shadows && !rt_reflections && !rt_gi) {
        rt_shadows = true;
        rt_reflections = true;
        rt_gi = true;
    }

    vec4 tex_col;
    vec4 mr_sample;
    vec3 n_sample = vec3(0.0, 0.0, 1.0);
    vec3 em_tex_srgb = vec3(0.0);
    vec3 tri_n_world = geom_N;
    vec3 cached_T = vec3(1.0, 0.0, 0.0);
    vec3 cached_B = vec3(0.0, 0.0, 1.0);
    bool has_cached_tb = false;
    bool used_triplanar = (in_uv_mode == 3u);

    // Hoist screen-space derivatives above branches & discard for uniform control flow
    // Apply -0.35 mip-LOD bias (scale gradients by 0.78) when Verglas TAA is active for crisp textures
    float grad_bias = taa_sharp_mip ? 0.78 : 1.0;
    vec3 rel_dx = dFdx(in_rel_pos) * grad_bias;
    vec3 rel_dy = dFdy(in_rel_pos) * grad_bias;
    vec2 uv_dx = dFdx(in_uv) * grad_bias;
    vec2 uv_dy = dFdy(in_uv) * grad_bias;
    vec3 dndu = dFdx(in_normal);
    vec3 dndv = dFdy(in_normal);

    if (used_triplanar) {
        vec3 tw = abs(geom_N);
        tw = tw * tw;
        tw = tw * tw;
        tw *= step(vec3(0.045), tw);
        float tw_sum = tw.x + tw.y + tw.z;
        tw = (tw_sum > 1e-4) ? (tw / tw_sum) : vec3(0.0, 1.0, 0.0);
        vec2 uv_scale = obj.pbr_params.zw;
        vec2 uvx = vec2(world_pos.z, -world_pos.y) * uv_scale;
        vec2 uvy = vec2(world_pos.x, -world_pos.z) * uv_scale;
        vec2 uvz = vec2(world_pos.x, -world_pos.y) * uv_scale;

        vec2 ddx_x = vec2(rel_dx.z, -rel_dx.y) * uv_scale;
        vec2 ddy_x = vec2(rel_dy.z, -rel_dy.y) * uv_scale;
        vec2 ddx_y = vec2(rel_dx.x, -rel_dx.z) * uv_scale;
        vec2 ddy_y = vec2(rel_dy.x, -rel_dy.z) * uv_scale;
        vec2 ddx_z = vec2(rel_dx.x, -rel_dx.y) * uv_scale;
        vec2 ddy_z = vec2(rel_dy.x, -rel_dy.y) * uv_scale;

        float pom_fade = (1.0 - smoothstep(7.5, 14.5, dist)) * smoothstep(0.18, 0.54, abs(dot(V, geom_N)));
        float p_depth_base = (is_mineral ? 0.016 : 0.006) * pom_fade;

        vec4 cx = vec4(0.0), cy = vec4(0.0), cz = vec4(0.0);
        vec4 mx = vec4(0.0), my = vec4(0.0), mz = vec4(0.0);
        vec3 nx = vec3(0.0, 0.0, 1.0), ny = vec3(0.0, 0.0, 1.0), nz = vec3(0.0, 0.0, 1.0);
        vec3 ex = vec3(0.0), ey = vec3(0.0), ez = vec3(0.0);

        if (tw.x > 0.045) {
            float pdx = p_depth_base * clamp((tw.x - 0.62) / 0.30, 0.0, 1.0);
            vec2 ray_x = vec2(V.z, -V.y) / max(abs(V.x), 0.35) * uv_scale;
            if (is_mineral) {
                sample_wall_stochastic(uvx, vec2(world_pos.z, world_pos.y), ddx_x, ddy_x, ray_x, pdx, has_emissive, cx, mx, nx, ex);
            } else {
                vec2 px_uv = steep_parallax_grad(uvx, ray_x, pdx, ddx_x, ddy_x);
                cx = textureGrad(u_albedo_tex, px_uv, ddx_x, ddy_x);
                mx = textureGrad(u_mr_tex, px_uv, ddx_x, ddy_x);
                nx = textureGrad(u_normal_tex, px_uv, ddx_x, ddy_x).xyz * 2.0 - 1.0;
                ex = has_emissive ? textureGrad(u_emissive_tex, px_uv, ddx_x, ddy_x).rgb : vec3(0.0);
            }
        }
        if (tw.y > 0.045) {
            float pdy = p_depth_base * clamp((tw.y - 0.62) / 0.30, 0.0, 1.0);
            vec2 ray_y = vec2(V.x, -V.z) / max(abs(V.y), 0.35) * uv_scale;
            if (is_mineral && geom_N.y > 0.65) {
                sample_mineral_floor_stochastic(uvy, world_pos.xz, ddx_y, ddy_y, ray_y, pdy, dist, has_emissive, cy, my, ny, ey);
            } else {
                vec2 py_uv = steep_parallax_grad(uvy, ray_y, pdy, ddx_y, ddy_y);
                cy = textureGrad(u_albedo_tex, py_uv, ddx_y, ddy_y);
                my = textureGrad(u_mr_tex, py_uv, ddx_y, ddy_y);
                ny = textureGrad(u_normal_tex, py_uv, ddx_y, ddy_y).xyz * 2.0 - 1.0;
                ey = has_emissive ? textureGrad(u_emissive_tex, py_uv, ddx_y, ddy_y).rgb : vec3(0.0);
            }
        }
        if (tw.z > 0.045) {
            float pdz = p_depth_base * clamp((tw.z - 0.62) / 0.30, 0.0, 1.0);
            vec2 ray_z = vec2(V.x, -V.y) / max(abs(V.z), 0.35) * uv_scale;
            if (is_mineral) {
                sample_wall_stochastic(uvz, vec2(world_pos.x, world_pos.y), ddx_z, ddy_z, ray_z, pdz, has_emissive, cz, mz, nz, ez);
            } else {
                vec2 pz_uv = steep_parallax_grad(uvz, ray_z, pdz, ddx_z, ddy_z);
                cz = textureGrad(u_albedo_tex, pz_uv, ddx_z, ddy_z);
                mz = textureGrad(u_mr_tex, pz_uv, ddx_z, ddy_z);
                nz = textureGrad(u_normal_tex, pz_uv, ddx_z, ddy_z).xyz * 2.0 - 1.0;
                ez = has_emissive ? textureGrad(u_emissive_tex, pz_uv, ddx_z, ddy_z).rgb : vec3(0.0);
            }
        }

        tex_col = cx * tw.x + cy * tw.y + cz * tw.z;
        mr_sample = mx * tw.x + my * tw.y + mz * tw.z;
        em_tex_srgb = ex * tw.x + ey * tw.y + ez * tw.z;

        vec3 world_xy_pert = vec3(0.0, nx.y, nx.x) * tw.x + vec3(ny.x, 0.0, ny.y) * tw.y + vec3(nz.x, nz.y, 0.0) * tw.z;
        world_xy_pert -= geom_N * dot(geom_N, world_xy_pert);
        float nz_blend = max(nx.z * tw.x + ny.z * tw.y + nz.z * tw.z, 0.05);
        tri_n_world = safe_norm3(geom_N * nz_blend + world_xy_pert, geom_N);
        n_sample = nx * tw.x + ny * tw.y + nz * tw.z;
    } else {
        vec2 p_uv = in_uv;
        vec2 ddx = uv_dx;
        vec2 ddy = uv_dy;
        if (dist < 14.0 && is_dielectric && abs(obj.pbr_params.z) < 4.0 && abs(obj.pbr_params.w) < 4.0 &&
            dot(in_tangent, in_tangent) > 1e-6 && dot(in_bitangent, in_bitangent) > 1e-6) {
            vec3 T_v = safe_norm3(in_tangent, vec3(1.0, 0.0, 0.0));
            vec3 B_v = safe_norm3(in_bitangent, vec3(0.0, 0.0, 1.0));
            cached_T = T_v;
            cached_B = B_v;
            has_cached_tb = true;
            float v_flip = (in_uv_mode == 1u || in_uv_mode == 2u) ? -1.0 : 1.0;
            vec2 uv_s = vec2((obj.pbr_params.z < 0.0) ? -1.0 : 1.0, ((obj.pbr_params.w < 0.0) ? -1.0 : 1.0) * v_flip);
            vec3 V_ts = vec3(dot(V, T_v) * uv_s.x, dot(V, B_v) * uv_s.y, dot(V, geom_N));
            float p_fade = (1.0 - smoothstep(7.0, 14.0, dist)) * smoothstep(0.18, 0.55, abs(V_ts.z));
            vec2 ray_uv = V_ts.xy / max(abs(V_ts.z), 0.35);
            p_uv = steep_parallax_grad(in_uv, ray_uv, 0.014 * p_fade, ddx, ddy);
        }
        tex_col = textureGrad(u_albedo_tex, p_uv, ddx, ddy);
        mr_sample = textureGrad(u_mr_tex, p_uv, ddx, ddy);
        n_sample = textureGrad(u_normal_tex, p_uv, ddx, ddy).xyz * 2.0 - 1.0;
        em_tex_srgb = has_emissive ? textureGrad(u_emissive_tex, p_uv, ddx, ddy).rgb : vec3(0.0);

        if (in_uv_mode == 2u && obj.pbr_params.x < 0.1 && obj.pbr_params.y > 0.5) {
            float stoch_dist = smoothstep(5.5, 22.0, dist);
            if (stoch_dist > 0.01) {
                bool is_horiz = (abs(geom_N.y) > 0.75);
                vec2 coord_st = is_horiz ? world_pos.xz : vec2(world_pos.x + world_pos.z, world_pos.y);
                float n_macro_st = value_fbm3(coord_st * 0.085 + vec2(3.7, -5.2));
                float w_st = smoothstep(0.28, 0.72, n_macro_st) * stoch_dist;
                if (w_st > 0.02) {
                    vec2 uv_flip = is_horiz ? vec2(-1.0, -1.0) : vec2(-1.0, 1.0);
                    vec2 uv_off = is_horiz ? vec2(0.37, 0.61) : vec2(0.53, 0.0);
                    vec2 p_uv2 = uv_flip * p_uv + uv_off;
                    vec2 ddx2 = uv_flip * ddx;
                    vec2 ddy2 = uv_flip * ddy;
                    vec4 alb2 = textureGrad(u_albedo_tex, p_uv2, ddx2, ddy2);
                    vec4 mr2 = textureGrad(u_mr_tex, p_uv2, ddx2, ddy2);
                    vec3 n2 = textureGrad(u_normal_tex, p_uv2, ddx2, ddy2).xyz * 2.0 - 1.0;
                    n2.xy *= uv_flip;
                    vec3 em2 = has_emissive ? textureGrad(u_emissive_tex, p_uv2, ddx2, ddy2).rgb : vec3(0.0);
                    float hb0 = (1.0 - w_st) * (1.0 - w_st) * (0.45 + 0.75 * mr_sample.r);
                    float hb1 = w_st * w_st * (0.45 + 0.75 * mr2.r);
                    float b1 = hb1 / max(hb0 + hb1, 1e-4);
                    float tone_drift = mix(0.95, 1.05, value_noise2(coord_st * 0.048 + vec2(-9.1, 4.3)));
                    tex_col = mix(tex_col, alb2 * vec4(vec3(tone_drift), 1.0), b1);
                    mr_sample = mix(mr_sample, mr2, b1);
                    n_sample = mix(n_sample, n2, b1);
                    em_tex_srgb = mix(em_tex_srgb, em2, b1);
                }
            }
        }
    }

    vec4 albedo_srgb = tex_col * obj.base_color;
    uint packed_mode = uint(max(obj.extra_params.y + 0.25, 0.0));
    uint alpha_mode = packed_mode & 7u;
    uint blend_sub = (packed_mode >> 3u) & 3u;
    if (alpha_mode == 1u && albedo_srgb.a < obj.extra_params.x) {
        discard;
    } else if (alpha_mode == 2u && albedo_srgb.a < max(obj.extra_params.x, 0.002)) {
        discard;
    }
    vec3 albedo = pow(max(albedo_srgb.rgb, vec3(1e-5)), vec3(2.2));
    if (alpha_mode == 2u && blend_sub == 1u) {
        vec3 add_rgb = has_emissive
            ? (obj.emissive_color.rgb * pow(max(em_tex_srgb, vec3(1e-5)), vec3(2.2)) * obj.extra_params.z * (0.45 + 0.55 * albedo))
            : (albedo * obj.base_color.rgb);
        out_hdr = vec4(sanitize_hdr(add_rgb), clamp(albedo_srgb.a, 0.0, 1.0));
        out_gbuf_mat = vec4(0.0);
        out_vel = vec2(0.0);
        out_gbuf_albedo = vec4(0.0);
        return;
    }

    float ao = mix(0.32, 1.0, mr_sample.r);
    float metallic = clamp(obj.pbr_params.x * mr_sample.b, 0.0, 1.0);
    float roughness = clamp(obj.pbr_params.y * mr_sample.g, 0.04, 1.0);

    // Multi-scale macro weathering, subtle ground dampness, tyre-track wear & vertical wall runoff
    float mineral_mask = (1.0 - metallic) * smoothstep(0.32, 0.85, roughness);
    if (mineral_mask > 0.01) {
        vec2 w_warp = (dist < 50.0)
            ? (vec2(value_noise2(world_pos.xz * 0.035), value_noise2(world_pos.xz * 0.035 + vec2(11.4, 7.9))) - 0.5)
            : vec2(0.0);
        float n_macro = value_noise2(world_pos.xz * 0.042 + w_warp * 1.4 + vec2(world_pos.y * 0.025, -world_pos.y * 0.022));
        float n_med = value_noise2(world_pos.xz * 0.16 - vec2(world_pos.y * 0.08, world_pos.y * 0.06));
        float n_fine = (dist < 36.0) ? value_noise2(world_pos.xz * 0.55 + vec2(world_pos.y * 0.14, -world_pos.y * 0.11)) : 0.5;
        float damp_broad = smoothstep(0.50, 0.78, value_noise2(world_pos.xz * 0.065 + w_warp * 2.2 + vec2(19.1, -6.4)));
        float wall_runoff = 0.0;
        if (abs(geom_N.y) < 0.96 && dist < 60.0) {
            wall_runoff = (1.0 - abs(geom_N.y)) * smoothstep(0.44, 0.82, value_noise2(vec2((world_pos.x + world_pos.z) * 0.62, world_pos.y * 0.09)));
        }

        float flat_plaza = smoothstep(0.75, 0.96, geom_N.y) * smoothstep(-0.25, 0.35, world_pos.y) * (1.0 - smoothstep(2.0, 4.5, world_pos.y));
        float tyre_wear = 0.0;
        if (flat_plaza > 0.001) {
            float lane_warp = (value_noise2(vec2(world_pos.x * 0.042, world_pos.z * 0.042)) - 0.5) * 2.6;
            float z_w = world_pos.z + lane_warp;
            float tn0 = (z_w + 19.2) / 0.52;
            float tn1 = (z_w + 17.4) / 0.52;
            float ts0 = (z_w - 18.0) / 0.52;
            float ts1 = (z_w - 19.8) / 0.52;
            float track_n = max(exp(-tn0 * tn0), exp(-tn1 * tn1));
            float track_s = max(exp(-ts0 * ts0), exp(-ts1 * ts1));
            tyre_wear = max(track_n, track_s) * flat_plaza * (0.45 + 0.55 * n_med);
        }

        float var_w = (n_macro * 0.54 + n_med * 0.28 + n_fine * 0.18) - 0.5;
        vec3 patch_tint = mix(vec3(0.94, 0.97, 1.03), vec3(1.04, 1.00, 0.94), n_macro);
        albedo *= patch_tint * (1.0 + var_w * 0.30 * mineral_mask) * (1.0 - damp_broad * 0.14 * mineral_mask) * (1.0 - tyre_wear * 0.12 * mineral_mask) * (1.0 - wall_runoff * 0.16 * mineral_mask);
        float rough_w = clamp(roughness + var_w * 0.11 * mineral_mask - damp_broad * 0.06 * mineral_mask - tyre_wear * 0.06 * mineral_mask - wall_runoff * 0.04 * mineral_mask, 0.06, 0.99);
        roughness = mix(roughness, mix(rough_w, max(rough_w, 0.52), 0.72), mineral_mask);
    }

    // Ground-contact capillary dampness along lower building plinths & curbs
    float wall_vert = (1.0 - abs(geom_N.y)) * (1.0 - metallic);
    if (wall_vert > 0.45 && obj.extra_params.z < 0.05 && world_pos.y > -0.15 && world_pos.y < 0.90) {
        float damp_noise = value_noise2(world_pos.xz * 0.48 + vec2(3.1, -7.4));
        float cap_h = smoothstep(0.76, 0.02, world_pos.y - (damp_noise - 0.5) * 0.26);
        float cap_w = cap_h * smoothstep(0.45, 0.85, wall_vert) * (0.58 + 0.42 * damp_noise);
        albedo *= mix(vec3(1.0), vec3(0.74, 0.76, 0.72), cap_w * 0.65);
        roughness = mix(roughness, max(roughness * 0.82, 0.54), cap_w * 0.48);
    }

    // Capillary waterline dampness & mossy silt staining near canal water level
    float wl_band = smoothstep(-1.95, -2.82, world_pos.y) * smoothstep(-3.70, -2.75, world_pos.y);
    if (wl_band > 0.005 && metallic < 0.99) {
        float wl_stain = wl_band * (1.0 - metallic) * (0.62 + 0.38 * value_noise2(world_pos.xz * 0.85 + world_pos.y * 1.4));
        if (wl_stain > 0.01) {
            albedo *= mix(vec3(1.0), vec3(0.40, 0.46, 0.33), wl_stain * 0.86);
            roughness = mix(roughness, 0.36, wl_stain * 0.58);
        }
    }

    vec3 N = geom_N;
    if (used_triplanar) {
        if (dot(n_sample, n_sample) > 0.1 && (abs(n_sample.x) + abs(n_sample.y) > 0.015)) {
            N = tri_n_world;
        }
    } else if (dot(n_sample, n_sample) > 0.1 && (abs(n_sample.x) + abs(n_sample.y) > 0.02)) {
        if (has_cached_tb) {
            mat3 TBN = mat3(cached_T, cached_B, N);
            N = safe_norm3(TBN * n_sample, N);
        } else if (dot(in_tangent, in_tangent) > 1e-6 && dot(in_bitangent, in_bitangent) > 1e-6) {
            mat3 TBN = mat3(safe_norm3(in_tangent, vec3(1.0, 0.0, 0.0)), safe_norm3(in_bitangent, vec3(0.0, 0.0, 1.0)), N);
            N = safe_norm3(TBN * n_sample, N);
        }
    }

    // Tokuyoshi & Kaplanyan specular AA using hoisted geometry derivatives and UV footprint
    float uv_foot = used_triplanar
        ? ((dot(rel_dx, rel_dx) + dot(rel_dy, rel_dy)) * dot(obj.pbr_params.zw, obj.pbr_params.zw) * 0.5)
        : (dot(uv_dx, uv_dx) + dot(uv_dy, uv_dy));
    float nm_tilt2 = dot(n_sample.xy, n_sample.xy);
    float spec_aa_var = 0.22 * (dot(dndu, dndu) + dot(dndv, dndv))
                      + 0.06 * min(nm_tilt2 * clamp(uv_foot * 42.0, 0.0, 1.5), 1.5);
    float spec_aa_kern = min(2.0 * spec_aa_var, 0.16);
    float base_alpha = roughness * roughness;
    float filtered_alpha2 = clamp(base_alpha * base_alpha + spec_aa_kern, 0.0001, 1.0);
    roughness = clamp(sqrt(sqrt(filtered_alpha2)), 0.04, 1.0);

    // Weather response: porous wet darkening + micro-clearcoat sheen
    float rain_w = clamp(ubo.weather_params.x, 0.0, 1.0);
    float snow_w = clamp(ubo.weather_params.y, 0.0, 1.0);
    float wet_coat_boost = 0.0;
    float damp_film = 0.0;
    if (rain_w > 0.01) {
        float up_mask = smoothstep(0.68, 0.95, geom_N.y);
        float porosity = (1.0 - metallic) * smoothstep(0.28, 0.85, roughness);
        float p_raw = value_noise2(world_pos.xz * 0.12) * 0.62 + value_noise2(world_pos.xz * 0.38 + vec2(3.7, -2.1)) * 0.38;
        float p_basin = clamp((p_raw - 0.5) * 1.45 + 0.5, 0.0, 1.0);
        float rain_pres = smoothstep(0.02, 0.22, rain_w) * (1.0 - snow_w);
        float rain_darken = clamp(rain_pres * (0.08 + 0.26 * up_mask * (0.35 + 0.65 * p_basin)), 0.0, 0.40);
        float wet_p = rain_darken * porosity;
        float alb_luma = dot(albedo, vec3(0.2126, 0.7152, 0.0722));
        vec3 wet_alb = max(mix(vec3(alb_luma), albedo, 1.16) * 0.66, vec3(0.0));
        albedo = mix(albedo, wet_alb, wet_p);

        float coat_pres = smoothstep(0.05, 0.28, rain_w) * (1.0 - snow_w);
        damp_film = coat_pres * up_mask * (0.28 + 0.72 * p_basin);
        roughness = mix(roughness, max(roughness * 0.74, 0.24), damp_film * porosity * 0.72);
        wet_coat_boost = damp_film * mix(0.20, 0.40, p_basin) * (1.0 - metallic * 0.35);
    }
    if (snow_w > 0.01) {
        float up_snow = smoothstep(0.55, 0.88, N.y) * snow_w;
        float s_noise = value_noise2(world_pos.xz * 0.35);
        float s_mask = clamp(up_snow * (0.55 + 0.65 * s_noise), 0.0, 0.92);
        albedo = mix(albedo, vec3(0.84, 0.88, 0.95), s_mask);
        roughness = mix(roughness, 0.72, s_mask);
        metallic *= (1.0 - s_mask);
    }

    float ndv = max(dot(N, V), 0.001);
    float glass_refl_mask = (1.0 - metallic) * (1.0 - smoothstep(0.10, 0.25, roughness));
    vec3 F0 = mix(vec3(mix(0.04, 0.058, glass_refl_mask)), albedo, metallic);

    float non_arch_mask = (used_triplanar || is_mineral) ? 0.0 : 1.0;
    float skin_mask = non_arch_mask * (1.0 - metallic)
        * smoothstep(0.28, 0.42, roughness) * (1.0 - smoothstep(0.48, 0.56, roughness))
        * smoothstep(0.045, 0.16, albedo.r - albedo.g)
        * smoothstep(0.02, 0.10, albedo.g - albedo.b)
        * smoothstep(0.18, 0.38, albedo.r);
    float foliage_mask = (1.0 - metallic) * smoothstep(0.50, 0.75, roughness)
        * smoothstep(0.008, 0.035, albedo.g - max(albedo.r * 0.88, albedo.b * 1.15))
        * (1.0 - skin_mask);
    float cloth_mask = non_arch_mask * (1.0 - metallic) * smoothstep(0.55, 0.85, roughness) * (1.0 - skin_mask) * (1.0 - foliage_mask) * 0.42;
    float mortar_coat_guard = is_mineral ? smoothstep(0.18, 0.65, mr_sample.r) : 1.0;
    float coat_mask = max((1.0 - smoothstep(0.05, 0.15, roughness)) * (1.0 - skin_mask) * 0.26, wet_coat_boost * (1.0 - skin_mask) * (1.0 - foliage_mask) * mortar_coat_guard);

    float hor_l = dot(ubo.sky_horizon_cnt.rgb, vec3(0.2126, 0.7152, 0.0722));
    float zen_l = dot(ubo.sky_zenith_exp.rgb, vec3(0.2126, 0.7152, 0.0722));
    float sun_warmth = clamp((ubo.sun_col_amb.r - ubo.sun_col_amb.b) * 1.45, 0.0, 1.0);
    float dusk_fac = smoothstep(0.08, 0.58, sun_warmth) * (1.0 - smoothstep(1.10, 1.85, ubo.sun_dir_int.w));
    float day_fac = clamp(smoothstep(0.20, 0.82, hor_l + zen_l * 1.25), 0.0, 1.0) * (1.0 - dusk_fac * 0.62);
    float night_fac = clamp(1.0 - smoothstep(0.025, 0.16, hor_l * 0.82 + zen_l * 1.40), 0.0, 1.0);
    float overcast_fac = clamp(max(ubo.flags.y, rain_w * 0.65), 0.0, 1.0) * day_fac;

    vec3 ao_mb = multi_bounce_ao(ao, albedo);
    float sky_vis = mix(0.46, 1.0, clamp(N.y * 0.5 + 0.5, 0.0, 1.0));
    float soffit_mask = smoothstep(0.10, -0.55, geom_N.y);

    vec3 sun_L = safe_norm3(ubo.sun_dir_int.xyz, vec3(0.0, 1.0, 0.0));
    vec2 csm_inv_sz = 1.0 / vec2(max(textureSize(u_shadow_cascades, 0).xy, ivec2(1)));
    vec2 spot_inv_sz = 1.0 / vec2(max(textureSize(u_spot_shadows, 0).xy, ivec2(1)));

    // Exact precomputed GGX Split-Sum BRDF LUT drives single & multi-scattering energy conservation
    vec2 env_ab = has_ibl
        ? textureLod(u_ibl_brdf_lut, vec2(clamp(ndv, 0.002, 0.998), clamp(roughness, 0.02, 0.99)), 0.0).rg
        : vec2(0.5, 0.1);
    float Ess = clamp(env_ab.x + env_ab.y, 0.0, 1.0);
    float ess_v_clamped = clamp(Ess, 0.14, 1.0);
    float ems_gain = min((1.0 - ess_v_clamped) / ess_v_clamped, 1.85);
    float omndv = clamp(1.0 - ndv, 0.0, 1.0);
    float omndv5 = fast_pow5(omndv);

    bool is_opaque = (alpha_mode != 2u);
    bool defer_sun = is_opaque && rt_shadows;
    bool defer_spec = is_opaque && rt_reflections;
    bool defer_gi = is_opaque && rt_gi;
    bool defer_fog = is_opaque && rt_active;

    // Direct Sun Lighting with PCSS-lite contact-hardening CSM shadows (deferred when RT Shadows active)
    vec3 key_tint = mix(ubo.sun_col_amb.rgb, ubo.sun_col_amb.rgb * vec3(1.07, 0.99, 0.90), dusk_fac * 0.55 + day_fac * 0.28);
    vec3 sun_rad = key_tint * ubo.sun_dir_int.w;
    float shadow = 1.0;
    vec3 Lo = vec3(0.0);
    if (!defer_sun) {
        shadow = (dot(N, sun_L) <= -0.02 && skin_mask < 0.01 && foliage_mask < 0.01)
            ? 0.0
            : sample_csm_shadow(in_rel_pos, dist, geom_N, N, sun_L, csm_inv_sz);
        float micro_occ = mix(0.68 + 0.32 * clamp(dot(N, sun_L) * 0.5 + 0.5, 0.0, 1.0), 1.0, smoothstep(0.0, 0.88, mr_sample.r));
        Lo = eval_brdf_aaa(N, V, sun_L, sun_rad, albedo, metallic, roughness, F0, skin_mask, cloth_mask, foliage_mask, coat_mask, ems_gain, omndv5) * shadow * micro_occ;

        // Shadowed hemisphere bounce fill under overhangs, viaducts, and awnings
        if (shadow < 0.99) {
            vec3 bounce_L = safe_norm3(vec3(-sun_L.x, 0.52, -sun_L.z), vec3(0.0, 1.0, 0.0));
            vec3 cool_tint = mix(ubo.sky_horizon_cnt.rgb, ubo.amb_col_fog_start.rgb, 0.68) * vec3(0.80, 0.93, 1.20);
            vec3 warm_earth = mix(ubo.fog_col_density.rgb, vec3(0.58, 0.49, 0.41), 0.32) * mix(0.42, 0.70, overcast_fac);
            float wall_side = 1.0 - abs(geom_N.y);
            float earth_w = clamp(wall_side * (1.0 - smoothstep(-0.3, 4.2, world_pos.y)) * 0.28 + soffit_mask * 0.24, 0.0, 0.46);
            vec3 fill_tint = mix(cool_tint, warm_earth, earth_w);
            vec3 cool_fill = fill_tint * (mix(0.32, 0.44, overcast_fac) * ao_mb * mix(0.72, 1.0, sky_vis));
            Lo += eval_brdf_aaa(N, V, bounce_L, cool_fill, albedo, metallic, roughness, F0, skin_mask, cloth_mask, foliage_mask, 0.0, ems_gain, omndv5) * (1.0 - shadow);
        }
    }

    // Tiled Forward+ Dynamic Point & Spot Lights
    uint total_lights = uint(clamp(ubo.sky_horizon_cnt.w, 0.0, 1024.0));
    uint tile_cols = uint(max(ubo.tile_params.x, 0.0));
    uint tile_rows = uint(max(ubo.tile_params.y, 0.0));
    if (total_lights > 0u && tile_cols > 0u && tile_rows > 0u) {
        uint tx = min(uint(max(gl_FragCoord.x, 0.0)) >> 5u, tile_cols - 1u);
        uint ty = min(uint(max(gl_FragCoord.y, 0.0)) >> 5u, tile_rows - 1u);
        uint tile_idx = ty * tile_cols + tx;
        uint tile_cnt = min(light_tiles[tile_idx].count, 63u);
        for (uint ti = 0u; ti < tile_cnt; ++ti) {
            uint li = light_tiles[tile_idx].indices[ti];
            if (li >= total_lights) continue;
            GpuPointLight3D lgt = lights[li];
            if (lgt.params.y < 0.5 || lgt.col_int.w <= 0.001) continue;
            vec3 to_light = lgt.pos_rad.xyz - in_rel_pos;
            float rad = max(lgt.pos_rad.w, 0.1);
            float l_dist2 = dot(to_light, to_light);
            if (l_dist2 >= rad * rad) continue;
            float inv_ld = inversesqrt(max(l_dist2, 1e-8));
            float l_dist = l_dist2 * inv_ld;
            vec3 L = to_light * inv_ld;
            if (dot(N, L) <= -0.02 && skin_mask < 0.01 && foliage_mask < 0.01) continue;
            float dr = l_dist / rad;
            float dr2 = dr * dr;
            float win = clamp(1.0 - dr2 * dr2, 0.0, 1.0);
            float att = (win * win) / (1.0 + 0.18 * l_dist + 0.11 * l_dist2);
            if (att * lgt.col_int.w <= 0.0015) continue;
            if (lgt.dir_spot.w < 1.2) {
                float cd = dot(-L, safe_norm3(lgt.dir_spot.xyz, vec3(0.0, -1.0, 0.0)));
                if (cd <= lgt.dir_spot.w) continue;
                float inner_eff = min(max(lgt.params.x, lgt.dir_spot.w + 0.075), 0.999);
                float spot_t = clamp((cd - lgt.dir_spot.w) / max(inner_eff - lgt.dir_spot.w, 0.01), 0.0, 1.0);
                att *= spot_t * spot_t * spot_t * (spot_t * (spot_t * 6.0 - 15.0) + 10.0);
                if (att * lgt.col_int.w <= 0.0015) continue;
            }
            if (lgt.params.w > 0.5) {
                int sslot = clamp(int(lgt.params.w + 0.5) - 1, 0, 3);
                att *= sample_spot_shadow(sslot, in_rel_pos, N, L, dist, spot_inv_sz);
                if (att <= 0.001) continue;
            }
            vec3 rad_col = lgt.col_int.rgb * lgt.col_int.w * att;
            Lo += eval_brdf_aaa(N, V, L, rad_col, albedo, metallic, roughness, F0, skin_mask, cloth_mask, foliage_mask, coat_mask, ems_gain, omndv5);
        }
    }

    // True Prefiltered HDRI Split-Sum IBL (Cosine-weighted Irradiance + GGX Prefilter Cubemap + BRDF LUT)
    vec3 FssEss = clamp(F0 * env_ab.x + env_ab.y, vec3(0.0), vec3(1.0));
    float Ems = 1.0 - Ess;
    vec3 Favg = F0 + (vec3(1.0) - F0) * (1.0 / 21.0);
    vec3 FmsEms = clamp((Ems * FssEss * Favg) / max(vec3(1.0) - Favg * Ems, vec3(0.05)), vec3(0.0), vec3(1.0) - FssEss);
    vec3 kD_env = (vec3(1.0) - (FssEss + FmsEms)) * (1.0 - metallic);

    vec3 irr = has_ibl
        ? textureLod(u_ibl_irradiance, N, 0.0).rgb
        : mix(ubo.sky_horizon_cnt.rgb * 0.45, ubo.sky_zenith_exp.rgb, clamp(N.y * 0.5 + 0.5, 0.0, 1.0));
    float amb_env_w = max(ubo.sun_col_amb.w, 0.22);
    float hemi_t = clamp(N.y * 0.5 + 0.5, 0.0, 1.0);
    float wall_m = 1.0 - abs(geom_N.y);
    float wall_h_grad = smoothstep(-0.5, 4.5, world_pos.y);
    vec3 ground_bounce_c = mix(ubo.fog_col_density.rgb, ubo.sky_horizon_cnt.rgb, 0.35)
        * mix(vec3(1.06, 0.97, 0.89), vec3(0.84, 0.92, 1.06), night_fac * 0.50 + rain_w * 0.25)
        * mix(1.0, 0.78, night_fac);
    float ground_w = (1.0 - hemi_t) * mix(0.20, 0.36, overcast_fac) + wall_m * (1.0 - wall_h_grad) * mix(0.12, 0.22, overcast_fac);
    vec3 hemi_irr = mix(irr * 0.86, ground_bounce_c * mix(0.95, 1.20, overcast_fac), clamp(ground_w, 0.0, 0.48));

    float seam_dir = 0.55 + 0.45 * clamp(dot(N, -sun_L) * 0.5 + 0.5, 0.0, 1.0);
    float seam_lift = wall_m * (0.005 + 0.008 * (1.0 - wall_h_grad)) * max(night_fac, dusk_fac * 0.45) * seam_dir * sky_vis;
    vec3 night_floor = mix(vec3(0.026, 0.035, 0.058), vec3(0.045, 0.060, 0.100), hemi_t);
    vec3 amb_irr = max((hemi_irr * mix(1.0, 0.78, soffit_mask * 0.65) + ubo.amb_col_fog_start.rgb * (0.76 + 0.16 * overcast_fac) * vec3(0.95, 0.99, 1.06)) * amb_env_w + vec3(seam_lift * 0.88, seam_lift * 0.95, seam_lift * 1.16), night_floor);
    vec3 amb = amb_irr * albedo * kD_env * ao_mb * mix(1.0, 0.82, soffit_mask * 0.55);

    // Anisotropic grazing sharpness on damp films, brushed metals, and smooth glass optics
    float aniso_sharp = clamp(damp_film * 0.85 + metallic * 0.48, 0.0, 1.0);
    float r_env = mix(roughness, max(roughness * 0.58, 0.03), pow(max(omndv, 1e-5), 2.2) * aniso_sharp);
    vec3 R = reflect(-V, N);
    vec3 R_aniso = safe_norm3(mix(R, safe_norm3(vec3(R.x, max(R.y * 0.72, 0.01), R.z), R), aniso_sharp * smoothstep(0.6, 0.95, geom_N.y) * 0.36), R);
    vec3 R_bent = safe_norm3(mix(R_aniso, geom_N, (1.0 - ao) * roughness * 0.45), R_aniso);
    float h_occ = compute_horizon_occlusion(R_aniso, geom_N, r_env);
    float spec_ao_in = ao * mix(mix(0.62, 0.92, sky_vis), 1.0, shadow);
    float spec_ao = compute_specular_occlusion(ndv, spec_ao_in, r_env) * h_occ;

    float ibl_r = mix(r_env, min(r_env * 0.42, 0.06), glass_refl_mask);
    ibl_r = mix(ibl_r, max(r_env * 0.78, 0.025), metallic);
    vec3 env_refl = has_ibl
        ? textureLod(u_ibl_prefilter, R_bent, clamp(ibl_r * 5.0, 0.0, 5.0)).rgb
        : mix(ubo.sky_horizon_cnt.rgb, ubo.sky_zenith_exp.rgb, clamp(R_bent.y, 0.0, 1.0));
    float glass_fresnel_boost = mix(1.0, 1.24, glass_refl_mask * fast_pow3(omndv));
    float env_gain = mix(0.58 + 0.42 * clamp(ubo.sun_col_amb.w, 0.0, 1.2), 0.86 + 0.14 * clamp(ubo.sun_col_amb.w, 0.0, 1.2), max(metallic * 0.72, glass_refl_mask));
    env_gain *= mix(1.0, 1.24, night_fac * max(metallic * 0.65, glass_refl_mask));
    env_gain *= mix(1.0, 1.12, dusk_fac * metallic * roughness);
    vec3 spec_ibl = env_refl * FssEss * glass_fresnel_boost * env_gain * spec_ao
                  + FmsEms * amb_irr * ao_mb * mix(0.70, 1.0, sky_vis) * env_gain;

    // Energy-conserving indirect clearcoat reflection lobe for rain-slicked surfaces & glossy optics
    if (coat_mask > 0.01) {
        float coat_r = mix(0.11, 0.04, clamp(coat_mask, 0.0, 1.0));
        float f_coat = 0.04 + 0.96 * omndv5;
        vec3 coat_ibl = has_ibl
            ? textureLod(u_ibl_prefilter, R_bent, clamp(coat_r * 5.0, 0.0, 5.0)).rgb
            : env_refl;
        float coat_sao = compute_specular_occlusion(ndv, spec_ao_in, coat_r) * h_occ;
        float coat_atten = 1.0 - clamp(f_coat * coat_mask * 0.55, 0.0, 0.60);
        amb *= coat_atten;
        spec_ibl = spec_ibl * coat_atten + coat_ibl * (f_coat * coat_mask * 0.56 * env_gain * coat_sao);
    }

    // Grazing Fresnel rim contrast
    vec3 cool_rim = mix(ubo.amb_col_fog_start.rgb, ubo.sky_horizon_cnt.rgb, 0.42) * vec3(0.84, 0.94, 1.16);
    vec3 warm_rim_l = mix(ubo.sun_col_amb.rgb, vec3(1.0, 0.50, 0.20), 0.42);
    float rim_sun_align = (dusk_fac > 0.001) ? pow(max(clamp(dot(V, -sun_L + N * 0.35), 0.0, 1.0), 1e-5), 1.8) : 0.0;
    vec3 rim_tint = mix(cool_rim, warm_rim_l, dusk_fac * rim_sun_align * 0.72);
    float rim_sao = compute_specular_occlusion(ndv, ao, 0.45) * h_occ;
    vec3 rim_lift = rim_tint * fast_pow4(omndv) * (mix(0.010, 0.062, metallic) * rim_sao);

    vec3 emissive = has_emissive ? (obj.emissive_color.rgb * pow(max(em_tex_srgb, vec3(1e-5)), vec3(2.2)) * obj.extra_params.z) : vec3(0.0);

    vec3 base_lit = Lo + emissive
                  + (defer_gi ? vec3(0.0) : (amb + rim_lift))
                  + (defer_spec ? vec3(0.0) : spec_ibl);
    vec3 color = defer_fog
        ? base_lit
        : apply_aerial_perspective(base_lit, in_rel_pos, world_pos, dist, sun_L, dusk_fac, night_fac, rain_w, has_ibl);

    // Pack G-Buffer MRT 1 (oct normal, effective roughness, physical F0), MRT 2 (velocity), MRT 3 (sqrt albedo, metallic)
    float f0_peak = max(F0.r, max(F0.g, F0.b));
    float f0_phys = clamp(max(f0_peak, 0.04 + glass_refl_mask * 0.04), 0.04, 1.0);
    float refl_pack = 0.02 + 0.98 * f0_phys;
    // Wet clearcoat films keep physical dielectric F0 (~0.04) and only lower roughness where genuinely wet
    float ssr_rough = (coat_mask > 0.25 && metallic < 0.2)
        ? min(roughness, mix(0.46, 0.16, clamp((coat_mask - 0.25) / 0.75, 0.0, 1.0)))
        : roughness;

    out_hdr = vec4(sanitize_hdr(color), clamp(albedo_srgb.a, 0.0, 1.0));
    out_gbuf_mat = vec4(oct_encode(N), clamp(ssr_rough, 0.04, 1.0), refl_pack);
    out_vel = compute_pixel_velocity();
    out_gbuf_albedo = vec4(sqrt(clamp(albedo, vec3(0.0), vec3(1.0))), metallic);
}
