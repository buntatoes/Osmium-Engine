#version 450

// SPDX-License-Identifier: Apache-2.0
// AAA 3D deferred decal shader:
// - 3D parallax-occluded bullet craters with metal/wood/concrete normal shading & cooling embers
// - Charred coal-fissure scorch blasts & debris shards
// - Photorealistic Beer-Lambert liquid blood splatters, pools, wall drips, and textured blood decals
//   with true finite-difference meniscus normals, dielectric IOR 1.39 dual-lobe GGX wet clearcoat,
//   real tiled scene point/spot lighting, skybox Fresnel reflections, and aggressive early-discard/LOD culling.

struct GpuDecal3D {
    mat4 model;
    mat4 inv_model;
    vec4 color;
    vec4 params;    // x=kind (0=bullet, 1=scorch, 2=splatter, 3=skid, 4=custom, 5=textured), y=fade, z=age, w=softness
    vec4 normal_up; // xyz=projection axis, w=blend_mode + normal_threshold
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
    vec4 fsr_vp; // xy = scaled viewport, zw = full attachment extent
    mat4 spot_vp[4];
    vec4 skybox_params;
} ubo;

layout(set = 0, binding = 4, std430) readonly buffer LightsSSBO {
    GpuPointLight3D lights[];
};

layout(set = 0, binding = 5, std430) readonly buffer LightTilesSSBO {
    GpuLightTile3D light_tiles[];
};

layout(set = 0, binding = 7) uniform sampler2D u_skybox_tex;

layout(set = 1, binding = 0) uniform sampler2D u_depth_tex;
layout(set = 1, binding = 1, std430) readonly buffer DecalsSSBO {
    GpuDecal3D decals[];
};
layout(set = 1, binding = 2) uniform sampler2D u_decal_tex;

layout(location = 0) flat in uint in_decal_idx;
layout(location = 0) out vec4 out_hdr;

const float PI = 3.14159265359;

float pow5(float x) {
    float x2 = x * x;
    return x2 * x2 * x;
}

vec3 safe_norm3(vec3 v, vec3 fallback) {
    float len2 = dot(v, v);
    return (len2 > 1e-10) ? (v * inversesqrt(len2)) : fallback;
}

vec2 safe_norm2(vec2 v, vec2 fallback) {
    float len2 = dot(v, v);
    return (len2 > 1e-10) ? (v * inversesqrt(len2)) : fallback;
}

vec3 srgb_to_linear(vec3 s) {
    vec3 c = max(s, vec3(0.0));
    return c * (c * (c * 0.305306011 + 0.682171111) + 0.012522878);
}

// Luminance-preserving soft HDR rolloff so wet clearcoat glints & fresh embers pop cleanly
vec3 cap_hdr(vec3 c, float peak) {
    float m = max(c.r, max(c.g, c.b));
    if (m <= peak * 0.52 || m <= 1e-5) {
        return max(c, vec3(0.0));
    }
    float shoulder = peak * 0.52;
    float head = peak - shoulder;
    float compressed = shoulder + head * (1.0 - exp(-(m - shoulder) / max(head, 1e-4)));
    return max(c * (compressed / m), vec3(0.0));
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
    return 0.62 * noise2(p) + 0.38 * noise2(p * 2.13 + vec2(11.7, 5.3));
}

float ridge2(vec2 p) {
    return 1.0 - abs(noise2(p) * 2.0 - 1.0);
}

float smin(float a, float b, float k) {
    float h = clamp(0.5 + 0.5 * (b - a) / max(k, 1e-4), 0.0, 1.0);
    return mix(b, a, h) - k * h * (1.0 - h);
}

vec2 rot2(vec2 p, float a) {
    float c = cos(a);
    float s = sin(a);
    return vec2(c * p.x - s * p.y, s * p.x + c * p.y);
}

// Camera-invariant deterministic seed derived from decal rotation/scale basis + coarse world cell
void build_blood_seed(GpuDecal3D dec, out vec2 seed, out float variant_u) {
    vec3 world_center = dec.model[3].xyz + ubo.cam_world_time.xyz;
    vec3 wc_q = floor(world_center * 4.0 + 0.5);
    vec3 bx = floor(dec.model[0].xyz * 128.0 + 0.5);
    vec3 bz = floor(dec.model[2].xyz * 128.0 + 0.5);
    float h0 = hash21(bx.xz * 0.37 + bz.zx * 0.53 + wc_q.xz * 1.13 + vec2(wc_q.y * 0.71, bx.y * 0.29));
    float h1 = hash21(bz.xz * 0.61 - bx.zx * 0.41 + wc_q.yz * 0.89 + vec2(wc_q.x * 0.47, bz.y * 0.33));
    seed = vec2(h0 * 97.3 + 11.1, h1 * 83.7 + 7.4);
    variant_u = fract(h0 * 3.17 + h1 * 1.93);
}

// Fast rational tight specular lobe for bullet craters
float sharp_spec(vec3 N, vec3 H, float shininess) {
    float ndh = max(dot(N, H), 0.0);
    float d = 1.0 - ndh;
    float denom = 1.0 + d * shininess * 0.25;
    float s = 1.0 / (denom * denom);
    return s * s * step(0.001, ndh);
}

// Dielectric blood dual-lobe GGX specular (IOR ~1.39 -> F0 = 0.028)
vec3 eval_blood_ggx(vec3 N, vec3 V, vec3 L, vec3 radiance, float rough_coat, float rough_sheen, float coat_weight) {
    float ndl = max(dot(N, L), 0.0);
    if (ndl <= 0.001) return vec3(0.0);
    vec3 H = safe_norm3(V + L, N);
    float ndh = max(dot(N, H), 0.0);
    float ndv = max(dot(N, V), 0.015);
    float hdv = max(dot(H, V), 0.0);

    float F = 0.028 + 0.972 * pow5(clamp(1.0 - hdv, 0.0, 1.0));

    // Primary sharp liquid clearcoat lobe
    float a1 = max(rough_coat * rough_coat, 0.0018);
    float a1_2 = a1 * a1;
    float d1_den = ndh * ndh * (a1_2 - 1.0) + 1.0;
    float D1 = a1_2 / max(PI * d1_den * d1_den, 1e-6);
    float k1 = ((rough_coat + 1.0) * (rough_coat + 1.0)) * 0.125;
    float G1 = (ndv / (ndv * (1.0 - k1) + k1)) * (ndl / (ndl * (1.0 - k1) + k1));
    float spec1 = (D1 * G1 * F) / max(4.0 * ndv * ndl, 0.002);

    // Secondary soft meniscus sheen lobe (smooth grazing roll-off around curved rims)
    float a2 = max(rough_sheen * rough_sheen, 0.020);
    float a2_2 = a2 * a2;
    float d2_den = ndh * ndh * (a2_2 - 1.0) + 1.0;
    float D2 = a2_2 / max(PI * d2_den * d2_den, 1e-6);
    float k2 = ((rough_sheen + 1.0) * (rough_sheen + 1.0)) * 0.125;
    float G2 = (ndv / (ndv * (1.0 - k2) + k2)) * (ndl / (ndl * (1.0 - k2) + k2));
    float spec2 = (D2 * G2 * F) / max(4.0 * ndv * ndl, 0.002);

    float total_s = (spec1 * 0.84 + spec2 * 0.22) * coat_weight;
    return min(vec3(total_s * ndl) * radiance, vec3(9.5));
}

// Fast environment reflection lookup matching Osmium Engine's skybox/atmosphere
vec3 sample_blood_env(vec3 dir) {
    if (ubo.skybox_params.x > 0.5) {
        float rot = ubo.skybox_params.z;
        float rc = cos(rot);
        float rs = sin(rot);
        vec3 sdir = vec3(dir.x * rc - dir.z * rs, dir.y, dir.x * rs + dir.z * rc);
        vec2 eq_uv = vec2(atan(sdir.z, sdir.x) * (0.5 / PI) + 0.5, acos(clamp(sdir.y, -1.0, 1.0)) / PI);
        eq_uv.y = clamp(eq_uv.y, 0.002, 0.998);
        vec3 env_lin = srgb_to_linear(textureLod(u_skybox_tex, eq_uv, 1.2).rgb) * clamp(ubo.skybox_params.y, 0.15, 2.2);
        return max(env_lin, vec3(0.0));
    }
    float up = clamp(dir.y * 0.5 + 0.5, 0.0, 1.0);
    return mix(ubo.fog_col_density.rgb * 0.45, mix(ubo.sky_horizon_cnt.rgb, ubo.sky_zenith_exp.rgb, up), smoothstep(0.35, 0.95, up));
}

