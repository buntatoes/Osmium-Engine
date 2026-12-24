#version 450

// SPDX-License-Identifier: Apache-2.0
// High-performance Forward+ tiled volumetric spotlight & point-light scattering:
// - Uses Forward+ 32x32 LightTilesSSBO to test only lights overlapping each tile
// - Exact analytic ray-sphere & ray-cone clipping before counting evaluated lights
// - Closed-form analytic point-light scattering integral + 4-6 IGN spotlight steps
// - Lightweight continuous trigonometric mist modulation (zero 8-hash 3D noise)

struct GpuPointLight3D {
    vec4 pos_rad;
    vec4 col_int;
    vec4 dir_spot;
    vec4 params; // x=inner_cos, y=enabled, z=is_spot, w=spot_shadow_slot_plus_1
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

layout(set = 0, binding = 4, std430) readonly buffer LightsSSBO {
    GpuPointLight3D lights[];
};

layout(set = 0, binding = 5, std430) readonly buffer LightTilesSSBO {
    GpuLightTile3D light_tiles[];
};

layout(set = 0, binding = 6) uniform sampler2DArray u_spot_shadows;
layout(set = 1, binding = 0) uniform sampler2D u_depth_tex;

layout(location = 0) in vec2 in_uv;
layout(location = 0) out vec4 out_hdr;

vec3 safe_norm3(vec3 v, vec3 fallback) {
    float l2 = dot(v, v);
    return (l2 > 1e-10) ? (v * inversesqrt(l2)) : fallback;
}

vec3 clamp_preserve_hue(vec3 c, float max_val) {
    float m = max(c.r, max(c.g, c.b));
    return (m > max_val) ? (c * (max_val / m)) : c;
}

// Lightweight continuous drifting mist modulation (replaces 8-corner 3D value noise)
float eval_mist_density(vec3 world_p, float time_s, float wind_spd, float rain_w) {
    vec3 q = world_p * 0.42 + vec3(time_s * (0.32 + wind_spd * 0.08), -time_s * 0.14, time_s * 0.16);
    float w0 = sin(q.x + cos(q.z * 0.87 + q.y * 0.63));
    float w1 = sin(q.z * 1.31 - q.x * 0.73 + sin(q.y * 1.15 - time_s * 0.21));
    float n = 0.5 + 0.25 * (w0 + w1);
    float height_pool = 0.78 + 0.56 * exp(-max(world_p.y + 1.8, 0.0) * 0.16);
    float contrast = mix(0.58, 1.40, smoothstep(0.18, 0.84, n));
    return mix(1.0, contrast * height_pool, 0.65 + 0.22 * rain_w);
}

float hg_phase(float cos_theta, float g) {
    float g2 = g * g;
    float denom = max(1.0 + g2 - 2.0 * g * cos_theta, 1e-4);
    return (1.0 - g2) / (denom * sqrt(denom));
}

// Single IGN-jittered shadow tap per raymarch step
float spot_shadow_sample_fast(int slot, vec3 rel_pos, float ign, vec2 shadow_texel) {
    vec4 sc = ubo.spot_vp[slot] * vec4(rel_pos, 1.0);
    if (sc.w <= 1e-4) return 0.0;
    vec3 proj = sc.xyz / sc.w;
    vec2 uv = proj.xy * 0.5 + 0.5;
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0 || proj.z > 1.0) {
        return 0.0;
    }
    if (proj.z <= 0.0) return 1.0;

    float ang = ign * 6.2831853;
    vec2 jit = vec2(cos(ang), sin(ang)) * shadow_texel;
    vec2 suv = clamp(uv + jit, vec2(0.001), vec2(0.999));
    float d = textureLod(u_spot_shadows, vec3(suv, float(slot)), 0.0).r;
    return ((proj.z - 0.0022) <= d) ? 1.0 : 0.0;
}

