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

layout(location = 0) out vec4 out_hdr;

const float PI = 3.14159265359;

const mat2 ROT_B = mat2( 0.7986,  0.6018, -0.6018,  0.7986); // +37 deg
const mat2 ROT_C = mat2( 0.6018, -0.7986,  0.7986,  0.6018); // -53 deg
const mat2 ROT_D = mat2( 0.9336,  0.3584, -0.3584,  0.9336); // +21 deg
const mat2 ROT_R = mat2( 0.6691,  0.7431, -0.7431,  0.6691); // +48 deg

const vec2 SSR_POISSON_8[8] = vec2[8](
    vec2(-0.742,  0.521),
    vec2( 0.684,  0.618),
    vec2(-0.628, -0.692),
    vec2( 0.774, -0.491),
    vec2( 0.082,  0.462),
    vec2( 0.448, -0.095),
    vec2(-0.114, -0.445),
    vec2(-0.468,  0.128)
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

float hash21(vec2 p) {
    p = fract(p * vec2(127.1, 311.7));
    p += dot(p, p + 34.5);
    return fract(p.x * p.y);
}

vec2 hash22(vec2 p) {
    uvec2 v = floatBitsToUint(p + vec2(0.0));
    v ^= (v >> 16u);
    v = v * 1664525u + 1013904223u;
    v.x += v.y * 1664525u;
    v.y += v.x * 1664525u;
    v ^= (v >> 16u);
    v.x += v.y * 1664525u;
    v.y += v.x * 1664525u;
    v ^= (v >> 16u);
    return vec2(v & 0x00FFFFFFu) * (1.0 / 16777216.0);
}

// Quintic value noise returning vec3(value, d/dx, d/dz) for C2-continuous analytical normals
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

    float val = k0 + k1 * u.x + k2 * u.y + k3 * u.x * u.y;
    vec2 grad = du * vec2(k1 + k3 * u.y, k2 + k3 * u.x);
    return vec3(val, grad);
}

// Two-octave rotated analytical FBM whose returned gradient stays normalized per base cell
// (prevents high-frequency chain-rule amplification from turning ripples into pixel stipple)
vec3 wave_octave_grad2(vec2 p) {
    const mat2 M = mat2(0.82, 0.57, -0.57, 0.82);
    const mat2 MT = mat2(0.82, -0.57, 0.57, 0.82);
    vec3 n0 = noised2(p);
    vec3 n1 = noised2(M * p * 1.93 + vec2(17.3, 9.1));
    float val = n0.x * 0.66 + n1.x * 0.34;
    vec2 grad = n0.yz * 0.66 + (MT * n1.yz) * 0.34;
    return vec3(val, grad);
}

// Dual-phase flow-advected octave sampling so current motion stays organic with zero linear stripes
vec3 flow_wave_octave(vec2 p, vec2 flow_dir, float t, float cycle_s) {
    float ph0 = fract(t / cycle_s);
    float ph1 = fract(ph0 + 0.5);
    float blend = abs(ph0 * 2.0 - 1.0);
    blend = blend * blend * (3.0 - 2.0 * blend);
    vec3 a = wave_octave_grad2(p - flow_dir * (ph0 * cycle_s));
    vec3 b = wave_octave_grad2(p + vec2(23.7, 11.9) - flow_dir * (ph1 * cycle_s));
    return mix(a, b, blend);
}

float fbm_scalar4(vec2 p) {
    float v = 0.0;
    float a = 0.5;
    mat2 rot = mat2(0.80, 0.60, -0.60, 0.80);
    for (int i = 0; i < 4; ++i) {
        v += a * noised2(p).x;
        p = rot * p * 2.07 + vec2(13.7, 7.9);
        a *= 0.5;
    }
    return v;
}

// Sparse staggered raindrop ring packet returning analytical world-XZ slope
vec2 rain_ring_layer(vec2 uv, float t, float seed, float density_thresh) {
    vec2 cell = floor(uv);
    vec2 local = fract(uv) - 0.5;
    vec2 grad = vec2(0.0);
    for (int j = -1; j <= 1; ++j) {
        for (int i = -1; i <= 1; ++i) {
            vec2 g = vec2(float(i), float(j));
            vec2 id = cell + g;
            float h_spawn = hash21(id + vec2(seed, seed * 1.7));
            if (h_spawn < density_thresh) continue;
            float h0 = hash21(id + vec2(11.3, 29.7 + seed));
            float h1 = hash21(id + vec2(43.1 + seed, 7.9));
            vec2 center = g + vec2(h0, h1) * 0.58 - 0.29;
            float rate = 0.72 + 0.54 * h0;
            float phase = fract(t * rate + h1);
            vec2 d = local - center;
            float dist = length(d);
            float max_r = 0.26 + 0.16 * h_spawn;
            float ring_r = phase * max_r;
            float env = exp(-abs(dist - ring_r) * 19.0) * (1.0 - phase) * (1.0 - phase);
            float wave = sin((dist - ring_r) * 46.0) * env;
            float mask = smoothstep(max_r + 0.06, 0.03, dist);
            grad += (d / max(dist, 1e-3)) * wave * mask;
        }
    }
    return grad;
}

vec2 compute_rain_ripples(vec2 wxz, float t, float rain_w) {
    float thresh = mix(0.66, 0.28, rain_w);
    vec2 g0 = rain_ring_layer(wxz * 2.65, t, 3.1, thresh);
    vec2 g1 = transpose(ROT_R) * rain_ring_layer((ROT_R * wxz) * 4.05 + vec2(19.4, -7.2), t * 1.13, 17.9, thresh + 0.06);
    return g0 * 0.62 + g1 * 0.45;
}

// Organic domain-warped Voronoi caustic network: smooth liquid filaments with zero rigid polygons
float voronoi_caustic_layer(vec2 uv, float t) {
    vec2 warp = vec2(
        noised2(uv * 0.55 + vec2(t * 0.12, -t * 0.08)).x - 0.5,
        noised2(uv * 0.55 + vec2(13.7 - t * 0.09, t * 0.11)).x - 0.5
    );
    vec2 wuv = uv + warp * 0.62;
    vec2 ip = floor(wuv);
    vec2 fp = fract(wuv);
    float d1 = 8.0;
    float d2 = 8.0;
    for (int y = -1; y <= 1; ++y) {
        for (int x = -1; x <= 1; ++x) {
            vec2 g = vec2(float(x), float(y));
            vec2 rnd = hash22(ip + g);
            vec2 o = g + 0.5 + 0.38 * sin(t * 1.08 + 6.2831853 * rnd) - fp;
            float d = dot(o, o);
            if (d < d1) {
                d2 = d1;
                d1 = d;
            } else if (d < d2) {
                d2 = d;
            }
        }
    }
    float edge_dist = sqrt(max(d2, 0.0)) - sqrt(max(d1, 0.0));
    return pow(clamp(1.0 - smoothstep(0.0, 0.34, edge_dist), 0.0, 1.0), 2.0);
}

// Organic domain-warped frothy lace & broken canal scum filaments (zero polka dots)
float cellular_foam(vec2 uv, float t) {
    vec2 warp = vec2(
        noised2(uv * 0.42 + vec2(t * 0.14, -t * 0.09)).x - 0.5,
        noised2(uv * 0.42 + vec2(17.1 - t * 0.11, t * 0.13)).x - 0.5
    );
    vec2 wuv = uv + warp * 0.72;
    vec2 ip = floor(wuv);
    vec2 fp = fract(wuv);
    float d1 = 8.0;
    float d2 = 8.0;
    for (int y = -1; y <= 1; ++y) {
        for (int x = -1; x <= 1; ++x) {
            vec2 g = vec2(float(x), float(y));
            vec2 rnd = hash22(ip + g);
            vec2 o = g + 0.5 + 0.40 * sin(t * 0.65 + 6.2831853 * rnd) - fp;
            float d = dot(o, o);
            if (d < d1) {
                d2 = d1;
                d1 = d;
            } else if (d < d2) {
                d2 = d;
            }
        }
    }
    float web = smoothstep(0.25, 0.015, sqrt(max(d2, 0.0)) - sqrt(max(d1, 0.0)));
    float filaments = smoothstep(0.34, 0.80, fbm_scalar4(wuv * 0.58 + vec2(t * 0.16, -t * 0.11)));
    float micro_scum = smoothstep(0.40, 0.84, noised2(wuv * 2.15 - vec2(t * 0.22, 0.0)).x);
    return clamp(web * (0.38 + 0.72 * filaments) * (0.58 + 0.42 * micro_scum), 0.0, 1.0);
}

