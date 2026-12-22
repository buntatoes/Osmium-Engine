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
} ubo;

layout(set = 0, binding = 7) uniform sampler2D u_skybox_tex;

layout(location = 0) in vec2 in_ndc;
layout(location = 0) out vec4 out_hdr;

const float PI = 3.14159265359;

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

vec3 sample_skybox_seamless(vec3 dir) {
    float rot = ubo.skybox_params.z;
    float rc = cos(rot);
    float rs = sin(rot);
    vec3 sdir = vec3(dir.x * rc - dir.z * rs, dir.y, dir.x * rs + dir.z * rc);
    vec2 eq_uv = vec2(atan(sdir.z, sdir.x) * (0.5 / PI) + 0.5, acos(clamp(sdir.y, -1.0, 1.0)) / PI);
    eq_uv.y = clamp(eq_uv.y, 0.001, 0.999);
    // Wrap horizontal UV derivative across atan(+/-PI) boundary to eliminate vertical mipmap seam
    vec2 dx = dFdx(eq_uv);
    vec2 dy = dFdy(eq_uv);
    if (abs(dx.x) > 0.5) dx.x -= sign(dx.x);
    if (abs(dy.x) > 0.5) dy.x -= sign(dy.x);
    return pow(max(textureGrad(u_skybox_tex, eq_uv, dx, dy).rgb, vec3(0.0)), vec3(2.2));
}