// Photorealistic Beer-Lambert liquid blood shading driven by real scene lights & environment
vec3 shade_blood_pbr(
    vec3 rel_pos, vec3 N, vec3 V, float thick, float meniscus_rim,
    float clot, float dry_edge, float age, float src_scale,
    float smear_mod, bool high_detail
) {
    // Fresh blood stays mirror-slick for ~25s, gradually coagulating/drying over minutes (thick centers dry slowest)
    float dry_rate = mix(0.0075, 0.0020, clamp(thick, 0.0, 1.0));
    float dry_t = clamp(1.0 - exp(-age * dry_rate), 0.0, 0.78);
    float wet_factor = 1.0 - dry_t * 0.72;

    // Beer-Lambert exponential optical depth through hemoglobin suspension:
    //   Thin edges (thick ~0.12..0.28): translucent rich arterial ruby-crimson
    //   Thick pooled interior (thick ~0.65..1.0): deep glossy near-black venous oxblood/wine
    float opt_depth = thick * mix(1.05, 1.58, clot) + dry_t * 0.34;
    vec3 sigma_a = vec3(2.35, 16.5, 14.4);
    vec3 thin_ruby = vec3(0.255, 0.0115, 0.0145) * src_scale;
    vec3 deep_oxblood = vec3(0.018, 0.0007, 0.0011) * src_scale;
    vec3 blood_alb = deep_oxblood + (thin_ruby - deep_oxblood) * exp(-sigma_a * opt_depth);

    // Subtle coagulation darkening along capillary dried shoreline & fibrous smears
    blood_alb *= mix(vec3(1.0), vec3(0.64, 0.68, 0.58), clamp(dry_edge * mix(0.45, 0.85, dry_t), 0.0, 0.85));
    blood_alb *= smear_mod;

    // Dual-lobe liquid clearcoat roughness: ultra-glossy ~0.055 fresh, satin ~0.24 dried
    float r_coat = clamp(mix(0.055, 0.25, dry_t) + clot * 0.055 + dry_edge * 0.065, 0.045, 0.42);
    float r_sheen = clamp(r_coat * 3.0, 0.16, 0.52);
    float coat_w = clamp(wet_factor * (0.94 - clot * 0.18), 0.28, 1.0);

    // 1. Directional Sun / Overhead Key Light
    vec3 sun_L = safe_norm3(ubo.sun_dir_int.xyz, vec3(0.32, 0.84, 0.44));
    vec3 sun_rad = ubo.sun_col_amb.rgb * max(ubo.sun_dir_int.w, 0.0);
    float sun_ndl = max(dot(N, sun_L), 0.0);
    vec3 diff_irrad = sun_rad * (sun_ndl * 0.62);
    vec3 spec_accum = eval_blood_ggx(N, V, sun_L, sun_rad, r_coat, r_sheen, coat_w);

    // 2. Real Tiled Scene Point & Spot Lights (club neons, ring overhead spots, alley lamps, muzzle flashes)
    uint total_lights = uint(clamp(ubo.sky_horizon_cnt.w, 0.0, 1024.0));
    uint tile_cols = uint(max(ubo.tile_params.x, 0.0));
    uint tile_rows = uint(max(ubo.tile_params.y, 0.0));
    if (total_lights > 0u && tile_cols > 0u && tile_rows > 0u) {
        uint tx = min(uint(max(gl_FragCoord.x, 0.0)) >> 5u, tile_cols - 1u);
        uint ty = min(uint(max(gl_FragCoord.y, 0.0)) >> 5u, tile_rows - 1u);
        uint tile_idx = ty * tile_cols + tx;
        uint max_l = high_detail ? 16u : 6u;
        uint tile_cnt = min(light_tiles[tile_idx].count, max_l);
        for (uint ti = 0u; ti < tile_cnt; ++ti) {
            uint li = light_tiles[tile_idx].indices[ti];
            if (li >= total_lights) continue;
            GpuPointLight3D lgt = lights[li];
            if (lgt.params.y < 0.5 || lgt.col_int.w <= 0.001) continue;
            vec3 to_l = lgt.pos_rad.xyz - rel_pos;
            float rad = max(lgt.pos_rad.w, 0.1);
            float d2 = dot(to_l, to_l);
            if (d2 >= rad * rad) continue;
            float inv_d = inversesqrt(max(d2, 1e-8));
            vec3 L_pt = to_l * inv_d;
            float ndl = dot(N, L_pt);
            if (ndl <= 0.001) continue;

            float dr2 = d2 / (rad * rad);
            float win = clamp(1.0 - dr2 * dr2, 0.0, 1.0);
            float att = (win * win) / (1.0 + d2 * 0.085);
            if (lgt.dir_spot.w < 1.2) {
                float cd = dot(-L_pt, safe_norm3(lgt.dir_spot.xyz, vec3(0.0, -1.0, 0.0)));
                if (cd <= lgt.dir_spot.w) continue;
                float spot_t = clamp((cd - lgt.dir_spot.w) / max(lgt.params.x - lgt.dir_spot.w, 0.01), 0.0, 1.0);
                att *= spot_t * spot_t * (3.0 - 2.0 * spot_t);
            }
            vec3 pt_rad = lgt.col_int.rgb * (lgt.col_int.w * att);
            diff_irrad += pt_rad * (ndl * 0.42);
            spec_accum += eval_blood_ggx(N, V, L_pt, pt_rad, r_coat, r_sheen, coat_w) * 1.15;
        }
    }

    // 3. Environment Reflection & Hemisphere Ambient (true blood IOR 1.39 Fresnel grazing gleam!)
    vec3 R = reflect(-V, N);
    float ndv = clamp(dot(N, V), 0.02, 1.0);
    float fres_env = 0.028 + 0.972 * pow5(1.0 - ndv);
    vec3 env_refl = sample_blood_env(R);
    vec3 env_amb = sample_blood_env(N);

    vec3 amb_irrad = max(ubo.amb_col_fog_start.rgb * 0.46 + env_amb * 0.16, vec3(0.045));
    float env_gloss = clamp(1.0 - r_coat * 1.65, 0.12, 0.92) * coat_w;
    // Meniscus rim catches a subtle ruby subsurface scatter + crisp grazing clearcoat glint
    vec3 env_spec = env_refl * (fres_env * env_gloss * mix(0.68, 1.15, meniscus_rim));
    vec3 rim_sss = vec3(0.11, 0.005, 0.007) * (meniscus_rim * (1.0 - thick * 0.45) * clamp(dot(diff_irrad + amb_irrad, vec3(0.333)), 0.06, 1.2) * fres_env);

    vec3 lit = blood_alb * (amb_irrad + diff_irrad) + cap_hdr(spec_accum + env_spec + rim_sss, 2.25);

    // Subtle distance atmospheric fog matching scene
    if (ubo.fog_col_density.w > 0.0001) {
        float dist = length(rel_pos);
        float fog_d = max(dist - ubo.amb_col_fog_start.w, 0.0);
        if (fog_d > 0.0) {
            vec3 world_pos = ubo.cam_world_time.xyz + rel_pos;
            float h_above = max(world_pos.y + 2.8, 0.0);
            float height_factor = exp(-h_above * 0.075);
            float fog_amt = clamp(1.0 - exp(-fog_d * ubo.fog_col_density.w * (0.35 + 0.65 * height_factor)), 0.0, 0.90);
            lit = mix(lit, ubo.fog_col_density.rgb, fog_amt);
        }
    }
    return lit;
}

