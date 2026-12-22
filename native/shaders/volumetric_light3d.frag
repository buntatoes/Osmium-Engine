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
} ubo;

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

float hash31(vec3 p) {
    uvec3 v = floatBitsToUint(p + vec3(0.0));
    v ^= (v >> 16u);
    uint h = v.x * 1664525u + 1013904223u;
    h ^= (h >> 16u);
    h = (h + v.y) * 1664525u + 1013904223u;
    h ^= (h >> 16u);
    h = (h + v.z) * 1664525u + 1013904223u;
    h ^= (h >> 16u);
    h = h * 1664525u + 1013904223u;
    h ^= (h >> 16u);
    return float(h & 0x00FFFFFFu) * (1.0 / 16777216.0);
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

// World-anchored drifting dust/mist density modulation (heavier near damp ground & canal)
float eval_mist_density(vec3 world_p, float time_s, float wind_spd, float rain_w) {
    vec3 drift_a = vec3(time_s * (0.28 + wind_spd * 0.08), -time_s * 0.14, time_s * 0.12);
    vec3 drift_b = vec3(-time_s * 0.18, time_s * 0.09, time_s * (0.22 + wind_spd * 0.06));
    float m0 = value_noise3(world_p * 0.28 + drift_a);
    float m1 = value_noise3(world_p * 0.67 + drift_b + vec3(4.3, -2.7, 8.1));
    float n = m0 * 0.64 + m1 * 0.36;
    float height_pool = 0.78 + 0.58 * exp(-max(world_p.y + 1.8, 0.0) * 0.16);
    float contrast = mix(0.54, 1.44, smoothstep(0.24, 0.78, n));
    return mix(1.0, contrast * height_pool, 0.65 + 0.22 * rain_w);
}

float hg_phase(float cos_theta, float g) {
    float g2 = g * g;
    float denom = max(1.0 + g2 - 2.0 * g * cos_theta, 1e-4);
    return (1.0 - g2) / (denom * sqrt(denom));
}

float spot_shadow_sample(int slot, vec3 rel_pos, float ign) {
    vec4 sc = ubo.spot_vp[slot] * vec4(rel_pos, 1.0);
    if (sc.w <= 1e-4) return 0.0;
    vec3 proj = sc.xyz / sc.w;
    vec2 uv = proj.xy * 0.5 + 0.5;
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0 || proj.z > 1.0) {
        return 0.0;
    }
    if (proj.z <= 0.0) return 1.0;

    vec2 texel = 1.65 / vec2(max(textureSize(u_spot_shadows, 0).xy, ivec2(1)));
    float ang = ign * 6.2831853;
    float ca = cos(ang);
    float sa = sin(ang);
    mat2 rot = mat2(ca, -sa, sa, ca);
    const vec2 taps[4] = vec2[4](
        vec2(-0.65, -0.35),
        vec2( 0.35, -0.65),
        vec2( 0.65,  0.35),
        vec2(-0.35,  0.65)
    );
    float lit = 0.0;
    float depth_cmp = proj.z - 0.0022;
    for (int i = 0; i < 4; ++i) {
        vec2 suv = clamp(uv + (rot * taps[i]) * texel, vec2(0.001), vec2(0.999));
        float d = texture(u_spot_shadows, vec3(suv, float(slot))).r;
        lit += (depth_cmp <= d) ? 1.0 : 0.0;
    }
    return lit * 0.25;
}

