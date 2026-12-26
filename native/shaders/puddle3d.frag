#version 450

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
    vec4 fsr_vp;         // xy=scaled viewport, zw=full attachment extent
    mat4 spot_vp[4];
    vec4 skybox_params;  // x=custom_enabled, y=exposure, z=rotation_rad, w=spot_shadow_count
    mat4 unjit_view_proj;
    mat4 prev_unjit_view_proj;
    vec4 cam_delta_ibl;
} ubo;

layout(set = 0, binding = 2) uniform sampler2DArray u_shadow_cascades;

layout(set = 0, binding = 4, std430) readonly buffer LightsSSBO {
    GpuPointLight3D lights[];
};

layout(set = 0, binding = 5, std430) readonly buffer LightTilesSSBO {
    GpuLightTile3D light_tiles[];
};

layout(set = 0, binding = 7) uniform sampler2D u_skybox_tex;
layout(set = 0, binding = 8) uniform samplerCube u_ibl_prefilter;

layout(set = 1, binding = 0) uniform sampler2D u_water_depth;
layout(set = 1, binding = 1) uniform sampler2D u_water_scene;

layout(location = 0) in vec2 in_uv;
layout(location = 0) out vec4 out_hdr;

const float PI = 3.14159265359;
const mat2 ROT_P1 = mat2( 0.8090,  0.5878, -0.5878,  0.8090); // +36 deg
const mat2 ROT_P2 = mat2( 0.6157, -0.7880,  0.7880,  0.6157); // -52 deg
const mat2 ROT_PR = mat2( 0.6691,  0.7431, -0.7431,  0.6691); // +48 deg

const float SHADOW_TENT_W[9] = float[9](
    0.0625, 0.1250, 0.0625,
    0.1250, 0.2500, 0.1250,
    0.0625, 0.1250, 0.0625
);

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

float hash21(vec2 p) {
    p = fract(p * vec2(127.1, 311.7));
    p += dot(p, p + 34.5);
    return fract(p.x * p.y);
}

// Quintic value noise returning vec3(value, d/dx, d/dz) for C2-continuous analytical ripples
vec3 noised2(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    vec2 du = 30.0 * f * f * (f * (f - 2.0) + 1.0);

    float a = hash21(i);
    float b = hash21(i + vec2(1.0, 0.0));
    float c = hash21(i + vec2(0.0, 1.0));
    float d = hash21(i + vec2(1.0, 1.0));

    float k0 = a;
    float k1 = b - a;
    float k2 = c - a;
    float k3 = a - b - c + d;

    return vec3(k0 + k1 * u.x + k2 * u.y + k3 * u.x * u.y, du * vec2(k1 + k3 * u.y, k2 + k3 * u.x));
}

float value_noise2(vec2 p) {
    return noised2(p).x;
}

float fbm4(vec2 p) {
    const mat2 ROT = mat2(0.80, 0.60, -0.60, 0.80);
    float sum = 0.0;
    float amp = 0.50;
    float norm_w = 0.0;
    for (int i = 0; i < 4; ++i) {
        sum += amp * noised2(p).x;
        norm_w += amp;
        p = ROT * p * 2.07 + vec2(13.7, 7.9);
        amp *= 0.50;
    }
    return sum / max(norm_w, 1e-4);
}

float basin_height(vec2 wxz) {
    vec2 q = wxz * 0.14;
    vec2 warp = vec2(
        noised2(q * 0.74 + vec2(4.1, -2.3)).x - 0.5,
        noised2(q * 0.74 + vec2(-7.3, 5.9)).x - 0.5
    );
    return fbm4(q + warp * 0.92);
}

// Dual-phase analytical capillary wind shimmer (zero finite-difference ringing)
vec2 dual_phase_ripple(vec2 p, vec2 drift, float t, float cycle_s) {
    float ph0 = fract(t / cycle_s);
    float ph1 = fract(ph0 + 0.5);
    float blend = abs(ph0 * 2.0 - 1.0);
    blend = blend * blend * (3.0 - 2.0 * blend);
    vec2 g0 = noised2(p - drift * (ph0 * cycle_s)).yz;
    vec2 g1 = noised2(p + vec2(17.9, 11.3) - drift * (ph1 * cycle_s)).yz;
    return mix(g0, g1, blend);
}

vec2 compute_wind_ripples(vec2 wxz, float t, float wind_spd, float px_world) {
    float spd = clamp(wind_spd * 0.18 + 0.12, 0.12, 0.72);
    float aa0 = smoothstep(0.90, 0.15, px_world * 3.4);
    float aa1 = smoothstep(0.68, 0.12, px_world * 6.8);
    vec2 dir = vec2(0.84, -0.54) * spd;
    vec2 g0 = transpose(ROT_P1) * dual_phase_ripple((ROT_P1 * wxz) * 3.4, (ROT_P1 * dir) * 1.15, t, 8.5);
    vec2 g1 = transpose(ROT_P2) * dual_phase_ripple((ROT_P2 * wxz) * 6.8, (ROT_P2 * dir) * 1.55, t, 5.7);
    return g0 * (0.62 * aa0) + g1 * (0.38 * aa1);
}

// Sparse delicate concentric raindrop rings with smooth C-infinity Gaussian wave packets
vec2 rain_ring_layer_puddle(vec2 uv, float t, float seed, float density_thresh) {
    vec2 cell = floor(uv);
    vec2 local = fract(uv) - 0.5;
    vec2 grad = vec2(0.0);
    for (int j = -1; j <= 1; ++j) {
        for (int i = -1; i <= 1; ++i) {
            vec2 g = vec2(float(i), float(j));
            vec2 id = cell + g;
            float h_spawn = hash21(id + vec2(seed, seed * 1.9));
            if (h_spawn < density_thresh) continue;
            float h0 = hash21(id + vec2(11.3, 29.7 + seed));
            float h1 = hash21(id + vec2(19.3 + seed, 47.1));
            vec2 center = g + vec2(h0, h1) * 0.62 - 0.31;
            float phase = fract(t * (0.68 + 0.42 * h0) + h1);
            vec2 d = local - center;
            float dist = length(d);
            float max_r = 0.24 + 0.17 * h_spawn;
            float ring_r = phase * max_r;
            float dr = dist - ring_r;
            float width_k = mix(490.0, 205.0, phase);
            float birth = smoothstep(0.0, 0.07, phase);
            float decay = (1.0 - phase) * (1.0 - phase);
            float env = exp(-dr * dr * width_k) * birth * decay;
            float wave = sin(dr * mix(54.0, 34.0, phase)) * env;
            float mask = smoothstep(max_r + 0.05, 0.025, dist);
            grad += (d / max(dist, 1e-3)) * wave * mask;
        }
    }
    return grad;
}