// 3D parallax-occluded bullet crater with surface-aware normal perturbation,
// metallic inner gleam, concrete spall collar, wood splintering, and fresh cooling ember rim
void eval_bullet_crater(
    vec2 centered, float r, float cent_fw, float seed, float age,
    vec3 base_col, vec3 view_dir, vec3 projection, vec3 tan_u, vec3 tan_v,
    out vec3 out_col, out float out_alpha_mul
) {
    bool high_detail = (cent_fw < 0.09);
    float max_bc = max(base_col.r, max(base_col.g, base_col.b));
    float is_metal = smoothstep(0.0, 0.05, base_col.b - base_col.r + 0.02) * (1.0 - smoothstep(0.32, 0.50, max_bc));
    float is_wood  = smoothstep(0.08, 0.22, base_col.r - base_col.b) * (1.0 - is_metal);

    float vz = max(abs(dot(view_dir, projection)), 0.28);
    vec2 view_ts = vec2(dot(view_dir, tan_u), dot(view_dir, tan_v)) / vz;
    vec2 parallax_uv = clamp(view_ts, vec2(-1.6), vec2(1.6)) * 0.14;

    vec2 eval_p = mix(centered, vec2(centered.x * 0.80, centered.y * 1.24), is_wood * 0.72);
    float eval_r = length(eval_p);
    vec2 ray = eval_p / max(eval_r, 1e-4);

    float n_coarse = noise2(eval_p * 11.5 - seed * 0.7);
    float n_fine = high_detail ? noise2(eval_p * 32.0 + seed) : n_coarse;
    float crack_a = ridge2(ray * 4.6 + seed + vec2(eval_r * 2.1, -eval_r * 1.8));
    float crack_b = high_detail ? ridge2(ray * 9.2 - seed * 0.55 + vec2(-eval_r * 3.4, eval_r * 2.5)) : crack_a;

    float c_mix = crack_a * 0.62 + crack_b * 0.38;
    float c2 = c_mix * c_mix;
    float fissures = (c2 * c2) * (1.0 - smoothstep(0.20, 0.94, eval_r)) * (1.0 - is_metal * 0.65);
    float micro_cracks = smoothstep(0.68, 0.93, crack_b) * (1.0 - smoothstep(0.24, 0.78, eval_r)) * (1.0 - is_metal * 0.55);

    float hole_r = mix(0.265, 0.225, is_metal) + (n_coarse - 0.5) * mix(0.085, 0.045, is_metal) + (crack_a - 0.5) * 0.038;
    float hole_aa = clamp(cent_fw * 1.05, 0.015, 0.065);
    float bore = 1.0 - smoothstep(hole_r - hole_aa, hole_r + hole_aa, eval_r);

    vec2 inner_p = eval_p - parallax_uv * 0.65;
    vec2 deep_p  = eval_p - parallax_uv * 1.15;
    float inner_wall = 1.0 - smoothstep(hole_r * 0.55, hole_r * 1.02, length(inner_p));
    float deep_pit   = 1.0 - smoothstep(hole_r * 0.24, hole_r * 0.84, length(deep_p));

    float rim = smoothstep(hole_r - 0.02, hole_r + 0.075, eval_r) * (1.0 - smoothstep(hole_r + 0.11, hole_r + 0.44 + n_coarse * 0.12, eval_r));
    float spall_lip = smoothstep(hole_r - 0.008, hole_r + 0.042, eval_r) * (1.0 - smoothstep(hole_r + 0.052, hole_r + 0.148, eval_r));
    float inner_bevel = smoothstep(hole_r - 0.075, hole_r - 0.008, eval_r) * (1.0 - smoothstep(hole_r + 0.005, hole_r + 0.070, eval_r));

    float rim_slope = spall_lip * mix(0.55, 0.82, is_metal) - bore * (1.0 - deep_pit) * 0.95;
    vec2 n_pert = ray * rim_slope + vec2(n_fine - 0.5, crack_b - 0.5) * (0.28 * rim);
    vec3 N_crater = safe_norm3(projection + tan_u * n_pert.x + tan_v * n_pert.y, projection);

    vec3 to_sun = safe_norm3(-ubo.sun_dir_int.xyz + vec3(0.2, 0.65, 0.18), vec3(0.2, 0.9, 0.15));
    vec3 to_tung = normalize(vec3(0.28, 0.82, 0.48));
    float ndl = clamp(dot(N_crater, to_sun) * 0.65 + dot(N_crater, to_tung) * 0.45 + 0.24, 0.24, 1.40);

    float chips = 0.0;
    if (high_detail && is_metal < 0.75) {
        vec2 cgrid = centered * 15.0;
        vec2 ccell = floor(cgrid) + seed * 3.1;
        float cs = hash21(ccell);
        float cd = length(fract(cgrid) - (hash22(ccell + 4.3) * 0.5 + 0.25));
        float chip_aa = clamp(cent_fw * 4.0, 0.03, 0.14);
        chips = (1.0 - smoothstep(0.18 - chip_aa, 0.18 + chip_aa, cd)) * smoothstep(0.72, 0.95, cs)
              * smoothstep(hole_r + 0.04, hole_r + 0.18, eval_r) * (1.0 - smoothstep(0.66, 0.96, eval_r));
    }

    float soot = (1.0 - smoothstep(hole_r + 0.03, 0.96, eval_r)) * (0.26 + 0.74 * n_coarse);

    vec3 pit_col = vec3(0.003, 0.003, 0.005);
    vec3 wall_base = mix(vec3(0.038, 0.035, 0.032), vec3(0.095, 0.105, 0.120), is_metal);
    vec3 wall_col = wall_base * (0.65 + 0.55 * n_fine) * mix(0.45, 1.15, clamp(inner_wall, 0.0, 1.0));
    vec3 bore_col = mix(wall_col, pit_col, clamp(deep_pit * 1.20, 0.0, 1.0));

    vec3 spall_concrete = mix(base_col * 0.46, vec3(0.32, 0.30, 0.28), 0.68);
    vec3 spall_wood = vec3(0.30, 0.20, 0.12);
    vec3 spall_metal = vec3(0.24, 0.26, 0.30);
    vec3 spall_tint = mix(mix(spall_concrete, spall_wood, is_wood), spall_metal, is_metal);
    vec3 spall_col = spall_tint * (0.58 + 0.42 * n_fine) * ndl;

    vec3 H_sun = safe_norm3(view_dir + to_sun, N_crater);
    vec3 H_tung = safe_norm3(view_dir + to_tung, N_crater);
    float metal_spec = (sharp_spec(N_crater, H_sun, 96.0) * 0.85 + sharp_spec(N_crater, H_tung, 140.0) * 1.15);
    vec3 sheared_steel = vec3(0.72, 0.76, 0.82) * (0.35 + 0.65 * ndl) + vec3(1.45, 1.38, 1.28) * metal_spec;
    vec3 brass_graze = vec3(0.36, 0.26, 0.16) * (0.55 + 0.45 * n_fine) * exp(-age * 0.06);

    vec3 col = mix(spall_col, bore_col, clamp(bore * 1.25 + fissures * 0.82 + micro_cracks * 0.45, 0.0, 1.0));
    col += mix(vec3(0.20, 0.18, 0.16) * ndl, sheared_steel * 0.78, is_metal) * spall_lip * (0.50 + 0.50 * n_fine);
    col += mix(brass_graze * 0.65, sheared_steel * 0.95, is_metal) * inner_bevel;
    col = mix(col, vec3(0.014, 0.014, 0.016), clamp(soot * (1.0 - spall_lip * 0.60) * 0.54, 0.0, 0.72));
    col = mix(col, mix(vec3(0.25, 0.23, 0.21), vec3(0.34, 0.24, 0.14), is_wood) * (0.65 + 0.35 * n_fine), chips * 0.64);

    if (age < 2.2) {
        float hot_t = exp(-age * 1.65);
        float pulse = 0.86 + 0.14 * sin(ubo.cam_world_time.w * 7.5 + seed * 2.9);
        float ember_ring = (inner_bevel * 0.95 + spall_lip * 0.35 + fissures * 0.55) * (0.55 + 0.45 * n_fine);
        vec3 ember_rgb = mix(vec3(2.4, 0.30, 0.02), vec3(4.8, 1.95, 0.45), clamp(hot_t * 1.15, 0.0, 1.0));
        col += cap_hdr(ember_rgb * (ember_ring * hot_t * pulse * mix(0.75, 1.35, is_metal)), 4.2);
    }

    out_col = col;
    out_alpha_mul = clamp(bore * 0.99 + rim * 0.88 + spall_lip * 0.94 + fissures * 0.76 + micro_cracks * 0.44 + chips * 0.58 + soot * 0.42, 0.0, 0.98);
}

