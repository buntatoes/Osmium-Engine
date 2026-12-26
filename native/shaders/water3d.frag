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
    vec4 weather_params;
    vec4 tile_params;
    vec4 fsr_vp;
    mat4 spot_vp[4];
    vec4 skybox_params;
    mat4 unjit_view_proj;
    mat4 prev_unjit_view_proj;
    vec4 cam_delta_ibl;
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

layout(set = 1, binding = 0) uniform sampler2D u_water_depth;
layout(set = 1, binding = 1) uniform sampler2D u_water_scene;

layout(location = 0) in vec3 in_rel_pos;
layout(location = 1) in vec2 in_world_xz;
layout(location = 2) in vec2 in_uv;
layout(location = 3) in float in_wave_h;
layout(location = 4) flat in uint in_inst_id;
layout(location = 5) in vec3 in_gerstner_n;
layout(location = 6) in vec3 in_gerstner_t;
layout(location = 7) in vec3 in_gerstner_b;
layout(location = 8) in float in_jacobian;
layout(location = 9) in float in_edge_dist_m;

layout(location = 0) out vec4 out_hdr;

const float PI = 3.14159265359;
const vec2 CANAL_FLOW = vec2(0.45, 0.0);

const mat2 ROT_B = mat2( 0.7771,  0.6293, -0.6293,  0.7771); // +39 deg
const mat2 ROT_C = mat2( 0.6293, -0.7771,  0.7771,  0.6293); // -51 deg
const mat2 ROT_D = mat2( 0.9135,  0.4067, -0.4067,  0.9135); // +24 deg
const mat2 ROT_R = mat2( 0.6691,  0.7431, -0.7431,  0.6691); // +48 deg

const vec2 ROT_B_FLOW = vec2(0.349695, -0.283185); // ROT_B * CANAL_FLOW
const vec2 ROT_R_FLOW = vec2(0.301095,  0.334395); // ROT_R * CANAL_FLOW

float pow3(float x) { return x * x * x; }
float pow4(float x) { float x2 = x * x; return x2 * x2; }
float pow5(float x) { float x2 = x * x; return x2 * x2 * x; }
float pow6(float x) { float x2 = x * x; return x2 * x2 * x2; }
float pow9(float x) { float x3 = x * x * x; return x3 * x3 * x3; }
float pow12(float x) { float x3 = x * x * x; float x6 = x3 * x3; return x6 * x6; }
float pow14(float x) { float x2 = x * x; float x4 = x2 * x2; return x4 * x4 * x4 * x2; }
float pow24(float x) { float x12 = pow12(x); return x12 * x12; }
float pow56(float x) { float x2 = x * x; float x4 = x2 * x2; float x8 = x4 * x4; float x16 = x8 * x8; float x32 = x16 * x16; return x32 * x16 * x8; }

vec3 sanitize_hdr(vec3 c) {
    vec3 out_c = c;
    if (isnan(out_c.x) || isinf(out_c.x)) out_c.x = 0.0;
    if (isnan(out_c.y) || isinf(out_c.y)) out_c.y = 0.0;
    if (isnan(out_c.z) || isinf(out_c.z)) out_c.z = 0.0;
    return clamp(out_c, vec3(0.0), vec3(65000.0));
}

vec3 safe_norm3(vec3 v, vec3 fallback) {
    float len2 = dot(v, v);
    return (len2 > 1e-10) ? (v * inversesqrt(len2)) : fallback;
}

struct WaterSkyCtx {
    vec3 sun_d;
    float sun_hlen;
    float rain_w;
    float time_s;
    float hor_l;
    float zen_l;
    float dusk_fac;
    float day_fac;
    float night_fac;
    float rot_c;
    float rot_s;
    float exp_scale;
    float star_str;
    bool has_skybox;
};

WaterSkyCtx build_water_sky_ctx() {
    WaterSkyCtx ctx;
    ctx.rain_w = clamp(ubo.weather_params.x, 0.0, 1.0);
    ctx.time_s = ubo.cam_world_time.w;
    ctx.sun_d = safe_norm3(ubo.sun_dir_int.xyz, vec3(0.0, 1.0, 0.0));
    ctx.sun_hlen = length(ctx.sun_d.xz);
    ctx.hor_l = dot(ubo.sky_horizon_cnt.rgb, vec3(0.2126, 0.7152, 0.0722));
    ctx.zen_l = dot(ubo.sky_zenith_exp.rgb, vec3(0.2126, 0.7152, 0.0722));
    float sun_warmth = clamp((ubo.sun_col_amb.r - ubo.sun_col_amb.b) * 1.45, 0.0, 1.0);
    ctx.dusk_fac = smoothstep(0.08, 0.58, sun_warmth) * (1.0 - smoothstep(1.10, 1.85, ubo.sun_dir_int.w));
    ctx.day_fac = clamp(smoothstep(0.20, 0.82, ctx.hor_l + ctx.zen_l * 1.25), 0.0, 1.0) * (1.0 - ctx.dusk_fac * 0.62);
    ctx.night_fac = clamp(1.0 - smoothstep(0.025, 0.16, ctx.hor_l * 0.82 + ctx.zen_l * 1.40), 0.0, 1.0);
    ctx.has_skybox = (ubo.skybox_params.x > 0.5);
    float rot = ubo.skybox_params.z;
    ctx.rot_c = ctx.has_skybox ? cos(rot) : 1.0;
    ctx.rot_s = ctx.has_skybox ? sin(rot) : 0.0;
    ctx.exp_scale = clamp(ubo.skybox_params.y, 0.1, 2.5);
    ctx.star_str = ubo.flags.w * (1.0 - ctx.rain_w * 0.78);
    return ctx;
}

vec2 safe_norm2(vec2 v, vec2 fallback) {
    float len2 = dot(v, v);
    return (len2 > 1e-10) ? (v * inversesqrt(len2)) : fallback;
}

float safe_pow(float x, float e) {
    return (x > 0.0) ? pow(max(x, 1e-6), e) : 0.0;
}

vec3 safe_pow3(vec3 v, float e) {
    return vec3(safe_pow(v.x, e), safe_pow(v.y, e), safe_pow(v.z, e));
}

float safe_sqrt(float x) {
    return sqrt(max(x, 0.0));
}

float hash21(vec2 p) {
    p = fract(p * vec2(127.1, 311.7));
    p += dot(p, p + 34.5);
    return fract(p.x * p.y);
}

// Quintic value noise returning vec3(value, d/dx, d/dz) for smooth analytical normals
vec3 noised2(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    vec2 du = 30.0 * f * f * (f * (f - 2.0) + 1.0);

    float a = hash21(i);
    float b = hash21(i + vec2(1.0, 0.0));
    float c = hash21(i + vec2(0.0, 1.0));
    float d = hash21(i + vec2(1.0, 1.0));

    float k1 = b - a;
    float k2 = c - a;
    float k3 = a - b - c + d;

    return vec3(a + k1 * u.x + k2 * u.y + k3 * u.x * u.y, du * vec2(k1 + k3 * u.y, k2 + k3 * u.x));
}

// Dual-phase flow-advected analytical noise (zero linear scroll stripes)
vec3 flow_noise_dual(vec2 p, vec2 flow_dir, float t, float cycle_s) {
    float ph0 = fract(t / cycle_s);
    float ph1 = fract(ph0 + 0.5);
    float blend = abs(ph0 * 2.0 - 1.0);
    blend = blend * blend * (3.0 - 2.0 * blend);
    vec3 a = noised2(p - flow_dir * (ph0 * cycle_s));
    vec3 b = noised2(p + vec2(23.7, 11.9) - flow_dir * (ph1 * cycle_s));
    return mix(a, b, blend);
}

// Fast 2-octave organic shimmer for subtle sunlit shallow-bed caustics
float fast_shallow_caustic(vec2 c_proj, float t) {
    vec2 u0 = c_proj * 2.1 - CANAL_FLOW * t * 0.28;
    vec2 u1 = (ROT_B * c_proj) * 3.05 + vec2(7.3, -4.9) - ROT_B_FLOW * t * 0.22;
    float a = noised2(u0 + vec2(0.0, sin(t * 0.45 + u0.x) * 0.22)).x;
    float b = noised2(u1 + vec2(cos(t * 0.38 + u1.y) * 0.22, 0.0)).x;
    float w = sin((a + b) * 6.2831853 + t * 0.55) * 0.5 + 0.5;
    return smoothstep(0.56, 0.96, w) * (0.45 + 0.55 * smoothstep(0.28, 0.78, a * b * 2.2));
}