vec3 safe_norm3(vec3 v, vec3 fallback) {
    float l2 = dot(v, v);
    return (l2 > 1e-10) ? (v * inversesqrt(l2)) : fallback;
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

    // Live vertical sky dome gradient from UBO zenith/horizon
    float up = clamp(dir.y, 0.0, 1.0);
    vec3 sky_grad = mix(ubo.sky_horizon_cnt.rgb, ubo.sky_zenith_exp.rgb, pow(up, mix(0.60, 0.48, dusk_fac)));

    // Keep distant skyline silhouettes crisp right at the horizon while relighting clouds dynamically
    float skyline_band = smoothstep(0.045, 0.004, dir.y) * smoothstep(-0.02, 0.004, dir.y);
    float silhouette = smoothstep(0.14, 0.025, raw_luma) * skyline_band;

    // Cloud bellies stay rich indigo/slate (never flat black); breaks transmit live sky luminance
    vec3 belly_base = mix(ubo.sky_zenith_exp.rgb, ubo.amb_col_fog_start.rgb, 0.32);
    vec3 cloud_dark = belly_base * mix(0.32, 0.56, day_fac);
    cloud_dark = mix(cloud_dark, vec3(0.008, 0.011, 0.022), night_fac * 0.55);
    vec3 cloud_lit = sky_grad * mix(1.05, 1.72, cloud_open);

    // Subtle warm sunlit/sunset rims wrapping cloud undersides along the live sun azimuth
    vec2 dir_h = dir.xz;
    vec2 sun_h = sun_dir.xz;
    float dir_hlen = length(dir_h);
    float sun_hlen = length(sun_h);
    float az_dot = (dir_hlen > 1e-4 && sun_hlen > 1e-4) ? max(dot(dir_h / dir_hlen, sun_h / sun_hlen), 0.0) : 0.0;

    float horizon_band = exp(-pow(max(dir.y, 0.0) / mix(0.18, 0.25, dusk_fac), 1.60));
    float sunset_glow = dusk_fac * (pow(az_dot, 2.8) * 0.92 + pow(az_dot, 9.0) * 1.18) * horizon_band;
    float cloud_edge_rim = smoothstep(0.08, 0.52, raw_luma) * (1.0 - smoothstep(0.60, 0.92, raw_luma));
    float anti_az = 1.0 - az_dot;

    vec3 gold_rim = mix(ubo.sun_col_amb.rgb, vec3(1.0, 0.56, 0.20), 0.42);
    vec3 rose_rim = vec3(0.95, 0.36, 0.38);
    vec3 warm_rim = mix(gold_rim, rose_rim, clamp(anti_az * 0.55 + clamp(dir.y * 1.6, 0.0, 0.45), 0.0, 0.72));
    vec3 sky_col = mix(cloud_dark, cloud_lit, smoothstep(0.06, 0.92, cloud_open));
    // Broad warm dusk horizon belt + golden/rose cloud-edge scattering at sunset
    sky_col += ubo.sky_horizon_cnt.rgb * (dusk_fac * horizon_band * (0.28 + 0.54 * cloud_open));
    sky_col += warm_rim * (sunset_glow * (0.45 + 0.96 * cloud_open) + dusk_fac * (pow(cos_theta, 4.5) * 0.68 + 0.24 * pow(az_dot, 1.8) * horizon_band) * cloud_edge_rim) * (1.0 - rain_w * 0.38);

    // Daytime forward Mie cloud break + crisp silver-blue daylight depth
    float mie_day = pow(cos_theta, 6.0) * 0.12 + pow(cos_theta, 24.0) * 0.34 * cloud_open;
    sky_col += ubo.sun_col_amb.rgb * mie_day * day_fac * (1.0 - rain_w * 0.45) * max(ubo.sun_dir_int.w, 0.3);

    // Subtle misty lunar corona & 22-degree atmospheric halo around live moon direction at night
    float moon_d = (cos_theta - 0.927) / 0.036;
    float moon_ring = exp(-moon_d * moon_d) * 0.14 * mix(0.45, 1.0, cloud_thick);
    float moon_glow = night_fac * (pow(cos_theta, 12.0) * 0.26 + pow(cos_theta, 56.0) * 0.42 + moon_ring + pow(cos_theta, 320.0) * 0.55 * cloud_open);
    vec3 moon_tint = mix(ubo.sun_col_amb.rgb, vec3(0.72, 0.84, 1.0), 0.55);
    sky_col += moon_tint * moon_glow * (1.0 - rain_w * 0.50);

    // Keep subtle dusk chroma texture detail strictly near sunset so noon/night stay hue-pure
    float tex_chroma_w = dusk_fac * smoothstep(0.04, 0.40, raw_luma) * 0.16;
    sky_col = mix(sky_col, env_lin * 1.15, tex_chroma_w);

    // Apply distant skyline silhouette near the horizon
    sky_col = mix(sky_col, belly_base * 0.18 + vec3(0.004, 0.005, 0.009), silhouette * 0.85);

    // Normalize exposure across 24h cycle so noon stays crisp and sunset/night remain luminous & readable
    float tod_exp = mix(1.0, 0.86, day_fac);
    sky_col *= mix(1.0, exp_scale, 0.72) * tod_exp;

    // Dual-scale drifting atmospheric wisps above horizon
    if (dir.y > 0.003) {
        float cloud_speed = max(ubo.flags.z, 0.02) * (0.85 + rain_w * 0.55);
        vec2 dome_uv = dir.xz / (dir.y + 0.24) * 1.15;
        vec2 wind_a = vec2(time_s * 0.014 * cloud_speed, time_s * 0.006 * cloud_speed);
        vec2 wind_b = vec2(time_s * 0.022 * cloud_speed, -time_s * 0.008 * cloud_speed);
        float wisp_macro = fbm_clouds(dome_uv + wind_a);
        float wisp_fine = fbm_clouds(dome_uv * 2.15 + wind_b + vec2(3.4, -1.9));
        float wisp = wisp_macro * 0.65 + wisp_fine * 0.35;
        float wisp_mask = smoothstep(0.42, 0.78, wisp) * smoothstep(0.003, 0.14, dir.y) * (1.0 - smoothstep(0.22, 0.60, dir.y));
        float wisp_edge = smoothstep(0.40, 0.58, wisp) * (1.0 - smoothstep(0.60, 0.80, wisp));
        vec3 mist_base = mix(belly_base * 0.74, sky_grad * mix(0.95, 1.18, day_fac), smoothstep(0.42, 0.78, wisp));
        vec3 mist_tint = mix(ubo.fog_col_density.rgb * 0.88, mist_base, 0.58)
                       + warm_rim * (dusk_fac * (sunset_glow * 0.24 + wisp_edge * pow(az_dot, 2.2) * 0.26) * (1.0 - rain_w * 0.45));
        sky_col = mix(sky_col, mist_tint, wisp_mask * (0.14 + rain_w * 0.22));
    }

    // Dual-scale crisp round pinpoint starfield visible strictly through genuine cloud breaks
    float star_str = ubo.flags.w * (1.0 - rain_w * 0.78);
    if (include_stars && star_str > 0.01 && dir.y > 0.05) {
        float star_vis = clamp(1.0 - smoothstep(0.015, 0.14, zen_l + hor_l * 0.32), 0.0, 1.0);
        float gap_mask = smoothstep(0.06, 0.22, dir.y) * smoothstep(0.32, 0.78, cloud_open) * smoothstep(0.46, 0.12, cloud_thick);
        if (star_vis * gap_mask > 0.02) {
            vec2 sp = star_cube_uv(dir);
            // Primary crisp pinpoint round stars
            vec2 g1 = sp * 115.0;
            vec2 id1 = floor(g1);
            vec2 f1 = fract(g1);
            float h1 = hash21(id1);
            float star_sum = 0.0;
            vec3 star_tint = vec3(0.86, 0.92, 1.0);
            if (h1 > 0.9945) {
                vec2 ctr1 = vec2(0.24 + 0.52 * fract(h1 * 37.3), 0.24 + 0.52 * fract(h1 * 91.7));
                vec2 dd1 = f1 - ctr1;
                float r2 = dot(dd1, dd1);
                float mag1 = smoothstep(0.9945, 0.9996, h1);
                float tw1 = 0.76 + 0.24 * sin(time_s * 2.1 + h1 * 43.0);
                star_sum += exp(-r2 * 145.0) * (0.48 + 1.38 * mag1) * tw1;
                star_tint = mix(vec3(0.80, 0.89, 1.0), vec3(1.0, 0.92, 0.80), fract(h1 * 19.7));
            }
            // Faint secondary distant dust stars
            vec2 g2 = sp * 195.0 + vec2(19.3, 7.1);
            vec2 id2 = floor(g2);
            vec2 f2 = fract(g2);
            float h2 = hash21(id2);
            if (h2 > 0.9940) {
                vec2 ctr2 = vec2(0.26 + 0.48 * fract(h2 * 53.1), 0.26 + 0.48 * fract(h2 * 71.9));
                vec2 dd2 = f2 - ctr2;
                float tw2 = 0.80 + 0.20 * sin(time_s * 1.7 + h2 * 67.0);
                star_sum += exp(-dot(dd2, dd2) * 185.0) * 0.40 * tw2;
            }
            sky_col += star_tint * (star_sum * star_vis * gap_mask * star_str);
        }
    }

    // Coherent aerial horizon fog belt matching pbr3d.frag distant fog
    vec3 matched_fog = mix(ubo.fog_col_density.rgb, ubo.sky_horizon_cnt.rgb, 0.38);
    matched_fog += warm_rim * (dusk_fac * pow(az_dot, 4.0) * 0.28 * (1.0 - rain_w * 0.40));
    float fog_scale = clamp(ubo.fog_col_density.w * 240.0, 0.32, 1.0);
    float bm_d = (dir.y - 0.002) / 0.064;
    float band_mist = exp(-bm_d * bm_d) * mix(0.28, 0.46, rain_w) * fog_scale;
    sky_col = mix(sky_col, matched_fog, band_mist);

    // Smoothly harmonize lower hemisphere bounce below horizon
    float lower_w = smoothstep(-0.02, -0.45, dir.y);
    vec3 ground_bounce = ubo.fog_col_density.rgb * mix(0.52, 0.34, night_fac);
    sky_col = mix(sky_col, ground_bounce, lower_w * 0.72);
    sky_col = mix(sky_col, ubo.fog_col_density.rgb * mix(0.76, 0.56, night_fac), rain_w * 0.20);
    return max(sky_col, vec3(0.0));
}