vec2 compute_rain_ripples(vec2 wxz, float t, float rain_w) {
    float thresh = mix(0.74, 0.29, rain_w);
    vec2 g0 = rain_ring_layer_puddle(wxz * 2.35, t, 4.7, thresh);
    vec2 g1 = transpose(ROT_PR) * rain_ring_layer_puddle((ROT_PR * wxz) * 3.90 + vec2(13.1, -8.7), t * 1.11, 21.3, thresh + 0.07);
    return g0 * 0.65 + g1 * 0.46;
}

vec2 star_cube_uv(vec3 dir) {
    vec3 ad = abs(dir);
    if (ad.y >= ad.x && ad.y >= ad.z) {
        return dir.xz / max(ad.y, 1e-4);
    } else if (ad.x >= ad.z) {
        return dir.zy / max(ad.x, 1e-4) + vec2(3.1, -1.7);
    }
    return dir.xy / max(ad.z, 1e-4) + vec2(-2.3, 4.1);
}

vec3 reconstruct_rel_pos(vec2 ndc_xy, float d) {
    vec4 wp = ubo.inv_view_proj_rot * vec4(ndc_xy, d, 1.0);
    return wp.xyz / max(abs(wp.w), 1e-5);
}

float linear_z_from_depth(vec4 inv_row3, vec2 ndc_xy, float d) {
    return 1.0 / max(abs(dot(inv_row3, vec4(ndc_xy, d, 1.0))), 1e-5);
}