// Cube-face tangent projection keeps reflected pinpoint stars strictly round from horizon to zenith
vec2 star_cube_uv(vec3 dir) {
    vec3 ad = abs(dir);
    if (ad.y >= ad.x && ad.y >= ad.z) {
        return dir.xz / max(ad.y, 1e-4);
    } else if (ad.x >= ad.z) {
        return dir.zy / max(ad.x, 1e-4) + vec2(3.1, -1.7);
    }
    return dir.xy / max(ad.z, 1e-4) + vec2(-2.3, 4.1);
}

// Matches skybox3d.frag dynamic Time-of-Day atmosphere curve with explicit roughness LOD and night stars
vec3 sample_skybox_dir(vec3 dir, float lod) {
    float rain_w = clamp(ubo.weather_params.x, 0.0, 1.0);
    float time_s = ubo.cam_world_time.w;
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
        vec3 env_lin = pow(max(textureLod(u_skybox_tex, eq_uv, lod).rgb, vec3(0.0)), vec3(2.2));
        float raw_luma = dot(env_lin, vec3(0.2126, 0.7152, 0.0722));
        float cloud_open = smoothstep(0.025, 0.50, raw_luma);
        float cloud_thick = 1.0 - cloud_open;
        float exp_scale = clamp(ubo.skybox_params.y, 0.1, 2.5);

        float up = clamp(dir.y, 0.0, 1.0);
        vec3 sky_grad = mix(ubo.sky_horizon_cnt.rgb, ubo.sky_zenith_exp.rgb, pow(up, mix(0.60, 0.48, dusk_fac)));
        vec3 belly_base = mix(ubo.sky_zenith_exp.rgb, ubo.amb_col_fog_start.rgb, 0.32);
        vec3 cloud_dark = belly_base * mix(0.32, 0.56, day_fac);
        cloud_dark = mix(cloud_dark, vec3(0.008, 0.011, 0.022), night_fac * 0.55);
        vec3 cloud_lit = sky_grad * mix(1.05, 1.72, cloud_open);

        float dir_hlen = length(dir.xz);
        float sun_hlen = length(sun_d.xz);
        float az_dot = (dir_hlen > 1e-4 && sun_hlen > 1e-4) ? max(dot(dir.xz / dir_hlen, sun_d.xz / sun_hlen), 0.0) : 0.0;
        float horizon_band = exp(-pow(max(dir.y, 0.0) / mix(0.18, 0.25, dusk_fac), 1.60));
        float sunset_glow = dusk_fac * (pow(az_dot, 2.8) * 0.92 + pow(az_dot, 9.0) * 1.18) * horizon_band;
        float cloud_edge_rim = smoothstep(0.08, 0.52, raw_luma) * (1.0 - smoothstep(0.60, 0.92, raw_luma));
        float anti_az = 1.0 - az_dot;
        vec3 gold_rim = mix(ubo.sun_col_amb.rgb, vec3(1.0, 0.56, 0.20), 0.42);
        vec3 rose_rim = vec3(0.95, 0.36, 0.38);
        vec3 warm_rim = mix(gold_rim, rose_rim, clamp(anti_az * 0.55 + clamp(dir.y * 1.6, 0.0, 0.45), 0.0, 0.72));

        vec3 sb = mix(cloud_dark, cloud_lit, smoothstep(0.06, 0.92, cloud_open));
        sb += ubo.sky_horizon_cnt.rgb * (dusk_fac * horizon_band * (0.28 + 0.54 * cloud_open));
        sb += warm_rim * (sunset_glow * (0.45 + 0.96 * cloud_open) + dusk_fac * (pow(cos_t, 4.5) * 0.68 + 0.24 * pow(az_dot, 1.8) * horizon_band) * cloud_edge_rim) * (1.0 - rain_w * 0.38);
        sb += ubo.sun_col_amb.rgb * (pow(cos_t, 6.0) * 0.12 + pow(cos_t, 24.0) * 0.34 * cloud_open) * day_fac * (1.0 - rain_w * 0.45) * max(ubo.sun_dir_int.w, 0.3);
        float moon_d = (cos_t - 0.927) / 0.036;
        float moon_ring = exp(-moon_d * moon_d) * 0.14 * mix(0.45, 1.0, cloud_thick);
        float moon_corona = (pow(cos_t, 12.0) * 0.26 + pow(cos_t, 56.0) * 0.42 + moon_ring + pow(cos_t, 320.0) * 0.55 * cloud_open);
        vec3 moon_tint = mix(ubo.sun_col_amb.rgb, vec3(0.72, 0.84, 1.0), 0.55);
        sb += moon_tint * (night_fac * moon_corona * (1.0 - rain_w * 0.50));
        sb = mix(sb, env_lin * 1.15, dusk_fac * smoothstep(0.04, 0.40, raw_luma) * 0.16);
        sb *= mix(1.0, exp_scale, 0.72) * mix(1.0, 0.86, day_fac);

        float star_str = ubo.flags.w * (1.0 - rain_w * 0.78);
        if (lod < 1.35 && star_str > 0.01 && dir.y > 0.05) {
            float star_vis = clamp(1.0 - smoothstep(0.015, 0.14, zen_l + hor_l * 0.32), 0.0, 1.0);
            float gap_mask = smoothstep(0.06, 0.22, dir.y) * smoothstep(0.32, 0.78, cloud_open) * smoothstep(0.46, 0.12, cloud_thick);
            float sharp_w = smoothstep(1.35, 0.25, lod);
            if (star_vis * gap_mask * sharp_w > 0.02) {
                vec2 sp = star_cube_uv(dir);
                vec2 g1 = sp * 115.0;
                vec2 f1 = fract(g1);
                float h1 = hash21(floor(g1));
                float star_sum = 0.0;
                vec3 star_tint = vec3(0.86, 0.92, 1.0);
                if (h1 > 0.9945) {
                    vec2 ctr1 = vec2(0.24 + 0.52 * fract(h1 * 37.3), 0.24 + 0.52 * fract(h1 * 91.7));
                    vec2 dd1 = f1 - ctr1;
                    float mag1 = smoothstep(0.9945, 0.9996, h1);
                    float tw1 = 0.76 + 0.24 * sin(time_s * 2.1 + h1 * 43.0);
                    star_sum += exp(-dot(dd1, dd1) * 145.0) * (0.48 + 1.38 * mag1) * tw1;
                    star_tint = mix(vec3(0.80, 0.89, 1.0), vec3(1.0, 0.92, 0.80), fract(h1 * 19.7));
                }
                sb += star_tint * (star_sum * star_vis * gap_mask * sharp_w * star_str * 1.15);
            }
        }

        vec3 matched_fog = mix(ubo.fog_col_density.rgb, ubo.sky_horizon_cnt.rgb, 0.38);
        sb = mix(sb, matched_fog, smoothstep(0.04, -0.06, dir.y) * 0.78);
        sb = mix(sb, ubo.fog_col_density.rgb * mix(0.76, 0.56, night_fac), rain_w * 0.24);
        return max(sb, vec3(0.0));
    }
    float up = clamp(dir.y, 0.0, 1.0);
    vec3 sky = mix(ubo.sky_horizon_cnt.rgb, ubo.sky_zenith_exp.rgb, pow(up, 0.65));
    if (dir.y < 0.0) {
        sky = mix(ubo.sky_horizon_cnt.rgb, ubo.fog_col_density.rgb * 0.55, clamp(-dir.y * 4.0, 0.0, 1.0));
    }
    sky = mix(sky, ubo.fog_col_density.rgb * 0.85, rain_w * 0.42);
    float star_str = ubo.flags.w * (1.0 - rain_w * 0.85);
    if (lod < 1.35 && star_str > 0.01 && dir.y > 0.05) {
        float night_mask = clamp((0.16 - zen_l) / 0.14, 0.0, 1.0) * smoothstep(0.05, 0.25, dir.y);
        if (night_mask > 0.01) {
            vec2 sp = star_cube_uv(dir);
            vec2 g = sp * 115.0;
            vec2 f = fract(g);
            float h = hash21(floor(g));
            if (h > 0.9945) {
                vec2 ctr = vec2(0.24 + 0.52 * fract(h * 37.3), 0.24 + 0.52 * fract(h * 91.7));
                vec2 dd = f - ctr;
                float twinkle = 0.76 + 0.24 * sin(time_s * 2.2 + h * 40.0);
                sky += vec3(0.86, 0.92, 1.0) * (exp(-dot(dd, dd) * 145.0) * smoothstep(0.9945, 0.9996, h) * twinkle * night_mask * star_str * 1.45);
            }
        }
    }
    sky += ubo.sun_col_amb.rgb * max(ubo.sun_dir_int.w, 0.3) * (pow(cos_t, 14.0) * 0.34 * (1.0 - rain_w * 0.45));
    return sky;
}