void main() {
    vec4 far_pt = ubo.inv_view_proj_rot * vec4(in_ndc, 1.0, 1.0);
    vec3 dir = safe_norm3(far_pt.xyz / max(abs(far_pt.w), 1e-5), vec3(0.0, 0.0, -1.0));
    vec3 sun_dir = safe_norm3(ubo.sun_dir_int.xyz, vec3(0.0, 1.0, 0.0));

    float up = clamp(dir.y, 0.0, 1.0);
    float horizon_t = pow(1.0 - up, 2.6);
    vec3 rayleigh = mix(ubo.sky_zenith_exp.rgb, ubo.sky_horizon_cnt.rgb, horizon_t);

    // Below horizon blends smoothly into muted ground atmospheric bounce
    float below = clamp(-dir.y * 4.0, 0.0, 1.0);
    rayleigh = mix(rayleigh, ubo.fog_col_density.rgb * 0.55, below);

    float rain_w = clamp(ubo.weather_params.x, 0.0, 1.0);
    float cos_theta = max(dot(dir, sun_dir), 0.0);
    bool custom_sky = (ubo.skybox_params.x > 0.5);

    if (custom_sky) {
        vec3 env_lin = sample_skybox_seamless(dir);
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
        float mie_halo = pow(cos_theta, 12.0) * 0.35 + pow(cos_theta, 96.0) * 0.9;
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
            float silver_lining = pow(cos_theta, 6.0) * 0.48 * (1.0 - rain_w * 0.55);
            vec3 cloud_lit = mix(ubo.sky_horizon_cnt.rgb * 0.65, vec3(1.0), 0.55) * max(ubo.sun_dir_int.w * 0.55, 0.22)
                           + ubo.sun_col_amb.rgb * silver_lining;
            vec3 cloud_dark = ubo.fog_col_density.rgb * mix(0.54, 0.35, rain_w);
            vec3 cloud_col = mix(cloud_dark, cloud_lit, clamp(0.35 + 0.65 * cloud_h, 0.0, 1.0));
            color = mix(color, cloud_col, clamp(density * 0.88, 0.0, 0.94));
        }

        float horiz_haze = smoothstep(0.08, -0.02, dir.y);
        color = mix(color, ubo.fog_col_density.rgb, horiz_haze * 0.72);
    }

    out_hdr = vec4(color, 1.0);
}