vec3 sample_skybox_dir(vec3 dir, float rain_w) {
    if (ubo.cam_delta_ibl.w > 0.5) {
        return max(textureLod(u_ibl_prefilter, dir, mix(0.25, 0.95, rain_w)).rgb, vec3(0.0));
    }
    vec3 sun_d = safe_norm3(ubo.sun_dir_int.xyz, vec3(0.0, 1.0, 0.0));
    float cos_t = max(dot(dir, sun_d), 0.0);
    float hor_l = dot(ubo.sky_horizon_cnt.rgb, vec3(0.2126, 0.7152, 0.0722));
    float zen_l = dot(ubo.sky_zenith_exp.rgb, vec3(0.2126, 0.7152, 0.0722));
    float sun_warmth = clamp((ubo.sun_col_amb.r - ubo.sun_col_amb.b) * 1.45, 0.0, 1.0);
    float dusk_fac = smoothstep(0.08, 0.58, sun_warmth) * (1.0 - smoothstep(1.10, 1.85, ubo.sun_dir_int.w));
    float day_fac = clamp(smoothstep(0.20, 0.82, hor_l + zen_l * 1.25), 0.0, 1.0) * (1.0 - dusk_fac * 0.62);
    float night_fac = clamp(1.0 - smoothstep(0.025, 0.16, hor_l * 0.82 + zen_l * 1.40), 0.0, 1.0);

    if (ubo.skybox_params.x > 0.5) {
        float rot = ubo.skybox_params.z;
        float rc = cos(rot);
        float rs = sin(rot);
        vec3 sdir = vec3(dir.x * rc - dir.z * rs, dir.y, dir.x * rs + dir.z * rc);
        vec2 eq_uv = vec2(atan(sdir.z, sdir.x) * (0.5 / PI) + 0.5, acos(clamp(sdir.y, -1.0, 1.0)) / PI);
        eq_uv.y = clamp(eq_uv.y, 0.001, 0.999);
        vec3 env_lin = safe_pow3(max(textureLod(u_skybox_tex, eq_uv, 0.55).rgb, vec3(0.0)), 2.2);
        float raw_luma = dot(env_lin, vec3(0.2126, 0.7152, 0.0722));
        float cloud_open = smoothstep(0.025, 0.50, raw_luma);
        float exp_scale = clamp(ubo.skybox_params.y, 0.1, 2.5);

        float up = clamp(dir.y, 0.0, 1.0);
        vec3 sky_grad = mix(ubo.sky_horizon_cnt.rgb, ubo.sky_zenith_exp.rgb, safe_pow(up, mix(0.60, 0.48, dusk_fac)));
        vec3 belly_base = mix(ubo.sky_zenith_exp.rgb, ubo.amb_col_fog_start.rgb, 0.32);
        vec3 cloud_dark = belly_base * mix(0.32, 0.56, day_fac);
        cloud_dark = mix(cloud_dark, vec3(0.008, 0.011, 0.022), night_fac * 0.55);
        vec3 cloud_lit = sky_grad * mix(1.05, 1.72, cloud_open);

        float dir_hlen = length(dir.xz);
        float sun_hlen = length(sun_d.xz);
        float az_dot = (dir_hlen > 1e-4 && sun_hlen > 1e-4) ? max(dot(dir.xz / dir_hlen, sun_d.xz / sun_hlen), 0.0) : 0.0;
        float horizon_band = exp(-safe_pow(max(dir.y, 0.0) / mix(0.18, 0.25, dusk_fac), 1.60));
        float sunset_glow = dusk_fac * (safe_pow(az_dot, 2.8) * 0.92 + safe_pow(az_dot, 9.0) * 1.18) * horizon_band;
        float cloud_edge_rim = smoothstep(0.08, 0.52, raw_luma) * (1.0 - smoothstep(0.60, 0.92, raw_luma));
        float anti_az = 1.0 - az_dot;
        vec3 gold_rim = mix(ubo.sun_col_amb.rgb, vec3(1.0, 0.56, 0.20), 0.42);
        vec3 rose_rim = vec3(0.95, 0.36, 0.38);
        vec3 warm_rim = mix(gold_rim, rose_rim, clamp(anti_az * 0.55 + clamp(dir.y * 1.6, 0.0, 0.45), 0.0, 0.72));

        vec3 sb = mix(cloud_dark, cloud_lit, smoothstep(0.06, 0.92, cloud_open));
        sb += ubo.sky_horizon_cnt.rgb * (dusk_fac * horizon_band * (0.28 + 0.54 * cloud_open));
        sb += warm_rim * (sunset_glow * (0.45 + 0.96 * cloud_open) + dusk_fac * (safe_pow(cos_t, 4.5) * 0.68 + 0.24 * safe_pow(az_dot, 1.8) * horizon_band) * cloud_edge_rim) * (1.0 - rain_w * 0.38);
        sb += ubo.sun_col_amb.rgb * (safe_pow(cos_t, 6.0) * 0.12 + safe_pow(cos_t, 24.0) * 0.34 * cloud_open) * day_fac * (1.0 - rain_w * 0.45) * max(ubo.sun_dir_int.w, 0.3);
        float moon_d = (cos_t - 0.927) / 0.036;
        float moon_ring = exp(-moon_d * moon_d) * 0.14 * mix(0.45, 1.0, 1.0 - cloud_open);
        float moon_corona = (safe_pow(cos_t, 12.0) * 0.26 + safe_pow(cos_t, 56.0) * 0.42 + moon_ring + safe_pow(cos_t, 320.0) * 0.55 * cloud_open);
        vec3 moon_tint = mix(ubo.sun_col_amb.rgb, vec3(0.72, 0.84, 1.0), 0.55);
        sb += moon_tint * (night_fac * moon_corona * (1.0 - rain_w * 0.50));
        sb = mix(sb, env_lin * 1.15, dusk_fac * smoothstep(0.04, 0.40, raw_luma) * 0.16);
        sb *= mix(1.0, exp_scale, 0.72) * mix(1.0, 0.86, day_fac);

        float star_str = ubo.flags.w * (1.0 - rain_w * 0.78);
        if (star_str > 0.01 && dir.y > 0.05) {
            float star_vis = clamp(1.0 - smoothstep(0.015, 0.14, zen_l + hor_l * 0.32), 0.0, 1.0);
            float cloud_thick = 1.0 - cloud_open;
            float gap_mask = smoothstep(0.06, 0.22, dir.y) * smoothstep(0.32, 0.78, cloud_open) * smoothstep(0.46, 0.12, cloud_thick);
            if (star_vis * gap_mask > 0.02) {
                vec2 sp = star_cube_uv(dir);
                vec2 g1 = sp * 115.0;
                vec2 f1 = fract(g1);
                float h1 = hash21(floor(g1));
                if (h1 > 0.9945) {
                    vec2 ctr1 = vec2(0.24 + 0.52 * fract(h1 * 37.3), 0.24 + 0.52 * fract(h1 * 91.7));
                    vec2 dd1 = f1 - ctr1;
                    float mag1 = smoothstep(0.9945, 0.9996, h1);
                    float tw1 = 0.76 + 0.24 * sin(ubo.cam_world_time.w * 2.1 + h1 * 43.0);
                    vec3 star_tint = mix(vec3(0.80, 0.89, 1.0), vec3(1.0, 0.92, 0.80), fract(h1 * 19.7));
                    sb += star_tint * (exp(-dot(dd1, dd1) * 145.0) * (0.48 + 1.38 * mag1) * tw1 * star_vis * gap_mask * star_str * 1.15);
                }
            }
        }

        vec3 matched_fog = mix(ubo.fog_col_density.rgb, ubo.sky_horizon_cnt.rgb, 0.38);
        sb = mix(sb, matched_fog, smoothstep(0.05, -0.05, dir.y) * 0.78);
        sb = mix(sb, ubo.fog_col_density.rgb * mix(0.76, 0.56, night_fac), rain_w * 0.22);
        return max(sb, vec3(0.0));
    }
    float up = clamp(dir.y, 0.0, 1.0);
    vec3 sky = mix(ubo.sky_horizon_cnt.rgb, ubo.sky_zenith_exp.rgb, safe_pow(up, 0.65));
    if (dir.y < 0.0) {
        sky = mix(ubo.sky_horizon_cnt.rgb, ubo.fog_col_density.rgb * 0.52, clamp(-dir.y * 4.0, 0.0, 1.0));
    }
    sky = mix(sky, ubo.fog_col_density.rgb * 0.80, rain_w * 0.35);
    sky += ubo.sun_col_amb.rgb * max(ubo.sun_dir_int.w, 0.3) * (safe_pow(cos_t, 16.0) * 0.32 * (1.0 - rain_w * 0.45));
    return sky;
}