// Sparse staggered raindrop ring packet returning smooth analytical world-XZ slope
vec2 rain_ring_layer(vec2 uv, vec2 flow_drift, float t, float seed, float density_thresh) {
    vec2 adv_uv = uv - flow_drift * t;
    vec2 cell = floor(adv_uv);
    vec2 local = fract(adv_uv) - 0.5;
    vec2 grad = vec2(0.0);
    for (int j = -1; j <= 1; ++j) {
        for (int i = -1; i <= 1; ++i) {
            vec2 g = vec2(float(i), float(j));
            vec2 id = cell + g;
            float h_spawn = hash21(id + vec2(seed, seed * 1.7));
            if (h_spawn < density_thresh) continue;
            float h0 = hash21(id + vec2(11.3, 29.7 + seed));
            float h1 = hash21(id + vec2(43.1 + seed, 7.9));
            vec2 center = g + vec2(h0, h1) * 0.60 - 0.30;
            vec2 d = local - center;
            float max_r = 0.24 + 0.16 * h_spawn;
            float bound_r = max_r + 0.05;
            float d2 = dot(d, d);
            if (d2 >= bound_r * bound_r) continue;
            float dist = sqrt(max(d2, 1e-8));
            float phase = fract(t * (0.68 + 0.46 * h0) + h1);
            float ring_r = phase * max_r;
            float dr = dist - ring_r;
            float omp = 1.0 - phase;
            float env = exp(-dr * dr * mix(480.0, 200.0, phase)) * smoothstep(0.0, 0.07, phase) * omp * omp;
            float wave = sin(dr * mix(56.0, 36.0, phase)) * env;
            grad += (d / max(dist, 1e-3)) * wave * smoothstep(bound_r, 0.025, dist);
        }
    }
    return grad;
}

vec2 compute_rain_ripples(vec2 wxz, float t, float rain_w) {
    float thresh = mix(0.76, 0.34, rain_w);
    vec2 g0 = rain_ring_layer(wxz * 2.55, CANAL_FLOW * (0.22 * 2.55), t, 3.1, thresh);
    vec2 g1 = transpose(ROT_R) * rain_ring_layer(
        (ROT_R * wxz) * 4.10 + vec2(19.4, -7.2),
        ROT_R_FLOW * (0.22 * 4.10),
        t * 1.12,
        17.9,
        thresh + 0.08
    );
    return g0 * 0.62 + g1 * 0.42;
}

vec2 star_cube_uv(vec3 dir) {
    vec3 ad = abs(dir);
    if (ad.y >= ad.x && ad.y >= ad.z) return dir.xz / max(ad.y, 1e-4);
    if (ad.x >= ad.z) return dir.zy / max(ad.x, 1e-4) + vec2(3.1, -1.7);
    return dir.xy / max(ad.z, 1e-4) + vec2(-2.3, 4.1);
}

vec3 fast_srgb_to_lin(vec3 c) {
    vec3 x = max(c, vec3(0.0));
    return x * (x * (x * 0.305306011 + 0.682171111) + 0.012522878);
}

// Dynamic skybox sampling matched to skybox3d.frag with explicit roughness LOD
// Uses prefiltered linear HDRI cubemap when available for fast, physically exact reflections.
vec3 sample_skybox_dir(vec3 dir, float lod, WaterSkyCtx ctx) {
    if (ubo.cam_delta_ibl.w > 0.5) {
        return max(textureLod(u_ibl_prefilter, dir, clamp(lod, 0.0, 5.0)).rgb, vec3(0.0));
    }
    float cos_t = max(dot(dir, ctx.sun_d), 0.0);

    if (ctx.has_skybox) {
        vec3 sdir = vec3(dir.x * ctx.rot_c - dir.z * ctx.rot_s, dir.y, dir.x * ctx.rot_s + dir.z * ctx.rot_c);
        vec2 eq_uv = vec2(atan(sdir.z, sdir.x) * (0.5 / PI) + 0.5, clamp(acos(clamp(sdir.y, -1.0, 1.0)) / PI, 0.001, 0.999));
        vec3 env_lin = fast_srgb_to_lin(textureLod(u_skybox_tex, eq_uv, lod).rgb);
        float raw_luma = dot(env_lin, vec3(0.2126, 0.7152, 0.0722));
        float cloud_open = smoothstep(0.025, 0.50, raw_luma);
        float cloud_thick = 1.0 - cloud_open;

        float up = clamp(dir.y, 0.0, 1.0);
        vec3 sky_grad = mix(ubo.sky_horizon_cnt.rgb, ubo.sky_zenith_exp.rgb, safe_pow(up, mix(0.60, 0.48, ctx.dusk_fac)));
        vec3 belly_base = mix(ubo.sky_zenith_exp.rgb, ubo.amb_col_fog_start.rgb, 0.32);
        vec3 cloud_dark = mix(belly_base * mix(0.32, 0.56, ctx.day_fac), vec3(0.008, 0.011, 0.022), ctx.night_fac * 0.55);
        vec3 cloud_lit = sky_grad * mix(1.05, 1.65, cloud_open);

        vec3 sb = mix(cloud_dark, cloud_lit, smoothstep(0.06, 0.92, cloud_open));
        if (ctx.dusk_fac > 0.001) {
            float dir_hlen = length(dir.xz);
            float az_dot = (dir_hlen > 1e-4 && ctx.sun_hlen > 1e-4) ? max(dot(dir.xz / dir_hlen, ctx.sun_d.xz / ctx.sun_hlen), 0.0) : 0.0;
            float horizon_band = exp(-safe_pow(max(dir.y, 0.0) / mix(0.18, 0.25, ctx.dusk_fac), 1.60));
            float sunset_glow = ctx.dusk_fac * (safe_pow(az_dot, 2.8) * 0.88 + pow9(az_dot) * 1.12) * horizon_band;
            float cloud_edge_rim = smoothstep(0.08, 0.52, raw_luma) * (1.0 - smoothstep(0.60, 0.92, raw_luma));
            vec3 warm_rim = mix(
                mix(ubo.sun_col_amb.rgb, vec3(1.0, 0.56, 0.20), 0.42),
                vec3(0.95, 0.36, 0.38),
                clamp((1.0 - az_dot) * 0.55 + clamp(dir.y * 1.6, 0.0, 0.45), 0.0, 0.72)
            );
            sb += ubo.sky_horizon_cnt.rgb * (ctx.dusk_fac * horizon_band * (0.26 + 0.50 * cloud_open));
            sb += warm_rim * (sunset_glow * (0.42 + 0.90 * cloud_open) + ctx.dusk_fac * (safe_pow(cos_t, 4.5) * 0.62 + 0.22 * safe_pow(az_dot, 1.8) * horizon_band) * cloud_edge_rim) * (1.0 - ctx.rain_w * 0.38);
        }
        if (ctx.day_fac > 0.001) {
            sb += ubo.sun_col_amb.rgb * (pow6(cos_t) * 0.12 + pow24(cos_t) * 0.30 * cloud_open) * ctx.day_fac * (1.0 - ctx.rain_w * 0.45) * max(ubo.sun_dir_int.w, 0.3);
        }
        if (ctx.night_fac > 0.001) {
            float moon_d = (cos_t - 0.927) / 0.036;
            float moon_corona = pow12(cos_t) * 0.24 + pow56(cos_t) * 0.38 + exp(-moon_d * moon_d) * 0.12 * mix(0.45, 1.0, cloud_thick);
            sb += mix(ubo.sun_col_amb.rgb, vec3(0.72, 0.84, 1.0), 0.55) * (ctx.night_fac * moon_corona * (1.0 - ctx.rain_w * 0.50));
        }
        sb *= mix(1.0, ctx.exp_scale, 0.70) * mix(1.0, 0.82, ctx.day_fac);

        if (lod < 1.25 && ctx.star_str > 0.01 && dir.y > 0.06) {
            float star_vis = clamp(1.0 - smoothstep(0.015, 0.14, ctx.zen_l + ctx.hor_l * 0.32), 0.0, 1.0);
            float gap_mask = smoothstep(0.06, 0.22, dir.y) * smoothstep(0.32, 0.78, cloud_open) * smoothstep(0.46, 0.12, cloud_thick);
            float sharp_w = smoothstep(1.25, 0.25, lod);
            if (star_vis * gap_mask * sharp_w > 0.04) {
                vec2 g1 = star_cube_uv(dir) * 115.0;
                float h1 = hash21(floor(g1));
                if (h1 > 0.995) {
                    vec2 dd1 = fract(g1) - vec2(0.24 + 0.52 * fract(h1 * 37.3), 0.24 + 0.52 * fract(h1 * 91.7));
                    float tw1 = 0.78 + 0.22 * sin(ctx.time_s * 2.1 + h1 * 43.0);
                    float s_val = exp(-dot(dd1, dd1) * 150.0) * smoothstep(0.995, 0.9996, h1) * tw1;
                    sb += mix(vec3(0.80, 0.89, 1.0), vec3(1.0, 0.92, 0.80), fract(h1 * 19.7)) * (s_val * star_vis * gap_mask * sharp_w * ctx.star_str);
                }
            }
        }

        vec3 matched_fog = mix(ubo.fog_col_density.rgb, ubo.sky_horizon_cnt.rgb, 0.36);
        sb = mix(sb, matched_fog, smoothstep(0.04, -0.06, dir.y) * 0.80);
        sb = mix(sb, ubo.fog_col_density.rgb * mix(0.76, 0.54, ctx.night_fac), ctx.rain_w * 0.24);
        return max(sb, vec3(0.0));
    }
    vec3 sky = mix(ubo.sky_horizon_cnt.rgb, ubo.sky_zenith_exp.rgb, safe_pow(clamp(dir.y, 0.0, 1.0), 0.65));
    if (dir.y < 0.0) sky = mix(ubo.sky_horizon_cnt.rgb, ubo.fog_col_density.rgb * 0.52, clamp(-dir.y * 4.0, 0.0, 1.0));
    sky = mix(sky, ubo.fog_col_density.rgb * 0.85, ctx.rain_w * 0.42);
    sky += ubo.sun_col_amb.rgb * max(ubo.sun_dir_int.w, 0.3) * (pow14(cos_t) * 0.30 * (1.0 - ctx.rain_w * 0.45));
    return sky;
}