// Charred blast scorch crater with radial soot fingers, ash halo, and cooling glowing coal fissures
void eval_scorch_crater(
    vec2 centered, float r, float cent_fw, float seed, float age,
    vec3 base_col, out vec3 out_col, out float out_alpha_mul
) {
    bool high_detail = (cent_fw < 0.09);
    vec2 ray = centered / max(r, 1e-4);
    vec2 warp = vec2(noise2(centered * 3.8 + seed), noise2(centered * 3.8 - seed + 7.4)) - 0.5;
    vec2 wc = centered + warp * 0.36;
    float n_broad = noise2(wc * 4.6 + seed);
    float n_detail = high_detail ? noise2(wc * 12.8 - seed * 0.65) : n_broad;
    float n_rays = noise2(ray * 5.2 + seed + vec2(r * 2.5, -r * 1.9));
    float n = n_broad * 0.48 + n_detail * 0.30 + n_rays * 0.22;

    float blast_edge = 1.0 - smoothstep(0.14, 0.99, r + (n - 0.5) * 0.44);
    float fingers = (n_rays * n_rays) * (1.0 - smoothstep(0.28, 0.98, r));
    float core_pit = 1.0 - smoothstep(0.05, 0.42, r + (n_broad - 0.5) * 0.18);
    float mid_soot = smoothstep(0.16, 0.52, r) * (1.0 - smoothstep(0.56, 0.94, r));

    float ash_specks = 0.0;
    if (high_detail) {
        vec2 agrid = centered * 22.0;
        vec2 acell = floor(agrid) + seed * 1.9;
        float asc = hash21(acell);
        float ad = length(fract(agrid) - (hash22(acell + 2.7) * 0.5 + 0.25));
        float ash_aa = clamp(cent_fw * 4.8, 0.04, 0.16);
        ash_specks = (1.0 - smoothstep(0.18 - ash_aa, 0.18 + ash_aa, ad)) * smoothstep(0.62, 0.92, asc)
                   * smoothstep(0.32, 0.56, r) * (1.0 - smoothstep(0.76, 0.99, r));
    }
    float ash_band = smoothstep(0.42, 0.68, r) * (1.0 - smoothstep(0.74, 0.98, r)) * (0.35 + 0.65 * n_detail);

    vec3 base_tint = max(base_col, vec3(0.025));
    vec3 soot_outer = vec3(0.016, 0.015, 0.017) * mix(vec3(1.0), base_tint * 2.2, 0.35);
    vec3 soot_core = vec3(0.003, 0.003, 0.004);
    vec3 col = mix(soot_outer, soot_core, clamp(core_pit * 1.12 + mid_soot * 0.25, 0.0, 1.0));
    col += vec3(0.072, 0.066, 0.062) * (ash_band * 0.85 + ash_specks * 1.25);

    if (age < 6.8) {
        float ember_life = clamp(1.0 - age / 6.6, 0.0, 1.0);
        float hot_life = clamp(1.0 - age / 2.4, 0.0, 1.0);
        float breathe = 0.82 + 0.18 * sin(ubo.cam_world_time.w * 3.1 + seed * 3.7 + n_broad * 5.0);
        float ember_vein = ridge2(wc * 8.4 + seed * 1.3);
        float center_mask = 1.0 - smoothstep(0.06, 0.50, r + (n_broad - 0.5) * 0.14);
        float coal_mask = smoothstep(0.56, 0.86, ember_vein * 0.65 + n_detail * 0.35) * center_mask;
        float coal_core = coal_mask * coal_mask;
        vec3 ember_col = mix(vec3(2.4, 0.22, 0.02), vec3(5.2, 1.65, 0.28), coal_core * (0.45 + 0.55 * hot_life));
        col += cap_hdr(ember_col * (coal_mask * ember_life * ember_life * breathe), 4.6);
    }

    out_col = col;
    out_alpha_mul = clamp(blast_edge * 0.96 + fingers * 0.35 + ash_band * 0.24 + ash_specks * 0.28, 0.0, 0.98);
}

// Sinuous gravity-driven wall blood rivulets with organic micro-meander,
// surface-tension necking, wet capillary tracks, and convex hanging teardrop beads
void eval_drip_curtain(
    float along_down, float across, float cent_fw,
    float freq, float seed_x, float seed_y, float len_bias, float width_base,
    float edge_aa,
    out float out_mask, out float out_trail, out float out_bulb,
    out vec2 out_slope_perp_down
) {
    float cell_x = floor(across * freq + seed_x);
    float fx = fract(across * freq + seed_x) - 0.5;
    vec2 lh = hash22(vec2(cell_x * 1.37 + seed_x, seed_y * 2.13));
    float lane_on = smoothstep(0.20, 0.48, lh.x);
    float drip_len = (len_bias + lh.y * 0.68) * (1.0 - smoothstep(0.26, 0.86, abs(across)));
    float start_y = -0.14 + (hash21(vec2(cell_x, seed_y + 19.3)) - 0.5) * 0.18;

    // Multi-harmonic sinuous path tracking subtle wall grain & micro-gravity meanders
    float wob = sin(along_down * (7.5 + lh.x * 6.5) + lh.y * 6.28318) * 0.048
              + sin(along_down * (19.0 + lh.y * 11.0) + lh.x * 11.3) * 0.022;
    float dx = fx - wob - (lh.x - 0.5) * 0.28;

    float span_t = clamp((along_down - start_y) / max(drip_len - start_y, 0.08), 0.0, 1.0);
    // Surface-tension pinch right above the hanging head bead
    float neck = 1.0 - 0.52 * smoothstep(0.58, 0.90, span_t);
    float half_w = width_base * mix(1.08, 0.48, span_t) * neck;
    float x_aa = max(edge_aa * freq * 0.65, 0.022);
    float stream_core = (1.0 - smoothstep(half_w - x_aa, half_w + x_aa, abs(dx)))
                      * smoothstep(start_y - 0.04, start_y + 0.06, along_down)
                      * (1.0 - smoothstep(drip_len - 0.055, drip_len + 0.015, along_down));

    // Bulbous gravity-weighted hanging teardrop bead at drip tip
    float bulb_r = width_base * (1.78 + lh.y * 0.62);
    vec2 b_uv = vec2(dx / max(bulb_r, 0.02), (along_down - (drip_len - 0.012)) / max(bulb_r / freq * 1.55, 0.02));
    // Slight teardrop elongation on top of bead
    b_uv.x *= mix(1.24, 0.92, smoothstep(-0.8, 0.6, b_uv.y));
    float b_d = length(b_uv);
    float bulb_mask = (1.0 - smoothstep(0.84 - x_aa, 1.04 + x_aa * 0.4, b_d)) * step(0.11, drip_len - start_y);
    float bulb_dome = sqrt(max(0.0, 1.0 - min(b_d * b_d, 1.0)));

    float inside = lane_on * smoothstep(-0.08, 0.14, along_down - start_y);
    out_mask = max(stream_core, bulb_mask) * inside;
    out_trail = stream_core * inside * (1.0 - bulb_mask * 0.65);
    out_bulb = bulb_dome * bulb_mask * inside;

    vec2 trail_sl = vec2(clamp(dx / max(half_w, 0.014), -1.0, 1.0), 0.0) * (stream_core * 0.72);
    vec2 bulb_sl = vec2(clamp(b_uv.x, -1.0, 1.0), clamp(b_uv.y, -1.0, 1.0)) * (bulb_mask * 1.25);
    out_slope_perp_down = mix(trail_sl, bulb_sl, bulb_mask) * inside;
}

