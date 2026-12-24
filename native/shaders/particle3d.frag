#version 450

// SPDX-License-Identifier: Apache-2.0
// AAA 3D particle fragment shader with domain-warped advected hydrocarbon flame
// tongues, soot-crusted fissured fuel-air explosion fireballs, fire-bounce backlit
// volumetric smoke, flickering blackbody sparks, double-edge Fresnel Mach shockwaves,
// glossy arterial blood, and screen-size LOD early-outs for high GPU performance.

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
    vec4 fsr_vp; // xy = scaled viewport, zw = full attachment extent
    mat4 spot_vp[4];
    vec4 skybox_params;
} ubo;

layout(set = 1, binding = 0) uniform sampler2D u_depth_tex;

layout(location = 0) in vec2 in_uv;      // [-1, 1]
layout(location = 1) in vec4 in_color;   // linear HDR rgb, a
layout(location = 2) in vec4 in_params;  // x=kind, y=life_t, z=stretch, w=softness
layout(location = 3) in vec3 in_rel_pos; // camera-relative world pos
layout(location = 4) flat in uint in_seed;

layout(location = 0) out vec4 out_hdr;

float pow5(float x) {
    float x2 = x * x;
    return x2 * x2 * x;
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

float noise2(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * (3.0 - 2.0 * f);
    return mix(
        mix(hash21(i), hash21(i + vec2(1.0, 0.0)), u.x),
        mix(hash21(i + vec2(0.0, 1.0)), hash21(i + vec2(1.0, 1.0)), u.x),
        u.y
    );
}

float fbm2(vec2 p) {
    float v = 0.62 * noise2(p);
    v += 0.38 * noise2(p * 2.07 + vec2(13.1, 7.7));
    return v;
}

float fbm_lod(vec2 p, bool high_detail) {
    float v = 0.55 * noise2(p);
    p = p * 2.07 + vec2(13.1, 7.7);
    v += 0.30 * noise2(p);
    if (high_detail) {
        p = p * 2.07 + vec2(13.1, 7.7);
        v += 0.15 * noise2(p);
    } else {
        v *= 1.176;
    }
    return v;
}

// Fast rational Blinn-Phong lobe approximation (avoids expensive pow on hot particle paths)
float fast_spec(vec3 N, vec3 H, float shininess) {
    float ndh = max(dot(N, H), 0.0);
    float d = 1.0 - ndh;
    float denom = 1.0 + d * shininess * 0.25;
    float s = 1.0 / (denom * denom);
    return s * s * step(0.001, ndh);
}

// Luminance-preserving soft HDR rolloff so flashes punch cleanly without washing out the screen
vec3 cap_hdr(vec3 c, float peak) {
    float m = max(c.r, max(c.g, c.b));
    if (m <= peak * 0.55 || m <= 1e-5) {
        return max(c, vec3(0.0));
    }
    float shoulder = peak * 0.55;
    float head = peak - shoulder;
    float compressed = shoulder + head * (1.0 - exp(-(m - shoulder) / max(head, 1e-4)));
    return max(c * (compressed / m), vec3(0.0));
}

// Physically-inspired blackbody thermal ramp:
// 0.0 = cooling dark ember -> 0.24 = deep crimson -> 0.54 = molten amber -> 0.80 = gold -> 1.0 = 6500K white-hot
vec3 blackbody_ramp(float t) {
    float k = clamp(t, 0.0, 1.0);
    vec3 c_cool   = vec3(0.24, 0.024, 0.005);
    vec3 c_crim   = vec3(1.18, 0.125, 0.012);
    vec3 c_amber  = vec3(2.45, 0.80, 0.10);
    vec3 c_gold   = vec3(3.95, 2.48, 0.82);
    vec3 c_white  = vec3(5.60, 5.20, 4.55);
    vec3 col = mix(c_cool, c_crim, smoothstep(0.0, 0.24, k));
    col = mix(col, c_amber, smoothstep(0.22, 0.54, k));
    col = mix(col, c_gold,  smoothstep(0.50, 0.80, k));
    col = mix(col, c_white, smoothstep(0.76, 1.00, k));
    return col;
}

void eval_spark_streak(vec2 uv, float r, float uv_fw, float life_t, float t_anim, float seed, vec3 base_col, out vec3 out_col, out float out_mask) {
    float dx = abs(uv.x);
    float dy = uv.y;
    // Anti-aliased razor needle profile that widens cleanly when sparks are sub-pixel
    float width_k = 46.0 / (1.0 + uv_fw * 20.0);
    float taper = mix(0.62, 2.25, smoothstep(-0.88, 0.68, dy));
    float body = (1.0 - smoothstep(0.28, 1.0, abs(dy))) * smoothstep(-0.99, 0.48, dy);
    float head_dy = dy - 0.40;
    float head_flare = exp(-(dx * dx * 22.0 + head_dy * head_dy * 18.0));
    float core = exp(-dx * dx * width_k * taper) * (0.48 + 0.52 * body);
    float halo = exp(-r * r * 4.5) * 0.22;
    float outer_fade = 1.0 - smoothstep(0.80, 1.0, r);

    // Turbulent ember flicker + thermal cooling from white-gold head to deep ember red tail
    float flicker = 0.78 + 0.22 * sin(t_anim * 26.0 + seed * 3.1 + dy * 4.0);
    float cool_life = clamp(1.0 - life_t * 0.74, 0.14, 1.0);
    float head_temp = smoothstep(-0.88, 0.56, dy) * 0.66 + head_flare * 0.52 + core * 0.28;
    float temp = clamp(head_temp * cool_life, 0.06, 1.0);
    vec3 bb = blackbody_ramp(temp);

    float b_luma = max(base_col.r, max(base_col.g, base_col.b));
    float energy = clamp(0.72 + b_luma * 0.26, 0.78, 2.25) * flicker;
    // Preserve custom non-warm spark hues (e.g., electric cyan/blue) while driving warm hits through blackbody
    float is_warm = smoothstep(0.0, 0.35, base_col.r - base_col.b * 0.85);
    vec3 spark_rgb = mix(
        mix(base_col, vec3(2.8, 3.0, 3.4) * energy, clamp(core * 0.72 + head_flare * 0.55, 0.0, 1.0)),
        bb * energy,
        is_warm
    );

    out_col = cap_hdr(spark_rgb * (0.78 + core * 1.48 + head_flare * 1.38), 9.4);
    out_mask = clamp((core + head_flare * 0.80 + halo) * outer_fade, 0.0, 1.0);
}

void main() {
    // Hoist derivatives before dynamic discards for strict Vulkan/GLSL spec compliance
    vec2 uv_dx = dFdx(in_uv);
    vec2 uv_dy = dFdy(in_uv);
    float uv_fw = max(length(uv_dx), length(uv_dy));

    // Ultra-fast early bounding-circle & alpha discard BEFORE depth fetch or noise ALU
    float r2 = dot(in_uv, in_uv);
    if (r2 > 1.0 || in_color.a <= 0.004) discard;

    int kind = int(in_params.x + 0.5);
    uint seed_raw = in_seed & 0xFFFFu;
    uint sub_mode = in_seed >> 16u;

    // Early tapered silhouette discard for upright flame tongues BEFORE depth fetch & FBM
    if (kind == 2 && sub_mode == 1u) {
        float y01_pre = in_uv.y * 0.5 + 0.5;
        float env_pre = mix(0.92, 0.44, smoothstep(0.08, 0.96, y01_pre));
        if (abs(in_uv.x) > env_pre) discard;
    }

    vec2 vp_full = max(ubo.fsr_vp.zw, vec2(1.0));
    vec2 vp_scaled = max(ubo.fsr_vp.xy, vec2(1.0));
    vec2 suv = gl_FragCoord.xy / vp_full;
    float scene_depth = textureLod(u_depth_tex, suv, 0.0).r;
    if (gl_FragCoord.z >= scene_depth) discard;

    float depth_fade = 1.0;
    float frag_dist = -1.0;
    float softness = in_params.w;
    if (softness > 0.005 && scene_depth < 0.9998) {
        vec2 ndc = (gl_FragCoord.xy / vp_scaled) * 2.0 - 1.0;
        vec4 sclip = vec4(ndc, scene_depth, 1.0);
        vec4 swp = ubo.inv_view_proj_rot * sclip;
        vec3 scene_rel = swp.xyz / max(abs(swp.w), 1e-5);
        float scene_dist = length(scene_rel);
        frag_dist = length(in_rel_pos);
        depth_fade = smoothstep(0.0, softness, scene_dist - frag_dist);
        if (depth_fade <= 0.004) discard;
    }

    float r = sqrt(r2);
    float life_t = clamp(in_params.y, 0.0, 1.0);
    float stretch = in_params.z;
    float seed = float(seed_raw % 251u) * 1.73;
    float t_anim = ubo.cam_world_time.w;
    bool high_detail = (uv_fw < 0.085);
    bool med_detail = (uv_fw < 0.165);

    vec3 col = max(in_color.rgb, vec3(0.0));
    float max_c = max(col.r, max(col.g, col.b));
    float mask = 0.0;

    if (kind == 0) {
        // Blinding blackbody impact/muzzle flash core with crisp micro-starburst diffraction
        float core = exp(-r2 * 12.5);
        float mid = exp(-r2 * 4.4) * 0.50;
        float halo = exp(-r2 * 2.1) * (1.0 - smoothstep(0.50, 1.0, r)) * 0.34;
        float ang = atan(in_uv.y, in_uv.x);
        float starburst = (0.5 + 0.5 * cos(ang * 4.0 + seed)) * exp(-r * 5.2) * (1.0 - life_t * 0.65) * 0.32;
        float flicker = 0.92 + 0.08 * sin(t_anim * 18.0 + seed);
        mask = clamp((core + mid + halo + starburst) * flicker * (1.0 - smoothstep(0.84, 1.0, r)), 0.0, 1.0);

        float is_warm = smoothstep(0.0, 0.35, col.r - col.b * 0.85);
        float flash_temp = clamp((core * 0.95 + mid * 0.62 + starburst * 0.55) * (1.0 - life_t * 0.42), 0.15, 1.0);
        vec3 bb_flash = blackbody_ramp(flash_temp) * clamp(0.65 + max_c * 0.22, 0.75, 2.1);
        vec3 tinted_flash = col * (0.88 + core * 1.65) + vec3(0.65, 0.56, 0.42) * (core * core);
        col = cap_hdr(mix(tinted_flash, bb_flash, is_warm * 0.80), 8.6);
    } else if (kind == 1 && (stretch > 1.4 || max_c > 1.55)) {
        eval_spark_streak(in_uv, r, uv_fw, life_t, t_anim, seed, col, col, mask);
    } else if (kind == 1) {
        // Multi-directional normal-mapped volumetric smoke with rim backlighting & fire-bounce under-glow
        vec2 base_uv = in_uv * 2.05 + vec2(seed, -life_t * 1.25);
        vec2 warp = high_detail
            ? (vec2(fbm2(base_uv + 3.1), fbm2(base_uv - 5.4)) - 0.5)
            : (vec2(noise2(base_uv + 3.1), noise2(base_uv - 5.4)) - 0.5);
        vec2 wuv = base_uv + warp * mix(0.68, 1.08, life_t);
        float n = fbm_lod(wuv, high_detail);

        // Animated curl edge erosion as smoke ages & dissipates
        float erode = life_t * 0.28;
        float edge = (1.0 - smoothstep(0.14, 0.95, r + (n - 0.50) * 0.56 + erode)) * (1.0 - smoothstep(0.82, 1.0, r));
        if (edge <= 0.005) discard;

        // Analytical spherical normal + noise slope perturbation for true 3D volumetric shading
        float nx = 0.0;
        float ny = 0.0;
        if (high_detail) {
            const float eps = 0.09;
            nx = noise2(wuv + vec2(eps, 0.0)) - n;
            ny = noise2(wuv + vec2(0.0, eps)) - n;
        }
        float pz = sqrt(max(0.08, 1.0 - r2 * 0.72));
        vec3 puff_n = safe_norm3(vec3(in_uv * 0.95 - vec2(nx, ny) * 2.6, pz), vec3(0.0, 0.0, 1.0));
        vec3 to_sun = safe_norm3(-ubo.sun_dir_int.xyz, vec3(0.0, 1.0, 0.0));
        vec3 to_overhead = normalize(vec3(0.24, 0.85, 0.46));

        float ndl = clamp(dot(puff_n, to_sun) * 0.52 + 0.48, 0.08, 1.0);
        float ndo = clamp(dot(puff_n, to_overhead) * 0.50 + 0.50, 0.12, 1.0);
        // Silver-lining rim backlighting around thin smoke silhouette edges
        float rim_w = smoothstep(0.28, 0.90, r) * (0.35 + 0.65 * (1.0 - n * 0.55));
        float core_ao = mix(0.42, 1.12, smoothstep(0.16, 0.80, n));

        vec3 env_light = ubo.amb_col_fog_start.rgb * 0.56
                       + ubo.sun_col_amb.rgb * (ndl * 0.72 + rim_w * 0.36)
                       + vec3(0.26, 0.28, 0.34) * (ndo * 0.40 + rim_w * 0.22);
        vec3 lit_smoke = col * core_ao * env_light;

        // Underside warm orange-amber fire bounce glow for fire/explosion smoke plumes
        bool is_fire_smoke = (sub_mode == 3u);
        float is_dark_plume = 1.0 - smoothstep(0.18, 0.52, max_c);
        vec3 fire_bounce = vec3(0.0);
        if (is_fire_smoke || is_dark_plume > 0.15) {
            float under_dir = smoothstep(0.38, -0.78, puff_n.y);
            float billow_trans = smoothstep(0.96, 0.10, r) * (0.48 + 0.52 * (1.0 - n * 0.65));
            float fire_flick = 0.82 + 0.18 * sin(t_anim * 13.5 + seed * 1.9);
            float bounce_strength = is_fire_smoke
                ? (1.0 - life_t * 0.68) * 1.15
                : (1.0 - smoothstep(0.0, 0.65, life_t)) * is_dark_plume * 0.65;
            fire_bounce = vec3(2.20, 0.62, 0.09) * (under_dir * billow_trans * bounce_strength * fire_flick);

            // Internal incandescent crevice glow inside fresh explosion smoke billows
            float hot_window = (1.0 - smoothstep(0.0, 0.54, life_t)) * (is_fire_smoke ? 0.85 : is_dark_plume);
            if (hot_window > 0.01) {
                float curl = med_detail ? fbm2(base_uv * 1.80 - warp * 0.60 + vec2(t_anim * 0.25, -life_t * 0.65)) : n;
                float crevice = smoothstep(0.28, 0.66, 1.0 - n * 0.72 + curl * 0.30) * (1.0 - smoothstep(0.06, 0.74, r));
                fire_bounce += blackbody_ramp(clamp(crevice * (0.82 - life_t * 0.45), 0.10, 0.84)) * (crevice * hot_window * 1.15);
            }
        }

        col = cap_hdr(lit_smoke + fire_bounce, 5.4);
        mask = edge * (0.56 + 0.44 * n);
    } else if (kind == 2 && sub_mode == 1u) {
        // AAA Upright Advected Domain-Warped Hydrocarbon Flame Tongue
        float y01 = clamp(in_uv.y * 0.5 + 0.5, 0.0, 1.0);
        float flow = t_anim * 4.5 + life_t * 2.6;
        vec2 p_uv = vec2(in_uv.x * mix(1.55, 2.55, y01), in_uv.y * 1.42 - flow) + vec2(seed, seed * 0.57);
        vec2 q = high_detail
            ? (vec2(fbm2(p_uv), fbm2(p_uv + vec2(5.2, 1.3))) - 0.5)
            : (vec2(noise2(p_uv), noise2(p_uv + vec2(5.2, 1.3))) - 0.5);
        float turb = fbm_lod(p_uv * 1.55 + q * 1.42, high_detail);
        float wisp_n = med_detail
            ? noise2(vec2(in_uv.x * 3.8 + q.x * 1.4, in_uv.y * 2.5 - flow * 1.35) + seed * 1.13)
            : turb;

        // Tapered flame silhouette: wide combustion base narrowing into undulating licking/detaching tips
        float sway_x = in_uv.x - q.x * mix(0.10, 0.46, y01);
        float base_round = smoothstep(0.0, 0.16, y01);
        float tip_taper = mix(0.76, 0.11, pow(max(y01, 0.0001), 0.74));
        float rad_norm = abs(sway_x) / max(tip_taper, 0.08);
        float top_erode = smoothstep(0.46, 1.0, y01) * 0.62 + life_t * 0.26;
        float flame_field = (1.0 - rad_norm) * base_round
                          + (turb - 0.46) * mix(0.38, 0.88, y01)
                          + (wisp_n - 0.52) * 0.34 * smoothstep(0.32, 0.95, y01)
                          - top_erode;
        float shape = smoothstep(0.02, 0.34, flame_field)
                    * (1.0 - smoothstep(0.84, 1.0, y01))
                    * (1.0 - smoothstep(0.86, 1.0, r));
        if (shape <= 0.005) discard;

        // Physical blackbody combustion gradient: base-to-tip & core-to-edge
        float core_d = clamp(1.0 - rad_norm * 0.92, 0.0, 1.0);
        float vert_cool = 1.0 - smoothstep(0.14, 0.96, y01);
        float flicker = 0.90 + 0.10 * sin(t_anim * 22.0 + seed * 2.7 + y01 * 5.0);
        float temp = clamp(core_d * (0.58 + 0.50 * vert_cool) * (1.0 - life_t * 0.40) + (turb - 0.42) * 0.44, 0.0, 1.0);
        float energy = clamp(0.92 + max_c * 0.14, 0.92, 1.88) * flicker;
        float is_warm = smoothstep(0.0, 0.30, col.r - col.b * 0.85);

        vec3 fire_col = blackbody_ramp(temp) * energy;
        // Faint hot blue-white hydrocarbon ignition shimmer right at the vaporization base
        float hydro_base = smoothstep(0.30, 0.05, y01) * smoothstep(0.0, 0.10, y01) * core_d * core_d * (1.0 - life_t * 0.65) * is_warm;
        vec3 hydro_blue = vec3(0.42, 0.86, 2.90) * energy;
        fire_col = mix(fire_col, hydro_blue, clamp(hydro_base * 0.46, 0.0, 0.46));

        // Wispy dark carbonizing soot tips as flame cools & ages
        float tip_soot = smoothstep(0.42, 0.92, y01 + life_t * 0.38) * (1.0 - smoothstep(0.08, 0.44, temp));
        vec3 soot_col = vec3(0.048, 0.040, 0.036);
        fire_col = mix(fire_col, soot_col, clamp(tip_soot * 0.86, 0.0, 0.86));

        // Support cool plasma/electric flames if non-warm tint is supplied
        vec3 cool_flame = mix(col * (0.85 + turb * 0.65), vec3(3.6, 4.2, 5.0) * energy, clamp(temp * 0.85, 0.0, 1.0));
        col = cap_hdr(mix(cool_flame, fire_col, is_warm), 8.8);
        mask = shape;
    } else if (kind == 2 && sub_mode == 2u) {
        // AAA Fuel-Air Explosion Fireball: billowing charcoal soot crust cracked by incandescent fissures
        vec2 p_fb = in_uv * 1.95 + vec2(seed, -life_t * 1.35);
        vec2 q_fb = high_detail
            ? (vec2(fbm2(p_fb + 2.3), fbm2(p_fb - 4.7)) - 0.5)
            : (vec2(noise2(p_fb + 2.3), noise2(p_fb - 4.7)) - 0.5);
        vec2 w_fb = p_fb + q_fb * mix(0.85, 1.35, life_t);
        float n_fb = fbm_lod(w_fb * 1.25, high_detail);

        float erode_fb = life_t * 0.22;
        float shape = (1.0 - smoothstep(0.12, 0.96, r + (n_fb - 0.50) * 0.54 + erode_fb))
                    * (1.0 - smoothstep(0.84, 1.0, r));
        if (shape <= 0.005) discard;

        // Ridged turbulent fissure network cracking between rolling soot billows
        float fissure_raw = 1.0 - abs(n_fb * 2.0 - 1.0);
        float fissure = pow(clamp(fissure_raw, 0.0, 1.0), mix(1.35, 3.10, life_t));
        float fine_c = high_detail
            ? (1.0 - abs(noise2(w_fb * 3.10 + q_fb * 1.40) * 2.0 - 1.0))
            : fissure_raw;
        float crack = clamp(fissure * 0.72 + fine_c * fine_c * 0.42, 0.0, 1.0);

        float flash_w = 1.0 - smoothstep(0.0, 0.24, life_t);
        float core_w = 1.0 - smoothstep(0.0, 0.84, r);
        float temp = clamp(
            flash_w * (0.98 - r * 0.42)
            + crack * (1.24 - life_t * 0.88) * (0.48 + 0.52 * core_w)
            + (n_fb - 0.48) * 0.22,
            0.0, 1.0
        );
        float energy = clamp(0.95 + max_c * 0.14, 0.95, 1.95);
        float is_warm = smoothstep(0.0, 0.30, col.r - col.b * 0.85);
        vec3 fissure_warm = blackbody_ramp(temp) * energy;
        vec3 fissure_cool = mix(col * 1.35, vec3(3.6, 4.4, 5.2) * energy, clamp(temp * 0.90, 0.0, 1.0));
        vec3 fissure_col = mix(fissure_cool, fissure_warm, is_warm);

        // Volumetric 3D shaded charcoal soot crust with warm internal fissure spill & underside fire bounce
        float pz = sqrt(max(0.08, 1.0 - r2 * 0.74));
        vec3 puff_n = safe_norm3(vec3(in_uv * 0.95 - q_fb * 1.35, pz), vec3(0.0, 0.0, 1.0));
        vec3 to_sun = safe_norm3(-ubo.sun_dir_int.xyz, vec3(0.0, 1.0, 0.0));
        float ndl = clamp(dot(puff_n, to_sun) * 0.50 + 0.50, 0.10, 1.0);
        float rim = smoothstep(0.32, 0.92, r) * (0.45 + 0.55 * (1.0 - n_fb * 0.5));
        float under_glow = smoothstep(0.35, -0.75, puff_n.y) * (1.0 - life_t * 0.62);
        vec3 soot_env = ubo.amb_col_fog_start.rgb * 0.62 + ubo.sun_col_amb.rgb * (ndl * 0.62 + rim * 0.38);
        vec3 glow_tint = mix(vec3(0.35, 1.25, 1.95), vec3(1.45, 0.42, 0.07), is_warm);
        vec3 soot_lit = vec3(0.056, 0.049, 0.046) * soot_env
                      + glow_tint * (under_glow * 0.52 + crack * 0.36 * (1.0 - life_t * 0.72));

        // Evolve from blinding flash -> fiery soot-crusted cloud -> backlit dark rolling smoke
        float soot_skin = smoothstep(0.08, 0.58, life_t * 0.96 + r * 0.38 - crack * 0.52) * (1.0 - flash_w * 0.92);
        vec3 fb_col = mix(fissure_col, soot_lit, clamp(soot_skin * 0.94, 0.0, 0.94));

        col = cap_hdr(fb_col, 9.0);
        mask = shape * (0.68 + 0.32 * n_fb);
    } else if (kind == 2 && stretch > 0.001) {
        // Pressurized supersonic directional flame jet (punctured explosive barrel fuse hiss)
        float y01 = clamp(in_uv.y * 0.5 + 0.5, 0.0, 1.0);
        float cone_w = mix(0.24, 0.78, pow(max(y01, 0.0001), 0.62)) * (1.0 - smoothstep(0.76, 1.0, y01));
        if (abs(in_uv.x) > cone_w + 0.24) discard;

        vec2 juv = vec2(in_uv.x * 3.4, in_uv.y * 2.2 - t_anim * 14.0) + seed;
        float jt = fbm_lod(juv, high_detail);
        float rad_j = abs(in_uv.x) / max(cone_w, 0.08);
        float shape = (1.0 - smoothstep(0.20, 1.05, rad_j + (jt - 0.50) * 0.54))
                    * smoothstep(0.0, 0.14, y01)
                    * (1.0 - smoothstep(0.72, 1.0, y01));
        if (shape <= 0.005) discard;

        float ny_nozzle = in_uv.y + 0.68;
        float nozzle = exp(-(ny_nozzle * ny_nozzle * 10.0 + in_uv.x * in_uv.x * 24.0));
        float temp = clamp(nozzle * 1.15 + (1.0 - y01 * 0.65) * (1.0 - rad_j * 0.50) * 0.85 + (jt - 0.45) * 0.36, 0.08, 1.0);
        float is_warm = smoothstep(0.0, 0.30, col.r - col.b * 0.85);
        float energy = clamp(0.95 + max_c * 0.18, 0.95, 2.0);
        vec3 jet_warm = blackbody_ramp(temp) * energy;
        vec3 jet_cool = mix(col * 1.4, vec3(3.8, 4.4, 5.2) * energy, clamp(nozzle * 0.85 + (1.0 - rad_j) * 0.45, 0.0, 1.0));
        col = cap_hdr(mix(jet_cool, jet_warm, is_warm), 9.0);
        mask = shape;
    } else if (kind == 2) {
        // Rapid turbulent muzzle blast flash
        vec2 ray = in_uv / max(r, 1e-4);
        vec2 fuv = in_uv * vec2(1.30, 1.06) + vec2(seed, -t_anim * 3.8 - life_t * 2.1);
        float turb0 = noise2(fuv * 2.2);
        float turb = fbm_lod(fuv * 2.8 + vec2(turb0 - 0.5) * 0.92, high_detail);
        float is_flash = smoothstep(2.0, 4.2, max_c) * (1.0 - smoothstep(0.08, 0.48, life_t));

        float sp_n = noise2(ray * 6.0 + seed);
        float spikes = (sp_n * sp_n) * is_flash * (1.0 - smoothstep(0.18, 0.96, r));
        float shape = (1.0 - smoothstep(0.14, 0.95, r + (turb - 0.52) * 0.56 - spikes * 0.28)) * (1.0 - smoothstep(0.82, 1.0, r));
        if (shape <= 0.005) discard;

        float temp = clamp((1.0 - smoothstep(0.0, 0.68, r)) * (1.0 - life_t * 0.76) + (turb - 0.46) * 0.54 + spikes * 0.36, 0.0, 1.0);
        float energy = clamp(0.85 + max_c * 0.16, 0.85, 1.85);
        vec3 fire_col = blackbody_ramp(temp) * energy;
        vec3 char_curl = vec3(0.042, 0.036, 0.034);
        float soot_skin = (1.0 - smoothstep(0.05, 0.32, temp)) * smoothstep(0.28, 0.76, r + life_t * 0.35) * (1.0 - is_flash * 0.85);
        fire_col = mix(fire_col, char_curl, clamp(soot_skin * 0.82, 0.0, 0.82));

        col = cap_hdr(fire_col, 8.8);
        mask = shape;
    } else if (kind == 3 && max_c < 0.75 && in_color.a < 0.58 && stretch < 1.25) {
        // Soft backlit gunsmoke / dust wisp
        vec2 suv2 = in_uv * 2.15 + vec2(seed, -life_t * 1.35);
        vec2 warp2 = vec2(noise2(suv2 + 2.4), noise2(suv2 - 4.1)) - 0.5;
        float ns = fbm_lod(suv2 + warp2 * 0.72, high_detail);
        float edge_s = (1.0 - smoothstep(0.16, 0.94, r + (ns - 0.5) * 0.48)) * (1.0 - smoothstep(0.80, 1.0, r));
        if (edge_s <= 0.005) discard;
        float rim_s = smoothstep(0.32, 0.90, r) * 0.30;
        vec3 lit_s = col * (ubo.amb_col_fog_start.rgb * 0.70 + ubo.sun_col_amb.rgb * (0.42 + rim_s)) * mix(0.65, 1.15, ns);
        col = cap_hdr(lit_s, 2.0);
        mask = edge_s * (0.45 + 0.55 * ns);
    } else if (kind == 3) {
        eval_spark_streak(in_uv, r, uv_fw, life_t, t_anim, seed, col, col, mask);
    } else if (kind == 4) {
        // Preserved glossy arterial blood spray, Rayleigh-Plateau jet ribbons, and teardrop droplets
        vec3 tung_l = normalize(vec3(-0.34, 0.72, 0.60));
        vec3 cool_l = normalize(vec3(0.45, 0.48, 0.75));
        vec3 view_v = vec3(0.0, 0.0, 1.0);
        float var_id = fract(float(seed_raw) * 0.6180339);

        if (stretch < 0.001) {
            vec2 q = in_uv * mix(2.2, 3.6, life_t) + vec2(seed * 0.73, seed * 0.41);
            vec2 warp = vec2(noise2(q + 3.7), noise2(q - 5.1)) - 0.5;
            float n = fbm_lod(q + warp * 0.92 + vec2(0.0, life_t * 0.52), high_detail);
            float stip = high_detail ? noise2(in_uv * 18.0 + seed * 1.9) : 0.0;
            float specks = smoothstep(0.68, 0.94, stip) * (1.0 - smoothstep(0.28, 0.96, r));
            float volume = max(0.0, 1.0 - r2);
            float wisps = volume * volume * smoothstep(0.18, 0.72, n + volume * 0.22);
            mask = clamp(max(wisps, specks * 0.55 * (1.0 - life_t * 0.6)), 0.0, 1.0) * (1.0 - smoothstep(0.84, 1.0, r));
            if (mask <= 0.005) discard;

            float edge_trans = smoothstep(0.20, 0.78, r) * (1.0 - smoothstep(0.78, 1.0, r));
            float src_r = clamp(col.r, 0.14, 0.48);
            vec3 core_blood = vec3(src_r * 0.16, 0.005, 0.007);
            vec3 rim_blood = vec3(src_r * 0.88, 0.022, 0.026);
            vec3 lit_env = ubo.amb_col_fog_start.rgb * 0.65 + vec3(0.45, 0.34, 0.24);
            col = mix(core_blood, rim_blood, clamp(edge_trans * 0.75 + (1.0 - n) * 0.35 + specks * 0.4, 0.0, 1.0)) * lit_env;
        } else if (var_id < 0.42) {
            float along = in_uv.y;
            float wobble = sin(along * 5.2 + seed) * 0.065;
            float ax = in_uv.x - wobble;
            float beads = 0.5 + 0.5 * cos(along * 8.4 + seed * 1.3);
            float head_swell = smoothstep(-0.35, 0.55, along) * (1.0 - smoothstep(0.55, 0.96, along));
            float half_w = mix(0.055, 0.32, beads * beads * (0.55 + 0.45 * head_swell)) * (1.0 - smoothstep(0.78, 1.0, abs(along)));
            float aa = clamp(uv_fw * 1.1, 0.025, 0.12);
            mask = (1.0 - smoothstep(half_w - aa, half_w + aa, abs(ax))) * (1.0 - smoothstep(0.84, 1.0, abs(along)));
            if (mask <= 0.005) discard;

            float nx = clamp(ax / max(half_w, 0.03), -1.0, 1.0);
            float nz = sqrt(max(0.02, 1.0 - nx * nx));
            vec3 N = safe_norm3(vec3(nx * 0.92, (beads - 0.5) * 0.45, nz), view_v);
            float fresnel = 0.045 + 0.955 * pow5(1.0 - max(N.z, 0.0));
            float sp_t = fast_spec(N, safe_norm3(tung_l + view_v, view_v), 96.0);
            float sp_c = fast_spec(N, safe_norm3(cool_l + view_v, view_v), 64.0);

            float src_r = clamp(col.r, 0.16, 0.52);
            vec3 venous = vec3(src_r * 0.18, 0.004, 0.007);
            vec3 arterial = vec3(src_r * 1.05, 0.028, 0.032);
            vec3 base_b = mix(venous, arterial, 0.25 + 0.75 * (1.0 - abs(nx)) * (0.45 + 0.55 * smoothstep(-0.6, 0.5, along)));
            vec3 env = ubo.amb_col_fog_start.rgb * 0.60 + vec3(0.42, 0.30, 0.22);
            col = base_b * env
                + cap_hdr(vec3(1.65, 1.25, 0.85) * sp_t * (0.45 + 1.2 * fresnel)
                        + vec3(0.68, 0.84, 1.15) * sp_c * 0.65, 3.6);
        } else {
            vec2 q = in_uv - vec2(0.0, 0.14);
            float width = mix(1.92, 0.92, smoothstep(-0.78, 0.34, q.y));
            float sway = sin(q.y * 4.0 + seed) * 0.045 * (1.0 - smoothstep(-0.1, 0.5, q.y));
            q = vec2((q.x - sway) * width, q.y * 1.06);
            float d2_q = dot(q, q);
            if (d2_q > 0.78) discard;
            float d = sqrt(d2_q);
            float edge = clamp(uv_fw * 1.15, 0.024, 0.12);
            mask = 1.0 - smoothstep(0.76 - edge, 0.76 + edge, d);
            if (mask <= 0.005) discard;

            float z = sqrt(max(0.0, 1.0 - min(d2_q * 1.724, 1.0)));
            vec3 N = safe_norm3(vec3(q * 1.38, max(z, 0.05)), view_v);
            float ndv = clamp(dot(N, view_v), 0.02, 1.0);
            float fresnel = 0.045 + 0.955 * pow5(1.0 - ndv);
            float ndl = max(dot(N, tung_l), 0.0);
            float sp_t = fast_spec(N, safe_norm3(tung_l + view_v, view_v), 118.0);
            float sp_c = fast_spec(N, safe_norm3(cool_l + view_v, view_v), 72.0);
            float sss_rim = smoothstep(0.28, 0.76, d) * (1.0 - smoothstep(0.68, 0.80, d));

            float src_r = clamp(col.r, 0.16, 0.52);
            vec3 venous = vec3(src_r * 0.15, 0.004, 0.006);
            vec3 arterial = vec3(src_r * 1.12, 0.030, 0.034);
            vec3 body_col = mix(venous, arterial, clamp(ndl * 0.65 + sss_rim * 0.85, 0.0, 1.0));
            vec3 env = ubo.amb_col_fog_start.rgb * 0.62 + vec3(0.42, 0.30, 0.22);
            col = body_col * env
                + cap_hdr(vec3(1.75, 1.32, 0.90) * sp_t * (0.48 + 1.35 * fresnel) * (1.0 - life_t * 0.32)
                        + vec3(0.72, 0.88, 1.18) * sp_c * 0.68, 3.8);
        }
    } else if (kind == 5) {
        // Double-edge Fresnel Mach-cone shockwave / slow-mo bullet wake ring with air-shimmer dispersion
        vec2 u_dir = in_uv / max(r, 1e-4);
        float ripple = (noise2(u_dir * 4.5 + seed + vec2(life_t * 2.1, -life_t * 1.4)) - 0.5) * 0.058;
        float ring_r = 0.78 + ripple;
        float thickness = mix(0.20, 0.062, life_t);
        float d_lead = abs(r - ring_r);
        float d_trail = abs(r - (ring_r - thickness * 0.72));

        float crest = 1.0 - smoothstep(0.0, thickness, d_lead);
        float razor_lead = 1.0 - smoothstep(0.0, max(thickness * 0.24, uv_fw * 1.1), abs(r - (ring_r + thickness * 0.14)));
        float razor_trail = (1.0 - smoothstep(0.0, max(thickness * 0.36, uv_fw * 1.3), d_trail)) * 0.62;
        float inner_wisp = (1.0 - smoothstep(0.0, thickness * 2.2, max(ring_r - r, 0.0))) * 0.20;
        mask = clamp(crest + razor_lead * 0.92 + razor_trail + inner_wisp, 0.0, 1.0) * (1.0 - smoothstep(0.90, 1.0, r));
        if (mask <= 0.005) discard;

        // Chromatic air-compression sheen (subtle warm outer edge, cool cyan inner Mach slipstream)
        float rad_grad = clamp((r - (ring_r - thickness)) / max(thickness * 1.5, 0.02), 0.0, 1.0);
        vec3 chroma_shimmer = mix(vec3(0.82, 1.14, 1.42), vec3(1.38, 1.12, 0.86), rad_grad);
        vec3 shock_tint = mix(col, col * chroma_shimmer + vec3(0.32, 0.36, 0.44) * razor_lead, 0.52);
        col = cap_hdr(shock_tint * (0.85 + crest * 0.95 + razor_lead * 1.85 + razor_trail * 0.75), 7.2);
    } else if (kind == 6) {
        // Ambient dust mote / shimmer disc
        float omr = max(1.0 - r, 0.0);
        float soft_disc = omr * sqrt(omr) * (1.0 - smoothstep(0.75, 1.0, r));
        float shimmer = 0.66 + 0.34 * sin(t_anim * 2.5 + seed);
        mask = soft_disc * shimmer;
    } else {
        // DebrisChunk (kind == 7): torn gore meat lumps & asymmetric fractured chips
        bool is_gore_chunk = (col.r > 2.4 * max(col.g, col.b)) && (max_c > 0.05);
        float c_s = cos(seed * 2.13);
        float s_s = sin(seed * 2.13);
        vec2 suv_rot = mat2(c_s, -s_s, s_s, c_s) * in_uv;
        if (is_gore_chunk) {
            float asp_g = mix(0.58, 0.94, fract(seed * 0.73));
            vec2 g_uv = vec2(suv_rot.x, suv_rot.y / asp_g);
            float d_ell = length(g_uv);
            vec2 dir_u = (d_ell > 1e-5) ? (g_uv / d_ell) : vec2(1.0, 0.0);
            float n_edge = fbm2(dir_u * 1.95 + vec2(seed * 1.37, -seed * 0.91)) - 0.45;
            float edge_r = clamp(0.62 + n_edge * 0.40, 0.34, 0.88);
            if (d_ell > edge_r) discard;

            float fiber = fbm2(vec2(suv_rot.x * 14.0 + seed, suv_rot.y * 4.5 - seed));
            float bump = noise2(suv_rot * 22.0 + seed * 0.7);
            float z = sqrt(max(0.05, 1.0 - min((d_ell / edge_r) * (d_ell / edge_r), 1.0)));
            vec3 nrm = safe_norm3(vec3(g_uv * 1.50 + vec2(fiber - 0.5, bump - 0.5) * 0.58, z), vec3(0.0, 0.0, 1.0));
            vec3 tung_d = normalize(vec3(-0.34, 0.72, 0.60));
            vec3 view_d = vec3(0.0, 0.0, 1.0);
            float ndl = max(dot(nrm, tung_d), 0.0);
            float wet_spec = fast_spec(nrm, safe_norm3(tung_d + view_d, view_d), 88.0);
            float cool_spec = fast_spec(nrm, safe_norm3(vec3(0.45, 0.42, 0.78) + view_d, view_d), 54.0);
            float fresnel = 0.045 + 0.955 * pow5(1.0 - max(nrm.z, 0.0));

            vec3 meat_dark = vec3(0.045, 0.004, 0.005);
            vec3 meat_mid = vec3(clamp(col.r, 0.16, 0.42) * 0.92, 0.018, 0.020);
            vec3 fascia = vec3(0.32, 0.16, 0.15);
            vec3 alb = mix(meat_dark, meat_mid, smoothstep(0.20, 0.78, fiber) * (0.45 + 0.55 * (1.0 - smoothstep(edge_r - 0.22, edge_r, d_ell))));
            alb = mix(alb, fascia, smoothstep(0.76, 0.94, fiber) * 0.28);
            vec3 env = ubo.amb_col_fog_start.rgb * 0.58 + vec3(0.38, 0.28, 0.20) * (0.35 + 0.85 * ndl);
            col = alb * env
                + cap_hdr(vec3(1.58, 1.20, 0.82) * wet_spec * (0.48 + 1.25 * fresnel)
                        + vec3(0.62, 0.78, 1.05) * cool_spec * 0.48, 3.6);
            float gore_aa = clamp(uv_fw * 1.25, 0.035, 0.12);
            mask = 1.0 - smoothstep(edge_r - gore_aa, edge_r, d_ell);
        } else {
            float asp_s = mix(0.46, 0.88, fract(seed * 0.59));
            vec2 p_rot = vec2(suv_rot.x * 1.05, suv_rot.y / asp_s);
            vec2 n0 = safe_norm3(vec3(1.0, 0.22 * sin(seed * 3.1), 0.0), vec3(1.0, 0.0, 0.0)).xy;
            vec2 n1 = safe_norm3(vec3(-0.28 * cos(seed * 2.7), 1.0, 0.0), vec3(0.0, 1.0, 0.0)).xy;
            vec2 n2 = safe_norm3(vec3(0.74, -0.67 + 0.35 * sin(seed * 4.3), 0.0), vec3(0.7, -0.7, 0.0)).xy;
            vec2 n3 = safe_norm3(vec3(-0.71, -0.70 + 0.32 * cos(seed * 5.1), 0.0), vec3(-0.7, -0.7, 0.0)).xy;
            float chip_d = max(
                max(dot(p_rot, n0) + 0.08 * sin(seed * 1.7), dot(p_rot, -n0) + 0.06 * cos(seed * 2.3)),
                max(dot(p_rot, n1) + 0.07 * sin(seed * 3.9), dot(p_rot, -n1) + 0.09 * cos(seed * 4.7))
            );
            chip_d = max(chip_d, max(dot(p_rot, n2) + 0.05 * sin(seed * 5.3), dot(p_rot, n3) + 0.04 * cos(seed * 6.1)));
            float shard_lim = 0.60 + 0.18 * fract(seed * 1.37);
            if (chip_d > shard_lim) discard;
            float grain = noise2(suv_rot * 7.6 + seed);
            vec3 nrm = safe_norm3(vec3(in_uv * 1.48 + (grain - 0.5) * 0.34, sqrt(max(0.08, 1.0 - r2))), vec3(0.0, 0.0, 1.0));
            vec3 sun_d = safe_norm3(-ubo.sun_dir_int.xyz, vec3(0.0, 1.0, 0.0));
            float ndl = max(dot(nrm, sun_d), 0.0);
            vec3 half_v = safe_norm3(sun_d + vec3(0.0, 0.22, 0.97), vec3(0.0, 0.0, 1.0));
            float glint = fast_spec(nrm, half_v, 38.0);
            float rim_edge = smoothstep(shard_lim - 0.17, shard_lim, chip_d);
            float is_bright_shard = smoothstep(0.28, 0.62, max_c);
            vec3 lit = ubo.amb_col_fog_start.rgb * 0.44 + ubo.sun_col_amb.rgb * (0.28 + 0.85 * ndl);
            vec3 spec_tint = mix(vec3(1.0), col, 0.28);
            col = cap_hdr(col * lit * mix(0.64, 1.28, grain) + spec_tint * glint * (0.32 + 0.56 * rim_edge + 0.48 * is_bright_shard), 5.2);
            float shard_aa = clamp(uv_fw * 1.35, 0.045, 0.13);
            mask = 1.0 - smoothstep(shard_lim - shard_aa, shard_lim, chip_d);
        }
    }

    float alpha = clamp(in_color.a * mask * depth_fade, 0.0, 1.0);
    if (!(alpha > 0.004)) discard;

    float fog_dens = ubo.fog_col_density.w;
    if (fog_dens > 0.0001) {
        float dist = (frag_dist >= 0.0) ? frag_dist : length(in_rel_pos);
        float fog_f = 1.0 - exp(-max(0.0, dist - ubo.amb_col_fog_start.w) * fog_dens);
        col = mix(col, ubo.fog_col_density.rgb, clamp(fog_f * 0.62, 0.0, 0.85));
    }

    out_hdr = vec4(max(col, vec3(0.0)), alpha);
}