vec2 project_rel_to_uv_clamped(vec3 rel_pos, vec2 uv_scale, vec2 texel_half, out bool valid) {
    vec4 hc = ubo.view_proj * vec4(rel_pos, 1.0);
    if (hc.w <= 0.05) {
        valid = false;
        return vec2(0.0);
    }
    vec3 ndc = hc.xyz / hc.w;
    valid = (ndc.x >= -1.0 && ndc.x <= 1.0 && ndc.y >= -1.0 && ndc.y <= 1.0 && ndc.z >= 0.0 && ndc.z <= 1.0);
    return clamp((ndc.xy * 0.5 + 0.5) * uv_scale, texel_half, uv_scale - texel_half);
}

vec3 reconstruct_rel_pos(vec2 ndc_xy, float d) {
    vec4 wp = ubo.inv_view_proj_rot * vec4(ndc_xy, d, 1.0);
    return wp.xyz / max(abs(wp.w), 1e-5);
}

float linear_z_from_depth(vec4 inv_row3, vec2 ndc_xy, float d) {
    return 1.0 / max(abs(dot(inv_row3, vec4(ndc_xy, d, 1.0))), 1e-5);
}

// Lean 5-tap cross-tent CSM shadow PCF (explicit LOD 0, zero diagonal stipple)
float sample_water_csm_shadow(vec3 rel_pos, float dist, vec3 N, vec3 sun_dir, vec2 csm_inv_sz) {
    if (ubo.flags.x < 0.5) return 1.0;
    if (dist > ubo.cascade_splits.w) return 1.0;

    int c = 3;
    if (dist < ubo.cascade_splits.x) c = 0;
    else if (dist < ubo.cascade_splits.y) c = 1;
    else if (dist < ubo.cascade_splits.z) c = 2;

    vec4 sc = ubo.cascade_vp[c] * vec4(rel_pos, 1.0);
    vec3 proj = sc.xyz / max(sc.w, 1e-5);
    vec2 uv = proj.xy * 0.5 + 0.5;
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0 || proj.z < 0.0 || proj.z > 1.0) return 1.0;

    float base_bias = max(ubo.weather_params.z, 0.0010);
    float bias = max(base_bias * (1.0 - max(dot(N, sun_dir), 0.0)), base_bias * 0.35) * (1.0 + float(c) * 0.52);
    float cmp_d = proj.z - bias;
    vec2 texel = (1.35 + float(c) * 0.45) * csm_inv_sz;
    float layer = float(c);

    float h_c = (cmp_d <= textureLod(u_shadow_cascades, vec3(uv, layer), 0.0).r) ? 4.0 : 0.0;
    float h_n = (cmp_d <= textureLod(u_shadow_cascades, vec3(clamp(uv + vec2(0.0, -texel.y), vec2(0.0), vec2(1.0)), layer), 0.0).r) ? 1.0 : 0.0;
    float h_s = (cmp_d <= textureLod(u_shadow_cascades, vec3(clamp(uv + vec2(0.0,  texel.y), vec2(0.0), vec2(1.0)), layer), 0.0).r) ? 1.0 : 0.0;
    float h_w = (cmp_d <= textureLod(u_shadow_cascades, vec3(clamp(uv + vec2(-texel.x, 0.0), vec2(0.0), vec2(1.0)), layer), 0.0).r) ? 1.0 : 0.0;
    float h_e = (cmp_d <= textureLod(u_shadow_cascades, vec3(clamp(uv + vec2( texel.x, 0.0), vec2(0.0), vec2(1.0)), layer), 0.0).r) ? 1.0 : 0.0;
    float s = (h_c + h_n + h_s + h_w + h_e) * 0.125;
    if (c == 3) s = mix(s, 1.0, smoothstep(ubo.cascade_splits.w * 0.88, ubo.cascade_splits.w, dist));
    return s;
}

float ggx_ndf(float ndh, float roughness) {
    float a = roughness * roughness;
    float a2 = a * a;
    float denom = ndh * ndh * (a2 - 1.0) + 1.0;
    return a2 / max(PI * denom * denom, 1e-6);
}

vec3 eval_water_ggx(vec3 N, vec3 V, vec3 L, vec3 rad, float roughness, float f0_val) {
    float ndl = max(dot(N, L), 0.0);
    if (ndl <= 0.0) return vec3(0.0);
    vec3 H = safe_norm3(V + L, N);
    float ndv = max(dot(N, V), 0.001);
    float ndh = max(dot(N, H), 0.0);
    float hdv = max(dot(H, V), 0.0);

    float D = ggx_ndf(ndh, roughness);
    float k = ((roughness + 1.0) * (roughness + 1.0)) * 0.125;
    float G = (ndv / max(ndv * (1.0 - k) + k, 1e-5)) * (ndl / max(ndl * (1.0 - k) + k, 1e-5));
    float omh = clamp(1.0 - hdv, 0.0, 1.0);
    float omh2 = omh * omh;
    float F = f0_val + (1.0 - f0_val) * (omh2 * omh2 * omh);
    return rad * ((D * G * F) / max(4.0 * ndv * ndl, 0.001) * ndl);
}

// Anisotropic GGX lobe stretched gently along viewer-to-light axis for broken ripple shimmer columns
vec3 eval_water_lamp_streak(vec3 N, vec3 V, vec3 L, vec3 rad, float rough_x, float rough_z, float f0_val) {
    float ndl = max(dot(N, L), 0.0);
    if (ndl <= 0.0) return vec3(0.0);
    vec3 H = safe_norm3(V + L, N);
    float ndv = max(dot(N, V), 0.001);
    float ndh = max(dot(N, H), 0.0);
    float hdv = max(dot(H, V), 0.0);

    vec3 v_hor = safe_norm3(vec3(V.x, 0.0, V.z), vec3(0.0, 0.0, 1.0));
    vec3 B = safe_norm3(v_hor - N * dot(N, v_hor), vec3(0.0, 0.0, 1.0));
    vec3 T = safe_norm3(cross(B, N), vec3(1.0, 0.0, 0.0));

    float ax = max(rough_x * rough_x, 0.0007);
    float az = max(rough_z * rough_z, 0.0038);
    float tdh = dot(T, H);
    float bdh = dot(B, H);
    float d_denom = (tdh * tdh) / (ax * ax) + (bdh * bdh) / (az * az) + ndh * ndh;
    float D = 1.0 / max(PI * ax * az * d_denom * d_denom, 1e-6);

    float omh = clamp(1.0 - hdv, 0.0, 1.0);
    float omh2 = omh * omh;
    float F = f0_val + (1.0 - f0_val) * (omh2 * omh2 * omh);
    float gv = ndv / max(ndv * 0.85 + 0.15, 1e-4);
    float gl = ndl / max(ndl * 0.85 + 0.15, 1e-4);
    return rad * ((D * gv * gl * F) / max(4.0 * ndv * ndl, 0.002) * ndl);
}