vec2 project_rel_to_uv_clamped(vec3 rel_pos, vec2 uv_scale, vec2 texel_half, out float clip_z, out bool valid) {
    vec4 hc = ubo.view_proj * vec4(rel_pos, 1.0);
    if (hc.w <= 0.05) {
        clip_z = 1.0;
        valid = false;
        return vec2(0.0);
    }
    vec3 ndc = hc.xyz / hc.w;
    clip_z = ndc.z;
    valid = (ndc.x >= -1.0 && ndc.x <= 1.0 && ndc.y >= -1.0 && ndc.y <= 1.0 && ndc.z >= 0.0 && ndc.z <= 1.0);
    vec2 raw_uv = (ndc.xy * 0.5 + 0.5) * uv_scale;
    return clamp(raw_uv, texel_half, uv_scale - texel_half);
}

vec3 reconstruct_rel_pos(vec2 ndc_xy, float d) {
    vec4 wp = ubo.inv_view_proj_rot * vec4(ndc_xy, d, 1.0);
    return wp.xyz / max(abs(wp.w), 1e-5);
}

float linear_z_from_depth(vec4 inv_row3, vec2 ndc_xy, float d) {
    return 1.0 / max(abs(dot(inv_row3, vec4(ndc_xy, d, 1.0))), 1e-5);
}

// Fast 5-tap rotated CSM shadow sampling for surface glints and submerged caustics
float sample_water_csm_shadow(vec3 rel_pos, vec3 N, vec3 sun_dir, float ign) {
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
    vec2 texel = (2.4 + float(c) * 0.85) / vec2(max(textureSize(u_shadow_cascades, 0).xy, ivec2(1)));

    float ang = ign * 6.2831853;
    float ca = cos(ang);
    float sa = sin(ang);
    vec2 o0 = vec2(ca, sa) * texel;
    vec2 o1 = vec2(-sa, ca) * texel;

    float lit = 0.0;
    lit += (cmp_d <= texture(u_shadow_cascades, vec3(uv, float(c))).r) ? 1.0 : 0.0;
    lit += (cmp_d <= texture(u_shadow_cascades, vec3(uv + o0, float(c))).r) ? 1.0 : 0.0;
    lit += (cmp_d <= texture(u_shadow_cascades, vec3(uv - o0, float(c))).r) ? 1.0 : 0.0;
    lit += (cmp_d <= texture(u_shadow_cascades, vec3(uv + o1, float(c))).r) ? 1.0 : 0.0;
    lit += (cmp_d <= texture(u_shadow_cascades, vec3(uv - o1, float(c))).r) ? 1.0 : 0.0;
    float s = lit * 0.20;
    if (c == 3) {
        float fade = smoothstep(ubo.cascade_splits.w * 0.88, ubo.cascade_splits.w, dist);
        s = mix(s, 1.0, fade);
    }
    return s;
}

float ggx_ndf(float ndh, float roughness) {
    float a = roughness * roughness;
    float a2 = a * a;
    float denom = ndh * ndh * (a2 - 1.0) + 1.0;
    return a2 / max(PI * denom * denom, 1e-6);
}

float smith_g(float ndv, float ndl, float roughness) {
    float r = roughness + 1.0;
    float k = (r * r) * 0.125;
    float gv = ndv / max(ndv * (1.0 - k) + k, 1e-5);
    float gl = ndl / max(ndl * (1.0 - k) + k, 1e-5);
    return gv * gl;
}