// Deterministic CSM shadow PCF (3x3 tent near, 5-tap cross-tent far; explicit LOD 0, zero diagonal stipple)
float sample_puddle_csm_shadow(vec3 rel_pos, vec3 N, vec3 sun_dir) {
    if (ubo.flags.x < 0.5) return 1.0;
    float dist = length(rel_pos);
    if (dist > ubo.cascade_splits.w) return 1.0;

    int c = 3;
    if (dist < ubo.cascade_splits.x) c = 0;
    else if (dist < ubo.cascade_splits.y) c = 1;
    else if (dist < ubo.cascade_splits.z) c = 2;

    vec4 sc = ubo.cascade_vp[c] * vec4(rel_pos, 1.0);
    vec3 proj = sc.xyz / max(sc.w, 1e-5);
    vec2 uv = proj.xy * 0.5 + 0.5;
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0 || proj.z < 0.0 || proj.z > 1.0) {
        return 1.0;
    }

    float base_bias = max(ubo.weather_params.z, 0.0010);
    float bias = max(base_bias * (1.0 - max(dot(N, sun_dir), 0.0)), base_bias * 0.35) * (1.0 + float(c) * 0.52);
    float cmp_d = proj.z - bias;
    vec2 texel = (1.30 + float(c) * 0.42) / vec2(max(textureSize(u_shadow_cascades, 0).xy, ivec2(1)));
    float layer = float(c);

    // 5-tap cross-tent PCF on all cascades (44% fewer fetches than 3x3 on wet plazas)
    float h_c = (cmp_d <= textureLod(u_shadow_cascades, vec3(uv, layer), 0.0).r) ? 4.0 : 0.0;
    float h_n = (cmp_d <= textureLod(u_shadow_cascades, vec3(clamp(uv + vec2(0.0, -texel.y), vec2(0.0), vec2(1.0)), layer), 0.0).r) ? 1.0 : 0.0;
    float h_s = (cmp_d <= textureLod(u_shadow_cascades, vec3(clamp(uv + vec2(0.0,  texel.y), vec2(0.0), vec2(1.0)), layer), 0.0).r) ? 1.0 : 0.0;
    float h_w = (cmp_d <= textureLod(u_shadow_cascades, vec3(clamp(uv + vec2(-texel.x, 0.0), vec2(0.0), vec2(1.0)), layer), 0.0).r) ? 1.0 : 0.0;
    float h_e = (cmp_d <= textureLod(u_shadow_cascades, vec3(clamp(uv + vec2( texel.x, 0.0), vec2(0.0), vec2(1.0)), layer), 0.0).r) ? 1.0 : 0.0;
    float lit = (h_c + h_n + h_s + h_w + h_e) * 0.125;
    return lit;
}

vec3 eval_puddle_ggx(vec3 N, vec3 V, vec3 L, vec3 radiance, float roughness) {
    float ndl = max(dot(N, L), 0.0);
    if (ndl <= 0.001) return vec3(0.0);
    vec3 H = safe_norm3(V + L, N);
    float ndh = max(dot(N, H), 0.0);
    float ndv = max(dot(N, V), 0.001);
    float hdv = max(dot(H, V), 0.0);
    float a = max(roughness * roughness, 0.0012);
    float a2 = a * a;
    float d_den = ndh * ndh * (a2 - 1.0) + 1.0;
    float D = a2 / max(PI * d_den * d_den, 1e-6);
    float k = ((roughness + 1.0) * (roughness + 1.0)) * 0.125;
    float gv = ndv / max(ndv * (1.0 - k) + k, 1e-5);
    float gl = ndl / max(ndl * (1.0 - k) + k, 1e-5);
    float omh = clamp(1.0 - hdv, 0.0, 1.0);
    float omh2 = omh * omh;
    float F = 0.02 + 0.98 * (omh2 * omh2 * omh);
    float spec = (D * gv * gl * F) / max(4.0 * ndv * ndl, 0.001);
    return min(vec3(spec * ndl) * radiance, vec3(14.0));
}