// Multi-scale ballistic teardrop cast-off satellite droplets aligned along flight vectors
void eval_castoff_droplets(
    vec2 centered, vec2 origin, float cent_fw, vec2 seed,
    float min_r, float max_r, float grid_freq, float density, float rot_ang, float stretch_amt,
    out float out_mask, out vec2 out_slope, out float out_thickness
) {
    vec2 gp = rot2(centered, rot_ang) * grid_freq;
    vec2 cell = floor(gp);
    vec2 f = fract(gp);
    vec2 h = hash22(cell + seed * 1.31);
    vec2 h2 = hash22(cell - seed * 0.77 + 19.7);
    vec2 center = h * 0.52 + 0.24;

    vec2 world_cell = rot2((cell + center) / grid_freq, -rot_ang);
    vec2 away_v = world_cell - origin;
    float away_d = length(away_v);
    vec2 away_dir = (away_d > 1e-4) ? (away_v / away_d) : vec2(1.0, 0.0);
    vec2 away_dir_g = rot2(away_dir, rot_ang);
    vec2 perp_dir_g = vec2(-away_dir_g.y, away_dir_g.x);

    vec2 rel = f - center;
    float along = dot(rel, away_dir_g);
    float across = dot(rel, perp_dir_g);

    // Ballistic elongation increases with flight distance; sharp tail points back toward impact
    float elong = mix(1.05, 1.05 + stretch_amt * (0.62 + h2.x * 1.05), smoothstep(0.16, 0.85, away_d));
    float taper = mix(1.62, 0.82, smoothstep(-0.24, 0.18, along));
    vec2 tear = vec2(along / elong, across * taper);
    float d = length(tear);

    float rad = mix(0.08, 0.24, h2.y * h2.y);
    float aa = clamp(cent_fw * grid_freq * 0.65, 0.024, 0.15);
    float present = smoothstep(density, density + 0.22, h.x)
                  * smoothstep(min_r, min_r + 0.13, away_d)
                  * (1.0 - smoothstep(max_r - 0.17, max_r, away_d));
    float m = (1.0 - smoothstep(rad - aa, rad + aa, d)) * present;
    float dn = clamp(d / max(rad, 0.02), 0.0, 1.0);
    out_mask = m;
    out_thickness = sqrt(max(0.0, 1.0 - dn * dn)) * m;
    vec2 sl_g = (away_dir_g * (along / max(rad * elong, 0.02)) + perp_dir_g * (across * taper / max(rad, 0.02))) * m;
    out_slope = rot2(sl_g, -rot_ang);
}

// Core 4-archetype ballistic blood SDF (shared between main eval & true finite-difference meniscus normal!)
void eval_blood_core_sdf(
    vec2 p, vec2 seed, float variant_u, float wall_mask,
    vec2 drip_local, vec2 perp_local, bool high_detail,
    out float out_sdf, out vec2 out_origin, out float out_streak_bias,
    out float out_smear_mask, out float out_smear_comb,
    out float out_broad, out float out_fine
) {
    vec2 warp_n = vec2(fbm2(p * 3.2 + seed), fbm2(p * 3.2 - seed + 14.3)) - 0.5;
    vec2 wc = p + warp_n * 0.26;
    float broad = fbm2(wc * 4.0 + seed * 0.63);
    float med = high_detail ? fbm2(p * 11.2 - seed * 0.87) : broad;
    float fine = high_detail ? noise2(p * 26.0 + seed * 0.41) : med;

    out_broad = broad;
    out_fine = fine;
    out_origin = vec2(0.0);
    out_streak_bias = 0.0;
    out_smear_mask = 0.0;
    out_smear_comb = 0.0;
    out_sdf = 1.0;

    if (wall_mask > 0.25) {
        // Archetype 1: High-velocity wall impact splash with sharp radial arterial spines
        out_origin = -drip_local * 0.22;
        vec2 po = wc - out_origin;
        float rp = length(po);
        vec2 ray_p = po / max(rp, 1e-4);
        float sp0 = ridge2(ray_p * 7.6 + seed);
        float spines = (sp0 * sp0 * sp0 * sp0) * 0.44;
        float sp1 = ridge2(ray_p * 15.5 - seed * 0.7);
        float fine_spines = (sp1 * sp1 * sp1 * sp1) * 0.24;
        float lobe_a = length((wc - out_origin + perp_local * 0.10) * vec2(1.10, 1.36)) - (0.29 + broad * 0.14);
        float lobe_b = length((wc - out_origin - perp_local * 0.14 - drip_local * 0.05) * vec2(1.26, 1.18)) - (0.24 + med * 0.12);
        out_sdf = smin(lobe_a, lobe_b, 0.16) - spines - fine_spines - (fine - 0.5) * 0.035;
        out_streak_bias = 0.95;
    } else if (variant_u < 0.30) {
        // Archetype 2: High-velocity directional arterial cast-off fan with tapered ballistic needles
        out_origin = vec2(0.0, -0.24);
        vec2 po = p - out_origin;
        float rp = length(po);
        vec2 ray_p = po / max(rp, 1e-4);
        float fan_mask = smoothstep(-0.55, 0.55, ray_p.y);
        float ang = atan(ray_p.y, ray_p.x);
        float sp_a = ridge2(vec2(ang * 4.8 + seed.x, rp * 1.4 + seed.y));
        float sp_b = ridge2(vec2(ang * 10.5 - seed.y, rp * 2.2 - seed.x));
        float spear = (sp_a * sp_a * sp_a * sp_a) * 0.52 + (sp_b * sp_b * sp_b * sp_b) * 0.28;
        float back_sp = (sp_a * sp_a * sp_a) * (1.0 - fan_mask) * 0.18;
        float fan_reach = 0.19 + fan_mask * (0.34 + spear) + back_sp + (broad - 0.5) * 0.12;
        vec2 w_ell = (wc - out_origin) * vec2(mix(1.18, 0.88, fan_mask), mix(1.06, 0.80, fan_mask));
        out_sdf = length(w_ell) - fan_reach - (fine - 0.5) * 0.03;
        out_streak_bias = 1.42;
    } else if (variant_u < 0.62) {
        // Archetype 3: Thick gravity-settled organic floor blood pool with capillary creep bays
        out_origin = (hash22(seed) - 0.5) * 0.16;
        vec2 p1 = wc - out_origin;
        vec2 p2 = wc - out_origin - rot2(vec2(0.26, 0.11), seed.x);
        vec2 p3 = wc - out_origin - rot2(vec2(-0.22, 0.19), seed.y);
        vec2 p4 = wc - out_origin - rot2(vec2(0.06, -0.24), seed.x + seed.y);
        float l1 = length(p1 * vec2(0.92, 1.18)) - (0.36 + broad * 0.14);
        float l2 = length(p2 * vec2(1.18, 0.90)) - (0.27 + med * 0.12);
        float l3 = length(p3 * vec2(1.08, 1.16)) - (0.23 + (1.0 - broad) * 0.13);
        float l4 = length(p4 * vec2(1.24, 0.96)) - (0.19 + med * 0.11);
        float merged = smin(smin(l1, l2, 0.18), smin(l3, l4, 0.16), 0.16);
        vec2 ray_p = (p - out_origin) / max(length(p - out_origin), 1e-4);
        float rad_c = length(p - out_origin);
        float capillary = (ridge2(ray_p * 8.2 + seed) - 0.40) * 0.13 * smoothstep(0.14, 0.42, rad_c) + (fine - 0.5) * 0.055;
        out_sdf = merged - capillary;
        out_streak_bias = 0.38;
    } else if (variant_u < 0.82) {
        // Archetype 4a: Directional visceral combat drag smear with combed fibrous streaks
        out_origin = vec2(-0.28, -0.10);
        float curve_y = p.y - 0.20 * p.x * p.x + 0.065 * sin(p.x * 4.4 + seed.x);
        float end_taper = 1.0 - smoothstep(0.20, 0.90, abs(p.x));
        float half_h = (0.17 + 0.23 * broad) * end_taper;
        float comb = fbm2(vec2(p.x * 3.2 + seed.x, curve_y * 26.0 - seed.y));
        float torn = smoothstep(0.20, 0.68, comb) * (1.0 - smoothstep(0.50, 0.94, abs(p.x)));
        out_smear_comb = comb;
        out_smear_mask = (1.0 - smoothstep(half_h - 0.025, half_h + 0.065, abs(curve_y)))
                       * (0.44 + 0.56 * torn) * smoothstep(0.0, 0.14, end_taper);
        vec2 anchor = wc - vec2(-0.30, -0.02);
        out_sdf = length(anchor * vec2(0.88, 1.52)) - (0.27 + med * 0.13);
        out_streak_bias = 1.12;
    } else {
        // Archetype 4b: High-velocity blunt/shotgun twin-lobe burst with explosive needles
        vec2 off = rot2(vec2(0.25, 0.05), seed.y);
        out_origin = -off * 0.52;
        vec2 a = wc + off;
        vec2 b = wc - off * 0.92;
        float la = length(a) - (0.28 + broad * 0.12);
        float lb = length(b * vec2(1.16, 0.92)) - (0.23 + med * 0.13);
        vec2 ray_a = (p + off) / max(length(p + off), 1e-4);
        float spk = ridge2(ray_a * 11.2 + seed);
        float spikes = (spk * spk * spk * spk) * 0.42;
        out_sdf = smin(la, lb, 0.19) - spikes - (fine - 0.5) * 0.048;
        out_streak_bias = 1.10;
    }
}