vec3 eval_water_ggx(vec3 N, vec3 V, vec3 L, vec3 rad, float roughness, float f0_val) {
    float ndl = max(dot(N, L), 0.0);
    if (ndl <= 0.0) return vec3(0.0);
    vec3 H = safe_norm3(V + L, N);
    float ndv = max(dot(N, V), 0.001);
    float ndh = max(dot(N, H), 0.0);
    float hdv = max(dot(H, V), 0.0);

    float D = ggx_ndf(ndh, roughness);
    float G = smith_g(ndv, ndl, roughness);
    float F = f0_val + (1.0 - f0_val) * pow(clamp(1.0 - hdv, 0.0, 1.0), 5.0);
    float spec = (D * G * F) / max(4.0 * ndv * ndl, 0.001);
    return rad * (spec * ndl);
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

    // Pixel world-space footprint computed in uniform control flow for Nyquist wave AA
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
        vert_depth = 3.0;
    }

    GpuObject3D obj = objects[in_inst_id];
    bool custom_style = (obj.pbr_params.w > 0.5);
    vec2 flow_xz = (obj.extra_params.w > 0.5) ? obj.extra_params.xz : vec2(0.15, 0.0);
    float murk = custom_style ? clamp(obj.pbr_params.x, 0.0, 1.0) : 0.35;
    float foam_mult = custom_style ? max(obj.pbr_params.y, 0.0) : 0.25;
    float wave_sc = custom_style ? max(obj.pbr_params.z, 0.0) : 0.45;

    float t = ubo.cam_world_time.w;
    float dist = length(in_rel_pos);
    float rain_w = clamp(ubo.weather_params.x, 0.0, 1.0);
    float ign = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));

    // World-space obstacle perimeter & upstream Kelvin V-wake probe (piers, crates, drums)
    float pier_contact = 0.0;
    float wake_trail = 0.0;
    float wake_arm_l = 0.0;
    float wake_arm_r = 0.0;
    if (dist < 48.0) {
        float probe_fade = smoothstep(48.0, 12.0, dist);
        vec3 peri_offs[8] = vec3[8](
            vec3(-0.22, 0.0,  0.00),
            vec3( 0.22, 0.0,  0.00),
            vec3( 0.00, 0.0,  0.22),
            vec3( 0.00, 0.0, -0.22),
            vec3(-0.50, 0.0,  0.00),
            vec3( 0.50, 0.0,  0.00),
            vec3( 0.00, 0.0,  0.50),
            vec3( 0.00, 0.0, -0.50)
        );
        for (int k = 0; k < 8; ++k) {
            float pcz;
            bool pv;
            vec2 puv = project_rel_to_uv_clamped(in_rel_pos + peri_offs[k], uv_scale, texel_half, pcz, pv);
            if (pv) {
                float psd = textureLod(u_water_depth, puv, 0.0).r;
                if (psd < 0.9998) {
                    vec2 pndc = (puv / uv_scale) * 2.0 - 1.0;
                    vec3 pbed = reconstruct_rel_pos(pndc, psd);
                    float pd = in_rel_pos.y - pbed.y;
                    float ring_w = (k < 4) ? 1.0 : 0.68;
                    if (pd >= -0.85 && pd <= 0.08) {
                        float touch = smoothstep(0.08, -0.02, pd) * smoothstep(-0.85, -0.10, pd);
                        pier_contact = max(pier_contact, touch * ring_w * probe_fade);
                    }
                }
            }
        }

        // Upstream Kelvin V-wake arms & centerline turbulent wake (canal flow = +X)
        vec3 wake_offs[6] = vec3[6](
            vec3(-0.68, 0.0,  0.00),
            vec3(-1.45, 0.0,  0.00),
            vec3(-0.74, 0.0, -0.35),
            vec3(-1.50, 0.0, -0.71),
            vec3(-0.74, 0.0,  0.35),
            vec3(-1.50, 0.0,  0.71)
        );
        for (int k = 0; k < 6; ++k) {
            float wcz;
            bool wv;
            vec2 wuv = project_rel_to_uv_clamped(in_rel_pos + wake_offs[k], uv_scale, texel_half, wcz, wv);
            if (wv) {
                float wsd = textureLod(u_water_depth, wuv, 0.0).r;
                if (wsd < 0.9998) {
                    vec2 wndc = (wuv / uv_scale) * 2.0 - 1.0;
                    vec3 wbed = reconstruct_rel_pos(wndc, wsd);
                    float wd = in_rel_pos.y - wbed.y;
                    if (wd >= -0.85 && wd <= 0.06) {
                        float dist_w = (k % 2 == 0) ? 0.95 : 0.58;
                        float hit_w = smoothstep(0.06, -0.03, wd) * smoothstep(-0.85, -0.08, wd) * dist_w * probe_fade;
                        if (k < 2) wake_trail = max(wake_trail, hit_w * 0.88);
                        else if (k < 4) wake_arm_l = max(wake_arm_l, hit_w);
                        else wake_arm_r = max(wake_arm_r, hit_w);
                    }
                }
            }
        }
        wake_trail = max(wake_trail, max(wake_arm_l, wake_arm_r) * 0.78);
    }

    // Per-pixel central-difference bed slope (eliminates 2x2 quad stair-stepping along shorelines)
    vec2 cur_fb_uv = clamp(gl_FragCoord.xy / vp_full, texel_half, uv_scale - texel_half);
    vec2 bed_grad_w = vec2(0.0);
    float bed_slope = 0.0;
    if (dist < 48.0) {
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
        float dep_r = max(in_rel_pos.y - pr.y, 0.0);
        float dep_l = max(in_rel_pos.y - pl.y, 0.0);
        float dep_u = max(in_rel_pos.y - pu.y, 0.0);
        float dep_d = max(in_rel_pos.y - pd.y, 0.0);
        vec2 span_x = pr.xz - pl.xz;
        vec2 span_y = pu.xz - pd.xz;
        float len_x2 = max(dot(span_x, span_x), 0.002);
        float len_y2 = max(dot(span_y, span_y), 0.002);
        vec2 raw_g = (span_x * ((dep_r - dep_l) / len_x2)) + (span_y * ((dep_u - dep_d) / len_y2));
        float raw_l = length(raw_g);
        bed_slope = min(raw_l, 3.5);
        if (raw_l > 1e-4) bed_grad_w = raw_g * (bed_slope / raw_l);
    }

    // Multi-scale Gerstner TBN + 4 rotated dual-phase capillary octaves + Toksvig AA variance
    vec3 g_n = safe_norm3(in_gerstner_n, vec3(0.0, 1.0, 0.0));
    vec3 g_t = safe_norm3(in_gerstner_t - g_n * dot(g_n, in_gerstner_t), vec3(1.0, 0.0, 0.0));
    vec3 g_b = normalize(cross(g_t, g_n));

    float wind_patch = noised2(p * 0.085 + vec2(-t * 0.042, t * 0.025)).x;
    float wind_var = mix(0.68, 1.32, wind_patch);
    float depth_damp = smoothstep(0.0, 0.085, vert_depth);
    float rip_amp = mix(0.024, 0.052, clamp(wave_sc, 0.0, 1.25)) * depth_damp * wind_var;

    // Slight anisotropic stretch along canal flow axis for authentic flowing river ripples
    vec2 p_sw = p * vec2(0.48, 0.62);
    vec2 p_ch = (ROT_B * p) * 1.12;
    vec2 p_c1 = (ROT_C * p) * 2.55;
    vec2 p_c2 = (ROT_D * p) * 5.30;

    // Pixel-footprint low-pass attenuation fades each octave cleanly before Nyquist aliasing
    float aa_sw = smoothstep(1.35, 0.25, px_world * 0.55);
    float aa_ch = smoothstep(0.95, 0.16, px_world * 1.12);
    float aa_c1 = smoothstep(0.75, 0.14, px_world * 2.55);
    float aa_c2 = smoothstep(0.62, 0.12, px_world * 5.30);

    vec3 o0 = flow_wave_octave(p_sw, flow_xz * vec2(0.48, 0.62) * 0.68 + vec2(0.0, 0.08), t, 14.0);
    vec3 o1 = flow_wave_octave(p_ch, (ROT_B * flow_xz) * 0.90 + vec2(-0.10, 0.14), t, 11.0);
    vec3 o2 = flow_wave_octave(p_c1, (ROT_C * flow_xz) * 1.25 + vec2(0.16, -0.20), t, 8.5);
    vec3 o3 = wave_octave_grad2(p_c2 - (ROT_D * flow_xz) * t * 1.15 + vec2(0.0, t * 0.22));

    // Drifting urban hydrocarbon oil-slick eddies (calm high-frequency capillary ripples)
    vec2 oil_warp = vec2(
        noised2(p * 0.36 - flow_xz * t * 0.18).x,
        noised2(p * 0.36 + vec2(11.7, 5.3) - flow_xz * t * 0.14).x
    );
    vec2 oil_uv = p * 0.22 - flow_xz * t * 0.26 + (oil_warp - 0.5) * 0.55;
    float oil_raw = fbm_scalar4(oil_uv);
    float oil_eddy = clamp(oil_raw + pier_contact * 0.10 + smoothstep(0.24, 0.02, vert_depth) * 0.05, 0.0, 1.0);
    float oil_mask = smoothstep(0.54, 0.78, oil_eddy) * smoothstep(0.015, 0.10, vert_depth);

    // Pink-spectrum wave weighting: broad rolling swells dominate silhouette/reflections,
    // mid & fine capillary octaves add crisp layered liquid glints without stippling.
    float w0 = 0.50 * aa_sw;
    float w1 = 0.32 * aa_ch;
    float w2 = 0.18 * aa_c1 * (1.0 - 0.45 * oil_mask);
    float w3 = 0.10 * aa_c2 * (1.0 - 0.72 * oil_mask);

    vec2 g_world = o0.yz * vec2(0.85, 1.08) * w0
                 + (transpose(ROT_B) * o1.yz) * w1
                 + (transpose(ROT_C) * o2.yz) * w2
                 + (transpose(ROT_D) * o3.yz) * w3;

    // Feed filtered-out sub-pixel slope variance into Toksvig roughness (zero horizon shimmer)
    float filtered_loss = 0.32 * (1.0 - aa_ch) + 0.22 * (1.0 - aa_c1) + 0.14 * (1.0 - aa_c2);
    float toksvig_var = filtered_loss * rip_amp * 2.2;

    vec2 slope_xz = g_world * rip_amp;

    // Bank & obstacle capillary interference ripples radiating cleanly off shallow seams
    float dist_aa = smoothstep(42.0, 8.0, dist);
    float shore_rip_mask = clamp(smoothstep(0.28, 0.015, vert_depth) * smoothstep(0.08, 0.34, bed_slope) + pier_contact * 0.90, 0.0, 1.0);
    if (shore_rip_mask > 0.01 && dist < 42.0) {
        float rip_phase = vert_depth * 36.0 - t * 3.2 + o0.x * 2.6;
        float cap_d = cos(rip_phase) * shore_rip_mask * 0.032 * dist_aa * aa_c1;
        vec2 slope_dir = (bed_slope > 0.02) ? (bed_grad_w / bed_slope) : vec2(0.0, 1.0);
        slope_xz += slope_dir * cap_d;
    }

    // Animated Kelvin V-wake chevron ripples fanning downstream behind piers, crates, and drums
    if ((wake_arm_l > 0.02 || wake_arm_r > 0.02) && dist < 40.0) {
        vec2 norm_l = normalize(vec2(0.42, 0.90));
        vec2 norm_r = normalize(vec2(0.42, -0.90));
        float wl_phase = dot(p, norm_l) * 12.5 - t * 3.9 + o0.x * 1.4;
        float wr_phase = dot(p, norm_r) * 12.5 - t * 3.9 + o0.x * 1.4;
        slope_xz += norm_l * (cos(wl_phase) * wake_arm_l * 0.046 * dist_aa * aa_ch);
        slope_xz += norm_r * (cos(wr_phase) * wake_arm_r * 0.046 * dist_aa * aa_ch);
    }

    // Raindrop ring ripples (dual-layer sparse organic impacts, pixel-footprint AA)
    float rain_vis = smoothstep(26.0, 3.0, dist) * rain_w * smoothstep(0.55, 0.12, px_world * 2.8);
    if (rain_vis > 0.01) {
        vec2 r_grad = compute_rain_ripples(p, t, rain_w);
        slope_xz += r_grad * (0.048 * rain_vis);
    }

    vec3 local_n = normalize(vec3(-slope_xz.x, 1.0, -slope_xz.y));
    vec3 N = normalize(g_t * local_n.x + g_n * local_n.y + g_b * local_n.z);

    vec3 V = safe_norm3(-in_rel_pos, vec3(0.0, 0.0, 1.0));
    vec3 L = safe_norm3(ubo.sun_dir_int.xyz, vec3(0.4, 0.8, 0.4));
    float ndotv = max(dot(N, V), 0.001);
    float f0_water = mix(0.026, 0.044, oil_mask * 0.72);
    float fresnel = f0_water + (1.0 - f0_water) * pow(clamp(1.0 - ndotv, 0.0, 1.0), 4.1);

    // Roughness (combines wind patches, Toksvig sub-pixel variance, rain agitation & oil damping)
    float rough_patch = mix(0.022, 0.082, wind_patch);
    float micro_rough = sqrt(clamp(
        rough_patch * rough_patch + toksvig_var * toksvig_var + rain_w * rain_w * 0.0016 + murk * 0.0004,
        0.0004, 0.088
    ));
    micro_rough = mix(micro_rough, micro_rough * 0.54, oil_mask * 0.65);
    float glint_rough = clamp(micro_rough * 0.40, 0.011, 0.072);

    // Reflection direction with gentle chop roughness lift near grazing angles
    vec3 R = reflect(-V, N);
    float r_floor = mix(0.006, 0.020, clamp(ndotv, 0.0, 1.0));
    if (R.y < r_floor) {
        R = reflect(R, vec3(0.0, 1.0, 0.0));
        R.y = max(R.y, r_floor);
        R = normalize(R);
    }

    // Dynamic skybox reflection with roughness-driven mip softening (preserves crisp night stars)
    float sky_lod = mix(0.18, 2.05, clamp(micro_rough * 4.5, 0.0, 1.0));
    vec3 sky_refl = sample_skybox_dir(R, sky_lod);
    sky_refl *= mix(0.90, 1.0, smoothstep(0.0, 0.14, R.y));

    // Adaptive projective Screen-Space Reflections:
    // 56 jittered adaptive-growth steps + 7 binary-search refinement steps + thickness gate
    // + roughness/choppiness-scaled anisotropic Karis bilateral reconstruction.
    vec3 ssr_col = sky_refl;
    float ssr_hit = 0.0;
    vec2 hit_uv = vec2(0.0);
    float hit_w_final = 1.0;
    float refl_ray_dist = 50.0;

    vec3 P0 = in_rel_pos + R * 0.025;
    vec4 c0 = ubo.view_proj * vec4(P0, 1.0);
    if (c0.w <= 0.06) {
        P0 = in_rel_pos;
        c0 = ubo.view_proj * vec4(P0, 1.0);
    }
    vec4 cd = ubo.view_proj * vec4(R, 0.0);

    if (c0.w > 0.05) {
        float t_max = 120.0;
        if (cd.w < -1e-6) t_max = min(t_max, max((0.10 - c0.w) / cd.w, 0.0));
        {
            float a = c0.x + 1.02 * c0.w;
            float b = cd.x + 1.02 * cd.w;
            if (a >= 0.0 && b < -1e-6) t_max = min(t_max, -a / b);
        }
        {
            float a = 1.02 * c0.w - c0.x;
            float b = 1.02 * cd.w - cd.x;
            if (a >= 0.0 && b < -1e-6) t_max = min(t_max, -a / b);
        }
        {
            float a = c0.y + 1.02 * c0.w;
            float b = cd.y + 1.02 * cd.w;
            if (a >= 0.0 && b < -1e-6) t_max = min(t_max, -a / b);
        }
        {
            float a = 1.02 * c0.w - c0.y;
            float b = 1.02 * cd.w - cd.y;
            if (a >= 0.0 && b < -1e-6) t_max = min(t_max, -a / b);
        }
        if (c0.z >= 0.0 && cd.z < -1e-6) t_max = min(t_max, -c0.z / cd.z);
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
            float ray_px_len = length((uv1 - uv0) * vp_full);

            const int SSR_STEPS = 56;
            float prev_a = 0.0;
            float prev_ray_w = 1.0 / max(inv_w0, 1e-5);
            bool found_cand = false;

            for (int i = 0; i < SSR_STEPS; ++i) {
                float s = (float(i) + 0.25 + ign * 0.55) / float(SSR_STEPS);
                // Quadratic-biased growth keeps foreground pier/crate steps ultra-dense
                float a = clamp(s * (0.38 + 0.62 * s), 0.0, 1.0);
                float step_px = abs(a - prev_a) * ray_px_len;

                int sub_n = (step_px > 10.0) ? 3 : ((step_px > 5.0) ? 2 : 1);
                float sub_prev = prev_a;
                float sub_prev_w = prev_ray_w;

                for (int sub = 1; sub <= 3; ++sub) {
                    if (sub > sub_n) break;
                    float frac = float(sub) / float(sub_n);
                    float ca = mix(prev_a, a, frac);
                    vec3 cndc = mix(ndc0, ndc1, ca);
                    float ray_w = 1.0 / max(mix(inv_w0, inv_w1, ca), 1e-5);
                    if (abs(cndc.x) > 1.01 || abs(cndc.y) > 1.01 || cndc.z < 0.0 || cndc.z > 1.0) {
                        sub_prev = ca;
                        sub_prev_w = ray_w;
                        continue;
                    }
                    vec2 suv = clamp((cndc.xy * 0.5 + 0.5) * uv_scale, texel_half, uv_scale - texel_half);
                    float sd = textureLod(u_water_depth, suv, 0.0).r;
                    float step_w = max(abs(ray_w - sub_prev_w), 0.05);

                    if (sd < 0.9998 && cndc.z > sd) {
                        float hit_w = linear_z_from_depth(inv_row3, cndc.xy, sd);
                        float err_w = ray_w - hit_w;
                        float coarse_thick = clamp(0.30 + hit_w * 0.032 + step_w * 1.25, 0.30, 1.85);
                        if (err_w > -0.04 && err_w < coarse_thick) {
                            // 7-step binary search pinpoints exact hit and rejects thin occluders
                            float lo = sub_prev;
                            float hi = ca;
                            for (int b = 0; b < 7; ++b) {
                                float mid = 0.5 * (lo + hi);
                                vec3 mndc = mix(ndc0, ndc1, mid);
                                vec2 muv = clamp((mndc.xy * 0.5 + 0.5) * uv_scale, texel_half, uv_scale - texel_half);
                                float msd = textureLod(u_water_depth, muv, 0.0).r;
                                bool m_hit = false;
                                if (msd < 0.9998 && mndc.z > msd) {
                                    float m_rw = 1.0 / max(mix(inv_w0, inv_w1, mid), 1e-5);
                                    float m_hw = linear_z_from_depth(inv_row3, mndc.xy, msd);
                                    if ((m_rw - m_hw) < coarse_thick) {
                                        m_hit = true;
                                    }
                                }
                                if (m_hit) hi = mid; else lo = mid;
                            }

                            vec3 fndc = mix(ndc0, ndc1, hi);
                            vec2 fuv = clamp((fndc.xy * 0.5 + 0.5) * uv_scale, texel_half, uv_scale - texel_half);
                            float fsd = textureLod(u_water_depth, fuv, 0.0).r;
                            if (fsd < 0.9998) {
                                float f_rw = 1.0 / max(mix(inv_w0, inv_w1, hi), 1e-5);
                                float f_hw = linear_z_from_depth(inv_row3, fndc.xy, fsd);
                                float depth_err = f_rw - f_hw;
                                float fine_thick = clamp(0.18 + f_hw * 0.020 + step_w * 0.30, 0.18, 0.85);
                                if (depth_err > -0.05 && depth_err < fine_thick) {
                                    vec3 hit_rel = reconstruct_rel_pos(fndc.xy, fsd);
                                    refl_ray_dist = length(hit_rel - in_rel_pos);
                                    float thick_conf = 1.0 - smoothstep(fine_thick * 0.55, fine_thick, depth_err);
                                    vec2 norm_uv = fuv / max(uv_scale, vec2(1e-4));
                                    vec2 edge = smoothstep(vec2(0.0), vec2(0.09), norm_uv)
                                              * smoothstep(vec2(0.0), vec2(0.09), vec2(1.0) - norm_uv);
                                    float dist_fade = smoothstep(120.0, 40.0, refl_ray_dist);
                                    ssr_hit = clamp(edge.x * edge.y * dist_fade * thick_conf, 0.0, 1.0);
                                    hit_uv = fuv;
                                    hit_w_final = f_hw;
                                    found_cand = true;
                                    break;
                                }
                            }
                        }
                    }
                    sub_prev = ca;
                    sub_prev_w = ray_w;
                }

                if (found_cand) break;
                prev_a = a;
                prev_ray_w = 1.0 / max(mix(inv_w0, inv_w1, a), 1e-5);
            }
        }
    }

    if (ssr_hit > 0.005) {
        vec2 ruv = clamp(hit_uv, scene_texel * 1.5, uv_scale - scene_texel * 1.5);
        vec3 center_c = min(textureLod(u_water_scene, ruv, 0.0).rgb, vec3(8.0));
        float center_luma = dot(center_c, vec3(0.2126, 0.7152, 0.0722));
        center_c /= (1.0 + max(center_luma - 2.8, 0.0) * 0.30);

        // Anisotropic roughness/choppiness-scaled Karis bilateral filter:
        // crisp near crate/pier/viaduct bases, vertically stretched on distant choppy ripples
        float chop_blur = length(slope_xz) * 24.0 + micro_rough * 12.0;
        float blur_px = clamp(0.50 + refl_ray_dist * 0.024 + chop_blur + murk * 0.25, 0.50, 3.0);
        vec2 blur_scale = vec2(blur_px, blur_px * 1.55) * scene_texel;

        float center_kw = 1.0 / (1.0 + center_luma * 0.30);
        vec3 accum_c = center_c * center_kw;
        float accum_w = center_kw;
        float depth_tol = max(1.35, hit_w_final * 0.24);

        float jr = ign * 6.2831853;
        mat2 jrot = mat2(cos(jr), sin(jr), -sin(jr), cos(jr));

        for (int k = 0; k < 8; ++k) {
            vec2 off = (jrot * SSR_POISSON_8[k]) * blur_scale;
            vec2 suv_k = clamp(ruv + off, texel_half, uv_scale - texel_half);
            float tap_d = textureLod(u_water_depth, suv_k, 0.0).r;
            if (tap_d >= 0.9998) continue;

            vec2 tndc = (suv_k / uv_scale) * 2.0 - 1.0;
            float tap_w = linear_z_from_depth(inv_row3, tndc, tap_d);
            float d_diff = abs(tap_w - hit_w_final);
            float geo_w = exp(-d_diff / depth_tol);
            if (d_diff > depth_tol * 2.6) geo_w = 0.0;

            vec3 tap_c = min(textureLod(u_water_scene, suv_k, 0.0).rgb, vec3(8.0));
            float tap_luma = dot(tap_c, vec3(0.2126, 0.7152, 0.0722));
            tap_c /= (1.0 + max(tap_luma - 2.8, 0.0) * 0.30);
            float karis_w = 1.0 / (1.0 + tap_luma * 0.30);

            float w = geo_w * karis_w;
            accum_c += tap_c * w;
            accum_w += w;
        }

        vec3 ssr_sample = accum_c / max(accum_w, 1e-4);
        ssr_col = mix(sky_refl, ssr_sample, ssr_hit);
    }

    // Continuous time-of-day weights derived strictly from live UBO sky/sun uniforms
    float hor_l = dot(ubo.sky_horizon_cnt.rgb, vec3(0.2126, 0.7152, 0.0722));
    float zen_l = dot(ubo.sky_zenith_exp.rgb, vec3(0.2126, 0.7152, 0.0722));
    float sun_warmth = clamp((ubo.sun_col_amb.r - ubo.sun_col_amb.b) * 1.45, 0.0, 1.0);
    float dusk_fac = smoothstep(0.08, 0.58, sun_warmth) * (1.0 - smoothstep(1.10, 1.85, ubo.sun_dir_int.w));
    float day_fac = clamp(smoothstep(0.20, 0.82, hor_l + zen_l * 1.25), 0.0, 1.0) * (1.0 - dusk_fac * 0.62);
    float night_fac = clamp(1.0 - smoothstep(0.025, 0.16, hor_l * 0.82 + zen_l * 1.40), 0.0, 1.0);
    float twilight_w = clamp(dusk_fac * 0.78 + night_fac, 0.0, 1.0);

    // Surface CSM shadow for direct specular glints, caustics, and deep viaduct shadow troughs
    float shadow_surf = sample_water_csm_shadow(in_rel_pos, N, L, ign);

    // Live sky-hemisphere irradiance matched to overcast/twilight depth without inflating olive scattering
    vec3 sky_zen_irr = sample_skybox_dir(vec3(0.0, 1.0, 0.0), 3.0);
    vec3 sky_hor_irr = sample_skybox_dir(safe_norm3(vec3(L.x, 0.22, L.z), vec3(0.0, 0.22, 1.0)), 2.5);
    vec3 sky_hemi_irr = mix(sky_hor_irr, sky_zen_irr, 0.58);
    vec3 amb_irr = ubo.amb_col_fog_start.rgb * max(ubo.sun_col_amb.w, 0.18);
    float amb_luma = dot(amb_irr, vec3(0.2126, 0.7152, 0.0722));
    float dark_comp = 1.0 + 0.28 * clamp((0.18 - amb_luma) / 0.16, 0.0, 1.0);
    vec3 indirect_irr = (amb_irr * 0.68 + sky_hemi_irr * 0.52 + ubo.fog_col_density.rgb * 0.12) * dark_comp;
    vec3 sun_irr = ubo.sun_col_amb.rgb * ubo.sun_dir_int.w;
    vec3 water_irr = indirect_irr * mix(0.56, 1.0, shadow_surf)
                   + sun_irr * (0.04 + 0.14 * max(dot(N, L), 0.0) * shadow_surf);

    // Smooth camera-aligned Snell refraction with dry-edge fade & foreground occlusion guard
    vec3 T_refr = refract(-V, N, 0.75);
    vec3 T_macro = refract(-V, vec3(0.0, 1.0, 0.0), 0.75);
    float refr_fade = smoothstep(0.0, 0.09, vert_depth);
    vec3 refr_delta = (T_refr - T_macro) * clamp(vert_depth * 1.15, 0.0, 0.52) * refr_fade;
    float refr_z;
    bool refr_v;
    vec2 refr_uv = project_rel_to_uv_clamped(rel_bed + refr_delta, uv_scale, texel_half, refr_z, refr_v);
    if (!refr_v) refr_uv = cur_fb_uv;

    float refr_d = textureLod(u_water_depth, refr_uv, 0.0).r;
    if (refr_d <= gl_FragCoord.z || (refr_d >= 0.9999 && scene_d < 0.9999)) {
        refr_uv = cur_fb_uv;
        refr_d = scene_d;
    }

    // Subtle chromatic dispersion in shallow clean water near camera
    vec2 refr_off = refr_uv - cur_fb_uv;
    float disp_amt = smoothstep(20.0, 2.5, dist) * (1.0 - murk * 0.50) * 0.16;
    vec2 uv_r = clamp(refr_uv + refr_off * disp_amt, texel_half, uv_scale - texel_half);
    vec2 uv_b = clamp(refr_uv - refr_off * disp_amt, texel_half, uv_scale - texel_half);
    float dr = textureLod(u_water_depth, uv_r, 0.0).r;
    float db = textureLod(u_water_depth, uv_b, 0.0).r;
    vec3 bed_hdr = vec3(
        texture(u_water_scene, (dr > gl_FragCoord.z && dr < 0.9999) ? uv_r : refr_uv).r,
        texture(u_water_scene, refr_uv).g,
        texture(u_water_scene, (db > gl_FragCoord.z && db < 0.9999) ? uv_b : refr_uv).b
    );

    // Reconstruct submerged world coordinates & project dual-layer flow-mapped Voronoi caustics
    vec2 refr_ndc = (refr_uv / uv_scale) * 2.0 - 1.0;
    vec3 rel_bed_refr = (refr_d < 0.9998) ? reconstruct_rel_pos(refr_ndc, refr_d) : rel_bed;
    float bed_depth = (refr_d < 0.9998) ? max(in_rel_pos.y - rel_bed_refr.y, 0.0) : vert_depth;
    float refr_ray_depth = (refr_d < 0.9998) ? max(length(rel_bed_refr - in_rel_pos), 0.0) : ray_depth;

    if (refr_d < 0.9998 && dist < 46.0 && bed_depth < 1.35) {
        vec3 world_bed = rel_bed_refr + ubo.cam_world_time.xyz;
        vec2 c_proj = world_bed.xz - world_bed.y * (L.xz / max(abs(L.y), 0.30));
        vec2 disp_dir = normalize(L.xz + vec2(0.35, 0.22));
        float c_chr = 0.0055;

        vec2 c_uv_a = c_proj * 2.80 - flow_xz * t * 0.62;
        vec2 c_uv_b = (ROT_B * c_proj) * 4.25 + vec2(-t * 0.20, t * 0.28);

        vec3 ca_rgb = vec3(
            voronoi_caustic_layer(c_uv_a + disp_dir * c_chr, t),
            voronoi_caustic_layer(c_uv_a, t),
            voronoi_caustic_layer(c_uv_a - disp_dir * c_chr, t)
        );
        vec3 cb_rgb = vec3(
            voronoi_caustic_layer(c_uv_b + disp_dir * c_chr * 1.1, t * 1.12),
            voronoi_caustic_layer(c_uv_b, t * 1.12),
            voronoi_caustic_layer(c_uv_b - disp_dir * c_chr * 1.1, t * 1.12)
        );

        vec3 caustic_pat = mix(ca_rgb * 0.44 + cb_rgb * 0.34, ca_rgb * cb_rgb * 1.25, 0.45);
        float c_pool = smoothstep(0.28, 0.74, fbm_scalar4(c_proj * 0.52 - flow_xz * t * 0.12));
        float bed_shadow = sample_water_csm_shadow(rel_bed_refr, vec3(0.0, 1.0, 0.0), L, ign);
        float c_depth_fade = exp(-bed_depth * 2.85) * smoothstep(0.025, 0.13, bed_depth);
        float c_dist_fade = smoothstep(42.0, 9.0, dist);
        // Crisp organic sun caustics at noon; subtle muted shimmer along shadowed dusk stair banks
        vec3 c_light = sun_irr * mix(0.04, 0.90, bed_shadow) * (1.0 - rain_w * 0.58)
                     + sky_hemi_irr * (0.042 * (0.28 + 0.72 * day_fac));
        float c_strength = mix(0.68, 0.24, murk) * c_depth_fade * c_dist_fade * (0.42 + 0.58 * c_pool);
        bed_hdr += caustic_pat * c_light * c_strength * 0.20;
    }

    // Two-stage Beer-Lambert depth absorption keeping shallow submerged bank stones subtly readable
    float optical_depth = mix(refr_ray_depth, bed_depth, 0.36);
    vec3 sigma_shallow = mix(vec3(0.92, 0.58, 0.66), vec3(1.62, 1.08, 1.22), murk);
    vec3 sigma_deep = mix(vec3(2.25, 1.38, 1.56), vec3(3.45, 2.18, 2.48), murk);
    float deep_stage = smoothstep(0.08, 0.58, optical_depth);
    vec3 transmit = mix(
        exp(-optical_depth * sigma_shallow),
        exp(-0.42 * sigma_shallow - max(optical_depth - 0.42, 0.0) * sigma_deep),
        deep_stage
    );

    // Dark blue-emerald-slate urban canal scattering albedo calibrated against AgX contrast toe:
    // stormy overcast green-slate at noon, moody deep slate-emerald-indigo at dusk/night (above 0/255)
    vec3 lin_base = custom_style ? pow(max(obj.base_color.rgb, vec3(0.02)), vec3(2.2)) : vec3(0.014, 0.032, 0.036);
    vec3 tint_hue = lin_base / max(max(lin_base.r, max(lin_base.g, lin_base.b)), 0.01);
    vec3 shallow_silt = mix(vec3(0.068, 0.096, 0.094), vec3(0.074, 0.098, 0.088), murk) * mix(vec3(1.0), tint_hue, 0.20);
    vec3 deep_emerald = mix(vec3(0.032, 0.048, 0.052), vec3(0.036, 0.049, 0.048), murk) * mix(vec3(1.0), tint_hue, 0.16);
    shallow_silt *= mix(vec3(1.0), vec3(0.54, 0.66, 0.78), twilight_w);
    deep_emerald *= mix(vec3(1.0), vec3(0.48, 0.58, 0.72), twilight_w);
    vec3 scatter_albedo = mix(shallow_silt, deep_emerald, deep_stage);
    vec3 shadow_floor = mix(vec3(0.0072, 0.0102, 0.0124), vec3(0.0098, 0.0136, 0.0164), shadow_surf) * (1.0 - night_fac * 0.25);
    vec3 water_volume = max(scatter_albedo * water_irr, shadow_floor);

    // Forward view-to-sun subsurface scatter through thin raised Gerstner crests & shallow silt
    vec3 H_sss = safe_norm3(L + N * 0.42, L);
    float fwd_scatter = pow(clamp(dot(V, -H_sss), 0.0, 1.0), 3.0);
    float crest_thin = clamp(max(in_wave_h * 16.0, 0.0) + max(1.0 - in_jacobian, 0.0) * 0.85, 0.0, 1.0);
    float shallow_sss = smoothstep(0.60, 0.05, bed_depth);
    vec3 sss_tint = mix(vec3(0.10, 0.22, 0.19), vec3(0.11, 0.17, 0.14), murk);
    vec3 sss_col = sss_tint * sun_irr * shadow_surf
                 * (fwd_scatter * (0.26 + 0.52 * crest_thin) + 0.12 * shallow_sss) * (1.0 - murk * 0.30);

    // Tiled Forward+ point/spot lights: dual-lobe GGX specular sheen + turbid diffuse water in-scatter
    vec3 sun_rad = sun_irr * shadow_surf;
    vec3 spec_glints = eval_water_ggx(N, V, L, sun_rad, micro_rough, f0_water) * 0.62
                     + eval_water_ggx(N, V, L, sun_rad, glint_rough, f0_water) * (1.20 - murk * 0.30);
    vec3 pt_water_scatter = vec3(0.0);
    vec3 pt_foam_irr = vec3(0.0);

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
            if (lgt.params.y < 0.5) continue;
            vec3 to_l = lgt.pos_rad.xyz - in_rel_pos;
            float ld = length(to_l);
            float rad = max(lgt.pos_rad.w, 0.1);
            if (ld >= rad) continue;
            vec3 ldir = to_l / max(ld, 1e-4);
            float att = pow(clamp(1.0 - ld / rad, 0.0, 1.0), 2.0);
            if (lgt.dir_spot.w < 1.2) {
                float cd_spot = dot(-ldir, safe_norm3(lgt.dir_spot.xyz, vec3(0.0, -1.0, 0.0)));
                att *= clamp((cd_spot - lgt.dir_spot.w) / max(lgt.params.x - lgt.dir_spot.w, 0.01), 0.0, 1.0);
            }
            vec3 pt_rad = lgt.col_int.rgb * lgt.col_int.w * att;
            float ndl_wrap = clamp(dot(N, ldir) * 0.65 + 0.35, 0.0, 1.0);
            vec3 pt_spec = eval_water_ggx(N, V, ldir, pt_rad, micro_rough, f0_water) * 1.45
                         + eval_water_ggx(N, V, ldir, pt_rad, glint_rough, f0_water) * 1.85;
            spec_glints += min(pt_spec, vec3(10.0));
            pt_water_scatter += pt_rad * ndl_wrap;
            pt_foam_irr += pt_rad * max(dot(g_n, ldir), 0.18);
        }
    }

    water_volume += scatter_albedo * min(pt_water_scatter, vec3(8.0)) * (0.18 + 0.22 * murk);
    vec3 under_hdr = mix(water_volume, bed_hdr, transmit) + sss_col;

    // Subtle organic hydrocarbon thin-film iridescence shimmer at grazing angles
    float film_d = mix(240.0, 560.0, fract(oil_eddy * 2.15 + oil_warp.x * 0.35));
    float cos_film = sqrt(max(1.0 - (1.0 - ndotv * ndotv) / (1.46 * 1.46), 0.12));
    float opd = 2.0 * 1.46 * film_d * cos_film;
    vec3 irid_raw = 0.5 + 0.5 * cos((2.0 * PI * opd) / vec3(645.0, 535.0, 460.0));
    float irid_luma = dot(irid_raw, vec3(0.2126, 0.7152, 0.0722));
    vec3 oil_irid = mix(vec3(irid_luma), irid_raw, 0.54);
    float oil_grazing = oil_mask * pow(clamp(1.0 - ndotv, 0.0, 1.0), 1.35) * 0.48;
    vec3 ssr_oil = ssr_col * mix(vec3(1.0), vec3(0.76) + oil_irid * 0.72, oil_grazing)
                 + oil_irid * (sky_refl * 0.22 + sun_rad * 0.05) * oil_grazing;

    float refl_w = clamp(fresnel * 1.18, 0.055, 0.96);
    vec3 col = mix(under_hdr, ssr_oil, refl_w) + spec_glints;

    // Flow-aligned scum streaks, organic bubble lace, pier/crate contact collars & Kelvin wake foam
    vec2 flow_uv = p - flow_xz * t * 0.52;
    float warp_s = noised2(flow_uv * 0.65 + vec2(0.0, t * 0.10)).x - 0.5;
    vec2 streak_uv = vec2(flow_uv.x * 0.52, flow_uv.y * 2.15 + warp_s * 1.15);
    float flow_streak = smoothstep(0.56, 0.88, fbm_scalar4(streak_uv + vec2(-t * 0.08, 0.0)));
    float streak_mask = smoothstep(0.18, 0.68, vert_depth) * smoothstep(58.0, 10.0, dist);

    float foam_fbm = fbm_scalar4(flow_uv * 2.4 + vec2(0.0, sin(flow_uv.x * 0.9 + t * 0.55) * 0.25));
    float foam_cells = cellular_foam(flow_uv * 8.2 + o0.x * 0.85, t);
    float foam_clump = smoothstep(0.36, 0.82, fbm_scalar4(flow_uv * 4.5 - vec2(t * 0.13, 0.0)));
    float foam_lace = smoothstep(0.36, 0.82, foam_fbm * 0.44 + foam_cells * 0.56) * (0.55 + 0.45 * foam_clump);

    float lap_wave = sin(t * 1.9 + p.x * 1.35 + o0.x * 2.2) * 0.014;
    float col_d = max(vert_depth + lap_wave, 0.0);

    float slope_mask = smoothstep(0.04, 0.26, bed_slope);
    float shore_feather = smoothstep(0.002, 0.022, vert_depth);
    float bank_contact = smoothstep(0.22, 0.012, col_d) * shore_feather * (0.42 + 0.58 * slope_mask);
    float shallow_wisp = smoothstep(0.46, 0.04, col_d) * slope_mask * smoothstep(0.42, 0.82, foam_fbm) * 0.58;
    float obstacle_foam = (pier_contact * 1.05 + wake_trail * 0.78) * (0.34 + 0.66 * smoothstep(0.22, 0.76, foam_lace));
    float crest_foam = smoothstep(0.74, 0.34, in_jacobian) * smoothstep(0.44, 0.82, foam_lace) * 0.52;
    float current_streaks = flow_streak * (0.28 + 0.72 * foam_cells) * streak_mask * 0.32;

    float foam_scale = clamp(foam_mult * 1.75, 0.0, 1.15);
    float foam_amt = clamp((bank_contact * (0.45 + 0.55 * foam_lace) + shallow_wisp * (0.35 + 0.65 * foam_cells) + obstacle_foam + crest_foam + current_streaks) * foam_scale, 0.0, 0.64);

    // Concave capillary wet meniscus rim catching glancing sky/lamp light along banks, piers & crates
    float meniscus_band = clamp(smoothstep(0.075, 0.003, vert_depth) * (0.35 + 0.55 * slope_mask) + pier_contact * 0.42, 0.0, 0.55);
    float meniscus_rim = smoothstep(0.004, 0.015, vert_depth) * smoothstep(0.040, 0.015, vert_depth) * (slope_mask + pier_contact * 0.85);
    col = col * (1.0 - meniscus_band * 0.30) + (sky_refl * 0.82 + pt_foam_irr * 0.14) * (meniscus_rim * 0.22);

    vec3 foam_albedo = mix(vec3(0.22, 0.26, 0.27), vec3(0.42, 0.46, 0.47), foam_cells);
    vec3 foam_irr = (amb_irr * 0.78 + sky_hemi_irr * 0.54 + ubo.fog_col_density.rgb * 0.12) * mix(1.0, dark_comp, 0.35);
    vec3 foam_lit = foam_albedo * (foam_irr * mix(0.80, 1.0, shadow_surf)
                                 + sun_irr * (0.12 + 0.62 * shadow_surf)
                                 + min(pt_foam_irr, vec3(6.0)) * 0.46);
    col = mix(col, foam_lit, foam_amt);

    // Height-layered exponential atmospheric fog with low drifting canal mist
    float fog_d = ubo.fog_col_density.w;
    if (fog_d > 1e-6 && dist > ubo.amb_col_fog_start.w) {
        vec3 wpos_w = ubo.cam_world_time.xyz + in_rel_pos;
        float height_factor = exp(-max(wpos_w.y + 2.8, 0.0) * 0.075);
        float mist_t = ubo.cam_world_time.w * 0.14;
        float mist_n = noised2(wpos_w.xz * 0.055 + vec2(mist_t, -mist_t * 0.45)).x;
        float low_mist = exp(-max(wpos_w.y + 2.4, 0.0) * 0.36) * (0.55 + 0.45 * mist_n);
        float f = 1.0 - exp(-max(dist - ubo.amb_col_fog_start.w, 0.0) * fog_d * (0.28 + 0.62 * height_factor + 0.25 * low_mist));
        vec3 hdir = safe_norm3(vec3(in_rel_pos.x, max(in_rel_pos.y * 0.15, 0.02), in_rel_pos.z), vec3(0.0, 0.02, 1.0));
        vec3 fog_sky = (ubo.skybox_params.x > 0.5) ? mix(ubo.fog_col_density.rgb, sample_skybox_dir(hdir, 1.5), 0.48) : ubo.fog_col_density.rgb;
        col = mix(col, fog_sky, clamp(f, 0.0, 0.94));
    }

    float edge_feather = smoothstep(0.0, 0.036, vert_depth);
    out_hdr = vec4(sanitize_hdr(col), edge_feather);
}