void main() {
    uint total_lights = uint(clamp(ubo.sky_horizon_cnt.w, 0.0, 1024.0));
    if (total_lights == 0u) discard;

    vec2 vp_full = max(ubo.fsr_vp.zw, vec2(1.0));
    vec2 vp_scaled = max(ubo.fsr_vp.xy, vec2(1.0));
    vec2 suv = gl_FragCoord.xy / vp_full;
    float depth = texture(u_depth_tex, suv).r;

    vec2 ndc = (gl_FragCoord.xy / vp_scaled) * 2.0 - 1.0;
    vec4 clip_far = vec4(ndc, min(depth, 0.9997), 1.0);
    vec4 wp_far = ubo.inv_view_proj_rot * clip_far;
    vec3 rel_far = wp_far.xyz / max(abs(wp_far.w), 1e-5);
    float max_dist = length(rel_far);
    vec3 rd = rel_far / max(max_dist, 1e-4);

    float ign = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));
    float rain_w = clamp(ubo.weather_params.x, 0.0, 1.0);
    float wind_spd = max(ubo.weather_params.w, 0.4);
    float time_s = ubo.cam_world_time.w;
    float haze_density = clamp(ubo.fog_col_density.w * (5.6 + rain_w * 2.6) + 0.022 + rain_w * 0.012, 0.022, 0.24);
    float daylight_atten = mix(1.22, 0.36, smoothstep(0.45, 1.80, ubo.sun_dir_int.w));
    vec3 vol_sum = vec3(0.0);

    uint evaluated = 0u;
    for (uint li = 0u; li < total_lights && evaluated < 32u; ++li) {
        GpuPointLight3D lgt = lights[li];
        // Skip disabled or zero-intensity daytime lights cleanly with zero glow/halo
        if (lgt.params.y < 0.5 || lgt.col_int.w <= 0.001 || dot(lgt.col_int.rgb, vec3(1.0)) <= 1e-4) continue;
        evaluated += 1u;

        vec3 lpos = lgt.pos_rad.xyz;
        float light_cam_dist = length(lpos);
        // Suppress camera-mounted lights so they illuminate surfaces cleanly without blinding the lens.
        float mount_fade = smoothstep(0.65, 1.85, light_cam_dist);
        if (mount_fade <= 0.01) continue;

        float rad = max(lgt.pos_rad.w, 0.25);
        float b = dot(lpos, rd);
        float c = dot(lpos, lpos) - rad * rad;
        float disc = b * b - c;
        if (disc <= 0.0) continue;

        float sq = sqrt(disc);
        float t0 = max(b - sq, 0.18);
        float t1 = min(b + sq, max_dist);
        if (t1 <= t0) continue;

        float intensity_term = log2(1.0 + max(lgt.col_int.w, 0.0)) * 0.44;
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
            float penumbra_hi = max(inner_cos, outer_cos + 0.095);
            bool has_shadow = (lgt.params.w > 0.5);
            int sslot = has_shadow ? clamp(int(lgt.params.w + 0.5) - 1, 0, 3) : 0;

            // Analytical forward-cone clipping so all 20 raymarch steps sample inside the beam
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
                // Local orthonormal frame around beam axis for subtle fluted refractor-glass IES modulation
                vec3 ref_axis = (abs(sdir.y) < 0.92) ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
                vec3 beam_u = safe_norm3(cross(ref_axis, sdir), vec3(1.0, 0.0, 0.0));
                vec3 beam_v = cross(sdir, beam_u);

                const int STEPS = 24;
                float step_len = (tc1 - tc0) / float(STEPS);
                for (int s = 0; s < STEPS; ++s) {
                    float step_ign = fract(ign + float(s) * 0.618034);
                    float t = tc0 + (float(s) + ign) * step_len;
                    vec3 p = rd * t;
                    vec3 to_p = p - lpos;
                    float d = length(to_p);
                    if (d >= rad) continue;
                    vec3 pdir = to_p / max(d, 1e-4);
                    float cd = dot(pdir, sdir);
                    if (cd <= outer_cos) continue;

                    // IES-like layered streetlamp / searchlight profile: crisp forward core + controlled outer apron
                    // + subtle refractor-glass azimuthal fluting so sweeping beams stay sharp through dusk mist
                    float ang_t = smoothstep(outer_cos, penumbra_hi, cd);
                    float core_lobe = pow(smoothstep(mix(outer_cos, inner_cos, 0.28), max(inner_cos, outer_cos + 0.04), cd), 2.8);
                    float skirt_lobe = smoothstep(outer_cos, mix(outer_cos, penumbra_hi, 0.55), cd) * 0.26;
                    float edge_soft = mix(1.0, 0.50 + 0.50 * ang_t, smoothstep(rad * 0.20, rad * 0.94, d));
                    float az_u = dot(pdir, beam_u);
                    float az_v = dot(pdir, beam_v);
                    float az_len = max(length(vec2(az_u, az_v)), 1e-4);
                    float flute = 0.90 + 0.10 * sin(atan(az_v, az_u) * 6.0) * smoothstep(0.02, 0.25, az_len);
                    float ies_cone = (core_lobe * 0.92 + skirt_lobe) * ang_t * edge_soft * flute;

                    float norm_d = clamp(1.0 - d / rad, 0.0, 1.0);
                    float dist_falloff = (norm_d * norm_d) / (1.0 + d * d * 0.090) * smoothstep(rad * 0.98, rad * 0.30, d);
                    float near_boost = 1.0 + 0.90 * smoothstep(2.6, 0.28, d) / (0.34 + d * d);
                    float ray_fade = smoothstep(0.38, 1.85, t);
                    float fixture_lip = smoothstep(0.05, 0.32, d);
                    float att = dist_falloff * near_boost * ies_cone * ray_fade * fixture_lip;
                    if (att <= 0.0012) continue;

                    if (has_shadow) {
                        att *= spot_shadow_sample(sslot, p, step_ign);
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

            // Crisp dual-lobe front-facing optical aperture glare (never spills behind hooded housings or dark roofs)
            float spot_view = dot(sdir, -rd);
            float lens_facing = smoothstep(outer_cos - 0.06, penumbra_hi, spot_view);
            float r_spin = clamp(rad * 0.0045, 0.055, 0.11);
            float r_saura = clamp(rad * 0.011, 0.12, 0.20);
            float pin_glare = pow(r_spin / sqrt(d_perp * d_perp + r_spin * r_spin), 3.2);
            float aura_glare = pow(r_saura / sqrt(d_perp * d_perp + r_saura * r_saura), 2.0) * 0.22;
            float near_env = smoothstep(0.68, 0.10, d_perp);
            float spot_core_s = intensity_term * (pin_glare + aura_glare) * near_env * lens_facing * vis_core * mount_fade * eye_near_fade * dist_ext * mix(0.72, 1.0, daylight_atten) * 0.78;
            if (has_shadow) {
                float s_w = spot_shadow_sample(sslot, cp, ign);
                spot_core_s *= mix(1.0, s_w, smoothstep(0.24, 0.68, d_perp));
            }
            vec3 spot_core = clamp_preserve_hue(lgt.col_int.rgb * spot_core_s, 1.15);

            vol_sum += shaft + spot_core;
        } else {
            // Closed-form ray-to-point closest-approach Mie scattering halo + crisp dual-lobe optical bulb glare
            float u0 = t0 - b;
            float u1 = t1 - b;
            float r_halo = clamp(rad * 0.16, 0.45, 2.25);
            float h_halo = sqrt(d_perp * d_perp + r_halo * r_halo);
            float seg_int = (atan(u1 / h_halo) - atan(u0 / h_halo)) / max(h_halo, 1e-3);
            float edge_env = pow(clamp(1.0 - d_perp / rad, 0.0, 1.0), 2.15);
            float view_cos = dot(rd, safe_norm3(lpos, rd));
            float mie = 0.46 + 0.54 * clamp(hg_phase(view_cos, 0.54) * 0.34, 0.0, 2.2);

            float pt_mist = eval_mist_density(ubo.cam_world_time.xyz + cp, time_s, wind_spd, rain_w);
            float halo_s = intensity_term * (seg_int * r_halo * 0.28) * edge_env * mie * pt_mist * haze_density * mount_fade * eye_near_fade * dist_ext * daylight_atten * 1.80;
            vec3 halo = clamp_preserve_hue(lgt.col_int.rgb * halo_s, 0.16 * daylight_atten + 0.020);

            float pt_vis = smoothstep(-0.08, 0.12, max_dist - b);
            float r_pin = clamp(rad * 0.0085, 0.045, 0.095);
            float r_aura = clamp(rad * 0.024, 0.13, 0.24);
            float pin_glare = pow(r_pin / sqrt(d_perp * d_perp + r_pin * r_pin), 3.4);
            float aura_glare = pow(r_aura / sqrt(d_perp * d_perp + r_aura * r_aura), 2.15) * 0.24;
            float core_env = 1.0 - smoothstep(rad * 0.16, rad * 0.38, d_perp);
            float core_s = intensity_term * (pin_glare + aura_glare) * core_env * pt_vis * mount_fade * eye_near_fade * dist_ext * mix(0.68, 1.0, daylight_atten) * 0.78;
            vec3 core = clamp_preserve_hue(lgt.col_int.rgb * core_s, 1.10);

            vol_sum += halo + core;
        }
    }

    if (max(vol_sum.r, max(vol_sum.g, vol_sum.b)) < 1e-4) discard;
    out_hdr = vec4(clamp_preserve_hue(vol_sum, 1.85), 1.0);
}
