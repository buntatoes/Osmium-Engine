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
} ubo;

layout(set = 0, binding = 2) uniform sampler2DArray u_shadow_cascades;

layout(set = 0, binding = 4, std430) readonly buffer LightsSSBO {
    GpuPointLight3D lights[];
};

layout(set = 0, binding = 5, std430) readonly buffer LightTilesSSBO {
    GpuLightTile3D light_tiles[];
};

layout(set = 0, binding = 7) uniform sampler2D u_skybox_tex;

layout(set = 1, binding = 0) uniform sampler2D u_water_depth;
layout(set = 1, binding = 1) uniform sampler2D u_water_scene;

layout(location = 0) in vec2 in_uv;
layout(location = 0) out vec4 out_hdr;

const float PI = 3.14159265359;

const vec2 SSR_VOGEL_12[12] = vec2[12](
    vec2( 0.204,  0.000),
    vec2(-0.261,  0.239),
    vec2( 0.041, -0.454),
    vec2( 0.340,  0.422),
    vec2(-0.608, -0.105),
    vec2( 0.443, -0.525),
    vec2( 0.011,  0.736),
    vec2(-0.619, -0.487),
    vec2( 0.832,  0.036),
    vec2(-0.473,  0.748),
    vec2(-0.181, -0.909),
    vec2( 0.810,  0.543)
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

float fbm4(vec2 p) {
    const mat2 ROT = mat2(0.80, 0.60, -0.60, 0.80);
    float sum = 0.0;
    float amp = 0.50;
    float norm_w = 0.0;
    for (int i = 0; i < 4; ++i) {
        sum += amp * value_noise2(p);
        norm_w += amp;
        p = ROT * p * 2.07 + vec2(13.7, 7.9);
        amp *= 0.50;
    }
    return sum / max(norm_w, 1e-4);
}

// Gentle wind-driven capillary micro-ripple normal perturbation (two counter-drifting octaves)
vec2 compute_wind_ripples(vec2 wxz, float t, float wind_spd) {
    float spd = clamp(wind_spd * 0.22 + 0.18, 0.18, 0.90);
    vec2 p0 = wxz * 3.8 + vec2(t * spd * 0.35, -t * spd * 0.21);
    vec2 p1 = wxz * 7.6 + vec2(-t * spd * 0.28, t * spd * 0.42);
    float eps = 0.06;
    float h0 = value_noise2(p0) * 0.62 + value_noise2(p1) * 0.38;
    float hx = value_noise2(p0 + vec2(eps, 0.0)) * 0.62 + value_noise2(p1 + vec2(eps, 0.0)) * 0.38;
    float hz = value_noise2(p0 + vec2(0.0, eps)) * 0.62 + value_noise2(p1 + vec2(0.0, eps)) * 0.38;
    return vec2((h0 - hx) / eps, (h0 - hz) / eps);
}

// Delicate concentric raindrop ripple rings in world XZ (crisp staggered two-scale rings)
vec2 compute_rain_ripples(vec2 wxz, float t) {
    vec2 cell = floor(wxz * 2.35);
    vec2 local = fract(wxz * 2.35) - 0.5;
    vec2 grad = vec2(0.0);
    for (int j = -1; j <= 1; ++j) {
        for (int i = -1; i <= 1; ++i) {
            vec2 g = vec2(float(i), float(j));
            vec2 id = cell + g;
            float h0 = hash21(id);
            float h1 = hash21(id + vec2(19.3, 47.1));
            vec2 center = g + vec2(h0, h1) * 0.65 - 0.325;
            float phase = fract(t * (0.82 + 0.44 * h0) + h1);
            vec2 d = local - center;
            float dist = length(d);
            float ring_r = phase * 0.42;
            float env = exp(-abs(dist - ring_r) * 20.0) * (1.0 - phase) * (1.0 - phase * 0.4);
            float wave = sin((dist - ring_r) * 44.0) * env;
            float mask = smoothstep(0.45, 0.035, dist);
            grad += (d / max(dist, 1e-3)) * wave * mask;
        }
    }
    return grad;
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
        vec3 env_lin = pow(max(textureLod(u_skybox_tex, eq_uv, 0.55).rgb, vec3(0.0)), vec3(2.2));
        float raw_luma = dot(env_lin, vec3(0.2126, 0.7152, 0.0722));
        float cloud_open = smoothstep(0.025, 0.50, raw_luma);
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
        float moon_ring = exp(-moon_d * moon_d) * 0.14 * mix(0.45, 1.0, 1.0 - cloud_open);
        float moon_corona = (pow(cos_t, 12.0) * 0.26 + pow(cos_t, 56.0) * 0.42 + moon_ring + pow(cos_t, 320.0) * 0.55 * cloud_open);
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
    vec3 sky = mix(ubo.sky_horizon_cnt.rgb, ubo.sky_zenith_exp.rgb, pow(up, 0.65));
    if (dir.y < 0.0) {
        sky = mix(ubo.sky_horizon_cnt.rgb, ubo.fog_col_density.rgb * 0.52, clamp(-dir.y * 4.0, 0.0, 1.0));
    }
    sky = mix(sky, ubo.fog_col_density.rgb * 0.80, rain_w * 0.35);
    sky += ubo.sun_col_amb.rgb * max(ubo.sun_dir_int.w, 0.3) * (pow(cos_t, 16.0) * 0.32 * (1.0 - rain_w * 0.45));
    return sky;
}

float sample_puddle_csm_shadow(vec3 rel_pos, vec3 N, vec3 sun_dir, float ign) {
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
    vec2 texel = (2.2 + float(c) * 0.85) / vec2(max(textureSize(u_shadow_cascades, 0).xy, ivec2(1)));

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
    return lit * 0.2;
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
    float gv = ndv / (ndv * (1.0 - k) + k);
    float gl = ndl / (ndl * (1.0 - k) + k);
    float F = 0.02 + 0.98 * pow(clamp(1.0 - hdv, 0.0, 1.0), 5.0);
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
    if (scene_d >= 0.9998) discard;

    vec2 ndc = (gl_FragCoord.xy / vp_scaled) * 2.0 - 1.0;
    vec3 rel_pos = reconstruct_rel_pos(ndc, scene_d);
    vec3 world_pos = ubo.cam_world_time.xyz + rel_pos;

    // Active only under rain/wetness on flat upward surfaces (normal slope gate below)
    if (rain_w <= 0.05) discard;
    float dist = length(rel_pos);
    if (dist > 105.0) discard;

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
    // recessed mortar joints FIRST and breaks naturally around raised stone crowns (RDR2/TLOU2 method).
    float luma_c = dot(scene_col, vec3(0.2126, 0.7152, 0.0722));
    vec2 h_off = scene_texel * mix(1.8, 0.7, smoothstep(4.0, 28.0, dist));
    float luma_n = 0.25 * (
        dot(textureLod(u_water_scene, clamp(cur_fb_uv + vec2(h_off.x, 0.0), texel_half, uv_scale - texel_half), 0.0).rgb, vec3(0.2126, 0.7152, 0.0722)) +
        dot(textureLod(u_water_scene, clamp(cur_fb_uv - vec2(h_off.x, 0.0), texel_half, uv_scale - texel_half), 0.0).rgb, vec3(0.2126, 0.7152, 0.0722)) +
        dot(textureLod(u_water_scene, clamp(cur_fb_uv + vec2(0.0, h_off.y), texel_half, uv_scale - texel_half), 0.0).rgb, vec3(0.2126, 0.7152, 0.0722)) +
        dot(textureLod(u_water_scene, clamp(cur_fb_uv - vec2(0.0, h_off.y), texel_half, uv_scale - texel_half), 0.0).rgb, vec3(0.2126, 0.7152, 0.0722))
    );
    // Darker joints/mortar return negative stone height; raised stone crowns return positive height.
    float h_stone = clamp((luma_c - luma_n) * 1.45, -0.14, 0.14) * smoothstep(55.0, 6.0, dist);

    // Organic domain-warped drainage basins (distinct puddles separated by damp matte stone walkways)
    vec2 q = world_pos.xz * 0.14;
    vec2 warp = vec2(
        value_noise2(q * 0.74 + vec2(4.1, -2.3)) - 0.5,
        value_noise2(q * 0.74 + vec2(-7.3, 5.9)) - 0.5
    );
    float basin = fbm4(q + warp * 0.92);
    float micro_dep = (value_noise2(world_pos.xz * 2.2) - 0.5) * 0.052 + (value_noise2(world_pos.xz * 5.6) - 0.5) * 0.026;
    float fill_h = basin + micro_dep - h_stone * 0.44;

    float rain_cov = clamp((rain_w - 0.02) / 0.98, 0.0, 1.0);
    float rain_fade = smoothstep(0.02, 0.14, rain_w);
    float water_thresh = mix(0.66, 0.48, rain_cov);
    float damp_w = 0.118;

    // Two-zone physical mask: porous soaked stone apron (damp_mask) + standing water film (water_mask)
    float water_mask = smoothstep(water_thresh - 0.011, water_thresh + 0.024, fill_h) * flat_fade * rain_fade;
    float damp_mask = smoothstep(water_thresh - damp_w, water_thresh + 0.018, fill_h) * flat_fade * rain_fade;
    if (damp_mask < 0.008) discard;

    float dist_fade = smoothstep(105.0, 58.0, dist);
    water_mask *= dist_fade;
    damp_mask *= dist_fade;

    // Porosity darkening: soaked stone traps light via internal scattering and enriches chroma
    float sat_factor = mix(0.58, 0.39, water_mask);
    float sc_luma = dot(scene_col, vec3(0.2126, 0.7152, 0.0722));
    vec3 rich_scene = max(mix(vec3(sc_luma), scene_col, mix(1.12, 1.18, water_mask)), vec3(0.0));
    vec3 soaked_col = rich_scene * vec3(sat_factor * 0.96, sat_factor * 0.99, sat_factor * 1.03);
    if (water_mask < 0.005) {
        out_hdr = vec4(sanitize_hdr(soaked_col), clamp(damp_mask * 0.58, 0.0, 1.0));
        return;
    }

    // Capillary meniscus tilt at the standing-water perimeter + wind ripples + raindrop rings
    float t = ubo.cam_world_time.w;
    float wind_spd = max(ubo.weather_params.w, 0.5);
    vec3 N = vec3(0.0, 1.0, 0.0);
    float edge_band = water_mask * (1.0 - water_mask) * 4.0;
    vec2 men_grad = vec2(dFdx(basin), dFdy(basin));
    float men_len = length(men_grad);
    vec2 men_tilt = (men_len > 1e-5) ? (men_grad / men_len) * edge_band * 0.042 : vec2(0.0);

    if (dist < 42.0) {
        float near_w = smoothstep(42.0, 4.0, dist);
        vec2 wind_g = compute_wind_ripples(world_pos.xz, t, wind_spd) * mix(0.005, 0.014, rain_w);
        vec2 rain_g = compute_rain_ripples(world_pos.xz, t) * mix(0.016, 0.044, rain_w);
        vec2 pert = (wind_g + rain_g) * near_w + men_tilt * near_w;
        N = normalize(vec3(pert.x, 1.0, pert.y));
    }

    // Strict dielectric water optics (IOR 1.33 -> F0 = 0.02, zero artificial chrome lift)
    vec3 V = safe_norm3(-rel_pos, vec3(0.0, 0.0, 1.0));
    float ndv = max(dot(N, V), 0.001);
    float fresnel = 0.02 + 0.98 * pow(clamp(1.0 - ndv, 0.0, 1.0), 5.0);

    vec3 R = reflect(-V, N);
    if (R.y < 0.008) {
        R.y = 0.008;
        R = normalize(R);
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

    // Launch slightly above ground to prevent flat-plane self-intersection
    vec3 P0 = rel_pos + vec3(0.0, 0.032, 0.0) + R * 0.05;
    vec4 c0 = ubo.view_proj * vec4(P0, 1.0);
    if (c0.w <= 0.06) {
        P0 = rel_pos + vec3(0.0, 0.032, 0.0);
        c0 = ubo.view_proj * vec4(P0, 1.0);
    }
    vec4 cd = ubo.view_proj * vec4(R, 0.0);

    if (c0.w > 0.05) {
        float t_max = 110.0;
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
            float ray_px_len = length((uv1 - uv0) * vp_full);

            const int SSR_STEPS = 64;
            float prev_a = 0.0;
            float prev_ray_w = 1.0 / max(inv_w0, 1e-5);
            float prev_err_w = -1.0;
            bool found_cand = false;

            for (int i = 0; i < SSR_STEPS; ++i) {
                float s = (float(i) + 0.5) / float(SSR_STEPS);
                float a = clamp(s * (0.72 + 0.28 * s), 0.0, 1.0);
                float step_px = abs(a - prev_a) * ray_px_len;
                int sub_n = (step_px > 9.0) ? 4 : ((step_px > 5.0) ? 3 : ((step_px > 2.2) ? 2 : 1));
                float sub_prev = prev_a;
                float sub_prev_w = prev_ray_w;

                for (int sub = 1; sub <= 4; ++sub) {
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
                    float step_w = max(abs(ray_w - sub_prev_w), 0.05);

                    float cur_err_w = -1.0;
                    if (sd < 0.9998) {
                        float hit_w = linear_z_from_depth(inv_row3, cndc.xy, sd);
                        cur_err_w = ray_w - hit_w;
                        float coarse_thick = clamp(0.22 + hit_w * 0.028 + step_w * 1.25, 0.22, 1.60);
                        // Require genuine front-to-back crossing to avoid edge streaking on horizontal curbs/stairs
                        if (prev_err_w <= 0.04 && cur_err_w > 0.0 && cur_err_w < coarse_thick) {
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
                                    float m_err = m_rw - m_hw;
                                    if (m_err >= -0.02 && m_err < coarse_thick) m_hit = true;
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
                                float fine_thick = clamp(0.13 + f_hw * 0.017 + step_w * 0.28, 0.13, 0.68);
                                if (depth_err > -0.02 && depth_err < fine_thick) {
                                    vec3 hit_rel = reconstruct_rel_pos(fndc.xy, fsd);
                                    float r_dist = length(hit_rel - rel_pos);
                                    if (r_dist > 0.14 && (hit_rel.y - rel_pos.y) > 0.045) {
                                        refl_ray_dist = r_dist;
                                        float thick_conf = 1.0 - smoothstep(fine_thick * 0.52, fine_thick, depth_err);
                                        vec2 norm_uv = fuv / max(uv_scale, vec2(1e-4));
                                        vec2 edge = smoothstep(vec2(0.0), vec2(0.042), norm_uv)
                                                  * smoothstep(vec2(0.0), vec2(0.042), vec2(1.0) - norm_uv);
                                        ssr_hit = clamp(edge.x * edge.y * smoothstep(115.0, 42.0, refl_ray_dist) * thick_conf, 0.0, 1.0);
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

    float ign = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));

    if (ssr_hit > 0.005) {
        vec2 ruv = clamp(hit_uv, scene_texel * 1.5, uv_scale - scene_texel * 1.5);
        vec3 center_c = min(textureLod(u_water_scene, ruv, 0.0).rgb, vec3(12.0));
        float center_luma = dot(center_c, vec3(0.2126, 0.7152, 0.0722));
        center_c /= (1.0 + max(center_luma - 3.2, 0.0) * 0.24);

        // Contact-sharp, distance-cone & grazing-anisotropic 12-tap Vogel-disk Karis bilateral blur
        float slope_var = length(N.xz);
        float cone_rad = clamp(0.30 + refl_ray_dist * 0.036 + slope_var * 7.2 + edge_band * 0.85, 0.30, 2.8);
        vec2 aniso_stretch = vec2(0.92, 1.0 + clamp(1.0 - ndv, 0.0, 1.0) * 0.80);
        float rot_a = ign * 6.2831853;
        mat2 v_rot = mat2(cos(rot_a), -sin(rot_a), sin(rot_a), cos(rot_a));

        float center_kw = 1.0 / (1.0 + center_luma * 0.24);
        vec3 accum_c = center_c * center_kw;
        float accum_w = center_kw;
        float depth_tol = max(1.10, hit_w_final * 0.20);

        for (int k = 0; k < 12; ++k) {
            vec2 off = (v_rot * SSR_VOGEL_12[k]) * aniso_stretch * scene_texel * cone_rad;
            vec2 suv_k = clamp(ruv + off, texel_half, uv_scale - texel_half);
            float tap_d = textureLod(u_water_depth, suv_k, 0.0).r;
            if (tap_d >= 0.9998) continue;

            vec2 tndc = (suv_k / uv_scale) * 2.0 - 1.0;
            float tap_w = linear_z_from_depth(inv_row3, tndc, tap_d);
            float d_diff = abs(tap_w - hit_w_final);
            float geo_w = exp(-d_diff / depth_tol);
            if (d_diff > depth_tol * 2.5) geo_w = 0.0;

            vec3 tap_c = min(textureLod(u_water_scene, suv_k, 0.0).rgb, vec3(12.0));
            float tap_luma = dot(tap_c, vec3(0.2126, 0.7152, 0.0722));
            tap_c /= (1.0 + max(tap_luma - 3.2, 0.0) * 0.24);
            float karis_w = 1.0 / (1.0 + tap_luma * 0.24);

            float w = geo_w * karis_w;
            accum_c += tap_c * w;
            accum_w += w;
        }

        vec3 ssr_sample = accum_c / max(accum_w, 1e-4);
        ssr_col = mix(sky_refl, ssr_sample, ssr_hit);
    }

    // Vivid dielectric micro-glints from sun/moon and tiled lamps (including meniscus rim catchlights)
    vec3 sun_L = safe_norm3(ubo.sun_dir_int.xyz, vec3(0.4, 0.8, 0.4));
    float shadow_surf = sample_puddle_csm_shadow(rel_pos, N, sun_L, ign);
    float spec_r = mix(0.030, 0.082, edge_band);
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
            float att = (win * win) / (1.0 + l_dist * l_dist * 0.12);
            if (lgt.dir_spot.w < 1.2) {
                float cd = dot(-L_pt, safe_norm3(lgt.dir_spot.xyz, vec3(0.0, -1.0, 0.0)));
                float spot_t = clamp((cd - lgt.dir_spot.w) / max(lgt.params.x - lgt.dir_spot.w, 0.01), 0.0, 1.0);
                att *= spot_t * spot_t * (3.0 - 2.0 * spot_t);
            }
            vec3 pt_rad = lgt.col_int.rgb * lgt.col_int.w * att;
            // Dual-lobe micro/broad glint so warm sodium lamps and cyan beacons shimmer vividly on wet ripples
            float pt_broad = clamp(spec_r * 2.4, 0.075, 0.22);
            spec_glint += (eval_puddle_ggx(N, V, L_pt, pt_rad, spec_r) * 1.65
                        +  eval_puddle_ggx(N, V, L_pt, pt_rad, pt_broad) * 0.78);
        }
    }

    // Physical wet stone transmission + Fresnel-weighted reflection + matching balanced atmospheric fog
    vec3 bed_col = soaked_col * vec3(0.92, 0.96, 1.00);
    float fog_d = max(dist - ubo.amb_col_fog_start.w, 0.0);
    float h_above = max(world_pos.y + 2.8, 0.0);
    float height_factor = exp(-h_above * 0.075);
    float mist_t = t * 0.14;
    float mist_n = value_noise2(world_pos.xz * 0.055 + vec2(mist_t, -mist_t * 0.45));
    float low_mist = exp(-max(world_pos.y + 2.4, 0.0) * 0.36) * (0.55 + 0.45 * mist_n);
    float fog_amt = clamp(1.0 - exp(-fog_d * ubo.fog_col_density.w * (0.28 + 0.62 * height_factor + 0.25 * low_mist)), 0.0, 0.92);
    vec3 fog_dir = safe_norm3(vec3(rel_pos.x, max(rel_pos.y * 0.15, 0.02), rel_pos.z), vec3(0.0, 0.02, 1.0));
    vec3 fog_col = (ubo.skybox_params.x > 0.5)
        ? mix(ubo.fog_col_density.rgb, sample_skybox_dir(fog_dir, rain_w), 0.42)
        : ubo.fog_col_density.rgb;

    // Strictly physical dielectric blend (IOR 1.33): GGX glints already carry Schlick Fresnel (F0=0.02)
    vec3 refl_fogged = mix(ssr_col, fog_col, fog_amt);
    vec3 bed_fogged = mix(bed_col, fog_col, fog_amt * 0.55);
    vec3 puddle_col = mix(bed_fogged, refl_fogged, clamp(fresnel, 0.02, 0.96)) + spec_glint * (1.0 - fog_amt);
    // Subtle organic transition between soaked porous stone apron and standing water
    vec3 out_rgb = mix(soaked_col, puddle_col, water_mask);
    float out_a = mix(damp_mask * 0.58, 1.0, water_mask);
    out_hdr = vec4(sanitize_hdr(out_rgb), clamp(out_a, 0.0, 1.0));
}
