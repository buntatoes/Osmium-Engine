#version 450

struct GpuDecal3D {
    mat4 model;
    mat4 inv_model;
    vec4 color;
    vec4 params;    // x=kind (0=bullet, 1=scorch, 2=splatter, 3=skid, 4=custom, 5=textured), y=fade, z=age, w=softness
    vec4 normal_up; // xyz=projection axis, w=blend_mode + normal_threshold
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

layout(set = 1, binding = 0) uniform sampler2D u_depth_tex;
layout(set = 1, binding = 1, std430) readonly buffer DecalsSSBO {
    GpuDecal3D decals[];
};
layout(set = 1, binding = 2) uniform sampler2D u_decal_tex;

layout(location = 0) flat in uint in_decal_idx;
layout(location = 0) out vec4 out_hdr;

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

float fbm3(vec2 p) {
    return noise2(p) * 0.54 + noise2(p * 2.17 + vec2(4.2, -7.1)) * 0.30 + noise2(p * 4.53 + vec2(-6.7, 9.4)) * 0.16;
}

vec3 safe_norm3(vec3 v, vec3 fallback) {
    float l2 = dot(v, v);
    return (l2 > 1e-10) ? (v * inversesqrt(l2)) : fallback;
}

void main() {
    vec2 vp_full = max(ubo.fsr_vp.zw, vec2(1.0));
    vec2 vp_scaled = max(ubo.fsr_vp.xy, vec2(1.0));
    vec2 suv = gl_FragCoord.xy / vp_full;
    float depth = texture(u_depth_tex, suv).r;
    if (depth >= 0.9998) discard;

    // Reconstruct exact camera-relative world position from scene depth
    vec2 ndc = (gl_FragCoord.xy / vp_scaled) * 2.0 - 1.0;
    vec4 clip = vec4(ndc, depth, 1.0);
    vec4 wp = ubo.inv_view_proj_rot * clip;
    vec3 rel_pos = wp.xyz / max(abs(wp.w), 1e-5);
    vec3 world_pos = ubo.cam_world_time.xyz + rel_pos;

    GpuDecal3D dec = decals[in_decal_idx];
    vec3 lp = (dec.inv_model * vec4(rel_pos, 1.0)).xyz;
    if (abs(lp.x) > 0.5 || abs(lp.y) > 0.5 || abs(lp.z) > 0.5) discard;

    vec2 uv = lp.xz + 0.5;
    vec2 centered = lp.xz * 2.0; // [-1, 1]
    float r = length(centered);
    float y_fade = 1.0 - smoothstep(0.26, 0.50, abs(lp.y));
    float age = dec.params.z;
    int kind = int(dec.params.x + 0.5);
    int blend_mode = int(floor(dec.normal_up.w + 0.001));
    float norm_thresh = fract(max(dec.normal_up.w, 0.0));

    // Reconstruct surface normal from scale-invariant screen-space depth derivatives
    vec3 proj_n = safe_norm3(dec.normal_up.xyz, vec3(0.0, 1.0, 0.0));
    vec3 surf_n = proj_n;
    vec3 dpx = dFdx(rel_pos);
    vec3 dpy = dFdy(rel_pos);
    float dlen = max(length(dpx), length(dpy));
    vec3 xprod = (dlen > 1e-7) ? cross(dpx / dlen, dpy / dlen) : vec3(0.0);
    float len2 = dot(xprod, xprod);
    if (len2 > 1e-6) {
        surf_n = xprod * inversesqrt(len2);
        if (dot(surf_n, -rel_pos) < 0.0) surf_n = -surf_n;
    }

    // Reject steep projection angles so wall/floor decals don't stretch across perpendicular faces
    float norm_fade = 1.0;
    if (norm_thresh > 0.02 && len2 > 1e-6) {
        float ndot = abs(dot(surf_n, proj_n));
        norm_fade = smoothstep(norm_thresh * 0.55, norm_thresh, ndot);
        if (norm_fade <= 0.01) discard;
    }

    vec3 col = dec.color.rgb;
    float alpha = dec.color.a * dec.params.y * y_fade * norm_fade;

    // Dynamic ToD hemispheric diffuse irradiance matching pbr3d.frag across noon, sunset, and night
    vec3 sun_L = safe_norm3(ubo.sun_dir_int.xyz, vec3(0.0, 1.0, 0.0));
    float ndl = max(dot(surf_n, sun_L), 0.0);
    float sun_warmth = clamp((ubo.sun_col_amb.r - ubo.sun_col_amb.b) * 1.45, 0.0, 1.0);
    float dusk_fac = smoothstep(0.08, 0.58, sun_warmth) * (1.0 - smoothstep(1.10, 1.85, ubo.sun_dir_int.w));
    float hemi_t = clamp(surf_n.y * 0.5 + 0.5, 0.0, 1.0);
    vec3 hemi_sky = mix(ubo.sky_horizon_cnt.rgb * 0.42, mix(ubo.sky_horizon_cnt.rgb, ubo.sky_zenith_exp.rgb, 0.55), hemi_t);
    vec3 night_floor = mix(vec3(0.028, 0.038, 0.066), vec3(0.050, 0.066, 0.110), hemi_t);
    vec3 amb_lit = max((hemi_sky * 0.48 + ubo.amb_col_fog_start.rgb * 0.86) * max(ubo.sun_col_amb.w, 0.22), night_floor);
    vec3 cool_bounce = mix(ubo.sky_horizon_cnt.rgb, ubo.amb_col_fog_start.rgb, 0.68) * vec3(0.86, 0.95, 1.16) * (0.14 * (1.0 - ndl));
    vec3 dusk_wrap = mix(ubo.sun_col_amb.rgb, vec3(1.0, 0.48, 0.22), 0.36) * (dusk_fac * 0.10 * clamp(dot(surf_n, sun_L) * 0.5 + 0.5, 0.0, 1.0));
    vec3 scene_lit = clamp(amb_lit + cool_bounce + dusk_wrap + ubo.sun_col_amb.rgb * ubo.sun_dir_int.w * ndl * 0.48, vec3(0.025), vec3(2.4));

    float rain_w = clamp(ubo.weather_params.x, 0.0, 1.0);
    float up_mask = smoothstep(0.55, 0.92, surf_n.y);
    float decal_wet = rain_w * up_mask;
    vec3 V = safe_norm3(-rel_pos, vec3(0.0, 0.0, 1.0));
    float ndv = max(dot(surf_n, V), 0.001);
    float wet_fresnel = 0.02 + 0.98 * pow(clamp(1.0 - ndv, 0.0, 1.0), 5.0);
    vec3 wet_sky_sheen = mix(ubo.sky_horizon_cnt.rgb, ubo.sky_zenith_exp.rgb, 0.38) * clamp(ubo.skybox_params.y, 0.4, 1.4);

    if (kind == 0) {
        // Bullet impact crater: dark bore + chipped concrete/metal star cracks + powder ring
        float ang = atan(centered.y, centered.x);
        float crack = noise2(vec2(ang * 3.5 + float(in_decal_idx) * 1.7, r * 6.0));
        float hole = 1.0 - smoothstep(0.20, 0.34, r);
        float rim = smoothstep(0.24, 0.42, r) * (1.0 - smoothstep(0.45, 0.78 + crack * 0.18, r));
        float soot = (1.0 - smoothstep(0.35, 0.96, r)) * (0.45 + 0.55 * crack);
        vec3 bore_col = vec3(0.015, 0.015, 0.018);
        vec3 rim_col = (dec.color.rgb * 0.45 + vec3(0.18, 0.17, 0.16)) * scene_lit * mix(1.0, 0.72, decal_wet);
        col = mix(rim_col, bore_col, clamp(hole * 1.15, 0.0, 1.0));
        alpha *= clamp(hole * 0.96 + rim * 0.78 + soot * 0.38, 0.0, 0.96);
    } else if (kind == 1) {
        // Explosion scorch crater: ragged carbon soot + hot glowing embers when fresh (< 4.5s)
        float n = noise2(centered * 4.5 + float(in_decal_idx) * 3.1) * 0.65 +
                  noise2(centered * 11.0) * 0.35;
        float blast = 1.0 - smoothstep(0.18, 0.98, r + (n - 0.5) * 0.36);
        vec3 soot_col = vec3(0.02, 0.02, 0.022) * dec.color.rgb * mix(1.0, 0.76, decal_wet);
        float ember_life = clamp(1.0 - age / 4.5, 0.0, 1.0);
        float ember_mask = (1.0 - smoothstep(0.05, 0.52, r)) * smoothstep(0.48, 0.78, n) * ember_life;
        vec3 ember_hdr = vec3(4.5, 1.25, 0.18) * ember_mask;
        col = soot_col + ember_hdr;
        alpha *= clamp(blast * 0.94, 0.0, 0.95);
    } else if (kind == 2) {
        // Organic paint/blood splatter puddle with radial droplets, glossy meniscus, and wet sheen
        float ang = atan(centered.y, centered.x);
        float seed = float(in_decal_idx) * 2.37;
        float n = noise2(centered * 4.8 + seed);
        float rays = noise2(vec2(ang * 4.5 + seed, r * 3.2));
        float drops = noise2(centered * 11.5 - seed * 0.7);
        float core = 1.0 - smoothstep(0.28, 0.72, r + (n - 0.5) * 0.36 + (rays - 0.5) * 0.24);
        float sat = smoothstep(0.76, 0.88, drops) * (1.0 - smoothstep(0.45, 0.96, r));
        float mask = clamp(max(core, sat * 0.92), 0.0, 1.0);
        float edge_darken = mix(0.66, 1.06, smoothstep(0.05, 0.65, core));
        vec3 splat_rgb = dec.color.rgb * edge_darken;
        float sp_luma = dot(splat_rgb, vec3(0.2126, 0.7152, 0.0722));
        splat_rgb = max(mix(vec3(sp_luma), splat_rgb, 1.18), vec3(0.0));
        vec3 H = safe_norm3(V + sun_L, surf_n);
        float ndh = max(dot(surf_n, H), 0.0);
        float gloss_r = mix(0.18, 0.07, decal_wet);
        float gloss_r2 = gloss_r * gloss_r;
        float a2 = gloss_r2 * gloss_r2;
        float d_den = ndh * ndh * (a2 - 1.0) + 1.0;
        float sun_spec = (a2 / max(3.14159265 * d_den * d_den, 1e-5)) * wet_fresnel * 0.14 * ndl;
        col = splat_rgb * scene_lit * mix(1.0, 0.80, decal_wet)
            + wet_sky_sheen * wet_fresnel * (0.04 + 0.07 * decal_wet)
            + ubo.sun_col_amb.rgb * ubo.sun_dir_int.w * min(sun_spec, 1.2);
        alpha *= clamp(mask * 0.94, 0.0, 0.95);
    } else if (kind == 3) {
        // Tire skidmark / dual rubber tread streaks (darkened & lightly glossy when rain-soaked)
        float edge_x = 1.0 - smoothstep(0.35, 0.50, abs(lp.x));
        float edge_z = 1.0 - smoothstep(0.38, 0.50, abs(lp.z));
        float tread = 0.65 + 0.35 * sin(uv.x * 44.0) * cos(uv.y * 18.0);
        float gr = noise2(uv * vec2(12.0, 4.0));
        col = vec3(0.025, 0.025, 0.028) * dec.color.rgb * scene_lit * mix(1.0, 0.72, decal_wet)
            + wet_sky_sheen * wet_fresnel * decal_wet * 0.035;
        alpha *= edge_x * edge_z * tread * (0.55 + 0.45 * gr) * 0.78;
    } else if (kind == 5) {
        // Projected textured decal (contact grime, dampness masks, mineral runoff stains)
        vec4 dtex = texture(u_decal_tex, vec2(uv.x, 1.0 - uv.y));
        vec3 tex_lin = pow(max(dtex.rgb, vec3(0.0)), vec3(2.2));
        float softness = max(dec.params.w, 0.04);
        float edge_lo = clamp(0.48 - softness * 0.40, 0.22, 0.47);
        float n_edge = noise2(uv * 9.5 + world_pos.xz * 0.35) * 0.62 + noise2(uv * 24.0) * 0.38;
        float box_fade = (1.0 - smoothstep(edge_lo, 0.50, abs(lp.x) + (n_edge - 0.5) * 0.08))
                       * (1.0 - smoothstep(edge_lo, 0.50, abs(lp.z) + (n_edge - 0.5) * 0.08));

        if (blend_mode == 3) {
            col = tex_lin * dec.color.rgb * 2.5;
            alpha *= dtex.a * box_fade;
        } else {
            // Multi-octave organic breakup dissolves decal bounds into masonry & cobbles
            float is_wall = 1.0 - smoothstep(0.35, 0.75, abs(surf_n.y));
            vec2 flow_coord = mix(world_pos.xz * 1.4, vec2((world_pos.x + world_pos.z) * 2.4, world_pos.y * 0.35), is_wall);
            float micro_var = 0.72 + 0.56 * fbm3(flow_coord);
            vec3 base_c = tex_lin * dec.color.rgb * micro_var;
            float porosity = clamp(dtex.a * 1.35, 0.0, 1.0);
            float b_luma = dot(base_c, vec3(0.2126, 0.7152, 0.0722));
            vec3 wet_c = max(mix(vec3(b_luma), base_c, 1.14) * 0.66, vec3(0.0));
            col = mix(base_c, wet_c, decal_wet * porosity * 0.85) * scene_lit;
            alpha *= dtex.a * box_fade * (0.82 + 0.36 * (n_edge - 0.5));

            // Physical dielectric wet sheen & subtle sun/moon specular catchlight on horizontal damp decals
            float is_wet_kind = (blend_mode == 1 || (blend_mode == 2 && surf_n.y > 0.65)) ? 1.0 : decal_wet * 0.65;
            if (is_wet_kind > 0.01 && surf_n.y > 0.55) {
                float wet_core = clamp(dtex.a * 1.45, 0.0, 1.0) * is_wet_kind;
                vec3 H = safe_norm3(V + sun_L, surf_n);
                float ndh = max(dot(surf_n, H), 0.0);
                float r_wet = mix(0.26, 0.09, rain_w);
                float r_wet2 = r_wet * r_wet;
                float a2 = r_wet2 * r_wet2;
                float d_den = ndh * ndh * (a2 - 1.0) + 1.0;
                float spec_wet = (a2 / max(3.14159265 * d_den * d_den, 1e-5)) * wet_fresnel * 0.12 * ndl;
                col += wet_sky_sheen * wet_fresnel * wet_core * (0.02 + 0.065 * rain_w)
                     + ubo.sun_col_amb.rgb * ubo.sun_dir_int.w * min(spec_wet, 1.0) * wet_core;
            }
        }
    } else {
        // Soft circular/box generic decal
        float box_fade = (1.0 - smoothstep(0.36, 0.50, abs(lp.x))) * (1.0 - smoothstep(0.36, 0.50, abs(lp.z)));
        alpha *= box_fade;
        if (blend_mode == 3) {
            col *= 2.5;
        } else {
            col = col * mix(1.0, 0.72, decal_wet) * scene_lit;
        }
    }

    // Fade non-emissive decals gracefully with height-layered canal mist fog matching pbr3d.frag
    if (blend_mode != 3) {
        float dist = length(rel_pos);
        float fog_d = max(dist - ubo.amb_col_fog_start.w, 0.0);
        float h_above = max(world_pos.y + 2.8, 0.0);
        float height_factor = exp(-h_above * 0.075);
        float mist_t = ubo.cam_world_time.w * 0.14;
        float mist_n = noise2(world_pos.xz * 0.055 + vec2(mist_t, -mist_t * 0.45));
        float low_mist = exp(-max(world_pos.y + 2.4, 0.0) * 0.36) * (0.55 + 0.45 * mist_n);
        float fog_amt = 1.0 - exp(-fog_d * ubo.fog_col_density.w * (0.28 + 0.62 * height_factor + 0.25 * low_mist));
        alpha *= (1.0 - clamp(fog_amt, 0.0, 1.0) * 0.92);
    }

    if (alpha < 0.012) discard;
    out_hdr = vec4(clamp(col, vec3(0.0), vec3(65000.0)), clamp(alpha, 0.0, 1.0));
}
