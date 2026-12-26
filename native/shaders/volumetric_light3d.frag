#version 450

struct GpuPointLight3D {
    vec4 pos_rad;
    vec4 col_int;
    vec4 dir_spot;
    vec4 params; // x=inner_cos, y=enabled, z=is_spot, w=spot_shadow_slot_plus_1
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

layout(set = 0, binding = 2) uniform sampler2DArray u_shadow_cascades;

layout(set = 0, binding = 4, std430) readonly buffer LightsSSBO {
    GpuPointLight3D lights[];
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

// Asymptotic hue-preserving roll-off avoids hard brightness plateaus across volumetric beam cores
vec3 soft_shoulder_hue(vec3 c, float knee, float ceil_val) {
    float m = max(c.r, max(c.g, c.b));
    if (m <= knee) return c;
    float span = max(ceil_val - knee, 1e-4);
    float excess = m - knee;
    float mapped = knee + span * (excess / (excess + span));
    return c * (mapped / max(m, 1e-5));
}

float hash31(vec3 p) {
    p = fract(p * vec3(0.1031, 0.1030, 0.0973));
    p += dot(p, p.yxz + 33.33);
    return fract((p.x + p.y) * p.z);
}

float value_noise3(vec3 p) {
    vec3 i = floor(p);
    vec3 f = fract(p);
    vec3 u = f * f * (3.0 - 2.0 * f);
    float n000 = hash31(i + vec3(0.0, 0.0, 0.0));
    float n100 = hash31(i + vec3(1.0, 0.0, 0.0));
    float n010 = hash31(i + vec3(0.0, 1.0, 0.0));
    float n110 = hash31(i + vec3(1.0, 1.0, 0.0));
    float n001 = hash31(i + vec3(0.0, 0.0, 1.0));
    float n101 = hash31(i + vec3(1.0, 0.0, 1.0));
    float n011 = hash31(i + vec3(0.0, 1.0, 1.0));
    float n111 = hash31(i + vec3(1.0, 1.0, 1.0));
    float nx00 = mix(n000, n100, u.x);
    float nx10 = mix(n010, n110, u.x);
    float nx01 = mix(n001, n101, u.x);
    float nx11 = mix(n011, n111, u.x);
    return mix(mix(nx00, nx10, u.y), mix(nx01, nx11, u.y), u.z);
}

// World-anchored drifting dust/mist density modulation (2 octaves near camera, 1 octave far)
float eval_mist_density(vec3 world_p, float time_s, float wind_spd, float rain_w, float cam_dist, float radial_env) {
    vec3 drift_a = vec3(time_s * (0.24 + wind_spd * 0.08), -time_s * 0.11, time_s * 0.10);
    float m0 = value_noise3(world_p * 0.24 + drift_a);
    float n;
    if (cam_dist <= 20.0 && radial_env >= 0.04) {
        vec3 drift_b = vec3(-time_s * 0.16, time_s * 0.08, time_s * (0.20 + wind_spd * 0.06));
        float m1 = value_noise3(world_p * 0.62 + drift_b + vec3(4.3, -2.7, 8.1));
        n = m0 * 0.64 + m1 * 0.36;
    } else {
        n = m0;
    }
    float height_pool = 0.78 + 0.54 * exp(-max(world_p.y + 1.8, 0.0) * 0.16);
    float contrast = mix(0.46, 1.52, smoothstep(0.22, 0.80, n));
    return mix(1.0, contrast * height_pool, 0.72 + 0.20 * rain_w);
}

float hg_phase(float cos_theta, float g) {
    float g2 = g * g;
    float denom = max(1.0 + g2 - 2.0 * g * cos_theta, 1e-4);
    return (1.0 - g2) / (12.5663706 * denom * sqrt(denom));
}

// Dual-lobe aerosol phase combines forward Mie scatter with a gentle isotropic dust tail
float dual_phase(float cos_theta, float g_fwd) {
    return hg_phase(cos_theta, g_fwd) * 0.78 + hg_phase(cos_theta, -0.18) * 0.22;
}

float spot_shadow_sample(int slot, vec3 rel_pos, mat2 rot, float cam_dist, vec2 spot_texel) {
    vec4 sc = ubo.spot_vp[slot] * vec4(rel_pos, 1.0);
    if (sc.w <= 1e-4) return 0.0;
    vec3 proj = sc.xyz / sc.w;
    vec2 uv = proj.xy * 0.5 + 0.5;
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0 || proj.z > 1.0) {
        return 0.0;
    }
    if (proj.z <= 0.0) return 1.0;

    float depth_cmp = proj.z - 0.0022;
    if (cam_dist > 16.0) {
        float d0 = textureLod(u_spot_shadows, vec3(clamp(uv, vec2(0.001), vec2(0.999)), float(slot)), 0.0).r;
        return (depth_cmp <= d0) ? 1.0 : 0.0;
    }
    vec2 o0 = (rot * vec2(-0.62, -0.34)) * spot_texel;
    float d0 = textureLod(u_spot_shadows, vec3(clamp(uv + o0, vec2(0.001), vec2(0.999)), float(slot)), 0.0).r;
    float d1 = textureLod(u_spot_shadows, vec3(clamp(uv - o0, vec2(0.001), vec2(0.999)), float(slot)), 0.0).r;
    return ((depth_cmp <= d0) ? 0.5 : 0.0) + ((depth_cmp <= d1) ? 0.5 : 0.0);
}

float sample_csm_vol(vec3 rel_pos, float dist) {
    if (dist > ubo.cascade_splits.z) return 1.0;
    int c = (dist < ubo.cascade_splits.x) ? 0 : ((dist < ubo.cascade_splits.y) ? 1 : 2);
    vec4 sc = ubo.cascade_vp[c] * vec4(rel_pos, 1.0);
    if (sc.w <= 1e-4) return 1.0;
    vec3 proj = sc.xyz / sc.w;
    vec2 uv = proj.xy * 0.5 + 0.5;
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0 || proj.z < 0.0 || proj.z > 1.0) return 1.0;
    float d = textureLod(u_shadow_cascades, vec3(uv, float(c)), 0.0).r;
    return ((proj.z - 0.0014) <= d) ? 1.0 : 0.0;
}