void main() {
    float rain_w = clamp(ubo.weather_params.x, 0.0, 1.0);
    if (rain_w < 0.02) discard;

    vec2 vp_full = max(ubo.fsr_vp.zw, vec2(1.0));
    vec2 vp_scaled = max(ubo.fsr_vp.xy, vec2(1.0));
    vec2 uv_scale = vp_scaled / vp_full;
    vec2 scene_sz = vec2(max(textureSize(u_water_scene, 0), ivec2(1)));
    vec2 scene_texel = 1.0 / scene_sz;
    vec2 texel_half = scene_texel * 0.5;
    ivec2 depth_sz = max(textureSize(u_water_depth, 0), ivec2(1));
    ivec2 px = clamp(ivec2(floor(gl_FragCoord.xy)), ivec2(0), depth_sz - ivec2(1));

    float scene_d = texelFetch(u_water_depth, px, 0).r;
    vec2 ndc = (gl_FragCoord.xy / vp_scaled) * 2.0 - 1.0;
    vec3 rel_pos = reconstruct_rel_pos(ndc, scene_d);
    vec3 world_pos = ubo.cam_world_time.xyz + rel_pos;
    // Compute world-space pixel footprint in uniform control flow (before per-pixel discards).
    vec2 wp_grad = fwidth(world_pos.xz);
    float px_world = (scene_d < 0.9998) ? clamp(length(wp_grad), 0.001, 4.0) : 1.0;

    if (scene_d >= 0.9998) discard;

    // Strictly flat courtyard ground elevation (excludes rooftops, canal walls, canal bed/water)
    if (world_pos.y <= -0.22 || world_pos.y >= 0.22) discard;
    float dist = length(rel_pos);
    if (dist > 75.0) discard;

    // Reconstruct smooth surface normal from edge-aware central-difference depth taps
    ivec2 px_r = clamp(px + ivec2(1, 0), ivec2(0), depth_sz - ivec2(1));
    ivec2 px_l = clamp(px - ivec2(1, 0), ivec2(0), depth_sz - ivec2(1));
    ivec2 px_d = clamp(px + ivec2(0, 1), ivec2(0), depth_sz - ivec2(1));
    ivec2 px_u = clamp(px - ivec2(0, 1), ivec2(0), depth_sz - ivec2(1));

    float d_r = texelFetch(u_water_depth, px_r, 0).r;
    float d_l = texelFetch(u_water_depth, px_l, 0).r;
    float d_d = texelFetch(u_water_depth, px_d, 0).r;
    float d_u = texelFetch(u_water_depth, px_u, 0).r;

    vec2 ndc_r = ((vec2(px_r) + 0.5) / vp_scaled) * 2.0 - 1.0;
    vec2 ndc_l = ((vec2(px_l) + 0.5) / vp_scaled) * 2.0 - 1.0;
    vec2 ndc_d = ((vec2(px_d) + 0.5) / vp_scaled) * 2.0 - 1.0;
    vec2 ndc_u = ((vec2(px_u) + 0.5) / vp_scaled) * 2.0 - 1.0;

    vec3 dx_r = (px_r.x != px.x && d_r < 0.9998) ? (reconstruct_rel_pos(ndc_r, d_r) - rel_pos) : vec3(1e4);
    vec3 dx_l = (px_l.x != px.x && d_l < 0.9998) ? (rel_pos - reconstruct_rel_pos(ndc_l, d_l)) : vec3(1e4);
    vec3 dy_d = (px_d.y != px.y && d_d < 0.9998) ? (reconstruct_rel_pos(ndc_d, d_d) - rel_pos) : vec3(1e4);
    vec3 dy_u = (px_u.y != px.y && d_u < 0.9998) ? (rel_pos - reconstruct_rel_pos(ndc_u, d_u)) : vec3(1e4);

    vec3 dx = (dot(dx_r, dx_r) < dot(dx_l, dx_l)) ? dx_r : dx_l;
    vec3 dy = (dot(dy_d, dy_d) < dot(dy_u, dy_u)) ? dy_d : dy_u;
    vec3 world_n = vec3(0.0);
    if (dot(dx, dx) < 1e6 && dot(dy, dy) < 1e6) {
        vec3 dx_n = safe_norm3(dx, vec3(0.0));
        vec3 dy_n = safe_norm3(dy, vec3(0.0));
        world_n = safe_norm3(cross(dx_n, dy_n), vec3(0.0));
    }
    if (dot(world_n, -rel_pos) < 0.0) world_n = -world_n;

    // Exclude vertical walls, props, crates, and sloped canal ramps cleanly
    if (world_n.y <= 0.965) discard;
    float flat_fade = smoothstep(0.965, 0.985, world_n.y);

    vec2 cur_fb_uv = clamp(gl_FragCoord.xy / vp_full, texel_half, uv_scale - texel_half);
    vec3 scene_col = textureLod(u_water_scene, cur_fb_uv, 0.0).rgb;

    // Estimate cobblestone micro-height from local luminance contrast so water pools inside
    // recessed mortar joints first and breaks naturally around raised stone crowns, while gating
    // sharp shadow discontinuities so cast shadows do not carve artificial cracks.
    float luma_c = dot(scene_col, vec3(0.2126, 0.7152, 0.0722));
    vec2 h_off = scene_texel * mix(1.9, 0.8, smoothstep(4.0, 28.0, dist));
    float luma_n = 0.25 * (
        dot(textureLod(u_water_scene, clamp(cur_fb_uv + vec2(h_off.x, 0.0), texel_half, uv_scale - texel_half), 0.0).rgb, vec3(0.2126, 0.7152, 0.0722)) +
        dot(textureLod(u_water_scene, clamp(cur_fb_uv - vec2(h_off.x, 0.0), texel_half, uv_scale - texel_half), 0.0).rgb, vec3(0.2126, 0.7152, 0.0722)) +
        dot(textureLod(u_water_scene, clamp(cur_fb_uv + vec2(0.0, h_off.y), texel_half, uv_scale - texel_half), 0.0).rgb, vec3(0.2126, 0.7152, 0.0722)) +
        dot(textureLod(u_water_scene, clamp(cur_fb_uv - vec2(0.0, h_off.y), texel_half, uv_scale - texel_half), 0.0).rgb, vec3(0.2126, 0.7152, 0.0722))
    );
    float luma_delta = luma_c - luma_n;
    float edge_gate = smoothstep(0.32, 0.09, abs(luma_delta));
    float h_stone = clamp(luma_delta * 1.15, -0.10, 0.10) * edge_gate * smoothstep(55.0, 6.0, dist);

    // Organic domain-warped drainage basins (distinct puddles separated by damp matte stone walkways)
    float basin = basin_height(world_pos.xz);
    float micro_dep = (noised2(world_pos.xz * 2.1).x - 0.5) * 0.056 + (noised2(world_pos.xz * 5.2).x - 0.5) * 0.028;
    float fill_h = basin + micro_dep - h_stone * 0.36;

    float rain_cov = clamp((rain_w - 0.02) / 0.98, 0.0, 1.0);
    float rain_fade = smoothstep(0.02, 0.14, rain_w);
    float water_thresh = mix(0.66, 0.48, rain_cov);

    // Three-zone feathered mask eliminates hard cut-out outlines:
    // damp porous stone apron -> shallow feathered film -> calm mirror standing water
    float water_mask = smoothstep(water_thresh - 0.046, water_thresh + 0.054, fill_h) * flat_fade * rain_fade;
    float deep_puddle = smoothstep(water_thresh - 0.008, water_thresh + 0.090, fill_h) * flat_fade * rain_fade;
    float damp_mask = smoothstep(water_thresh - 0.165, water_thresh + 0.040, fill_h) * flat_fade * rain_fade;
    if (damp_mask < 0.008) discard;

    float dist_fade = smoothstep(75.0, 48.0, dist);
    water_mask *= dist_fade;
    deep_puddle *= dist_fade;
    damp_mask *= dist_fade;

    // Porosity darkening: soaked asphalt/stone drops albedo and stays neutral dark slate
    float sat_factor = mix(0.48, 0.28, water_mask * (0.65 + 0.35 * deep_puddle));
    float sc_luma = dot(scene_col, vec3(0.2126, 0.7152, 0.0722));
    vec3 rich_scene = max(mix(vec3(sc_luma), scene_col, mix(1.08, 1.15, water_mask)), vec3(0.0));
    vec3 soaked_col = rich_scene * vec3(sat_factor * 0.96, sat_factor * 0.97, sat_factor * 0.98);
    if (water_mask < 0.005) {
        out_hdr = vec4(sanitize_hdr(soaked_col), clamp(damp_mask * 0.56, 0.0, 1.0));
        return;
    }

    // World-space finite-difference meniscus tilt (avoids 2x2 screen-quad dFdx/dFdy rim creases)
    float t = ubo.cam_world_time.w;
    float wind_spd = max(ubo.weather_params.w, 0.5);
    vec3 N = vec3(0.0, 1.0, 0.0);
    float edge_band = water_mask * (1.0 - deep_puddle);

    if (dist < 28.0) {
        float near_w = smoothstep(28.0, 4.0, dist);
        vec2 men_tilt = vec2(0.0);
        if (edge_band > 0.01) {
            float eps_m = 0.22;
            vec2 men_grad = vec2(
                basin_height(world_pos.xz + vec2(eps_m, 0.0)) - basin_height(world_pos.xz - vec2(eps_m, 0.0)),
                basin_height(world_pos.xz + vec2(0.0, eps_m)) - basin_height(world_pos.xz - vec2(0.0, eps_m))
            );
            float men_len = length(men_grad);
            if (men_len > 1e-5) {
                men_tilt = (men_grad / men_len) * edge_band * 0.024;
            }
        }
        float ripple_depth = 0.38 + 0.62 * deep_puddle;
        vec2 wind_g = compute_wind_ripples(world_pos.xz, t, wind_spd, px_world) * (mix(0.0085, 0.0210, rain_w) * ripple_depth);
        vec2 rain_g = (dist < 18.0) ? (compute_rain_ripples(world_pos.xz, t, rain_w) * (mix(0.016, 0.038, rain_w) * ripple_depth * smoothstep(18.0, 2.5, dist))) : vec2(0.0);
        vec2 pert = (wind_g + rain_g) * near_w + men_tilt * near_w;
        N = safe_norm3(vec3(pert.x, 1.0, pert.y), vec3(0.0, 1.0, 0.0));
    }

    // Strict dielectric water optics (IOR 1.33 -> F0 = 0.02, zero artificial chrome lift)
    vec3 V = safe_norm3(-rel_pos, vec3(0.0, 0.0, 1.0));
    float ndv = max(dot(N, V), 0.001);
    float omv = clamp(1.0 - ndv, 0.0, 1.0);
    float omv2 = omv * omv;
    float fresnel = 0.02 + 0.98 * (omv2 * omv2 * omv);

    vec3 R = reflect(-V, N);
    if (R.y < 0.008) {
        R.y = 0.008;
        R = safe_norm3(R, vec3(0.0, 1.0, 0.0));
    }

    vec4 inv_row3 = vec4(
        ubo.inv_view_proj_rot[0].w,
        ubo.inv_view_proj_rot[1].w,
        ubo.inv_view_proj_rot[2].w,
        ubo.inv_view_proj_rot[3].w
    );

    // Skybox fallback weighted naturally by ambient reflection darkening (wet overcast look)
    vec3 sky_refl = sample_skybox_dir(R, rain_w);
    sky_refl *= mix(0.72, 0.96, smoothstep(0.01, 0.16, R.y));
    vec3 ssr_col = sky_refl;
    float ssr_hit = 0.0;
    vec2 hit_uv = vec2(0.0);
    float hit_w_final = 1.0;
    float refl_ray_dist = 50.0;
    vec2 refl_screen_dir = vec2(0.0, 1.0);

    // Launch slightly above ground to prevent flat-plane self-intersection
    vec3 P0 = rel_pos + vec3(0.0, 0.032, 0.0) + R * 0.05;
    vec4 c0 = ubo.view_proj * vec4(P0, 1.0);
    if (c0.w <= 0.06) {
        P0 = rel_pos + vec3(0.0, 0.032, 0.0);
        c0 = ubo.view_proj * vec4(P0, 1.0);
    }
    vec4 cd = ubo.view_proj * vec4(R, 0.0);

    if (c0.w > 0.05) {
        float t_max = 75.0;
        if (cd.w < -1e-6) {
            t_max = min(t_max, max((0.10 - c0.w) / cd.w, 0.0));
        }
        {
            float a = c0.x + 1.01 * c0.w;
            float b = cd.x + 1.01 * cd.w;
            if (a >= 0.0 && b < -1e-6) t_max = min(t_max, -a / b);
        }
        {
            float a = 1.01 * c0.w - c0.x;
            float b = 1.01 * cd.w - cd.x;
            if (a >= 0.0 && b < -1e-6) t_max = min(t_max, -a / b);
        }
        {
            float a = c0.y + 1.01 * c0.w;
            float b = cd.y + 1.01 * cd.w;
            if (a >= 0.0 && b < -1e-6) t_max = min(t_max, -a / b);
        }
        {
            float a = 1.01 * c0.w - c0.y;
            float b = 1.01 * cd.w - cd.y;
            if (a >= 0.0 && b < -1e-6) t_max = min(t_max, -a / b);
        }
        if (c0.z >= 0.0 && cd.z < -1e-6) {
            t_max = min(t_max, -c0.z / cd.z);
        }
        {
            float a = c0.w - c0.z;
            float b = cd.w - cd.z;
            if (a >= 0.0 && b < -1e-6) t_max = min(t_max, -a / b);
        }

        if (t_max > 0.05) {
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

            const int SSR_STEPS = 32;
            int max_sub = (dist < 24.0) ? 2 : 1;
            float ssr_jit = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));
            float prev_a = 0.0;
            float prev_ray_w = 1.0 / max(inv_w0, 1e-5);
            float prev_err_w = -1.0;
            bool found_cand = false;

            for (int i = 0; i < SSR_STEPS; ++i) {
                float s = (float(i) + 0.15 + 0.70 * ssr_jit) / float(SSR_STEPS);
                float a = clamp(s * (0.65 + 0.35 * s), 0.0, 1.0);
                float step_px = abs(a - prev_a) * ray_px_len;
                int raw_sub = (step_px > 6.5) ? 2 : 1;
                int sub_n = min(raw_sub, max_sub);
                float sub_prev = prev_a;
                float sub_prev_w = prev_ray_w;

                for (int sub = 1; sub <= 2; ++sub) {
                    if (sub > sub_n) break;
                    float frac = float(sub) / float(sub_n);
                    float ca = mix(prev_a, a, frac);
                    vec3 cndc = mix(ndc0, ndc1, ca);
                    float ray_w = 1.0 / max(mix(inv_w0, inv_w1, ca), 1e-5);
                    if (abs(cndc.x) > 1.005 || abs(cndc.y) > 1.005 || cndc.z < 0.0 || cndc.z > 1.0) {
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
                        // Allow coarse crossing tolerance to scale with actual depth step so vertical walls never band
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
                                    float m_rw = 1.0 / max(mix(inv_w0, inv_w1, mid), 1e-5);
                                    float m_hw = linear_z_from_depth(inv_row3, mndc.xy, msd);
                                    m_err = m_rw - m_hw;
                                    if (m_err >= -0.025 && m_err < coarse_thick) m_hit = true;
                                }
                                if (m_hit) {
                                    hi = mid;
                                    err_hi = m_err;
                                } else {
                                    lo = mid;
                                    err_lo = m_err;
                                }
                            }

                            // Continuous linear interpolation strictly on same-surface depth crossings
                            float a_final = hi;
                            float err_span = err_hi - err_lo;
                            if (err_lo < 0.0 && err_hi > 0.0 && abs(err_lo) < coarse_thick * 1.5 && err_span > 1e-4) {
                                float cross_t = clamp(-err_lo / err_span, 0.0, 1.0);
                                float a_lin = mix(lo, hi, cross_t);
                                vec3 lndc = mix(ndc0, ndc1, a_lin);
                                vec2 luv = clamp((lndc.xy * 0.5 + 0.5) * uv_scale, texel_half, uv_scale - texel_half);
                                float lsd = textureLod(u_water_depth, luv, 0.0).r;
                                if (lsd < 0.9998) {
                                    float l_rw = 1.0 / max(mix(inv_w0, inv_w1, a_lin), 1e-5);
                                    float l_hw = linear_z_from_depth(inv_row3, lndc.xy, lsd);
                                    float l_err = l_rw - l_hw;
                                    if (l_err > -0.03 && l_err < coarse_thick) a_final = a_lin;
                                }
                            }

                            float rw_lo = 1.0 / max(mix(inv_w0, inv_w1, lo), 1e-5);
                            float rw_hi = 1.0 / max(mix(inv_w0, inv_w1, hi), 1e-5);
                            float refined_step_w = max(abs(rw_hi - rw_lo), 0.015);

                            vec3 fndc = mix(ndc0, ndc1, a_final);
                            vec2 fuv = clamp((fndc.xy * 0.5 + 0.5) * uv_scale, texel_half, uv_scale - texel_half);
                            float fsd = textureLod(u_water_depth, fuv, 0.0).r;
                            if (fsd < 0.9998) {
                                float f_rw = 1.0 / max(mix(inv_w0, inv_w1, a_final), 1e-5);
                                float f_hw = linear_z_from_depth(inv_row3, fndc.xy, fsd);
                                float depth_err = f_rw - f_hw;
                                float fine_thick = clamp(0.18 + f_hw * 0.024 + refined_step_w * 1.45, 0.18, 1.15);
                                if (depth_err > -0.025 && depth_err < fine_thick) {
                                    vec3 hit_rel = reconstruct_rel_pos(fndc.xy, fsd);
                                    float r_dist = length(hit_rel - rel_pos);
                                    // Reject near-camera held first-person viewmodel geometry from ground puddles
                                    if (r_dist > 0.14 && length(hit_rel) > 0.78 && (hit_rel.y - rel_pos.y) > 0.045) {
                                        refl_ray_dist = r_dist;
                                        float thick_conf = 1.0 - smoothstep(fine_thick * 0.35, fine_thick, depth_err);
                                        vec2 norm_uv = fuv / max(uv_scale, vec2(1e-4));
                                        vec2 edge = smoothstep(vec2(0.0), vec2(0.068), norm_uv)
                                                  * smoothstep(vec2(0.0), vec2(0.068), vec2(1.0) - norm_uv);
                                        ssr_hit = clamp(edge.x * edge.y * smoothstep(75.0, 38.0, refl_ray_dist) * thick_conf, 0.0, 1.0);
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

    if (ssr_hit > 0.01) {
        vec2 ruv = clamp(hit_uv, scene_texel * 1.5, uv_scale - scene_texel * 1.5);
        vec3 center_c = min(textureLod(u_water_scene, ruv, 0.0).rgb, vec3(12.0));
        float center_luma = dot(center_c, vec3(0.2126, 0.7152, 0.0722));
        center_c /= (1.0 + max(center_luma - 3.2, 0.0) * 0.24);

        // Deterministic along-reflection anisotropic cross-bilateral filter:
        // 5 taps near/rim/rippled, 3 taps on distant smooth puddles.
        float slope_var = length(N.xz);
        float rim_soft = 1.0 - deep_puddle;
        float blur_along = clamp(0.38 + refl_ray_dist * 0.032 + slope_var * 8.0 + rim_soft * 1.65, 0.38, 3.1);
        float blur_cross = clamp(0.28 + refl_ray_dist * 0.011 + slope_var * 3.0 + rim_soft * 0.75, 0.28, 1.45);
        vec2 refl_perp = vec2(-refl_screen_dir.y, refl_screen_dir.x);

        vec2 filter_offs[4] = vec2[4](
            refl_screen_dir * (blur_along * 0.85),
            -refl_screen_dir * (blur_along * 0.85),
            refl_perp * blur_cross,
            -refl_perp * blur_cross
        );
        float filter_g[4] = float[4](0.76, 0.76, 0.56, 0.56);
        int tap_count = (dist > 22.0 && slope_var < 0.015 && rim_soft < 0.25) ? 2 : 4;

        float center_kw = 1.0 / (1.0 + center_luma * 0.24);
        vec3 accum_c = center_c * center_kw;
        float accum_w = center_kw;
        float depth_tol = clamp(0.28 + hit_w_final * 0.055, 0.28, 1.40);

        for (int k = 0; k < 4; ++k) {
            if (k >= tap_count) break;
            vec2 suv_k = clamp(ruv + filter_offs[k] * scene_texel, texel_half, uv_scale - texel_half);
            float tap_d = textureLod(u_water_depth, suv_k, 0.0).r;
            if (tap_d >= 0.9998) {
                accum_c += sky_refl * (filter_g[k] * 0.30);
                accum_w += filter_g[k] * 0.30;
                continue;
            }

            vec2 tndc = (suv_k / uv_scale) * 2.0 - 1.0;
            float tap_w = linear_z_from_depth(inv_row3, tndc, tap_d);
            float d_diff = abs(tap_w - hit_w_final);
            if (d_diff > depth_tol * 2.0) continue;
            float geo_w = exp(-d_diff / depth_tol);

            vec3 tap_c = min(textureLod(u_water_scene, suv_k, 0.0).rgb, vec3(12.0));
            float tap_luma = dot(tap_c, vec3(0.2126, 0.7152, 0.0722));
            tap_c /= (1.0 + max(tap_luma - 3.2, 0.0) * 0.24);
            float karis_w = 1.0 / (1.0 + tap_luma * 0.24);

            float w = filter_g[k] * geo_w * karis_w;
            accum_c += tap_c * w;
            accum_w += w;
        }

        vec3 ssr_sample = accum_c / max(accum_w, 1e-4);
        ssr_col = mix(sky_refl, ssr_sample, ssr_hit);
    }

    // Vivid dielectric micro-glints from sun/moon and tiled lamps (including feathered meniscus catchlights)
    vec3 sun_L = safe_norm3(ubo.sun_dir_int.xyz, vec3(0.4, 0.8, 0.4));
    float shadow_surf = sample_puddle_csm_shadow(rel_pos, N, sun_L);
    float spec_r = mix(0.028, 0.095, edge_band);
    vec3 spec_glint = eval_puddle_ggx(N, V, sun_L, ubo.sun_col_amb.rgb * ubo.sun_dir_int.w, spec_r) * shadow_surf;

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
            vec3 to_light = lgt.pos_rad.xyz - rel_pos;
            float l_dist = length(to_light);
            float rad = max(lgt.pos_rad.w, 0.1);
            if (l_dist >= rad) continue;
            vec3 L_pt = to_light / max(l_dist, 1e-4);
            float dr = l_dist / rad;
            float win = clamp(1.0 - dr * dr * dr * dr, 0.0, 1.0);
            float att = (win * win) / (1.0 + 0.18 * l_dist + 0.11 * l_dist * l_dist);
            if (lgt.dir_spot.w < 1.2) {
                float cd = dot(-L_pt, safe_norm3(lgt.dir_spot.xyz, vec3(0.0, -1.0, 0.0)));
                float inner_eff = min(max(lgt.params.x, lgt.dir_spot.w + 0.075), 0.999);
                float spot_t = clamp((cd - lgt.dir_spot.w) / max(inner_eff - lgt.dir_spot.w, 0.01), 0.0, 1.0);
                att *= spot_t * spot_t * spot_t * (spot_t * (spot_t * 6.0 - 15.0) + 10.0);
            }
            vec3 pt_rad = lgt.col_int.rgb * lgt.col_int.w * att;
            // Dual-lobe micro/broad glint so warm sodium lamps and cyan beacons shimmer vividly on wet ripples
            float pt_broad = clamp(spec_r * 2.4, 0.075, 0.22);
            spec_glint += (eval_puddle_ggx(N, V, L_pt, pt_rad, spec_r) * 1.65
                        +  eval_puddle_ggx(N, V, L_pt, pt_rad, pt_broad) * 0.78);
        }
    }

    // Neutral dark wet stone transmission with faint charcoal silt pool depth + unified aerial perspective
    vec3 bed_col = mix(soaked_col * vec3(0.92, 0.93, 0.94), vec3(0.011, 0.012, 0.012), deep_puddle * 0.22);
    float fog_d = max(dist - ubo.amb_col_fog_start.w, 0.0);
    vec3 rd_p = rel_pos / max(dist, 1e-4);
    float falloff = 0.072;
    float cam_h = max(ubo.cam_world_time.y + 2.8, 0.0);
    float ray_dy = rd_p.y * fog_d * falloff;
    float height_int = (abs(ray_dy) > 1e-3)
        ? (exp(-cam_h * falloff) * (1.0 - exp(-ray_dy)) / ray_dy)
        : exp(-cam_h * falloff);
    height_int = clamp(height_int, 0.08, 1.45);
    float mist_t = t * 0.14;
    float mist_n = value_noise2(world_pos.xz * 0.048 + vec2(mist_t, -mist_t * 0.45));
    float low_mist = exp(-max(world_pos.y + 2.4, 0.0) * 0.36) * (0.50 + 0.50 * mist_n);
    float optical_d = fog_d * ubo.fog_col_density.w * (0.24 + 0.62 * height_int + 0.26 * low_mist);
    float fog_amt = clamp(1.0 - exp(-optical_d), 0.0, 0.88);
    vec3 fog_dir = safe_norm3(vec3(rel_pos.x, max(rel_pos.y * 0.14, 0.025), rel_pos.z), vec3(0.0, 0.025, 1.0));
    vec3 fog_col = (ubo.cam_delta_ibl.w > 0.5)
        ? mix(ubo.fog_col_density.rgb, textureLod(u_ibl_prefilter, fog_dir, 4.0).rgb, 0.48)
        : ((ubo.skybox_params.x > 0.5) ? mix(ubo.fog_col_density.rgb, sample_skybox_dir(fog_dir, rain_w), 0.42) : ubo.fog_col_density.rgb);

    // Smooth three-zone dielectric blend: wet stone apron -> feathered film -> mirror puddle
    vec3 refl_fogged = mix(ssr_col, fog_col, fog_amt);
    vec3 bed_fogged = mix(bed_col, fog_col, fog_amt * 0.55);
    float film_refl_w = clamp(fresnel * mix(0.55, 1.0, deep_puddle), 0.02, 0.96);
    vec3 puddle_col = mix(bed_fogged, refl_fogged, film_refl_w) + spec_glint * (1.0 - fog_amt) * mix(0.48, 1.0, deep_puddle);
    vec3 out_rgb = mix(soaked_col, puddle_col, water_mask);
    float out_a = mix(damp_mask * 0.56, 1.0, smoothstep(0.0, 0.85, water_mask));
    out_hdr = vec4(sanitize_hdr(out_rgb), clamp(out_a, 0.0, 1.0));
}
