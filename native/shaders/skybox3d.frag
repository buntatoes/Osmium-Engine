#version 450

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

layout(set = 0, binding = 7) uniform sampler2D u_skybox_tex;

layout(location = 0) in vec2 in_ndc;
layout(location = 0) out vec4 out_hdr;
layout(location = 1) out vec4 out_gbuf_mat;
layout(location = 2) out vec2 out_vel;
layout(location = 3) out vec4 out_gbuf_albedo;

const float PI = 3.14159265359;

vec3 safe_norm3(vec3 v, vec3 fallback) {
    float l2 = dot(v, v);
    return (l2 > 1e-10) ? (v * inversesqrt(l2)) : fallback;
}

float hg_sky_phase(float cos_t, float g) {
    float g2 = g * g;
    float d = max(1.0 + g2 - 2.0 * g * cos_t, 1e-4);
    return (1.0 - g2) / (4.0 * PI * d * sqrt(d));
}

float hash21(vec2 p) {
    p = fract(p * vec2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return fract(p.x * p.y);
}

float noise2d(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * (3.0 - 2.0 * f);
    float a = hash21(i);
    float b = hash21(i + vec2(1.0, 0.0));
    float c = hash21(i + vec2(0.0, 1.0));
    float d = hash21(i + vec2(1.0, 1.0));
    return mix(mix(a, b, u.x), mix(c, d, u.x), u.y);
}

float fbm_clouds(vec2 p) {
    float v = 0.0;
    float a = 0.52;
    for (int i = 0; i < 4; ++i) {
        v += a * noise2d(p);
        p = p * 2.07 + vec2(13.1, 7.4);
        a *= 0.5;
    }
    return v;
}

// Cube-face tangent projection keeps pinpoint stars strictly round from horizon to zenith
vec2 star_cube_uv(vec3 dir) {
    vec3 ad = abs(dir);
    if (ad.y >= ad.x && ad.y >= ad.z) {
        return dir.xz / max(ad.y, 1e-4);
    } else if (ad.x >= ad.z) {
        return dir.zy / max(ad.x, 1e-4) + vec2(3.1, -1.7);
    }
    return dir.xy / max(ad.z, 1e-4) + vec2(-2.3, 4.1);
}

vec3 sample_skybox_seamless(vec2 eq_uv, vec2 dx, vec2 dy) {
    return pow(max(textureGrad(u_skybox_tex, eq_uv, dx, dy).rgb, vec3(1e-5)), vec3(2.2));
}

// Dual-scale drifting cumulus/cirrus cloud wisps evaluated on upper dome
float eval_live_cloud_wisps(vec3 dir, float rain_w, float time_s, out float fine_detail) {
    float cloud_speed = max(ubo.flags.z, 0.02) * (0.85 + rain_w * 0.55);
    vec2 dome_uv = dir.xz / (dir.y + 0.22) * 1.18;
    vec2 wind_a = vec2(time_s * 0.013 * cloud_speed, time_s * 0.005 * cloud_speed);
    vec2 wind_b = vec2(time_s * 0.021 * cloud_speed, -time_s * 0.008 * cloud_speed);
    float wisp_macro = fbm_clouds(dome_uv + wind_a);
    float wisp_mid = fbm_clouds(dome_uv * 2.15 + wind_b + vec2(3.4, -1.9));
    float wisp_fine = fbm_clouds(dome_uv * 4.35 - wind_a * 0.7 + vec2(-2.1, 5.7));
    fine_detail = wisp_fine;
    return wisp_macro * 0.56 + wisp_mid * 0.29 + wisp_fine * 0.15;
}

// Subtle tilted galactic dust band intensity for crisp non-cartoonish night skies
float eval_galactic_band(vec3 dir) {
    vec3 gal_n = normalize(vec3(0.42, 0.76, -0.49));
    float d = dot(dir, gal_n);
    float band = exp(-(d * d) / 0.045);
    float rift = fbm_clouds(star_cube_uv(dir) * 2.8 + vec2(7.1, -3.4));
    return band * smoothstep(0.28, 0.78, rift);
}

vec3 eval_dynamic_sky(vec3 dir, vec3 env_lin, float rain_w, bool include_stars, float time_s) {
    vec3 sun_dir = safe_norm3(ubo.sun_dir_int.xyz, vec3(0.0, 1.0, 0.0));
    float cos_theta = max(dot(dir, sun_dir), 0.0);

    // Derive continuous time-of-day weights directly from live UBO sky/sun uniforms
    float hor_l = dot(ubo.sky_horizon_cnt.rgb, vec3(0.2126, 0.7152, 0.0722));
    float zen_l = dot(ubo.sky_zenith_exp.rgb, vec3(0.2126, 0.7152, 0.0722));
    float sun_warmth = clamp((ubo.sun_col_amb.r - ubo.sun_col_amb.b) * 1.45, 0.0, 1.0);
    float dusk_fac = smoothstep(0.08, 0.58, sun_warmth) * (1.0 - smoothstep(1.10, 1.85, ubo.sun_dir_int.w));
    float day_fac = clamp(smoothstep(0.20, 0.82, hor_l + zen_l * 1.25), 0.0, 1.0) * (1.0 - dusk_fac * 0.62);
    float night_fac = clamp(1.0 - smoothstep(0.025, 0.16, hor_l * 0.82 + zen_l * 1.40), 0.0, 1.0);

    float raw_luma = dot(env_lin, vec3(0.2126, 0.7152, 0.0722));
    float cloud_open = smoothstep(0.025, 0.50, raw_luma);
    float cloud_thick = 1.0 - cloud_open;
    float exp_scale = clamp(ubo.skybox_params.y, 0.1, 2.5);

    // Live vertical sky dome gradient from UBO zenith/horizon with richer twilight stratification
    float up = clamp(dir.y, 0.0, 1.0);
    vec3 deep_zen = mix(ubo.sky_zenith_exp.rgb, ubo.sky_zenith_exp.rgb * vec3(0.76, 0.84, 1.12), dusk_fac * 0.55 + night_fac * 0.45);
    vec3 sky_grad = mix(ubo.sky_horizon_cnt.rgb, deep_zen, pow(max(up, 1e-5), mix(0.58, 0.40, dusk_fac)));

    // Keep distant skyline silhouettes crisp right at the horizon while relighting clouds dynamically
    float skyline_band = smoothstep(0.048, 0.004, dir.y) * smoothstep(-0.02, 0.004, dir.y);
    float silhouette = smoothstep(0.14, 0.025, raw_luma) * skyline_band;

    // Cloud bellies stay rich slate/indigo (never flat gray mud); sunlit breaks carry crisp coastal-to-overcast contrast
    vec3 belly_base = mix(deep_zen, ubo.amb_col_fog_start.rgb, 0.28);
    vec3 cloud_dark = belly_base * mix(0.24, 0.42, day_fac);
    cloud_dark = mix(cloud_dark, vec3(0.007, 0.011, 0.022), night_fac * 0.72);
    vec3 day_break = mix(sky_grad, vec3(0.90, 0.94, 0.99), 0.26);
    vec3 overcast_break = mix(sky_grad, day_break, day_fac * (1.0 - dusk_fac) * 0.58);
    vec3 cloud_lit = overcast_break * mix(1.06, 1.72, cloud_open);

    // Dual-lobe Rayleigh/Mie twilight glow and warm cloud-underside scatter along live sun azimuth
    vec2 dir_h = dir.xz;
    vec2 sun_h = sun_dir.xz;
    float dir_hlen = length(dir_h);
    float sun_hlen = length(sun_h);
    float az_dot = (dir_hlen > 1e-4 && sun_hlen > 1e-4) ? max(dot(dir_h / dir_hlen, sun_h / sun_hlen), 0.0) : 0.0;
    float anti_az = clamp((dir_hlen > 1e-4 && sun_hlen > 1e-4) ? -dot(dir_h / dir_hlen, sun_h / sun_hlen) : 0.0, 0.0, 1.0);

    float horizon_band = exp(-pow(max(dir.y, 1e-5) / mix(0.16, 0.21, dusk_fac), 1.62));
    float az_safe = max(az_dot, 1e-5);
    float cos_safe = max(cos_theta, 1e-5);
    float mie_twilight = hg_sky_phase(cos_theta, 0.72) * 0.58 + hg_sky_phase(cos_theta, 0.30) * 0.42;
    // Controlled amber-gold twilight glow keeps clear separation against deep indigo zenith (no chalky pink washout)
    float sunset_glow = dusk_fac * (pow(az_safe, 2.8) * 0.52 + pow(az_safe, 9.0) * 0.95 + clamp(mie_twilight * 0.34, 0.0, 0.68)) * horizon_band;
    float cloud_edge_rim = smoothstep(0.06, 0.48, raw_luma) * (1.0 - smoothstep(0.56, 0.88, raw_luma));
    float cloud_underside = smoothstep(0.08, 0.52, cloud_thick) * (1.0 - smoothstep(0.58, 0.94, cloud_thick)) * exp(-up * 2.5);

    vec3 gold_rim = mix(ubo.sun_col_amb.rgb, vec3(1.0, 0.56, 0.20), 0.62);
    vec3 rose_rim = vec3(0.86, 0.35, 0.34);
    vec3 warm_rim = mix(gold_rim, rose_rim, clamp(anti_az * 0.55 + clamp(up * 1.40, 0.0, 0.45), 0.0, 0.68));
    // Sculpted cloud contrast curve accentuates crisp lit shoulders over moody storm undersides
    float cloud_contrast = smoothstep(0.04, 0.90, pow(max(cloud_open, 1e-4), mix(1.08, 0.92, day_fac)));
    vec3 sky_col = mix(cloud_dark, cloud_lit, cloud_contrast);

    // Subtle anti-solar dusty violet-rose Belt of Venus band for layered atmospheric scale
    float venus_d = (up - 0.12) / 0.085;
    float venus_band = exp(-venus_d * venus_d) * pow(max(anti_az, 1e-5), 1.45) * dusk_fac;
    sky_col += vec3(0.18, 0.085, 0.145) * venus_band * (0.42 + 0.58 * cloud_open) * (1.0 - rain_w * 0.55);

    // Balanced horizon warmth + sculpted cloud-rim silver/amber lining
    sky_col += ubo.sky_horizon_cnt.rgb * (dusk_fac * horizon_band * (0.14 + 0.34 * cloud_open));
    sky_col += warm_rim * (sunset_glow * (0.34 + 0.72 * cloud_open)
             + dusk_fac * (pow(cos_safe, 4.5) * 0.64 + 0.24 * pow(az_safe, 2.2) * horizon_band)
             * (cloud_edge_rim * 0.95 + cloud_underside * 0.58)) * (1.0 - rain_w * 0.36);

    // Crisp daytime sun break + forward Mie silver lining (breaks up flat overcast gray!)
    float mie_day = pow(cos_safe, 7.0) * 0.14 + pow(cos_safe, 32.0) * 0.42 * cloud_open + pow(cos_safe, 180.0) * 0.78 * cloud_open;
    vec3 day_key = mix(ubo.sun_col_amb.rgb, vec3(1.0, 0.96, 0.89), 0.35);
    sky_col += day_key * mie_day * day_fac * (1.0 - rain_w * 0.48) * max(ubo.sun_dir_int.w, 0.35);
    float day_silver = cloud_edge_rim * pow(cos_safe, 3.0) * day_fac * (1.0 - rain_w * 0.45) * 0.24;
    sky_col += day_key * day_silver;

    // Crisp non-cartoonish lunar disc, 22-degree ice halo & subtle silver cloud-edge lining at night
    float moon_d = (cos_theta - 0.927) / 0.032;
    float moon_ring = exp(-moon_d * moon_d) * 0.10 * mix(0.40, 1.0, cloud_thick);
    float moon_disc = smoothstep(0.99935, 0.99972, cos_theta) * 1.45 * smoothstep(0.18, 0.65, cloud_open);
    float moon_glow = night_fac * (pow(cos_safe, 16.0) * 0.18 + pow(cos_safe, 72.0) * 0.34 + moon_ring + pow(cos_safe, 420.0) * 0.46 * cloud_open + moon_disc);
    vec3 moon_tint = mix(ubo.sun_col_amb.rgb, vec3(0.76, 0.86, 1.0), 0.62);
    sky_col += moon_tint * moon_glow * (1.0 - rain_w * 0.56);
    sky_col += moon_tint * (night_fac * cloud_edge_rim * pow(cos_safe, 4.0) * 0.16 * (1.0 - rain_w * 0.55));

    // Deeper obsidian-indigo night sky with restrained warm-cool industrial horizon glow
    float gal_mask = night_fac * smoothstep(0.10, 0.45, up) * cloud_open * (1.0 - rain_w * 0.85);
    sky_col += vec3(0.014, 0.020, 0.034) * (eval_galactic_band(dir) * gal_mask);
    vec3 urban_glow = mix(vec3(0.016, 0.022, 0.038), vec3(0.044, 0.032, 0.022), 0.38) * exp(-up * 14.5) * night_fac;
    sky_col += urban_glow * (1.0 - rain_w * 0.35);

    // Preserve sculptural dusk chroma detail from the 2K equirectangular cloud bake
    float tex_chroma_w = dusk_fac * smoothstep(0.03, 0.45, raw_luma) * 0.24;
    sky_col = mix(sky_col, env_lin * 1.18, tex_chroma_w);

    // Apply distant skyline silhouette near the horizon
    sky_col = mix(sky_col, belly_base * 0.16 + vec3(0.004, 0.005, 0.009), silhouette * 0.88);

    // Normalize exposure across 24h cycle so noon has crisp depth and sunset/night stay rich
    float tod_exp = mix(0.96, 0.88, day_fac);
    sky_col *= mix(1.0, exp_scale, 0.72) * tod_exp;

    // Multi-scale drifting layered cloud wisps & high cirrus streaks above horizon
    if (dir.y > 0.004) {
        float wisp_fine = 0.0;
        float wisp = eval_live_cloud_wisps(dir, rain_w, time_s, wisp_fine);
        float wisp_mask = smoothstep(0.41, 0.77, wisp) * smoothstep(0.004, 0.15, dir.y) * (1.0 - smoothstep(0.26, 0.72, dir.y));
        float wisp_edge = smoothstep(0.39, 0.56, wisp) * (1.0 - smoothstep(0.58, 0.78, wisp));
        vec3 mist_base = mix(belly_base * 0.68, sky_grad * mix(0.94, 1.24, day_fac), smoothstep(0.42, 0.78, wisp));
        vec3 mist_tint = mix(ubo.fog_col_density.rgb * 0.84, mist_base, 0.62)
                       + warm_rim * (dusk_fac * (sunset_glow * 0.22 + wisp_edge * pow(az_safe, 2.4) * 0.36) * (1.0 - rain_w * 0.45))
                       + day_key * (day_fac * wisp_edge * pow(cos_safe, 3.0) * 0.22 * (1.0 - rain_w * 0.50))
                       + moon_tint * (night_fac * wisp_edge * pow(cos_safe, 5.0) * 0.10 * (1.0 - rain_w * 0.55));
        float wisp_alpha = (0.16 + rain_w * 0.22) * (0.78 + 0.22 * wisp_fine);
        sky_col = mix(sky_col, mist_tint, wisp_mask * wisp_alpha);

        // High-altitude sunlit cirrus streaks visible through clear zenith rifts
        vec2 ci_uv = vec2(dir.x * 1.9 + dir.z * 0.7, dir.z * 0.9 - dir.x * 0.4) / (dir.y + 0.35);
        float ci_n = fbm_clouds(ci_uv + vec2(time_s * 0.004, 0.0));
        float ci_mask = smoothstep(0.55, 0.82, ci_n) * smoothstep(0.10, 0.36, dir.y) * smoothstep(0.28, 0.72, cloud_open) * (1.0 - rain_w * 0.85);
        vec3 ci_col = mix(mix(vec3(0.76, 0.84, 0.96), warm_rim, dusk_fac * 0.78), moon_tint * 0.22, night_fac);
        sky_col = mix(sky_col, ci_col, ci_mask * mix(0.20, 0.09, night_fac));
    }

    // 3-tier crisp non-cartoonish round pinpoint starfield visible strictly through genuine cloud breaks
    float star_str = ubo.flags.w * (1.0 - rain_w * 0.82);
    if (include_stars && star_str > 0.01 && dir.y > 0.04) {
        float star_vis = clamp(1.0 - smoothstep(0.015, 0.13, zen_l + hor_l * 0.30), 0.0, 1.0);
        float gap_mask = smoothstep(0.05, 0.22, dir.y) * smoothstep(0.24, 0.72, cloud_open) * smoothstep(0.54, 0.14, cloud_thick);
        if (star_vis * gap_mask > 0.015) {
            vec2 sp = star_cube_uv(dir);
            float star_sum = 0.0;
            vec3 star_tint = vec3(0.86, 0.92, 1.0);

            // Tier 1: Rare bright spectral anchor stars (sharp pinpoint Gaussian, subtle realistic color temp)
            vec2 g0 = sp * 68.0 + vec2(3.7, -5.1);
            vec2 f0 = fract(g0);
            float h0 = hash21(floor(g0));
            if (h0 > 0.9962) {
                vec2 ctr0 = vec2(0.24 + 0.52 * fract(h0 * 41.7), 0.24 + 0.52 * fract(h0 * 83.3));
                vec2 dd0 = f0 - ctr0;
                float tw0 = 0.82 + 0.18 * sin(time_s * 1.9 + h0 * 57.0);
                float mag0 = smoothstep(0.9962, 0.9998, h0);
                star_sum += exp(-dot(dd0, dd0) * 210.0) * (0.95 + 1.45 * mag0) * tw0;
                star_tint = mix(vec3(0.76, 0.86, 1.0), vec3(1.0, 0.89, 0.74), fract(h0 * 23.1));
            }
            // Tier 2: Crisp primary field stars
            vec2 g1 = sp * 124.0;
            vec2 f1 = fract(g1);
            float h1 = hash21(floor(g1));
            if (h1 > 0.9935) {
                vec2 ctr1 = vec2(0.24 + 0.52 * fract(h1 * 37.3), 0.24 + 0.52 * fract(h1 * 91.7));
                vec2 dd1 = f1 - ctr1;
                float mag1 = smoothstep(0.9935, 0.9995, h1);
                float tw1 = 0.78 + 0.22 * sin(time_s * 2.3 + h1 * 43.0);
                float s1 = exp(-dot(dd1, dd1) * 195.0) * (0.38 + 1.05 * mag1) * tw1;
                vec3 t1 = mix(vec3(0.80, 0.89, 1.0), vec3(1.0, 0.92, 0.80), fract(h1 * 19.7));
                star_tint = (s1 > star_sum) ? t1 : star_tint;
                star_sum += s1;
            }
            // Tier 3: Fine faint background dust stars
            vec2 g2 = sp * 215.0 + vec2(19.3, 7.1);
            vec2 f2 = fract(g2);
            float h2 = hash21(floor(g2));
            if (h2 > 0.9915) {
                vec2 ctr2 = vec2(0.26 + 0.48 * fract(h2 * 53.1), 0.26 + 0.48 * fract(h2 * 71.9));
                vec2 dd2 = f2 - ctr2;
                float tw2 = 0.84 + 0.16 * sin(time_s * 1.5 + h2 * 67.0);
                star_sum += exp(-dot(dd2, dd2) * 240.0) * 0.26 * tw2;
            }
            sky_col += star_tint * (star_sum * star_vis * gap_mask * star_str);
        }
    }

    // Coherent aerial horizon fog belt matching pbr3d.frag Rayleigh/Mie distant haze
    vec3 cool_fog = mix(ubo.fog_col_density.rgb, ubo.sky_horizon_cnt.rgb, 0.34) * mix(vec3(0.94, 0.98, 1.06), vec3(1.0), night_fac * 0.45);
    vec3 matched_fog = cool_fog + warm_rim * (dusk_fac * pow(az_safe, 4.5) * 0.18 * (1.0 - rain_w * 0.40));
    float fog_scale = clamp(ubo.fog_col_density.w * 215.0, 0.26, 0.95);
    float bm_d = (dir.y - 0.002) / 0.056;
    float band_mist = exp(-bm_d * bm_d) * mix(0.22, 0.40, rain_w) * fog_scale;
    sky_col = mix(sky_col, matched_fog, band_mist);

    // Smoothly harmonize lower hemisphere bounce below horizon
    float lower_w = smoothstep(-0.02, -0.45, dir.y);
    vec3 ground_bounce = ubo.fog_col_density.rgb * mix(0.52, 0.32, night_fac);
    sky_col = mix(sky_col, ground_bounce, lower_w * 0.74);
    sky_col = mix(sky_col, ubo.fog_col_density.rgb * mix(0.74, 0.52, night_fac), rain_w * 0.18);
    return max(sky_col, vec3(0.0));
}

void main() {
    vec4 far_pt = ubo.inv_view_proj_rot * vec4(in_ndc, 1.0, 1.0);
    vec3 dir = safe_norm3(far_pt.xyz / max(abs(far_pt.w), 1e-5), vec3(0.0, 0.0, 1.0));
    vec3 sun_dir = safe_norm3(ubo.sun_dir_int.xyz, vec3(0.0, 1.0, 0.0));

    float up = clamp(dir.y, 0.0, 1.0);
    float horizon_t = pow(max(1.0 - up, 1e-5), 2.6);
    vec3 rayleigh = mix(ubo.sky_zenith_exp.rgb, ubo.sky_horizon_cnt.rgb, horizon_t);

    // Below horizon blends smoothly into muted ground atmospheric bounce
    float below = clamp(-dir.y * 4.0, 0.0, 1.0);
    rayleigh = mix(rayleigh, ubo.fog_col_density.rgb * 0.55, below);

    float rain_w = clamp(ubo.weather_params.x, 0.0, 1.0);
    float cos_theta = max(dot(dir, sun_dir), 0.0);
    bool custom_sky = (ubo.skybox_params.x > 0.5);

    // Hoist equirectangular UV and derivatives above branch for uniform control flow across all vendors
    float rot = ubo.skybox_params.z;
    float rc = cos(rot);
    float rs = sin(rot);
    vec3 sdir = vec3(dir.x * rc - dir.z * rs, dir.y, dir.x * rs + dir.z * rc);
    vec2 eq_uv = vec2(atan(sdir.z, sdir.x) * (0.5 / PI) + 0.5, acos(clamp(sdir.y, -1.0, 1.0)) / PI);
    eq_uv.y = clamp(eq_uv.y, 0.001, 0.999);
    vec2 eq_dx = dFdx(eq_uv);
    vec2 eq_dy = dFdy(eq_uv);
    if (abs(eq_dx.x) > 0.5) eq_dx.x -= sign(eq_dx.x);
    if (abs(eq_dy.x) > 0.5) eq_dy.x -= sign(eq_dy.x);

    if (custom_sky) {
        vec3 env_lin = sample_skybox_seamless(eq_uv, eq_dx, eq_dy);
        rayleigh = eval_dynamic_sky(dir, env_lin, rain_w, true, ubo.cam_world_time.w);
    } else {
        rayleigh = mix(rayleigh, ubo.fog_col_density.rgb * 0.85, rain_w * 0.42);
    }

    // Nighttime pinpoint starfield (cube-projected round stars for procedural sky fallback)
    float star_str = ubo.flags.w * (1.0 - rain_w * 0.85);
    if (!custom_sky && star_str > 0.01 && dir.y > 0.05) {
        float sky_luma = dot(ubo.sky_zenith_exp.rgb, vec3(0.299, 0.587, 0.114));
        float night_mask = clamp((0.16 - sky_luma) / 0.14, 0.0, 1.0) * smoothstep(0.05, 0.25, dir.y);
        if (night_mask > 0.01) {
            vec2 sp = star_cube_uv(dir);
            vec2 g = sp * 115.0;
            vec2 f = fract(g);
            float h = hash21(floor(g));
            if (h > 0.9945) {
                vec2 ctr = vec2(0.24 + 0.52 * fract(h * 37.3), 0.24 + 0.52 * fract(h * 91.7));
                vec2 dd = f - ctr;
                float twinkle = 0.76 + 0.24 * sin(ubo.cam_world_time.w * 2.2 + h * 40.0);
                float star = exp(-dot(dd, dd) * 145.0) * smoothstep(0.9945, 0.9996, h) * twinkle * night_mask * star_str * 1.65;
                rayleigh += vec3(0.86, 0.92, 1.0) * star;
            }
        }
    }

    // Mie forward sun scatter + crisp solar disc + multi-layer FBM cloud deck (procedural sky dome only)
    vec3 color = rayleigh;
    if (!custom_sky) {
        float cos_safe_p = max(cos_theta, 1e-5);
        float mie_halo = pow(cos_safe_p, 12.0) * 0.35 + pow(cos_safe_p, 96.0) * 0.9;
        float sun_disc = smoothstep(0.99945, 0.99985, dot(dir, sun_dir)) * 18.0 * (1.0 - rain_w * 0.75);
        vec3 sun_col = ubo.sun_col_amb.rgb * max(ubo.sun_dir_int.w, 0.5);
        color += sun_col * (mie_halo * (1.0 - rain_w * 0.45) + sun_disc);

        float cloud_cov = max(ubo.flags.y, rain_w * 0.82);
        if (cloud_cov > 0.01 && dir.y > 0.01) {
            float cloud_speed = max(ubo.flags.z, 0.01) * (1.0 + rain_w * 0.65);
            vec2 dome_uv = dir.xz / (dir.y + 0.18) * 1.45;
            dome_uv += vec2(ubo.cam_world_time.w * 0.025 * cloud_speed, ubo.cam_world_time.w * 0.011 * cloud_speed);
            float n = fbm_clouds(dome_uv);
            float n_detail = fbm_clouds(dome_uv * 2.3 + vec2(4.7, -3.2));
            float cloud_h = mix(n, n_detail, 0.32);
            float thresh = mix(0.76, 0.32, clamp(cloud_cov, 0.0, 1.0));
            float density = smoothstep(thresh, thresh + 0.25, cloud_h) * smoothstep(0.01, 0.20, dir.y);
            float silver_lining = pow(max(cos_theta, 1e-5), 6.0) * 0.48 * (1.0 - rain_w * 0.55);
            vec3 cloud_lit = mix(ubo.sky_horizon_cnt.rgb * 0.65, vec3(1.0), 0.55) * max(ubo.sun_dir_int.w * 0.55, 0.22)
                           + ubo.sun_col_amb.rgb * silver_lining;
            vec3 cloud_dark = ubo.fog_col_density.rgb * mix(0.54, 0.35, rain_w);
            vec3 cloud_col = mix(cloud_dark, cloud_lit, clamp(0.35 + 0.65 * cloud_h, 0.0, 1.0));
            color = mix(color, cloud_col, clamp(density * 0.88, 0.0, 0.94));
        }

        float horiz_haze = smoothstep(0.08, -0.02, dir.y);
        color = mix(color, ubo.fog_col_density.rgb, horiz_haze * 0.72);
    }

    vec4 curr_sky = ubo.unjit_view_proj * vec4(dir * 1000.0, 1.0);
    vec4 prev_sky = ubo.prev_unjit_view_proj * vec4(dir * 1000.0, 1.0);
    vec2 sky_vel = vec2(0.0);
    if (curr_sky.w > 1e-4 && prev_sky.w > 1e-4) {
        vec2 c_uv = (curr_sky.xy / curr_sky.w) * 0.5 + 0.5;
        vec2 p_uv = (prev_sky.xy / prev_sky.w) * 0.5 + 0.5;
        vec2 dv = p_uv - c_uv;
        if (!any(isnan(dv)) && !any(isinf(dv))) {
            sky_vel = clamp(dv, vec2(-2.0), vec2(2.0));
        }
    }

    out_hdr = vec4(color, 1.0);
    out_gbuf_mat = vec4(0.0, 0.0, 1.0, 0.0);
    out_vel = sky_vel;
    out_gbuf_albedo = vec4(0.0);
}