void main() {
    vec2 vp_full = max(ubo.fsr_vp.zw, vec2(1.0));
    vec2 vp_scaled = max(ubo.fsr_vp.xy, vec2(1.0));
    vec2 uv_scale = vp_scaled / vp_full;
    vec2 scene_sz = vec2(max(textureSize(u_water_scene, 0), ivec2(1)));
    vec2 scene_texel = 1.0 / scene_sz;
    vec2 texel_half = scene_texel * 0.5;
    ivec2 depth_sz = max(textureSize(u_water_depth, 0), ivec2(1));
    ivec2 px = clamp(ivec2(floor(gl_FragCoord.xy)), ivec2(0), depth_sz - ivec2(1));

    // Pixel world-space footprint hoisted into uniform control flow for Nyquist ripple AA
    vec2 p = in_world_xz;
    float px_world = clamp(length(fwidth(p)), 0.001, 4.0);

    float scene_d = texelFetch(u_water_depth, px, 0).r;
    if (gl_FragCoord.z >= scene_d) {
        discard;
    }

    vec4 inv_row3 = vec4(
        ubo.inv_view_proj_rot[0].w,
        ubo.inv_view_proj_rot[1].w,
        ubo.inv_view_proj_rot[2].w,
        ubo.inv_view_proj_rot[3].w
    );

    vec2 ndc_cur = (gl_FragCoord.xy / vp_scaled) * 2.0 - 1.0;
    vec3 rel_bed = reconstruct_rel_pos(ndc_cur, scene_d);
    float ray_depth = max(length(rel_bed - in_rel_pos), 0.0);
    float vert_depth = max(in_rel_pos.y - rel_bed.y, 0.0);
    if (scene_d >= 0.9999) {
        ray_depth = 8.0;
        vert_depth = 0.78;
    }

    GpuObject3D obj = objects[in_inst_id];
    bool custom_style = (obj.pbr_params.w > 0.5);
    float murk = custom_style ? clamp(obj.pbr_params.x, 0.0, 1.0) : 0.76;
    float foam_mult = custom_style ? max(obj.pbr_params.y, 0.0) : 0.35;
    float wave_sc = custom_style ? max(obj.pbr_params.z, 0.0) : 0.78;

    float t = ubo.cam_world_time.w;
    float dist = length(in_rel_pos);
    float inv_dist = (dist > 1e-5) ? (1.0 / dist) : 0.0;
    vec3 V = (dist > 1e-5) ? (-in_rel_pos * inv_dist) : vec3(0.0, 0.0, 1.0);
    WaterSkyCtx sky_ctx = build_water_sky_ctx();
    vec2 csm_inv_sz = 1.0 / vec2(max(textureSize(u_shadow_cascades, 0).xy, ivec2(1)));
    float rain_w = sky_ctx.rain_w;
    float wall_edge_damp = smoothstep(0.0, 0.85, in_edge_dist_m);
    vec2 cur_fb_uv = clamp(gl_FragCoord.xy / vp_full, texel_half, uv_scale - texel_half);

    // Lean obstacle & bank contact probes (4 cardinal + 2 wake + 4 slope = 10 depth taps max)
    float pier_contact = 0.0;
    float wake_trail = 0.0;
    vec2 bed_grad_w = vec2(0.0);
    float bed_slope = 0.0;
    if (dist < 18.0) {
        float probe_fade = smoothstep(18.0, 5.0, dist);
        vec3 peri_offs[4] = vec3[4](
            vec3(-0.22, 0.0,  0.00),
            vec3( 0.22, 0.0,  0.00),
            vec3( 0.00, 0.0,  0.22),
            vec3( 0.00, 0.0, -0.22)
        );
        for (int k = 0; k < 4; ++k) {
            bool pv;
            vec2 puv = project_rel_to_uv_clamped(in_rel_pos + peri_offs[k], uv_scale, texel_half, pv);
            if (pv) {
                float psd = textureLod(u_water_depth, puv, 0.0).r;
                if (psd < 0.9998) {
                    vec3 pbed = reconstruct_rel_pos((puv / uv_scale) * 2.0 - 1.0, psd);
                    float pd = in_rel_pos.y - pbed.y;
                    if (pd >= -0.95 && pd <= 0.08) {
                        float touch = smoothstep(0.08, -0.02, pd) * smoothstep(-0.95, -0.10, pd);
                        pier_contact = max(pier_contact, touch * probe_fade);
                    }
                }
            }
        }

        if (dist < 13.0) {
            float wake_fade = smoothstep(13.0, 4.0, dist);
            vec3 wake_offs[2] = vec3[2](
                vec3(-0.65, 0.0, -0.24),
                vec3(-0.65, 0.0,  0.24)
            );
            for (int k = 0; k < 2; ++k) {
                bool wv;
                vec2 wuv = project_rel_to_uv_clamped(in_rel_pos + wake_offs[k], uv_scale, texel_half, wv);
                if (wv) {
                    float wsd = textureLod(u_water_depth, wuv, 0.0).r;
                    if (wsd < 0.9998) {
                        vec3 wbed = reconstruct_rel_pos((wuv / uv_scale) * 2.0 - 1.0, wsd);
                        float wd = in_rel_pos.y - wbed.y;
                        if (wd >= -0.90 && wd <= 0.06) {
                            wake_trail = max(wake_trail, smoothstep(0.06, -0.02, wd) * smoothstep(-0.90, -0.08, wd) * wake_fade);
                        }
                    }
                }
            }
        }

        vec2 duv_x = vec2(scene_texel.x * 1.5, 0.0);
        vec2 duv_y = vec2(0.0, scene_texel.y * 1.5);
        vec2 uvr = clamp(cur_fb_uv + duv_x, texel_half, uv_scale - texel_half);
        vec2 uvl = clamp(cur_fb_uv - duv_x, texel_half, uv_scale - texel_half);
        vec2 uvu = clamp(cur_fb_uv + duv_y, texel_half, uv_scale - texel_half);
        vec2 uvd = clamp(cur_fb_uv - duv_y, texel_half, uv_scale - texel_half);
        float sdr = textureLod(u_water_depth, uvr, 0.0).r;
        float sdl = textureLod(u_water_depth, uvl, 0.0).r;
        float sdu = textureLod(u_water_depth, uvu, 0.0).r;
        float sdd = textureLod(u_water_depth, uvd, 0.0).r;
        vec3 pr = (sdr < 0.9998) ? reconstruct_rel_pos((uvr / uv_scale) * 2.0 - 1.0, sdr) : rel_bed;
        vec3 pl = (sdl < 0.9998) ? reconstruct_rel_pos((uvl / uv_scale) * 2.0 - 1.0, sdl) : rel_bed;
        vec3 pu = (sdu < 0.9998) ? reconstruct_rel_pos((uvu / uv_scale) * 2.0 - 1.0, sdu) : rel_bed;
        vec3 pd = (sdd < 0.9998) ? reconstruct_rel_pos((uvd / uv_scale) * 2.0 - 1.0, sdd) : rel_bed;
        vec2 span_x = pr.xz - pl.xz;
        vec2 span_y = pu.xz - pd.xz;
        vec2 raw_g = span_x * ((max(in_rel_pos.y - pr.y, 0.0) - max(in_rel_pos.y - pl.y, 0.0)) / max(dot(span_x, span_x), 0.002))
                   + span_y * ((max(in_rel_pos.y - pu.y, 0.0) - max(in_rel_pos.y - pd.y, 0.0)) / max(dot(span_y, span_y), 0.002));
        float raw_l = length(raw_g);
        bed_slope = min(raw_l, 3.5);
        if (raw_l > 1e-4) bed_grad_w = raw_g * (bed_slope / raw_l);
    }

    // Subtle macro swell (0.14 avoids parallel bridge reflection striping across stretched canal quads)
    vec3 g_n_raw = safe_norm3(in_gerstner_n, vec3(0.0, 1.0, 0.0));
    vec3 g_n = safe_norm3(mix(vec3(0.0, 1.0, 0.0), g_n_raw, 0.14), vec3(0.0, 1.0, 0.0));
    vec3 g_t = safe_norm3(in_gerstner_t - g_n * dot(g_n, in_gerstner_t), vec3(1.0, 0.0, 0.0));
    vec3 g_b = safe_norm3(cross(g_t, g_n), vec3(0.0, 0.0, 1.0));

    // Wind gust vs calm shelter patches (sheltered edges read dark & glassy, mid-channel rippled)
    float gust_raw = noised2(p * 0.095 + vec2(-t * 0.05, t * 0.024)).x;
    float bank_shelter = smoothstep(0.04, 0.55, vert_depth) * (1.0 - pier_contact * 0.45);
    float wind_patch = clamp(gust_raw * mix(0.32, 1.0, bank_shelter), 0.0, 1.0);
    float wind_var = mix(0.45, 1.45, wind_patch);
    float depth_damp = smoothstep(0.0, 0.05, vert_depth) * mix(0.35, 1.0, wall_edge_damp);
    float rip_amp = mix(0.024, 0.044, clamp(wave_sc, 0.0, 1.35)) * depth_damp * wind_var * (1.0 + rain_w * 0.42);

    // Tight high-frequency urban capillary spectrum (4 non-aligned layers, ~60% faster noise ALU)
    float aa_0 = smoothstep(1.30, 0.22, px_world * 0.85);
    float aa_1 = smoothstep(0.95, 0.16, px_world * 2.40);
    float aa_2 = smoothstep(0.70, 0.12, px_world * 7.20);
    float aa_3 = smoothstep(0.48, 0.12, px_world * 20.0);

    vec3 o0 = flow_noise_dual(p * vec2(0.88, 0.96), CANAL_FLOW * vec2(0.88, 0.96) * 0.62, t, 12.0);
    vec3 o1 = (aa_1 > 0.02) ? flow_noise_dual((ROT_B * p) * 2.40, (ROT_B * CANAL_FLOW) * 1.15 + vec2(-0.10, 0.14), t, 8.0) : vec3(0.5, 0.0, 0.0);
    vec2 g2 = (aa_2 > 0.02) ? noised2((ROT_C * p) * 7.20 - (ROT_C * CANAL_FLOW) * t * 0.95 + vec2(t * 0.18, -t * 0.23)).yz : vec2(0.0);
    vec2 g3 = (aa_3 > 0.02) ? noised2((ROT_D * p) * 16.50 - (ROT_D * CANAL_FLOW) * t * 1.25 + vec2(-t * 0.34, t * 0.27)).yz : vec2(0.0);

    // Subtle urban hydrocarbon slick patches that damp high-frequency capillaries slightly
    float oil_raw = noised2(p * 0.26 - CANAL_FLOW * t * 0.18 + vec2(o0.x * 0.45, -o0.x * 0.32)).x;
    float oil_eddy = clamp(oil_raw + pier_contact * 0.10 + smoothstep(0.20, 0.02, vert_depth) * 0.05, 0.0, 1.0);
    float oil_mask = smoothstep(0.58, 0.84, oil_eddy) * smoothstep(0.015, 0.09, vert_depth);

    // Dominant isotropic high-frequency capillary weighting breaks lamp lines and bridge arches organically
    vec2 g_world = o0.yz * (0.09 * aa_0)
                 + (transpose(ROT_B) * o1.yz) * (0.35 * aa_1 * (1.0 - 0.30 * oil_mask))
                 + (transpose(ROT_C) * g2) * (0.35 * aa_2 * (1.0 - 0.58 * oil_mask))
                 + (transpose(ROT_D) * g3) * (0.21 * aa_3 * (1.0 - 0.76 * oil_mask));

    float filtered_loss = 0.34 * (1.0 - aa_1) + 0.32 * (1.0 - aa_2) + 0.20 * (1.0 - aa_3);
    float toksvig_var = filtered_loss * rip_amp * 2.4;
    vec2 slope_xz = g_world * rip_amp;

    // Gentle shoreline capillary interference & downstream wake deflection
    float dist_aa = smoothstep(18.0, 5.0, dist);
    float shore_rip_mask = clamp(smoothstep(0.18, 0.012, vert_depth) * smoothstep(0.08, 0.34, bed_slope) + pier_contact * 0.70, 0.0, 1.0);
    if (shore_rip_mask > 0.02 && dist < 18.0) {
        vec2 slope_dir = (bed_slope > 0.02) ? (bed_grad_w / bed_slope) : vec2(0.0, 1.0);
        slope_xz += slope_dir * (cos(vert_depth * 44.0 - t * 2.8 + o0.x * 2.0) * shore_rip_mask * 0.016 * dist_aa * aa_1);
    }
    if (wake_trail > 0.02 && dist < 13.0) {
        vec2 wn = safe_norm2(vec2(0.45, 0.89), vec2(0.0, 1.0));
        slope_xz += wn * (cos(dot(p, wn) * 18.0 - t * 3.8 + o0.x * 1.4) * wake_trail * 0.022 * dist_aa * aa_1);
    }

    // Crisp raindrop ripple packets advected downstream (skipped when dry or distant)
    float rain_vis = (rain_w > 0.03) ? (smoothstep(22.0, 2.5, dist) * rain_w * smoothstep(0.50, 0.10, px_world * 2.6)) : 0.0;
    float rain_glint_boost = 0.0;
    if (rain_vis > 0.02) {
        vec2 r_grad = compute_rain_ripples(p, t, rain_w);
        slope_xz += r_grad * (0.042 * rain_vis);
        rain_glint_boost = clamp(length(r_grad) * rain_vis * 2.0, 0.0, 1.0);
    }

    vec3 local_n = safe_norm3(vec3(-slope_xz.x, 1.0, -slope_xz.y), vec3(0.0, 1.0, 0.0));
    vec3 N = safe_norm3(g_t * local_n.x + g_n * local_n.y + g_b * local_n.z, vec3(0.0, 1.0, 0.0));

    vec3 L = sky_ctx.sun_d;
    if (dot(N, V) < 0.0) {
        // Submerged underside view: Snell's window + murky charcoal-slate TIR fog
        vec3 N_sub = -N;
        float cos_i = clamp(dot(N_sub, V), 0.001, 1.0);
        float eta = 1.3333;
        float sin2_t = eta * eta * (1.0 - cos_i * cos_i);
        vec3 hor_irr_u = sample_skybox_dir(safe_norm3(vec3(L.x, 0.25, L.z), vec3(0.0, 0.25, 1.0)), 2.5, sky_ctx);
        vec3 tir_col = mix(vec3(0.006, 0.008, 0.007), hor_irr_u * 0.08, 0.30);
        vec3 air_col = tir_col;
        float tir_f = 1.0;
        if (sin2_t < 1.0) {
            vec3 T_air = refract(-V, N_sub, eta);
            if (dot(T_air, T_air) > 1e-6) {
                T_air = safe_norm3(T_air, vec3(0.0, 1.0, 0.0));
                T_air.y = max(T_air.y, 0.02);
                air_col = sample_skybox_dir(safe_norm3(T_air, vec3(0.0, 1.0, 0.0)), 0.45, sky_ctx);
                if (scene_d < 0.9998) air_col = mix(air_col, textureLod(u_water_scene, cur_fb_uv, 0.0).rgb * 0.85, 0.42);
                float omc = clamp(1.0 - cos_i, 0.0, 1.0);
                float omc2 = omc * omc;
                tir_f = clamp(0.02 + 0.98 * (omc2 * omc2 * omc) + smoothstep(0.76, 1.0, sin2_t) * 0.65, 0.02, 1.0);
            }
        }
        float sub_fog = clamp(1.0 - exp(-dist * max(ubo.fog_col_density.w * 3.0, 0.09)), 0.0, 0.90);
        vec3 sub_out = mix(mix(air_col, tir_col, tir_f), vec3(0.007, 0.009, 0.008) + hor_irr_u * 0.04, sub_fog);
        out_hdr = vec4(sanitize_hdr(sub_out), smoothstep(0.0, 0.036, max(dist, 0.0)));
        return;
    }

    float ndotv = max(dot(N, V), 0.001);
    // Strict physical dielectric Schlick Fresnel (IOR 1.333 => F0 = 0.02, zero artificial mirror lift)
    float f0_water = mix(0.020, 0.028, oil_mask * 0.40);
    float omv = clamp(1.0 - ndotv, 0.0, 1.0);
    float omv2 = omv * omv;
    float fresnel = f0_water + (1.0 - f0_water) * (omv2 * omv2 * omv);

    // Subtle capillary roughness keeps sky & bridge reflections softly broken, never mirror-plastic
    float rough_patch = mix(0.024, 0.088, wind_patch);
    float micro_rough = safe_sqrt(clamp(
        rough_patch * rough_patch + toksvig_var * toksvig_var + rain_w * rain_w * 0.0018 + murk * 0.0004,
        0.0008, 0.115
    ));
    micro_rough = mix(micro_rough, micro_rough * 0.58, oil_mask * 0.58);
    float glint_rough = clamp(micro_rough * 0.46 - rain_glint_boost * 0.008, 0.015, 0.072);

    vec3 R = reflect(-V, N);
    float r_floor = mix(0.020, 0.040, clamp(ndotv, 0.0, 1.0));
    if (R.y < r_floor) {
        R = safe_norm3(vec3(R.x, r_floor + abs(R.y) * 0.30, R.z), vec3(0.0, 1.0, 0.0));
    }

    float shadow_surf = sample_water_csm_shadow(in_rel_pos, dist, N, L, csm_inv_sz);

    float sky_lod = mix(0.32, 2.35, clamp(micro_rough * 6.5, 0.0, 1.0));
    vec3 sky_refl = sample_skybox_dir(R, sky_lod, sky_ctx);
    sky_refl *= mix(0.76, 0.94, smoothstep(0.0, 0.24, R.y)) * mix(0.78, 1.0, shadow_surf);

    // Fast distance-tiered adaptive SSR (16..28 steps, max 2 substeps, 5-step binary refine,
    // 5-tap cross filter with sky fallback): ~3.5x faster with clean artifact-free silhouettes.
    vec3 ssr_col = sky_refl;
    float ssr_hit = 0.0;
    vec2 hit_uv = vec2(0.0);
    float hit_w_final = 1.0;
    float refl_ray_dist = 50.0;
    vec2 refl_screen_dir = vec2(0.0, 1.0);

    if (fresnel >= 0.035 && dist < 82.0) {
        vec3 P0 = in_rel_pos + R * 0.04;
        vec4 c0 = ubo.view_proj * vec4(P0, 1.0);
        if (c0.w <= 0.06) {
            P0 = in_rel_pos;
            c0 = ubo.view_proj * vec4(P0, 1.0);
        }
        vec4 cd = ubo.view_proj * vec4(R, 0.0);

        if (c0.w > 0.05) {
            float t_max = 82.0;
            if (cd.w < -1e-6) t_max = min(t_max, max((0.10 - c0.w) / cd.w, 0.0));
            { float a = c0.x + 1.02 * c0.w; float b = cd.x + 1.02 * cd.w; if (a >= 0.0 && b < -1e-6) t_max = min(t_max, -a / b); }
            { float a = 1.02 * c0.w - c0.x; float b = 1.02 * cd.w - cd.x; if (a >= 0.0 && b < -1e-6) t_max = min(t_max, -a / b); }
            { float a = c0.y + 1.02 * c0.w; float b = cd.y + 1.02 * cd.w; if (a >= 0.0 && b < -1e-6) t_max = min(t_max, -a / b); }
            { float a = 1.02 * c0.w - c0.y; float b = 1.02 * cd.w - cd.y; if (a >= 0.0 && b < -1e-6) t_max = min(t_max, -a / b); }
            if (c0.z >= 0.0 && cd.z < -1e-6) t_max = min(t_max, -c0.z / cd.z);
            { float a = c0.w - c0.z; float b = cd.w - cd.z; if (a >= 0.0 && b < -1e-6) t_max = min(t_max, -a / b); }

            if (t_max > 0.08) {
                vec4 c1 = c0 + cd * t_max;
                vec3 ndc0 = c0.xyz / c0.w;
                vec3 ndc1 = c1.xyz / c1.w;
                float inv_w0 = 1.0 / c0.w;
                float inv_w1 = 1.0 / c1.w;
                vec2 uv0 = (ndc0.xy * 0.5 + 0.5) * uv_scale;
                vec2 uv1 = (ndc1.xy * 0.5 + 0.5) * uv_scale;
                vec2 ray_delta_uv = uv1 - uv0;
                float ray_px_len = length(ray_delta_uv * vp_full);
                refl_screen_dir = safe_norm2(ray_delta_uv, vec2(0.0, 1.0));

                int ssr_steps = (dist < 24.0) ? 28 : ((dist < 56.0) ? 22 : 16);
                int max_sub = (dist < 28.0) ? 2 : 1;
                float ssr_jit = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));
                float prev_a = 0.0;
                float prev_ray_w = 1.0 / max(inv_w0, 1e-5);
                float prev_err_w = -1.0;
                bool found_cand = false;

                for (int i = 0; i < 28; ++i) {
                    if (i >= ssr_steps) break;
                    float s = (float(i) + 0.15 + 0.70 * ssr_jit) / float(ssr_steps);
                    float a = clamp(s * (0.45 + 0.55 * s), 0.0, 1.0);
                    float step_px = abs(a - prev_a) * ray_px_len;
                    int sub_n = (max_sub > 1 && step_px > 9.0) ? 2 : 1;
                    float sub_prev = prev_a;
                    float sub_prev_w = prev_ray_w;

                    for (int sub = 1; sub <= 2; ++sub) {
                        if (sub > sub_n) break;
                        float ca = mix(prev_a, a, float(sub) / float(sub_n));
                        vec3 cndc = mix(ndc0, ndc1, ca);
                        float ray_w = 1.0 / max(mix(inv_w0, inv_w1, ca), 1e-5);
                        if (abs(cndc.x) > 1.01 || abs(cndc.y) > 1.01 || cndc.z < 0.0 || cndc.z > 1.0) {
                            prev_err_w = -1.0;
                            sub_prev = ca;
                            sub_prev_w = ray_w;
                            continue;
                        }
                        vec2 suv = clamp((cndc.xy * 0.5 + 0.5) * uv_scale, texel_half, uv_scale - texel_half);
                        float sd = textureLod(u_water_depth, suv, 0.0).r;
                        float step_w = max(abs(ray_w - sub_prev_w), 0.04);

                        float cur_err_w = -1.0;
                        if (sd < 0.9998) {
                            float hit_w = linear_z_from_depth(inv_row3, cndc.xy, sd);
                            cur_err_w = ray_w - hit_w;
                            float coarse_thick = clamp(0.28 + hit_w * 0.032 + step_w * 1.65, 0.28, 9.5);
                            if (prev_err_w <= 0.05 && cur_err_w > 0.0 && cur_err_w < coarse_thick) {
                                float lo = sub_prev;
                                float hi = ca;
                                float err_lo = prev_err_w;
                                float err_hi = cur_err_w;
                                for (int b = 0; b < 5; ++b) {
                                    float mid = 0.5 * (lo + hi);
                                    vec3 mndc = mix(ndc0, ndc1, mid);
                                    vec2 muv = clamp((mndc.xy * 0.5 + 0.5) * uv_scale, texel_half, uv_scale - texel_half);
                                    float msd = textureLod(u_water_depth, muv, 0.0).r;
                                    bool m_hit = false;
                                    float m_err = -1.0;
                                    if (msd < 0.9998 && mndc.z > msd) {
                                        m_err = (1.0 / max(mix(inv_w0, inv_w1, mid), 1e-5)) - linear_z_from_depth(inv_row3, mndc.xy, msd);
                                        if (m_err >= -0.025 && m_err < coarse_thick) m_hit = true;
                                    }
                                    if (m_hit) { hi = mid; err_hi = m_err; }
                                    else { lo = mid; err_lo = m_err; }
                                }

                                float a_final = hi;
                                float err_span = err_hi - err_lo;
                                if (err_lo < 0.0 && err_hi > 0.0 && abs(err_lo) < coarse_thick * 1.4 && err_span > 1e-4) {
                                    float a_lin = mix(lo, hi, clamp(-err_lo / err_span, 0.0, 1.0));
                                    vec3 lndc = mix(ndc0, ndc1, a_lin);
                                    vec2 luv = clamp((lndc.xy * 0.5 + 0.5) * uv_scale, texel_half, uv_scale - texel_half);
                                    float lsd = textureLod(u_water_depth, luv, 0.0).r;
                                    if (lsd < 0.9998) {
                                        float l_err = (1.0 / max(mix(inv_w0, inv_w1, a_lin), 1e-5)) - linear_z_from_depth(inv_row3, lndc.xy, lsd);
                                        if (l_err > -0.035 && l_err < coarse_thick) a_final = a_lin;
                                    }
                                }

                                float rw_lo = 1.0 / max(mix(inv_w0, inv_w1, lo), 1e-5);
                                float rw_hi = 1.0 / max(mix(inv_w0, inv_w1, hi), 1e-5);
                                vec3 fndc = mix(ndc0, ndc1, a_final);
                                vec2 fuv = clamp((fndc.xy * 0.5 + 0.5) * uv_scale, texel_half, uv_scale - texel_half);
                                float fsd = textureLod(u_water_depth, fuv, 0.0).r;
                                if (fsd < 0.9998) {
                                    float f_rw = 1.0 / max(mix(inv_w0, inv_w1, a_final), 1e-5);
                                    float f_hw = linear_z_from_depth(inv_row3, fndc.xy, fsd);
                                    float depth_err = f_rw - f_hw;
                                    float fine_thick = clamp(0.18 + f_hw * 0.024 + max(abs(rw_hi - rw_lo), 0.015) * 1.45, 0.18, 1.15);
                                    if (depth_err > -0.035 && depth_err < fine_thick) {
                                        vec3 hit_rel = reconstruct_rel_pos(fndc.xy, fsd);
                                        float r_dist = length(hit_rel - in_rel_pos);
                                        float y_above = hit_rel.y - in_rel_pos.y;
                                        if (r_dist > 0.12 && y_above > 0.02) {
                                            refl_ray_dist = r_dist;
                                            float thick_conf = 1.0 - smoothstep(fine_thick * 0.30, fine_thick, depth_err);
                                            vec2 norm_uv = fuv / max(uv_scale, vec2(1e-4));
                                            vec2 edge = smoothstep(vec2(0.0), vec2(0.095, 0.085), norm_uv)
                                                      * smoothstep(vec2(0.0), vec2(0.095, 0.085), vec2(1.0) - norm_uv);
                                            float dist_fade = smoothstep(82.0, 26.0, refl_ray_dist) * smoothstep(82.0, 56.0, dist);
                                            ssr_hit = clamp(edge.x * edge.y * dist_fade * thick_conf * smoothstep(0.02, 0.16, y_above), 0.0, 1.0);
                                            hit_uv = fuv;
                                            hit_w_final = f_hw;
                                            found_cand = true;
                                            break;
                                        }
                                    }
                                }
                            }
                        }
                        prev_err_w = cur_err_w;
                        sub_prev = ca;
                        sub_prev_w = ray_w;
                    }
                    if (found_cand) break;
                    prev_a = a;
                    prev_ray_w = 1.0 / max(mix(inv_w0, inv_w1, a), 1e-5);
                }
            }
        }
    }

    if (ssr_hit > 0.01) {
        vec2 ruv = clamp(hit_uv, scene_texel * 1.5, uv_scale - scene_texel * 1.5);
        vec3 center_c = min(textureLod(u_water_scene, ruv, 0.0).rgb, vec3(7.5));
        float center_luma = dot(center_c, vec3(0.2126, 0.7152, 0.0722));
        center_c /= (1.0 + max(center_luma - 2.4, 0.0) * 0.30);

        float chop_blur = length(slope_xz) * 32.0 + micro_rough * 22.0;
        float blur_along = clamp(0.82 + refl_ray_dist * 0.038 + chop_blur, 0.82, 4.80);
        float blur_cross = clamp(0.55 + refl_ray_dist * 0.018 + chop_blur * 0.50, 0.55, 2.35);
        vec2 refl_perp = vec2(-refl_screen_dir.y, refl_screen_dir.x);

        vec2 filter_offs[4] = vec2[4](
            refl_screen_dir * blur_along,
            -refl_screen_dir * blur_along,
            refl_perp * blur_cross,
            -refl_perp * blur_cross
        );
        float filter_g[4] = float[4](0.78, 0.78, 0.58, 0.58);

        float center_kw = 1.0 / (1.0 + center_luma * 0.28);
        vec3 accum_c = center_c * center_kw;
        float accum_w = center_kw;
        float valid_frac = 1.0;
        float depth_tol = clamp(0.40 + hit_w_final * 0.075, 0.40, 2.0);

        for (int k = 0; k < 4; ++k) {
            vec2 suv_k = clamp(ruv + filter_offs[k] * scene_texel, texel_half, uv_scale - texel_half);
            float tap_d = textureLod(u_water_depth, suv_k, 0.0).r;
            if (tap_d >= 0.9998) {
                accum_c += sky_refl * (filter_g[k] * 0.35);
                accum_w += filter_g[k] * 0.35;
                continue;
            }
            float tap_w = linear_z_from_depth(inv_row3, (suv_k / uv_scale) * 2.0 - 1.0, tap_d);
            float d_diff = abs(tap_w - hit_w_final);
            if (d_diff > depth_tol * 2.4) {
                valid_frac -= 0.16;
                continue;
            }
            vec3 tap_c = min(textureLod(u_water_scene, suv_k, 0.0).rgb, vec3(7.5));
            float tap_luma = dot(tap_c, vec3(0.2126, 0.7152, 0.0722));
            tap_c /= (1.0 + max(tap_luma - 2.4, 0.0) * 0.30);
            float w = filter_g[k] * exp(-d_diff / depth_tol) / (1.0 + tap_luma * 0.28);
            accum_c += tap_c * w;
            accum_w += w;
        }
        ssr_col = mix(sky_refl, accum_c / max(accum_w, 1e-4), clamp(ssr_hit * clamp(valid_frac, 0.36, 1.0), 0.0, 0.92));
    }

    // Reuse time-of-day irradiance weights from hoisted sky_ctx
    float dusk_fac = sky_ctx.dusk_fac;
    float day_fac = sky_ctx.day_fac;
    float night_fac = sky_ctx.night_fac;
    float twilight_w = clamp(dusk_fac * 0.78 + night_fac, 0.0, 1.0);

    // Restrained ambient irradiance keeps deep urban canal water dark & moody
    vec3 sky_hemi_irr = (ubo.cam_delta_ibl.w > 0.5)
        ? max(textureLod(u_ibl_irradiance, vec3(0.0, 1.0, 0.0), 0.0).rgb, vec3(0.0))
        : sample_skybox_dir(vec3(0.0, 0.85, 0.52), 3.4, sky_ctx);
    vec3 amb_irr = ubo.amb_col_fog_start.rgb * max(ubo.sun_col_amb.w, 0.15);
    vec3 indirect_irr = amb_irr * 0.42 + sky_hemi_irr * 0.22 + ubo.fog_col_density.rgb * 0.06;
    vec3 sun_irr = ubo.sun_col_amb.rgb * ubo.sun_dir_int.w;
    vec3 water_irr = indirect_irr * mix(0.50, 1.0, shadow_surf)
                   + sun_irr * (0.02 + 0.10 * max(dot(N, L), 0.0) * shadow_surf);

    // Clean single-tap Snell refraction (murky urban silt does not split crisp prisms)
    vec3 T_refr = refract(-V, N, 0.75);
    vec3 T_macro = refract(-V, vec3(0.0, 1.0, 0.0), 0.75);
    float refr_fade = smoothstep(0.0, 0.08, vert_depth);
    bool refr_v;
    vec2 refr_uv = project_rel_to_uv_clamped(rel_bed + (T_refr - T_macro) * clamp(vert_depth * 0.85, 0.0, 0.30) * refr_fade, uv_scale, texel_half, refr_v);
    if (!refr_v) refr_uv = cur_fb_uv;

    float refr_d = textureLod(u_water_depth, refr_uv, 0.0).r;
    if (refr_d <= gl_FragCoord.z || (refr_d >= 0.9999 && scene_d < 0.9999)) {
        refr_uv = cur_fb_uv;
        refr_d = scene_d;
    }
    vec3 bed_hdr = textureLod(u_water_scene, refr_uv, 0.0).rgb;

    vec3 rel_bed_refr = (refr_d < 0.9998) ? reconstruct_rel_pos((refr_uv / uv_scale) * 2.0 - 1.0, refr_d) : rel_bed;
    float bed_depth = (refr_d < 0.9998) ? max(in_rel_pos.y - rel_bed_refr.y, 0.0) : vert_depth;
    float refr_ray_depth = (refr_d < 0.9998) ? max(length(rel_bed_refr - in_rel_pos), 0.0) : ray_depth;

    // Fast, subtle sunlit shallow shimmer (skipped when overcast, grazing Fresnel > 0.85, or deep > 1.2m)
    float sun_caustic_vis = day_fac * smoothstep(0.22, 0.55, L.y) * (1.0 - rain_w * 0.85) * (1.0 - murk * 0.78);
    if (sun_caustic_vis > 0.04 && fresnel < 0.85 && refr_d < 0.9998 && dist < 18.0 && bed_depth < 1.20 && bed_depth > 0.03) {
        float sun_gate = smoothstep(0.32, 0.90, sample_water_csm_shadow(rel_bed_refr, length(rel_bed_refr), vec3(0.0, 1.0, 0.0), L, csm_inv_sz));
        if (sun_gate > 0.04) {
            vec3 world_bed = rel_bed_refr + ubo.cam_world_time.xyz;
            vec2 c_proj = world_bed.xz - world_bed.y * (L.xz / max(abs(L.y), 0.35));
            float sh = fast_shallow_caustic(c_proj, t);
            float c_fade = exp(-bed_depth * 2.8) * smoothstep(0.03, 0.16, bed_depth) * smoothstep(18.0, 5.0, dist);
            bed_hdr += sun_irr * vec3(0.95, 0.92, 0.78) * (sh * sun_gate * sun_caustic_vis * c_fade * 0.075);
        }
    }

    // Two-stage Beer-Lambert murky urban storm-drainage absorption (R~G<B => charcoal-umber-slate, zero cartoon green!)
    float optical_depth = mix(refr_ray_depth, bed_depth, 0.40);
    vec3 sigma_shallow = mix(vec3(1.85, 1.95, 2.35), vec3(2.90, 2.85, 3.35), murk);
    vec3 sigma_deep = mix(vec3(3.10, 3.20, 3.70), vec3(4.80, 4.70, 5.40), murk);
    float deep_stage = smoothstep(0.08, 0.65, optical_depth);
    vec3 transmit = mix(
        exp(-optical_depth * sigma_shallow),
        exp(-0.34 * sigma_shallow - max(optical_depth - 0.34, 0.0) * sigma_deep),
        deep_stage
    );

    // Desaturated dark charcoal-umber-slate water body (very subtle silt warmth in shallows)
    vec3 lin_base = custom_style ? fast_srgb_to_lin(max(obj.base_color.rgb, vec3(0.015))) : vec3(0.012, 0.013, 0.011);
    vec3 tint_hue = lin_base / max(max(lin_base.r, max(lin_base.g, lin_base.b)), 0.01);
    vec3 shallow_silt = mix(vec3(0.018, 0.018, 0.014), vec3(0.024, 0.022, 0.016), clamp(murk + pier_contact * 0.25, 0.0, 1.0)) * mix(vec3(1.0), tint_hue, 0.06);
    vec3 deep_body = mix(vec3(0.0046, 0.0052, 0.0048), vec3(0.0036, 0.0041, 0.0038), murk) * mix(vec3(1.0), tint_hue, 0.05);
    shallow_silt *= mix(vec3(1.0), vec3(0.56, 0.57, 0.58), twilight_w);
    deep_body *= mix(vec3(1.0), vec3(0.50, 0.52, 0.54), twilight_w);
    vec3 scatter_albedo = mix(shallow_silt, deep_body, deep_stage);

    // Deep wet-edge darkening collar seats concrete steps, piers, crates, and pallets firmly in water
    float obj_ao = 1.0 - clamp(pier_contact * 0.46 + smoothstep(0.14, 0.0, vert_depth) * smoothstep(0.08, 0.42, bed_slope) * 0.36, 0.0, 0.54);
    vec3 shadow_floor = mix(vec3(0.0018, 0.0020, 0.0019), vec3(0.0026, 0.0029, 0.0027), shadow_surf) * (1.0 - night_fac * 0.35);
    vec3 water_volume = max(scatter_albedo * water_irr * obj_ao, shadow_floor * obj_ao);
    bed_hdr *= mix(1.0, obj_ao, 0.85);

    // Ultra-subtle warm-olive forward scatter strictly looking toward low sun through thin crests
    vec3 H_sss = safe_norm3(L + N * 0.45, L);
    float fwd_scatter = pow5(max(dot(V, -H_sss), 0.0));
    float crest_thin = clamp(max(in_wave_h * 12.0, 0.0) + max(1.0 - in_jacobian, 0.0) * 0.45, 0.0, 1.0);
    vec3 sss_col = vec3(0.028, 0.026, 0.016) * sun_irr * shadow_surf * clamp(day_fac + dusk_fac * 0.9, 0.0, 1.0)
                 * (fwd_scatter * (0.10 + 0.22 * crest_thin)) * (1.0 - murk * 0.45) * obj_ao;

    // Anisotropic grazing solar & streetlamp shimmer broken tightly by capillary micro-ripples
    vec3 sun_rad = sun_irr * shadow_surf;
    float low_sun = smoothstep(0.60, 0.10, L.y);
    float sun_rx = clamp(micro_rough * 0.65, 0.014, 0.056);
    float sun_rz = clamp(micro_rough * mix(2.2, 4.2, wind_patch) + 0.042, 0.058, 0.24);
    vec3 spec_glints = eval_water_ggx(N, V, L, sun_rad, micro_rough, f0_water) * 0.52
                     + eval_water_ggx(N, V, L, sun_rad, glint_rough, f0_water) * (0.88 - murk * 0.22)
                     + eval_water_lamp_streak(N, V, L, sun_rad, sun_rx, sun_rz, f0_water) * (0.28 + 0.52 * low_sun) * (1.0 - rain_w * 0.35);
    vec3 pt_water_scatter = vec3(0.0);
    vec3 pt_foam_irr = vec3(0.0);

    uint total_lights = uint(clamp(ubo.sky_horizon_cnt.w, 0.0, 1024.0));
    uint tile_cols = uint(max(ubo.tile_params.x, 0.0));
    uint tile_rows = uint(max(ubo.tile_params.y, 0.0));
    if (total_lights > 0u && tile_cols > 0u && tile_rows > 0u) {
        float streak_rx = clamp(micro_rough * 0.68, 0.016, 0.060);
        float streak_rz = clamp(micro_rough * mix(2.8, 4.8, wind_patch) + 0.056, 0.076, 0.28);
        uint tx = min(uint(max(gl_FragCoord.x, 0.0)) >> 5u, tile_cols - 1u);
        uint ty = min(uint(max(gl_FragCoord.y, 0.0)) >> 5u, tile_rows - 1u);
        uint tile_idx = ty * tile_cols + tx;
        uint tile_cnt = min(light_tiles[tile_idx].count, 63u);
        for (uint ti = 0u; ti < tile_cnt; ++ti) {
            uint li = light_tiles[tile_idx].indices[ti];
            if (li >= total_lights) continue;
            GpuPointLight3D lgt = lights[li];
            if (lgt.params.y < 0.5) continue;
            vec3 to_l = lgt.pos_rad.xyz - in_rel_pos;
            float rad = max(lgt.pos_rad.w, 0.1);
            float ld2 = dot(to_l, to_l);
            if (ld2 >= rad * rad) continue;
            float inv_ld = inversesqrt(max(ld2, 1e-6));
            float ld = ld2 * inv_ld;
            vec3 ldir = to_l * inv_ld;
            float att_lin = clamp(1.0 - ld / rad, 0.0, 1.0);
            float att = att_lin * att_lin;
            if (lgt.dir_spot.w < 1.2) {
                float cd_spot = dot(-ldir, safe_norm3(lgt.dir_spot.xyz, vec3(0.0, -1.0, 0.0)));
                att *= clamp((cd_spot - lgt.dir_spot.w) / max(lgt.params.x - lgt.dir_spot.w, 0.01), 0.0, 1.0);
            }
            vec3 pt_rad = lgt.col_int.rgb * lgt.col_int.w * att;
            spec_glints += min(
                eval_water_lamp_streak(N, V, ldir, pt_rad, streak_rx, streak_rz, f0_water) * 1.15
                + eval_water_ggx(N, V, ldir, pt_rad, glint_rough, f0_water) * 0.58,
                vec3(5.5)
            );
            pt_water_scatter += pt_rad * clamp(dot(N, ldir) * 0.65 + 0.35, 0.0, 1.0);
            pt_foam_irr += pt_rad * max(dot(g_n, ldir), 0.16);
        }
    }

    water_volume += scatter_albedo * min(pt_water_scatter, vec3(5.0)) * (0.14 + 0.16 * murk);
    vec3 under_hdr = mix(water_volume, bed_hdr, transmit) + sss_col;

    // Restrained hydrocarbon thin-film oil sheen at grazing angles
    float film_d = mix(260.0, 520.0, fract(oil_eddy * 1.85));
    float opd = 2.0 * 1.46 * film_d * safe_sqrt(max(1.0 - (1.0 - ndotv * ndotv) / (1.46 * 1.46), 0.14));
    vec3 irid_raw = 0.5 + 0.5 * cos((2.0 * PI * opd) / vec3(645.0, 535.0, 460.0));
    vec3 oil_irid = mix(vec3(dot(irid_raw, vec3(0.2126, 0.7152, 0.0722))), irid_raw, 0.22);
    float oil_grazing = oil_mask * safe_pow(max(1.0 - ndotv, 0.0), 1.9) * 0.14;
    vec3 ssr_oil = ssr_col * mix(vec3(1.0), vec3(0.86) + oil_irid * 0.30, oil_grazing)
                 + oil_irid * (sky_refl * 0.07 + sun_rad * 0.015) * oil_grazing;

    // Pure physical Schlick Fresnel weight (zero artificial mirror floor!)
    vec3 col = mix(under_hdr, ssr_oil * mix(0.68, 1.0, obj_ao), clamp(fresnel, 0.02, 0.94)) + spec_glints * obj_ao;

    // Sparse, heavily broken organic grime & dark wet-edge contact (ZERO bright painted waterline collar)
    vec2 flow_uv = p - CANAL_FLOW * t * 0.42;
    float scum_low = noised2(flow_uv * 2.4 + vec2(0.0, t * 0.08)).x;
    float scum_hi = noised2(flow_uv * 8.8 - vec2(t * 0.16, -scum_low * 0.8)).x;
    float scum_break = smoothstep(0.56, 0.92, scum_low * 0.52 + scum_hi * 0.48);

    float slope_mask = smoothstep(0.06, 0.30, bed_slope);
    float shore_feather = smoothstep(0.001, 0.016, vert_depth);
    float bank_grime = smoothstep(0.065, 0.006, vert_depth) * shore_feather * (0.40 + 0.60 * slope_mask);
    float obj_grime = (pier_contact * 0.46 + wake_trail * 0.16) * scum_break;
    float foam_scale = clamp(0.32 + foam_mult * 0.45, 0.18, 0.65);
    float foam_amt = clamp((bank_grime * scum_break + obj_grime) * foam_scale, 0.0, 0.22);

    // Wet concrete darkening right at contact edge + faint razor-thin meniscus reflection glint
    float meniscus_dark = clamp(smoothstep(0.11, 0.002, vert_depth) * (0.42 + 0.58 * slope_mask) + pier_contact * 0.42, 0.0, 0.56);
    float meniscus_rim = smoothstep(0.003, 0.012, vert_depth) * smoothstep(0.028, 0.012, vert_depth) * (slope_mask + pier_contact * 0.72) * scum_low;
    col = col * (1.0 - meniscus_dark * 0.36) + (sky_refl * 0.50 + pt_foam_irr * 0.08) * (meniscus_rim * 0.12);

    vec3 scum_albedo = mix(vec3(0.060, 0.062, 0.052), vec3(0.132, 0.130, 0.116), scum_hi);
    vec3 foam_lit = scum_albedo * ((amb_irr * 0.58 + sky_hemi_irr * 0.34 + ubo.fog_col_density.rgb * 0.08) * mix(0.75, 1.0, shadow_surf)
                                 + sun_irr * (0.06 + 0.42 * shadow_surf)
                                 + min(pt_foam_irr, vec3(4.5)) * 0.34);
    col = mix(col, foam_lit, foam_amt);

    // Analytical Height-Integrated Atmospheric Depth matching pbr3d.frag
    float fog_d = ubo.fog_col_density.w;
    if (fog_d > 1e-6 && dist > ubo.amb_col_fog_start.w) {
        vec3 wpos_w = ubo.cam_world_time.xyz + in_rel_pos;
        float fd = max(dist - ubo.amb_col_fog_start.w, 0.0);
        vec3 rd_w = in_rel_pos * inv_dist;
        float falloff = 0.072;
        float cam_h = max(ubo.cam_world_time.y + 2.8, 0.0);
        float ray_dy = rd_w.y * fd * falloff;
        float height_int = (abs(ray_dy) > 1e-3)
            ? (exp(-cam_h * falloff) * (1.0 - exp(-ray_dy)) / ray_dy)
            : exp(-cam_h * falloff);
        height_int = clamp(height_int, 0.08, 1.45);
        float mist_n = noised2(wpos_w.xz * 0.048 + vec2(t * 0.14, -t * 0.063)).x;
        float low_mist = exp(-max(wpos_w.y + 2.4, 0.0) * 0.36) * (0.50 + 0.50 * mist_n);
        float optical_d = fd * fog_d * (0.24 + 0.62 * height_int + 0.26 * low_mist);
        vec3 beta_ext = mix(vec3(0.94, 0.99, 1.07), vec3(1.0), rain_w * 0.55 + night_fac * 0.45);
        vec3 transmittance = clamp(exp(-optical_d * beta_ext), vec3(0.12), vec3(1.0));
        vec3 hdir = safe_norm3(vec3(in_rel_pos.x, max(in_rel_pos.y * 0.14, 0.025), in_rel_pos.z), vec3(0.0, 0.025, 1.0));
        vec3 rayleigh_fog = ubo.fog_col_density.rgb * mix(vec3(0.92, 0.97, 1.08), vec3(1.0), night_fac * 0.40);
        float cos_s = max(dot(rd_w, L), 0.0);
        float mie_f = pow4(cos_s) * 0.65 + safe_pow(cos_s, 16.0) * 0.45;
        vec3 mie_tint = mix(ubo.sun_col_amb.rgb, vec3(1.0, 0.58, 0.26), dusk_fac * 0.62);
        vec3 scat_fog = rayleigh_fog + mie_tint * (mie_f * mix(0.07, 0.22, dusk_fac) * (1.0 - rain_w * 0.45) * (1.0 - night_fac * 0.80));
        vec3 fog_sky = (ubo.cam_delta_ibl.w > 0.5)
            ? mix(scat_fog, textureLod(u_ibl_prefilter, hdir, 4.0).rgb, 0.48)
            : (sky_ctx.has_skybox ? mix(scat_fog, sample_skybox_dir(hdir, 1.5, sky_ctx), 0.48) : scat_fog);
        col = col * transmittance + fog_sky * (vec3(1.0) - transmittance);
    }

    out_hdr = vec4(sanitize_hdr(col), smoothstep(0.0, 0.036, vert_depth));
}