void main() {
    uint total_lights = uint(clamp(ubo.sky_horizon_cnt.w, 0.0, 1024.0));
    if (total_lights == 0u) discard;

    uint tile_cols = uint(max(ubo.tile_params.x, 0.0));
    uint tile_rows = uint(max(ubo.tile_params.y, 0.0));
    bool use_tiles = (tile_cols > 0u && tile_rows > 0u);
    uint tile_idx = 0u;
    uint loop_count = total_lights;
    if (use_tiles) {
        uint tx = min(uint(max(gl_FragCoord.x, 0.0)) >> 5u, tile_cols - 1u);
        uint ty = min(uint(max(gl_FragCoord.y, 0.0)) >> 5u, tile_rows - 1u);
        tile_idx = ty * tile_cols + tx;
        loop_count = min(light_tiles[tile_idx].count, 63u);
        if (loop_count == 0u) discard;
    }

    vec2 vp_full = max(ubo.fsr_vp.zw, vec2(1.0));
    vec2 vp_scaled = max(ubo.fsr_vp.xy, vec2(1.0));
    vec2 suv = gl_FragCoord.xy / vp_full;
    float depth = textureLod(u_depth_tex, suv, 0.0).r;

    vec2 ndc = (gl_FragCoord.xy / vp_scaled) * 2.0 - 1.0;
    vec4 clip_far = vec4(ndc, min(depth, 0.9997), 1.0);
    vec4 wp_far = ubo.inv_view_proj_rot * clip_far;
    vec3 rel_far = wp_far.xyz / max(abs(wp_far.w), 1e-5);
    float max_dist2 = dot(rel_far, rel_far);
    float inv_max_dist = inversesqrt(max(max_dist2, 1e-8));
    float max_dist = max_dist2 * inv_max_dist;
    vec3 rd = rel_far * inv_max_dist;

    float ign = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));
    float rain_w = clamp(ubo.weather_params.x, 0.0, 1.0);
    float wind_spd = max(ubo.weather_params.w, 0.4);
    float time_s = ubo.cam_world_time.w;
    float haze_density = clamp(ubo.fog_col_density.w * (4.8 + rain_w * 2.4) + 0.017 + rain_w * 0.010, 0.017, 0.20);
    float daylight_atten = mix(1.12, 0.36, smoothstep(0.45, 1.80, ubo.sun_dir_int.w));
    vec2 shadow_texel = 1.45 / vec2(max(textureSize(u_spot_shadows, 0).xy, ivec2(1)));
    vec3 vol_sum = vec3(0.0);

    uint evaluated = 0u;
    for (uint iter = 0u; iter < loop_count && evaluated < 12u; ++iter) {
        uint li = use_tiles ? light_tiles[tile_idx].indices[iter] : iter;
        if (li >= total_lights) continue;
        GpuPointLight3D lgt = lights[li];
        if (lgt.params.y < 0.5 || lgt.col_int.w <= 0.001 || dot(lgt.col_int.rgb, vec3(1.0)) <= 1e-4) continue;

        vec3 lpos = lgt.pos_rad.xyz;
        float rad = max(lgt.pos_rad.w, 0.25);
        float lpos2 = dot(lpos, lpos);
        if (lpos2 < 0.42) continue;
        float max_cull = rad + 46.0;
        if (lpos2 > max_cull * max_cull) continue;

        // Exact analytic ray-sphere intersection clamped to [0.18, max_dist]
        float b = dot(lpos, rd);
        float rad2 = rad * rad;
        float c = lpos2 - rad2;
        float disc = b * b - c;
        if (disc <= 0.0) continue;

        float sq = sqrt(disc);
        float t0 = max(b - sq, 0.18);
        float t1 = min(b + sq, max_dist);
        if (t1 <= t0) continue;

        float light_cam_dist = sqrt(lpos2);
        float mount_fade = smoothstep(0.65, 1.85, light_cam_dist);
        if (mount_fade <= 0.01) continue;

        evaluated += 1u;

        float intensity_term = log2(1.0 + max(lgt.col_int.w, 0.0)) * 0.44;
        float t_closest = clamp(b, t0, t1);
        vec3 cp = rd * t_closest;
        vec3 diff_cp = cp - lpos;
        float dp2 = dot(diff_cp, diff_cp);
        float d_perp = sqrt(dp2);
        float vis_core = smoothstep(-0.05, 0.11, max_dist - b);
        float eye_near_fade = smoothstep(0.85, 2.80, t_closest);
        float dist_ext = exp(-t_closest * haze_density * 0.40);

        if (lgt.params.z >= 0.5) {
            vec3 sdir = safe_norm3(lgt.dir_spot.xyz, vec3(0.0, -1.0, 0.0));
            float outer_cos = lgt.dir_spot.w;
            float inner_cos = lgt.params.x;
            float penumbra_hi = max(inner_cos, outer_cos + 0.095);
            bool has_shadow = (lgt.params.w > 0.5);
            int sslot = has_shadow ? clamp(int(lgt.params.w + 0.5) - 1, 0, 3) : 0;

            float tc0 = t0;
            float tc1 = t1;
            vec3 ro = -lpos;
            float dv = dot(rd, sdir);
            float xv = dot(ro, sdir);
            bool cone_valid = true;
            if (abs(dv) < 1e-6) {
                if (xv < 0.0) cone_valid = false;
            } else {
                float t_plane = -xv / dv;
                if (dv > 0.0) tc0 = max(tc0, t_plane);
                else tc1 = min(tc1, t_plane);
            }
            if (cone_valid && tc1 > tc0) {
                float k = outer_cos * outer_cos;
                float a_c = dv * dv - k;
                float b_c = dv * xv - k * dot(rd, ro);
                float c_c = xv * xv - k * dot(ro, ro);
                float disc_c = b_c * b_c - a_c * c_c;
                if (abs(a_c) < 1e-6) {
                    if (abs(b_c) < 1e-6) {
                        if (c_c < 0.0) cone_valid = false;
                    } else {
                        float th = -c_c / (2.0 * b_c);
                        if (b_c > 0.0) tc0 = max(tc0, th);
                        else tc1 = min(tc1, th);
                    }
                } else if (a_c > 0.0) {
                    if (disc_c > 0.0) {
                        float sqc = sqrt(disc_c);
                        float r0 = (-b_c - sqc) / a_c;
                        float r1 = (-b_c + sqc) / a_c;
                        float f0 = a_c * tc0 * tc0 + 2.0 * b_c * tc0 + c_c;
                        float f1 = a_c * tc1 * tc1 + 2.0 * b_c * tc1 + c_c;
                        if (f0 < 0.0 && f1 < 0.0) {
                            cone_valid = false;
                        } else if (f0 < 0.0) {
                            tc0 = max(tc0, r1);
                        } else if (f1 < 0.0) {
                            tc1 = min(tc1, r0);
                        } else if (tc0 < r0 && tc1 > r1) {
                            if (xv + dv * ((tc0 + r0) * 0.5) >= 0.0) tc1 = r0;
                            else tc0 = r1;
                        }
                    }
                } else {
                    if (disc_c <= 0.0) {
                        cone_valid = false;
                    } else {
                        float sqc = sqrt(disc_c);
                        float r_lo = (-b_c + sqc) / a_c;
                        float r_hi = (-b_c - sqc) / a_c;
                        tc0 = max(tc0, r_lo);
                        tc1 = min(tc1, r_hi);
                    }
                }
            } else {
                cone_valid = false;
            }

            float accum = 0.0;
            if (cone_valid && tc1 > tc0) {
                int steps = (has_shadow && light_cam_dist < 22.0) ? 6 : 4;
                float step_len = (tc1 - tc0) / float(steps);
                float inv_rad = 1.0 / rad;
                for (int s = 0; s < steps; ++s) {
                    float step_ign = fract(ign + float(s) * 0.618034);
                    float t = tc0 + (float(s) + ign) * step_len;
                    vec3 p = rd * t;
                    vec3 to_p = p - lpos;
                    float d2 = dot(to_p, to_p);
                    if (d2 >= rad2) continue;
                    float inv_d = inversesqrt(max(d2, 1e-8));
                    float d = d2 * inv_d;
                    vec3 pdir = to_p * inv_d;
                    float cd = dot(pdir, sdir);
                    if (cd <= outer_cos) continue;

                    float ang_t = smoothstep(outer_cos, penumbra_hi, cd);
                    float core_s = smoothstep(mix(outer_cos, inner_cos, 0.28), max(inner_cos, outer_cos + 0.04), cd);
                    float core_lobe = core_s * core_s * sqrt(max(core_s, 1e-4));
                    float skirt_lobe = smoothstep(outer_cos, mix(outer_cos, penumbra_hi, 0.55), cd) * 0.26;
                    float edge_soft = mix(1.0, 0.50 + 0.50 * ang_t, smoothstep(rad * 0.20, rad * 0.94, d));
                    float ies_cone = (core_lobe * 0.92 + skirt_lobe) * ang_t * edge_soft;

                    float norm_d = clamp(1.0 - d * inv_rad, 0.0, 1.0);
                    float dist_falloff = (norm_d * norm_d) / (1.0 + d2 * 0.090) * smoothstep(rad * 0.98, rad * 0.30, d);
                    float near_boost = 1.0 + 0.90 * smoothstep(2.6, 0.28, d) / (0.34 + d2);
                    float ray_fade = smoothstep(0.75, 2.60, t);
                    float fixture_lip = smoothstep(0.05, 0.32, d);
                    float att = dist_falloff * near_boost * ies_cone * ray_fade * fixture_lip;
                    if (att <= 0.002) continue;

                    if (has_shadow) {
                        att *= spot_shadow_sample_fast(sslot, p, step_ign, shadow_texel);
                        if (att <= 0.001) continue;
                    }
                    float mist = eval_mist_density(ubo.cam_world_time.xyz + p, time_s, wind_spd, rain_w);
                    float cos_theta = dot(pdir, -rd);
                    float hg = hg_phase(cos_theta, 0.64);
                    float phase = 0.34 + 0.66 * clamp(hg * 0.42, 0.0, 2.8);
                    float ray_ext = exp(-t * haze_density * 0.45);
                    accum += att * mist * phase * ray_ext * step_len;
                }
            }

            vec3 shaft = lgt.col_int.rgb * (intensity_term * accum * haze_density * mount_fade * daylight_atten * 3.35);
            shaft = clamp_preserve_hue(shaft, 0.24 * daylight_atten + 0.025);

            float spot_view = dot(sdir, -rd);
            float lens_facing = smoothstep(outer_cos - 0.06, penumbra_hi, spot_view);
            float r_spin = clamp(rad * 0.0045, 0.055, 0.11);
            float r_saura = clamp(rad * 0.011, 0.12, 0.20);
            float p_ratio = r_spin * inversesqrt(dp2 + r_spin * r_spin);
            float a_ratio = r_saura * inversesqrt(dp2 + r_saura * r_saura);
            float pin_glare = p_ratio * p_ratio * p_ratio;
            float aura_glare = (a_ratio * a_ratio) * 0.22;
            float near_env = smoothstep(0.68, 0.10, d_perp);
            float spot_core_s = intensity_term * (pin_glare + aura_glare) * near_env * lens_facing * vis_core * mount_fade * eye_near_fade * dist_ext * mix(0.72, 1.0, daylight_atten) * 0.78;
            if (has_shadow && spot_core_s > 0.001) {
                float s_w = spot_shadow_sample_fast(sslot, cp, ign, shadow_texel);
                spot_core_s *= mix(1.0, s_w, smoothstep(0.24, 0.68, d_perp));
            }
            vec3 spot_core = clamp_preserve_hue(lgt.col_int.rgb * spot_core_s, 1.15);

            vol_sum += shaft + spot_core;
        } else {
            // Closed-form analytic point-light in-scattering integral strictly over [t0, t1]
            float u0 = t0 - b;
            float u1 = t1 - b;
            float r_halo = clamp(rad * 0.16, 0.45, 2.25);
            float h_halo = sqrt(dp2 + r_halo * r_halo);
            float inv_h_halo = 1.0 / max(h_halo, 1e-3);
            float seg_int = (atan(u1 * inv_h_halo) - atan(u0 * inv_h_halo)) * inv_h_halo;
            float ee = clamp(1.0 - d_perp / rad, 0.0, 1.0);
            float edge_env = ee * ee;
            float view_cos = b / max(light_cam_dist, 1e-4);
            float mie = 0.46 + 0.54 * clamp(hg_phase(view_cos, 0.54) * 0.34, 0.0, 2.2);

            float pt_mist = eval_mist_density(ubo.cam_world_time.xyz + cp, time_s, wind_spd, rain_w);
            float halo_s = intensity_term * (seg_int * r_halo * 0.26) * edge_env * mie * pt_mist * haze_density * mount_fade * eye_near_fade * dist_ext * daylight_atten * 1.32;
            vec3 halo = clamp_preserve_hue(lgt.col_int.rgb * halo_s, 0.11 * daylight_atten + 0.016);

            float pt_vis = smoothstep(-0.08, 0.12, max_dist - b);
            float r_pin = clamp(rad * 0.0085, 0.045, 0.095);
            float r_aura = clamp(rad * 0.024, 0.13, 0.24);
            float p_ratio = r_pin * inversesqrt(dp2 + r_pin * r_pin);
            float a_ratio = r_aura * inversesqrt(dp2 + r_aura * r_aura);
            float pin_glare = p_ratio * p_ratio * p_ratio;
            float aura_glare = (a_ratio * a_ratio) * 0.24;
            float core_env = 1.0 - smoothstep(rad * 0.16, rad * 0.38, d_perp);
            float core_s = intensity_term * (pin_glare + aura_glare) * core_env * pt_vis * mount_fade * eye_near_fade * dist_ext * mix(0.68, 1.0, daylight_atten) * 0.85;
            vec3 core = clamp_preserve_hue(lgt.col_int.rgb * core_s, 1.15);

            vol_sum += halo + core;
        }
    }

    if (max(vol_sum.r, max(vol_sum.g, vol_sum.b)) < 1e-4) discard;
    out_hdr = vec4(clamp_preserve_hue(vol_sum, 1.85), 1.0);
}