// Physical liquid surface-tension height profile from SDF margin (for true meniscus normal gradient!)
float blood_meniscus_height(float margin, float smear_m, float broad, float clot_n) {
    float m = max(margin, 0.0);
    // Steep convex meniscus bevel at [0..0.065], gentle glossy dome inside
    float men_t = clamp(m / 0.068, 0.0, 1.0);
    float men_h = sqrt(men_t) * 0.70;
    float pool_h = smoothstep(0.05, 0.34, m) * 0.30 * (0.78 + 0.22 * broad);
    float clot_h = (clot_n - 0.5) * 0.07 * smoothstep(0.04, 0.18, m);
    float core_h = (men_h + pool_h + clot_h) * smoothstep(-0.008, 0.012, margin);
    return max(core_h, smear_m * 0.34);
}

void main() {
    // Hoist all screen-space sampling and derivatives into uniform control flow
    vec2 vp_full = max(ubo.fsr_vp.zw, vec2(1.0));
    vec2 vp_scaled = max(ubo.fsr_vp.xy, vec2(1.0));
    vec2 suv = gl_FragCoord.xy / vp_full;
    float depth = textureLod(u_depth_tex, suv, 0.0).r;

    vec2 ndc = (gl_FragCoord.xy / vp_scaled) * 2.0 - 1.0;
    vec4 clip = vec4(ndc, min(depth, 0.9999), 1.0);
    vec4 wp = ubo.inv_view_proj_rot * clip;
    vec3 rel_pos = wp.xyz / max(abs(wp.w), 1e-5);
    vec3 rel_dx = dFdx(rel_pos);
    vec3 rel_dy = dFdy(rel_pos);

    GpuDecal3D dec = decals[in_decal_idx];
    vec3 lp = (dec.inv_model * vec4(rel_pos, 1.0)).xyz;
    vec2 uv = lp.xz + 0.5;
    vec2 uv_tex = vec2(uv.x, 1.0 - uv.y);
    vec2 uv_dx = dFdx(uv_tex);
    vec2 uv_dy = dFdy(uv_tex);
    vec2 centered = lp.xz * 2.0;
    vec2 cent_dx = dFdx(centered);
    vec2 cent_dy = dFdy(centered);
    float cent_fw = max(max(abs(cent_dx.x) + abs(cent_dy.x), abs(cent_dx.y) + abs(cent_dy.y)), 0.012);

    // Aggressive early-discard BEFORE any procedural noise, parallax, or lighting ALU
    if (depth >= 0.9998) discard;
    if (abs(lp.x) > 0.5 || abs(lp.y) > 0.5 || abs(lp.z) > 0.5) discard;

    float y_fade = 1.0 - smoothstep(0.28, 0.50, abs(lp.y));
    if (y_fade * dec.color.a <= 0.015) discard;

    vec3 projection = safe_norm3(dec.normal_up.xyz, vec3(0.0, 1.0, 0.0));
    vec3 surface_normal = cross(rel_dx, rel_dy);
    float sn_len2 = dot(surface_normal, surface_normal);
    float alignment = (sn_len2 > 1e-12) ? (abs(dot(surface_normal, projection)) * inversesqrt(sn_len2)) : 0.0;
    float corner_fade = smoothstep(0.26, 0.68, alignment);
    if (corner_fade <= 0.01) discard;

    int kind = int(dec.params.x + 0.5);
    vec3 col = dec.color.rgb;
    float max_c = max(dec.color.r, max(dec.color.g, dec.color.b));
    bool is_blood_tint = (col.r > 2.0 * max(col.g, col.b)) && (max_c > 0.03);
    float alpha = dec.color.a * ((kind == 2 && is_blood_tint) ? 1.0 : dec.params.y) * y_fade;
    if (alpha <= 0.015) discard;

    float r2 = dot(centered, centered);
    if ((kind == 0 || kind == 1) && r2 > 1.04) discard;
    float r = sqrt(r2);

    float age = max(dec.params.z, 0.0);
    int blend_mode = int(floor(dec.normal_up.w + 0.001));

    // Align tangent basis cleanly with decal local X and Z axes so heightfield gradients map 1:1 to world space!
    vec3 tan_u = safe_norm3(dec.model[0].xyz, vec3(1.0, 0.0, 0.0));
    vec3 tan_v = safe_norm3(dec.model[2].xyz, vec3(0.0, 0.0, 1.0));
    // Re-orthogonalize against projection axis
    tan_u = safe_norm3(tan_u - projection * dot(tan_u, projection), vec3(1.0, 0.0, 0.0));
    tan_v = safe_norm3(tan_v - projection * dot(tan_v, projection), cross(projection, tan_u));
    vec3 view_dir = safe_norm3(-rel_pos, vec3(0.0, 0.0, 1.0));

    float dec_scale = max(length(dec.model[0].xyz), length(dec.model[2].xyz));
    bool is_debris_tint = (dec.color.g > dec.color.r * 1.15 && max_c > 0.20) || (dec.color.r > dec.color.b * 2.0 && max_c > 0.075);
    bool is_dark_char = (max_c < 0.14) && (dec.color.r <= dec.color.b * 1.8);

    if (kind == 0) {
        float a_mul = 0.0;
        eval_bullet_crater(centered, r, cent_fw, float(in_decal_idx) * 1.73, age, dec.color.rgb, view_dir, projection, tan_u, tan_v, col, a_mul);
        alpha *= a_mul * corner_fade;
    } else if (kind == 1 && !is_debris_tint) {
        float a_mul = 0.0;
        eval_scorch_crater(centered, r, cent_fw, float(in_decal_idx) * 3.13, age, dec.color.rgb, col, a_mul);
        alpha *= a_mul * corner_fade;
    } else if (kind == 1) {
        float seed_d = float(in_decal_idx) * 2.91;
        vec2 ray_d = centered / max(r, 1e-4);
        float n_d = noise2(centered * 7.2 + seed_d) * 0.55 + noise2(centered * 18.0 - seed_d) * 0.45;
        float rays_d = noise2(ray_d * 6.5 + seed_d);
        float base_p = 1.0 - smoothstep(0.20, 0.86, r + (n_d - 0.5) * 0.36 + (rays_d - 0.5) * 0.20);
        vec2 sgrid = centered * 16.0;
        vec2 scell = floor(sgrid) + seed_d;
        float ss = hash21(scell);
        float sd = length((fract(sgrid) - (hash22(scell + 3.1) * 0.5 + 0.25)) * vec2(1.4, 0.72));
        float shard_aa = clamp(cent_fw * 4.5, 0.03, 0.14);
        float shards = (1.0 - smoothstep(0.18 - shard_aa, 0.18 + shard_aa, sd)) * smoothstep(0.50, 0.86, ss) * (1.0 - smoothstep(0.58, 0.98, r));
        float is_glass = smoothstep(0.18, 0.38, dec.color.g - dec.color.r);
        vec3 debris_c = dec.color.rgb * mix(0.62, 1.15, n_d);
        debris_c += vec3(0.45, 0.55, 0.50) * shards * is_glass * 0.55;
        col = debris_c;
        alpha *= clamp(max(base_p * 0.62, shards * 0.92), 0.0, 0.94) * corner_fade;
    } else if (kind == 2 && is_blood_tint) {
        // AAA Persistent Beer-Lambert Liquid Blood with true finite-difference meniscus normals & real scene lights
        bool high_detail = (cent_fw < 0.095);
        vec2 seed;
        float variant_u;
        build_blood_seed(dec, seed, variant_u);

        float wall_mask = 1.0 - smoothstep(0.36, 0.72, abs(projection.y));
        vec2 drip_local = vec2(0.0, 1.0);
        if (wall_mask > 0.02) {
            vec3 d_down = (dec.inv_model * vec4(0.0, -1.0, 0.0, 0.0)).xyz;
            drip_local = safe_norm2(d_down.xz, vec2(0.0, 1.0));
        }
        vec2 perp_local = vec2(-drip_local.y, drip_local.x);
        float along_down = dot(centered, drip_local);
        float across = dot(centered, perp_local);
        float edge_aa = clamp(cent_fw * 1.05, 0.010, 0.065);

        float sdf_core, streak_bias, smear_mask, smear_comb, broad, fine;
        vec2 origin;
        eval_blood_core_sdf(
            centered, seed, variant_u, wall_mask, drip_local, perp_local, high_detail,
            sdf_core, origin, streak_bias, smear_mask, smear_comb, broad, fine
        );

        float margin = -sdf_core;
        float box_guard = 1.0 - smoothstep(0.84, 0.99, max(abs(centered.x), abs(centered.y)));
        float core_raw = smoothstep(-edge_aa, edge_aa, margin);
        float core = max(core_raw, smear_mask) * box_guard;

        float drip_mask = 0.0;
        float drip_trail = 0.0;
        float drip_bulb = 0.0;
        vec2 drip_slope_pd = vec2(0.0);
        if (wall_mask > 0.02) {
            float dm0, dt0, db0; vec2 sl0;
            float dm1, dt1, db1; vec2 sl1;
            eval_drip_curtain(along_down, across, cent_fw, 4.8, seed.x, seed.y, 0.38, 0.155, edge_aa, dm0, dt0, db0, sl0);
            eval_drip_curtain(along_down, across + 0.09, cent_fw, 8.6, seed.y * 0.7 + 13.0, seed.x * 1.1, 0.26, 0.122, edge_aa, dm1, dt1, db1, sl1);
            drip_mask = max(dm0, dm1 * 0.92) * wall_mask * box_guard;
            drip_trail = max(dt0, dt1 * 0.88) * wall_mask * box_guard;
            drip_bulb = max(db0, db1) * wall_mask * box_guard;
            drip_slope_pd = (sl0 + sl1 * 0.82) * wall_mask * box_guard;
        }

        float d1_m = 0.0, d1_t = 0.0; vec2 d1_sl = vec2(0.0);
        float d2_m = 0.0, d2_t = 0.0; vec2 d2_sl = vec2(0.0);
        eval_castoff_droplets(centered, origin, cent_fw, seed, 0.18, 0.95, 6.6, 0.40, 0.31 + seed.x * 0.1, streak_bias, d1_m, d1_sl, d1_t);
        if (high_detail) {
            eval_castoff_droplets(centered, origin, cent_fw, seed * 1.7 + 31.0, 0.30, 0.98, 13.8, 0.54, -0.84 + seed.y * 0.1, streak_bias * 0.72, d2_m, d2_sl, d2_t);
        }
        float droplets = max(d1_m, d2_m * 0.88) * box_guard;

        float mist = 0.0;
        if (high_detail) {
            vec2 mgrid = rot2(centered, 0.57) * 26.0;
            vec2 mcell = floor(mgrid) - seed * 0.37;
            float mscat = hash21(mcell + 5.7);
            float mds = length(fract(mgrid) - (hash22(mcell + 2.1) * 0.52 + 0.24));
            float mist_aa = clamp(cent_fw * 6.5, 0.04, 0.18);
            mist = (1.0 - smoothstep(0.13 - mist_aa, 0.13 + mist_aa, mds))
                 * smoothstep(0.66, 0.92, mscat)
                 * smoothstep(0.32, 0.58, r)
                 * box_guard;
        }

        float mask = max(max(core, drip_mask * 0.95), max(droplets * 0.96, mist * 0.65));
        // Early-discard empty pixels BEFORE finite-difference meniscus normals & tiled scene lighting!
        if (mask <= 0.012) discard;

        float clot_n = fbm2(centered * 4.8 + seed * 1.7);
        float clot = smoothstep(0.62, 0.88, clot_n) * smoothstep(0.02, 0.18, margin);
        float h0 = blood_meniscus_height(margin, smear_mask, broad, clot_n);

        // True finite-difference meniscus normal gradient along local (X, Z) — razor-sharp raised rims on every lobe!
        vec2 core_slope = vec2(0.0);
        if (high_detail && core > 0.02) {
            float eps = clamp(cent_fw * 0.55, 0.006, 0.024);
            float sdf_x, sb_x, sm_x, sc_x, br_x, fn_x; vec2 o_x;
            float sdf_y, sb_y, sm_y, sc_y, br_y, fn_y; vec2 o_y;
            eval_blood_core_sdf(centered + vec2(eps, 0.0), seed, variant_u, wall_mask, drip_local, perp_local, false, sdf_x, o_x, sb_x, sm_x, sc_x, br_x, fn_x);
            eval_blood_core_sdf(centered + vec2(0.0, eps), seed, variant_u, wall_mask, drip_local, perp_local, false, sdf_y, o_y, sb_y, sm_y, sc_y, br_y, fn_y);
            float hx = blood_meniscus_height(-sdf_x, sm_x, br_x, clot_n);
            float hy = blood_meniscus_height(-sdf_y, sm_y, br_y, clot_n);
            core_slope = vec2(h0 - hx, h0 - hy) * (0.048 / eps);
        } else if (core > 0.02) {
            vec2 radial_fb = safe_norm2(centered - origin, vec2(1.0, 0.0));
            core_slope = radial_fb * (core * (1.0 - smoothstep(0.01, 0.075, max(margin, 0.0))) * 0.55);
        }

        // Combine true shoreline meniscus gradient + convex satellite droplet domes + hanging wall drip beads + micro-ripple
        vec2 ripple_uv = high_detail
            ? vec2((fine - 0.5) * 0.026, (noise2(centered * 18.0 + seed + 9.4) - 0.5) * 0.026)
            : vec2(0.0);
        vec2 drip_local_sl = perp_local * drip_slope_pd.x + drip_local * drip_slope_pd.y;
        vec2 total_slope = core_slope
                         + (d1_sl * 0.74 + d2_sl * 0.56) * (1.0 - core * 0.85)
                         + drip_local_sl * (1.0 - core * 0.65)
                         + ripple_uv * max(h0, drip_mask * 0.45);
        float sl_len = length(total_slope);
        if (sl_len > 0.82) total_slope *= (0.82 / sl_len);
        vec3 liquid_n = safe_norm3(projection + tan_u * total_slope.x + tan_v * total_slope.y, projection);

        // Compute unified physical liquid thickness across core pool, smears, wall drips, satellites & mist
        float drop_thick = max(d1_t, d2_t * 0.88) * 0.72;
        float drip_thick = max(drip_trail * 0.36, drip_bulb * 0.92);
        float thick = clamp(max(h0, max(drip_thick, max(drop_thick, mist * 0.22))), 0.0, 1.0);
        float meniscus_rim = clamp(
            core * (1.0 - smoothstep(0.006, 0.068, max(margin, 0.0)))
            + drip_bulb * 0.85 + max(d1_t, d2_t) * 0.65,
            0.0, 1.0
        );
        float dry_edge = core * (1.0 - smoothstep(0.0, 0.055, max(margin, 0.0))) * (0.60 + 0.40 * fine);
        float src_scale = clamp(dec.color.r / 0.21, 0.72, 1.28);
        float smear_mod = (smear_mask > 0.02 && margin < 0.02) ? mix(0.68, 1.12, smear_comb) : 1.0;

        col = shade_blood_pbr(
            rel_pos, liquid_n, view_dir, thick, meniscus_rim,
            clot, dry_edge, age, src_scale, smear_mod, high_detail
        );

        // Physically feathered Beer-Lambert alpha (soft translucent capillary film -> opaque thick oxblood pool)
        float normal_fade = smoothstep(0.30, 0.64, alignment);
        float beer_opacity = clamp(0.42 + 0.57 * (1.0 - exp(-thick * 4.6)), 0.0, 0.99);
        if (smear_mask > 0.02 && margin < 0.01) {
            beer_opacity = clamp(smear_mask * 0.88, 0.32, 0.95);
        }
        if (mist > 0.04 && max(core, max(drip_mask, droplets)) < 0.08) {
            beer_opacity = 0.58;
        }
        alpha *= mask * normal_fade * beer_opacity;
    } else if (kind == 2 && is_dark_char && dec_scale > 0.02 && dec_scale < 0.45) {
        if (r2 > 1.04) discard;
        float a_mul = 0.0;
        eval_bullet_crater(centered, r, cent_fw, float(in_decal_idx) * 1.73, age, dec.color.rgb, view_dir, projection, tan_u, tan_v, col, a_mul);
        alpha *= a_mul * corner_fade;
    } else if (kind == 2 && is_dark_char && dec_scale >= 0.85) {
        if (r2 > 1.04) discard;
        float a_mul = 0.0;
        eval_scorch_crater(centered, r, cent_fw, float(in_decal_idx) * 3.13, age, dec.color.rgb, col, a_mul);
        alpha *= a_mul * corner_fade;
    } else if (kind == 2) {
        vec2 ray = centered / max(r, 1e-4);
        float seed = float(in_decal_idx) * 2.37;
        float n = noise2(centered * 4.8 + seed) * 0.65 + noise2(centered * 11.5 - seed) * 0.35;
        float rays = noise2(ray * 5.2 + seed + vec2(r * 2.4, -r * 1.7));
        float drops = noise2(centered * 12.5 - seed * 0.7);
        float core = 1.0 - smoothstep(0.26, 0.74, r + (n - 0.5) * 0.36 + (rays - 0.5) * 0.24);
        float sat = smoothstep(0.75, 0.88, drops) * (1.0 - smoothstep(0.44, 0.96, r));
        float mask = clamp(max(core, sat * 0.90), 0.0, 1.0);
        float edge_darken = mix(0.54, 1.06, smoothstep(0.05, 0.65, core));
        col = dec.color.rgb * edge_darken;
        alpha *= clamp(mask * 0.94, 0.0, 0.95) * corner_fade;
    } else if (kind == 3 && is_dark_char && dec_scale >= 0.85 && abs(projection.y) > 0.65) {
        if (r2 > 1.04) discard;
        float a_mul = 0.0;
        eval_scorch_crater(centered, r, cent_fw, float(in_decal_idx) * 3.13, age, dec.color.rgb, col, a_mul);
        alpha *= a_mul * corner_fade;
    } else if (kind == 3) {
        float seed3 = float(in_decal_idx) * 4.19;
        float edge_x = 1.0 - smoothstep(0.30, 0.49, abs(lp.x));
        float edge_z = 1.0 - smoothstep(0.34, 0.50, abs(lp.z));
        float dual_track = 0.68 + 0.32 * smoothstep(0.08, 0.26, abs(lp.x));
        float streak = noise2(vec2(uv.x * 36.0 + seed3, uv.y * 4.2 - seed3)) * 0.65 +
                       noise2(vec2(uv.x * 74.0 - seed3, uv.y * 9.5)) * 0.35;
        float smudge = noise2(uv * vec2(8.0, 5.5) + seed3);
        col = vec3(0.020, 0.020, 0.024) * dec.color.rgb * mix(0.72, 1.15, smudge);
        alpha *= edge_x * edge_z * dual_track * (0.42 + 0.58 * streak) * 0.80 * corner_fade;
    } else if (kind == 5) {
        vec4 dtex_lod = textureGrad(u_decal_tex, uv_tex, uv_dx, uv_dy);
        vec3 dtex_lin = srgb_to_linear(dtex_lod.rgb);
        float softness = max(dec.params.w, 0.02);
        float edge_lo = clamp(0.50 - softness * 0.35, 0.25, 0.49);
        float box_fade = (1.0 - smoothstep(edge_lo, 0.50, abs(lp.x))) * (1.0 - smoothstep(edge_lo, 0.50, abs(lp.z)));
        float a_tex = dtex_lod.a * box_fade * corner_fade;
        if (alpha * a_tex <= 0.015) discard;

        // Upgrade textured blood decals (blood_splatter / blood_pool / blood_drip_cc0) with Beer-Lambert optics,
        // raised 2-tap texture meniscus normals, real tiled scene lights & wet liquid clearcoat!
        bool tex_is_blood = (blend_mode != 3) && (is_blood_tint || (dtex_lin.r > max(dtex_lin.g, dtex_lin.b) * 2.25 && dtex_lin.r < 0.65));
        if (tex_is_blood) {
            bool high_detail = (cent_fw < 0.095);
            // Derive physical thickness from texture alpha & dark Beer-Lambert core depth
            float luma_t = dot(dtex_lin, vec3(0.72, 0.20, 0.08));
            float dark_depth = clamp(1.0 - luma_t / 0.16, 0.0, 1.0);
            float thick = clamp(dtex_lod.a * (0.35 + 0.65 * dark_depth), 0.0, 1.0);

            // 2-tap meniscus height gradient using hoisted uv_dx/uv_dy (uniform-safe!)
            vec2 slope = vec2(0.0);
            if (high_detail) {
                float eps_u = clamp(max(length(uv_dx), length(uv_dy)) * 1.4, 0.0025, 0.016);
                vec4 tx = textureGrad(u_decal_tex, uv_tex + vec2(eps_u, 0.0), uv_dx, uv_dy);
                vec4 ty = textureGrad(u_decal_tex, uv_tex + vec2(0.0, -eps_u), uv_dx, uv_dy);
                float hx = sqrt(clamp(tx.a, 0.0, 1.0));
                float hy = sqrt(clamp(ty.a, 0.0, 1.0));
                float hc = sqrt(clamp(dtex_lod.a, 0.0, 1.0));
                slope = vec2(hc - hx, hc - hy) * 1.65;
                float sl = length(slope);
                if (sl > 0.78) slope *= (0.78 / sl);
            }
            vec3 liquid_n = safe_norm3(projection + tan_u * slope.x + tan_v * slope.y, projection);
            float meniscus_rim = clamp(smoothstep(0.08, 0.55, dtex_lod.a) * (1.0 - smoothstep(0.72, 0.96, dtex_lod.a)) * 1.35, 0.0, 1.0);
            float dry_edge = smoothstep(0.04, 0.45, dtex_lod.a) * (1.0 - smoothstep(0.45, 0.85, dtex_lod.a));
            float src_scale = clamp(max(dec.color.r, dtex_lin.r) / 0.20, 0.75, 1.25);

            col = shade_blood_pbr(
                rel_pos, liquid_n, view_dir, thick, meniscus_rim,
                dark_depth * 0.45, dry_edge, age, src_scale, 1.0, high_detail
            );
            // Blend texture color nuance subtly into Beer-Lambert shading so authored texture detail shines through
            col = mix(col, col * clamp(dtex_lin * 5.2, vec3(0.45), vec3(1.35)), 0.30);
            alpha *= a_tex;
        } else {
            col = dtex_lin * dec.color.rgb;
            alpha *= a_tex;
            if (blend_mode == 3) {
                col *= 2.5;
            }
        }
    } else {
        float box_fade = (1.0 - smoothstep(0.30, 0.50, abs(lp.x))) * (1.0 - smoothstep(0.30, 0.50, abs(lp.z)));
        float radial_fade = 1.0 - smoothstep(0.62, 1.0, r);
        alpha *= mix(box_fade, box_fade * radial_fade, 0.55) * corner_fade;
        if (blend_mode == 3) {
            col *= 2.5;
        }
    }

    if (!(alpha >= 0.015)) discard;
    out_hdr = vec4(max(col, vec3(0.0)), clamp(alpha, 0.0, 1.0));
}