void main() {
    uint total_lights = uint(clamp(ubo.sky_horizon_cnt.w, 0.0, 1024.0));
    bool do_sun_vol = (ubo.flags.x > 0.5 && ubo.sun_dir_int.w > 0.08);
    if (total_lights == 0u && !do_sun_vol) discard;

    vec2 vp_full = max(ubo.fsr_vp.zw, vec2(1.0));
    vec2 vp_scaled = max(ubo.fsr_vp.xy, vec2(1.0));
    vec2 suv = gl_FragCoord.xy / vp_full;
    float depth = textureLod(u_depth_tex, suv, 0.0).r;

    vec2 ndc = (gl_FragCoord.xy / vp_scaled) * 2.0 - 1.0;
    vec4 clip_far = vec4(ndc, min(depth, 0.9997), 1.0);
    vec4 wp_far = ubo.inv_view_proj_rot * clip_far;
    vec3 rel_far = wp_far.xyz / max(abs(wp_far.w), 1e-5);
    float max_dist = length(rel_far);
    vec3 rd = rel_far / max(max_dist, 1e-4);

    float ign = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));
    float ign_ang = ign * 6.2831853;
    float ign_ca = cos(ign_ang);
    float ign_sa = sin(ign_ang);
    mat2 ign_rot = mat2(ign_ca, -ign_sa, ign_sa, ign_ca);
    vec2 spot_texel = 1.65 / vec2(max(textureSize(u_spot_shadows, 0).xy, ivec2(1)));
    float rain_w = clamp(ubo.weather_params.x, 0.0, 1.0);
    float wind_spd = max(ubo.weather_params.w, 0.4);
    float time_s = ubo.cam_world_time.w;
    float haze_density = clamp(ubo.fog_col_density.w * (5.6 + rain_w * 2.6) + 0.022 + rain_w * 0.012, 0.022, 0.24);
    float daylight_atten = mix(1.22, 0.36, smoothstep(0.45, 1.80, ubo.sun_dir_int.w));
    vec3 vol_sum = vec3(0.0);

    uint evaluated = 0u;
    for (uint li = 0u; li < total_lights && evaluated < 16u; ++li) {
        GpuPointLight3D lgt = lights[li];
        // Skip disabled or zero-intensity daytime lights cleanly with zero glow/halo
        if (lgt.params.y < 0.5 || lgt.col_int.w <= 0.005 || dot(lgt.col_int.rgb, vec3(1.0)) <= 1e-4) continue;

        vec3 lpos = lgt.pos_rad.xyz;
        float rad = max(lgt.pos_rad.w, 0.25);
        float light_cam_dist2 = dot(lpos, lpos);
        float max_l_d = rad + 52.0;
        if (light_cam_dist2 > max_l_d * max_l_d) continue;
        // Fast-reject spheres entirely behind the camera or beyond scene depth before sqrt/disc
        float b = dot(lpos, rd);
        if (b + rad <= 0.18 || b - rad >= max_dist) continue;
        float light_cam_dist = sqrt(light_cam_dist2);
        // Suppress camera-mounted lights so they illuminate surfaces cleanly without blinding the lens.
        float mount_fade = smoothstep(0.65, 1.85, light_cam_dist);
        if (mount_fade <= 0.01) continue;
        // Skip negligible sub-pixel distant low-intensity lights before ray-sphere intersection
        float proj_rad = rad / max(light_cam_dist, 1.0);
        if (light_cam_dist > rad * 1.25 && proj_rad < 0.005 && lgt.col_int.w < 2.0) continue;
        float c = light_cam_dist2 - rad * rad;
        float disc = b * b - c;
        if (disc <= 0.0) continue;
        evaluated += 1u;

        float sq = sqrt(disc);
        float t0 = max(b - sq, 0.18);
        float t1 = min(b + sq, max_dist);
        if (t1 <= t0) continue;

        float intensity_term = log2(1.0 + max(lgt.col_int.w, 0.0)) * 0.44;
        if (intensity_term * haze_density * daylight_atten * mount_fade <= 0.0018) continue;
        float t_closest = clamp(b, t0, t1);
        vec3 cp = rd * t_closest;
        vec3 to_cp = cp - lpos;
        float d_perp = length(to_cp);
        float vis_core = smoothstep(-0.05, 0.11, max_dist - b);
        float eye_near_fade = smoothstep(0.35, 1.65, t_closest);
        float dist_ext = exp(-t_closest * haze_density * 0.40);

        if (lgt.params.z >= 0.5) {
            vec3 sdir = safe_norm3(lgt.dir_spot.xyz, vec3(0.0, -1.0, 0.0));
            float outer_cos = lgt.dir_spot.w;
            float inner_cos = lgt.params.x;
            float penumbra_hi = min(max(inner_cos, outer_cos + 0.135), 0.999);
            bool has_shadow = (lgt.params.w > 0.5);
            int sslot = has_shadow ? clamp(int(lgt.params.w + 0.5) - 1, 0, 3) : 0;

            // Analytical forward-cone clipping so all 24 raymarch steps sample inside the beam
            float tc0 = t0;
            float tc1 = t1;
            vec3 ro = -lpos;
            float dv = dot(rd, sdir);
            float xv = dot(ro, sdir);
            bool cone_valid = (intensity_term * haze_density * daylight_atten * mount_fade > 0.002);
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
                // Local orthonormal frame around beam axis for subtle fluted refractor-glass IES modulation
                vec3 ref_axis = (abs(sdir.y) < 0.92) ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
                vec3 beam_u = safe_norm3(cross(ref_axis, sdir), vec3(1.0, 0.0, 0.0));
                vec3 beam_v = cross(sdir, beam_u);

                int steps = (light_cam_dist < 18.0) ? 12 : ((light_cam_dist < 40.0) ? 9 : 6);
                float step_len = (tc1 - tc0) / float(steps);
                float cone_span = max(1.0 - outer_cos, 0.04);
                float inner_span = clamp((1.0 - inner_cos) / cone_span, 0.18, 0.90);
                float sat_accum = 0.99 / max(intensity_term * haze_density * mount_fade * daylight_atten * 3.15, 0.001);
                for (int s = 0; s < steps; ++s) {
                    if (accum >= sat_accum) break;
                    // Stratified low-amplitude ray offset avoids temporal shimmer under temporal upscaling
                    float t = tc0 + (float(s) + 0.5 + (ign - 0.5) * 0.55) * step_len;
                    vec3 p = rd * t;
                    vec3 to_p = p - lpos;
                    float d = length(to_p);
                    if (d >= rad) continue;
                    vec3 pdir = to_p / max(d, 1e-4);
                    float cd = dot(pdir, sdir);
                    if (cd <= outer_cos) continue;

                    // Gaussian radial beam profile inside a C2 quintic outer envelope (eliminates clipped cone edges)
                    float u_ang = clamp((cd - outer_cos) / cone_span, 0.0, 1.0);
                    float u_win = clamp(u_ang / 0.52, 0.0, 1.0);
                    float outer_env = u_win * u_win * u_win * (u_win * (u_win * 6.0 - 15.0) + 10.0);
                    float dist_n = clamp(d / rad, 0.0, 1.0);
                    float beam_sigma = mix(0.24, 0.44, inner_span) * mix(0.86, 1.28, dist_n);
                    float r_ang = (1.0 - u_ang) / max(beam_sigma, 0.12);
                    float gauss_core = exp(-r_ang * r_ang * 1.65);
                    float soft_skirt = exp(-r_ang * r_ang * 0.46) * 0.26;
                    float edge_soft = mix(1.0, outer_env, smoothstep(0.06, 0.68, dist_n));

                    float az_u = dot(pdir, beam_u);
                    float az_v = dot(pdir, beam_v);
                    float az_len = max(length(vec2(az_u, az_v)), 1e-4);
                    float flute = 0.93 + 0.07 * sin(atan(az_v, az_u) * 6.0) * smoothstep(0.02, 0.25, az_len);
                    float beam_prof = (gauss_core + soft_skirt) * outer_env * edge_soft * flute;

                    float norm_d = 1.0 - dist_n;
                    float dist_falloff = (norm_d * norm_d) / (1.0 + d * d * 0.13) * smoothstep(rad * 0.96, rad * 0.22, d);
                    float near_boost = 1.0 + 0.48 * smoothstep(2.2, 0.30, d) / (0.55 + d * d);
                    float ray_fade = smoothstep(0.32, 1.95, t);
                    float fixture_lip = smoothstep(0.10, 0.52, d);
                    // Soft fade against intersected floor/wall depth avoids sharp pasted cone seams
                    float contact_fade = smoothstep(0.0, 0.55, max_dist - t);
                    float att = dist_falloff * near_boost * beam_prof * ray_fade * fixture_lip * contact_fade;
                    if (att <= 0.002) continue;

                    if (has_shadow) {
                        att *= spot_shadow_sample(sslot, p, ign_rot, t, spot_texel);
                        if (att <= 0.002) continue;
                    }
                    float mist = eval_mist_density(ubo.cam_world_time.xyz + p, time_s, wind_spd, rain_w, t, beam_prof);
                    float cos_theta = dot(pdir, -rd);
                    float phase = 0.30 + 0.70 * clamp(dual_phase(cos_theta, 0.68) * 5.2, 0.0, 2.8);
                    float ray_ext = exp(-t * haze_density * 0.48 - d * haze_density * 0.36);
                    accum += att * mist * phase * ray_ext * step_len;
                }
            }

            vec3 shaft = lgt.col_int.rgb * (intensity_term * accum * haze_density * mount_fade * daylight_atten * 3.15);
            shaft = soft_shoulder_hue(shaft, 0.11 * daylight_atten + 0.012, 0.29 * daylight_atten + 0.036);

            // Crisp dual-lobe front-facing optical aperture glare (never spills behind hooded housings or dark roofs)
            float spot_view = dot(sdir, -rd);
            float lens_facing = smoothstep(outer_cos - 0.04, penumbra_hi, spot_view);
            float r_spin = clamp(rad * 0.0045, 0.055, 0.11);
            float r_saura = clamp(rad * 0.011, 0.12, 0.20);
            float pin_glare = pow(max(r_spin / sqrt(d_perp * d_perp + r_spin * r_spin), 1e-5), 3.2);
            float aura_glare = pow(max(r_saura / sqrt(d_perp * d_perp + r_saura * r_saura), 1e-5), 2.0) * 0.22;
            float near_env = smoothstep(0.68, 0.10, d_perp);
            float spot_core_s = intensity_term * (pin_glare + aura_glare) * near_env * lens_facing * vis_core * mount_fade * eye_near_fade * dist_ext * mix(0.72, 1.0, daylight_atten) * 0.74;
            if (has_shadow) {
                float s_w = spot_shadow_sample(sslot, cp, ign_rot, t_closest, spot_texel);
                spot_core_s *= mix(1.0, s_w, smoothstep(0.24, 0.68, d_perp));
            }
            vec3 spot_core = soft_shoulder_hue(lgt.col_int.rgb * spot_core_s, 0.55, 1.25);

            vol_sum += shaft + spot_core;
        } else {
            // Closed-form ray-to-point closest-approach Mie scattering halo + crisp dual-lobe optical bulb glare
            float u0 = t0 - b;
            float u1 = t1 - b;
            float r_halo = clamp(rad * 0.16, 0.45, 2.25);
            float h_halo = sqrt(d_perp * d_perp + r_halo * r_halo);
            float seg_int = (atan(u1 / h_halo) - atan(u0 / h_halo)) / max(h_halo, 1e-3);
            float edge_env = pow(max(clamp(1.0 - d_perp / rad, 0.0, 1.0), 1e-5), 2.35);
            float view_cos = dot(rd, safe_norm3(lpos, rd));
            float mie = 0.42 + 0.58 * clamp(dual_phase(view_cos, 0.58) * 4.4, 0.0, 2.2);

            float pt_mist = eval_mist_density(ubo.cam_world_time.xyz + cp, time_s, wind_spd, rain_w, t_closest, edge_env);
            float halo_s = intensity_term * (seg_int * r_halo * 0.28) * edge_env * mie * pt_mist * haze_density * mount_fade * eye_near_fade * dist_ext * daylight_atten * 1.78;
            vec3 halo = soft_shoulder_hue(lgt.col_int.rgb * halo_s, 0.10 * daylight_atten + 0.012, 0.24 * daylight_atten + 0.032);

            float pt_vis = smoothstep(-0.08, 0.12, max_dist - b);
            float r_pin = clamp(rad * 0.0085, 0.045, 0.095);
            float r_aura = clamp(rad * 0.024, 0.13, 0.24);
            float pin_glare = pow(max(r_pin / sqrt(d_perp * d_perp + r_pin * r_pin), 1e-5), 3.4);
            float aura_glare = pow(max(r_aura / sqrt(d_perp * d_perp + r_aura * r_aura), 1e-5), 2.15) * 0.24;
            float core_env = 1.0 - smoothstep(rad * 0.16, rad * 0.38, d_perp);
            float core_s = intensity_term * (pin_glare + aura_glare) * core_env * pt_vis * mount_fade * eye_near_fade * dist_ext * mix(0.68, 1.0, daylight_atten) * 0.74;
            vec3 core = soft_shoulder_hue(lgt.col_int.rgb * core_s, 0.55, 1.20);

            vol_sum += halo + core;
        }
    }

    // 3D CSM-Shadowed Volumetric Sun Shafts (stratified 12-step raymarch through cascades 0..2)
    vec3 sun_dir = safe_norm3(ubo.sun_dir_int.xyz, vec3(0.0, 1.0, 0.0));
    float sun_cos = dot(rd, sun_dir);
    if (do_sun_vol && max_dist > 2.5 && sun_dir.y > 0.02) {
        float sun_warmth = clamp((ubo.sun_col_amb.r - ubo.sun_col_amb.b) * 1.45, 0.0, 1.0);
        float dusk_fac = smoothstep(0.08, 0.58, sun_warmth) * (1.0 - smoothstep(1.10, 1.85, ubo.sun_dir_int.w));
        float sun_low = clamp(1.0 - max(sun_dir.y, 0.0) * 1.35, 0.15, 1.0);
        float phase_sun = clamp(dual_phase(sun_cos, 0.72) * 3.8, 0.04, 2.8);
        float march_max = min(max_dist, min(ubo.cascade_splits.z, 64.0));
        float march_min = 1.6;
        if (march_max > march_min + 0.5) {
            const int SUN_STEPS = 12;
            float sun_accum = 0.0;
            float prev_t = march_min;
            for (int s = 0; s < SUN_STEPS; ++s) {
                float u0 = (float(s) + ign) / float(SUN_STEPS);
                float u1 = (float(s + 1) + ign) / float(SUN_STEPS);
                float t_cur = mix(march_min, march_max, u0 * u0 * 0.55 + u0 * 0.45);
                float t_nxt = mix(march_min, march_max, min(u1 * u1 * 0.55 + u1 * 0.45, 1.0));
                float dt_s = max(t_nxt - prev_t, 0.1);
                prev_t = t_nxt;

                vec3 p_rel = rd * t_cur;
                float lit = sample_csm_vol(p_rel, t_cur);
                if (lit > 0.01) {
                    vec3 p_world = ubo.cam_world_time.xyz + p_rel;
                    float h_pool = 0.45 + 0.85 * exp(-max(p_world.y + 2.0, 0.0) * 0.18);
                    float drift = value_noise3(p_world * 0.14 + vec3(time_s * 0.16, -time_s * 0.05, time_s * 0.08));
                    float density_s = h_pool * (0.60 + 0.80 * drift);
                    float ext_s = exp(-t_cur * haze_density * 0.42);
                    float near_s = smoothstep(march_min, march_min + 3.5, t_cur);
                    sun_accum += lit * density_s * ext_s * near_s * dt_s;
                }
            }
            float shaft_gain = (0.00135 + 0.00145 * dusk_fac + 0.00095 * rain_w) * sun_low * phase_sun * clamp(ubo.sun_dir_int.w, 0.12, 1.85);
            vec3 shaft_tint = mix(ubo.sun_col_amb.rgb, vec3(1.0, 0.66, 0.34), dusk_fac * 0.45);
            shaft_tint = mix(shaft_tint, vec3(0.84, 0.90, 0.98), rain_w * 0.42);
            vol_sum += soft_shoulder_hue(shaft_tint * (sun_accum * shaft_gain), 0.065, 0.165);
        }
    }

    if (max(vol_sum.r, max(vol_sum.g, vol_sum.b)) < 1e-4) discard;
    out_hdr = vec4(clamp_preserve_hue(vol_sum, 1.65), 1.0);
}
