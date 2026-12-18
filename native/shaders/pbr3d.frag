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
    vec4 weather_params; // x=rain_wetness, y=snow_coverage, z=shadow_bias, w=wind_speed
    vec4 tile_params;    // x=tile_cols, y=tile_rows, z=viewport_w, w=viewport_h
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

layout(set = 1, binding = 0) uniform sampler2D u_albedo_tex;
layout(set = 1, binding = 1) uniform sampler2D u_normal_tex;
layout(set = 1, binding = 2) uniform sampler2D u_mr_tex;
layout(set = 1, binding = 3) uniform sampler2D u_emissive_tex;

layout(location = 0) in vec3 in_rel_pos;
layout(location = 1) in vec3 in_normal;
layout(location = 2) in vec3 in_tangent;
layout(location = 3) in vec3 in_bitangent;
layout(location = 4) in vec2 in_uv;
layout(location = 5) flat in uint in_inst_id;

layout(location = 0) out vec4 out_hdr;

const float PI = 3.14159265359;

const vec2 POISSON_16[16] = vec2[16](
    vec2(-0.94201624, -0.39906216), vec2( 0.94558609, -0.76890725),
    vec2(-0.09418410, -0.92938870), vec2( 0.34495938,  0.29387760),
    vec2(-0.91588581,  0.45771432), vec2(-0.81544232, -0.87912464),
    vec2(-0.38277543,  0.27676845), vec2( 0.97484398,  0.75648379),
    vec2( 0.44323325, -0.97511554), vec2( 0.53742981, -0.47373420),
    vec2(-0.26496911, -0.41893023), vec2( 0.79197514,  0.19090188),
    vec2(-0.24188840,  0.99706507), vec2(-0.81409955,  0.91437590),
    vec2( 0.19984126,  0.78641367), vec2( 0.14383161, -0.14100790)
);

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

// Animated concentric raindrop ripples in world XZ space
vec2 compute_rain_ripples(vec2 wxz, float t) {
    vec2 cell = floor(wxz * 1.65);
    vec2 local = fract(wxz * 1.65) - 0.5;
    vec2 grad = vec2(0.0);
    for (int j = -1; j <= 1; ++j) {
        for (int i = -1; i <= 1; ++i) {
            vec2 g = vec2(float(i), float(j));
            vec2 id = cell + g;
            float h0 = hash21(id);
            float h1 = hash21(id + vec2(19.3, 47.1));
            vec2 center = g + vec2(h0, h1) * 0.65 - 0.325;
            float phase = fract(t * (0.75 + 0.45 * h0) + h1);
            vec2 d = local - center;
            float dist = length(d);
            float ring_r = phase * 0.46;
            float wave = sin((dist - ring_r) * 34.0) * exp(-abs(dist - ring_r) * 14.0) * (1.0 - phase);
            float mask = smoothstep(0.48, 0.05, dist);
            grad += (d / max(dist, 1e-3)) * wave * mask;
        }
    }
    return grad;
}

float dist_ggx(vec3 N, vec3 H, float roughness) {
    float a = roughness * roughness;
    float a2 = a * a;
    float ndh = max(dot(N, H), 0.0);
    float ndh2 = ndh * ndh;
    float denom = ndh2 * (a2 - 1.0) + 1.0;
    return a2 / max(PI * denom * denom, 1e-5);
}

float geom_schlick(float ndv, float roughness) {
    float r = roughness + 1.0;
    float k = (r * r) * 0.125;
    return ndv / max(ndv * (1.0 - k) + k, 1e-5);
}

float geom_smith(vec3 N, vec3 V, vec3 L, float roughness) {
    return geom_schlick(max(dot(N, V), 0.0), roughness) *
           geom_schlick(max(dot(N, L), 0.0), roughness);
}

vec3 fresnel_schlick(float cos_theta, vec3 F0) {
    return F0 + (1.0 - F0) * pow(clamp(1.0 - cos_theta, 0.0, 1.0), 5.0);
}

vec3 fresnel_schlick_roughness(float cos_theta, vec3 F0, float roughness) {
    return F0 + (max(vec3(1.0 - roughness), F0) - F0) * pow(clamp(1.0 - cos_theta, 0.0, 1.0), 5.0);
}

vec3 eval_brdf_aaa(vec3 N, vec3 V, vec3 L, vec3 radiance, vec3 albedo,
                   float metallic, float roughness, vec3 F0,
                   float skin_mask, float cloth_mask, float coat_mask) {
    vec3 H = normalize(V + L);
    float ndv = max(dot(N, V), 0.001);
    float ndl_raw = dot(N, L);
    float ndl = max(ndl_raw, 0.0);

    // Multi-scatter energy-compensating GGX specular
    float NDF = dist_ggx(N, H, roughness);
    float G = geom_smith(N, V, L, roughness);
    vec3 F = fresnel_schlick(max(dot(H, V), 0.0), F0);
    vec3 spec = (NDF * G * F) / max(4.0 * ndv * max(ndl, 0.001), 0.001);
    float energy_comp = 1.0 + roughness * roughness * 0.35;
    spec *= mix(vec3(1.0), vec3(energy_comp) * (vec3(1.0) + F0 * 0.45), metallic * 0.8 + 0.2);

    // Secondary clearcoat specular lobe (eyes, glossy visors, car paint, rain-slicked surfaces)
    if (coat_mask > 0.01 && ndl > 0.0) {
        float NDF_c = dist_ggx(N, H, 0.08);
        float G_c = geom_smith(N, V, L, 0.08);
        float F_c = 0.04 + 0.96 * pow(clamp(1.0 - max(dot(H, V), 0.0), 0.0, 1.0), 5.0);
        spec += vec3((NDF_c * G_c * F_c) / max(4.0 * ndv * ndl, 0.001)) * coat_mask * 0.58;
    }

    vec3 kD = (vec3(1.0) - F) * (1.0 - metallic);
    vec3 diff = (kD * albedo / PI) * ndl;

    // Warm dual-lobe subsurface scattering wrap for lifelike skin
    if (skin_mask > 0.01) {
        float wrap = clamp((ndl_raw + 0.48) / 1.48, 0.0, 1.0);
        float sss_band = clamp(wrap - ndl, 0.0, 1.0);
        vec3 sss_tint = vec3(1.0, 0.36, 0.20) * albedo;
        float back_scatter = pow(clamp(dot(V, -L + N * 0.35), 0.0, 1.0), 3.0) * 0.32;
        diff += (sss_tint * (sss_band * 0.72 + back_scatter) / PI) * skin_mask;
    }

    // Grazing velvet micro-sheen for ballistic weave / fabric clothing
    if (cloth_mask > 0.01 && ndl > 0.0) {
        float sheen = pow(clamp(1.0 - max(dot(N, H), 0.0), 0.0, 1.0), 3.5);
        diff += mix(albedo, vec3(1.0), 0.25) * sheen * cloth_mask * 0.18 * ndl;
    }

    return (diff + spec * ndl) * radiance;
}

float eval_cascade_pcf(int c, vec3 rel_pos, vec3 N, vec3 sun_dir, mat2 rot) {
    vec4 sc = ubo.cascade_vp[c] * vec4(rel_pos, 1.0);
    vec3 proj = sc.xyz / max(sc.w, 1e-5);
    vec2 uv = proj.xy * 0.5 + 0.5;
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0 || proj.z < 0.0 || proj.z > 1.0) {
        return 1.0;
    }
    float base_bias = max(ubo.weather_params.z, 0.0010);
    float bias = max(base_bias * (1.0 - max(dot(N, sun_dir), 0.0)), base_bias * 0.32) * (1.0 + float(c) * 0.52);
    float depth_cmp = proj.z - bias;
    vec2 texel = (1.55 + float(c) * 0.50) / vec2(textureSize(u_shadow_cascades, 0).xy);

    float lit = 0.0;
    for (int i = 0; i < 16; ++i) {
        vec2 off = (rot * POISSON_16[i]) * texel;
        float d = texture(u_shadow_cascades, vec3(uv + off, float(c))).r;
        lit += (depth_cmp <= d) ? 1.0 : 0.0;
    }
    return lit * 0.0625;
}

float sample_csm_shadow(vec3 rel_pos, vec3 N, vec3 sun_dir) {
    if (ubo.flags.x < 0.5) return 1.0;
    float dist = length(rel_pos);
    if (dist > ubo.cascade_splits.w) return 1.0;

    int c = 3;
    float split_end = ubo.cascade_splits.w;
    if (dist < ubo.cascade_splits.x) { c = 0; split_end = ubo.cascade_splits.x; }
    else if (dist < ubo.cascade_splits.y) { c = 1; split_end = ubo.cascade_splits.y; }
    else if (dist < ubo.cascade_splits.z) { c = 2; split_end = ubo.cascade_splits.z; }

    float ign = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));
    float ang = ign * 6.2831853;
    mat2 rot = mat2(cos(ang), -sin(ang), sin(ang), cos(ang));

    float s0 = eval_cascade_pcf(c, rel_pos, N, sun_dir, rot);

    // Smooth 10% cascade-border blend to eliminate visible split seams
    if (c < 3) {
        float blend_zone = split_end * 0.10;
        float t = smoothstep(split_end - blend_zone, split_end, dist);
        if (t > 0.01) {
            float s1 = eval_cascade_pcf(c + 1, rel_pos, N, sun_dir, rot);
            return mix(s0, s1, t);
        }
    } else {
        float fade = smoothstep(ubo.cascade_splits.w * 0.88, ubo.cascade_splits.w, dist);
        return mix(s0, 1.0, fade);
    }
    return s0;
}

vec3 sample_procedural_ibl(vec3 dir, vec3 sun_dir, vec3 sun_col, float roughness) {
    float up = clamp(dir.y, -1.0, 1.0);
    vec3 ground_col = ubo.sky_horizon_cnt.rgb * vec3(0.24, 0.25, 0.28);
    vec3 horizon_col = ubo.sky_horizon_cnt.rgb;
    vec3 zenith_col = ubo.sky_zenith_exp.rgb;
    vec3 env = up >= 0.0
        ? mix(horizon_col, zenith_col, pow(up, mix(0.55, 0.9, roughness)))
        : mix(horizon_col * 0.55, ground_col, pow(-up, 0.45));

    float sun_align = max(dot(dir, sun_dir), 0.0);
    float sun_exp = mix(220.0, 6.0, roughness * roughness);
    float sun_lobe = pow(sun_align, sun_exp) * mix(1.4, 0.18, roughness);
    return env + sun_col * sun_lobe;
}

void main() {
    GpuObject3D obj = objects[in_inst_id];
    vec4 tex_col = texture(u_albedo_tex, in_uv);
    vec4 albedo_srgb = tex_col * obj.base_color;
    if (obj.extra_params.y > 0.5 && albedo_srgb.a < obj.extra_params.x) {
        discard;
    }
    vec3 albedo = pow(albedo_srgb.rgb, vec3(2.2));

    vec4 mr_sample = texture(u_mr_tex, in_uv);
    float ao = mix(0.22, 1.0, mr_sample.r);
    float metallic = clamp(obj.pbr_params.x * mr_sample.b, 0.0, 1.0);
    float roughness = clamp(obj.pbr_params.y * mr_sample.g, 0.04, 1.0);

    vec3 N = normalize(in_normal);
    vec3 n_sample = texture(u_normal_tex, in_uv).xyz * 2.0 - 1.0;
    if (dot(n_sample, n_sample) > 0.1 && (abs(n_sample.x) + abs(n_sample.y) > 0.02)) {
        mat3 TBN = mat3(normalize(in_tangent), normalize(in_bitangent), N);
        N = normalize(TBN * n_sample);
    }

    // Live Weather Surface Response: Rain wetness darkening, puddles, animated ripples & snow dusting
    float rain_w = clamp(ubo.weather_params.x, 0.0, 1.0);
    float snow_w = clamp(ubo.weather_params.y, 0.0, 1.0);
    float wet_coat_boost = 0.0;
    vec3 world_pos = ubo.cam_world_time.xyz + in_rel_pos;
    if (rain_w > 0.01) {
        float up_mask = smoothstep(0.45, 0.92, N.y);
        float porosity = (1.0 - metallic) * smoothstep(0.20, 0.85, roughness);
        float p_noise = value_noise2(world_pos.xz * 0.24) * 0.65 + value_noise2(world_pos.xz * 0.72) * 0.35;
        float puddle = smoothstep(0.44 - rain_w * 0.18, 0.64 - rain_w * 0.10, p_noise) * up_mask * rain_w;

        // Porous darkening on damp asphalt/concrete/fabric
        albedo *= mix(1.0, 0.54, clamp(rain_w * 0.65 + puddle * 0.35, 0.0, 1.0) * porosity);
        // Glossy wet film + mirror puddles
        roughness = mix(roughness, 0.18, rain_w * 0.55 * (0.35 + 0.65 * up_mask));
        roughness = mix(roughness, 0.055, puddle);
        wet_coat_boost = clamp(rain_w * 0.45 + puddle * 0.55, 0.0, 0.95);

        // Flatten puddle normal upward & animate concentric raindrop ripples
        if (puddle > 0.04) {
            vec2 rip = compute_rain_ripples(world_pos.xz, ubo.cam_world_time.w);
            vec3 puddle_n = normalize(vec3(rip.x * 0.16, 1.0, rip.y * 0.16));
            N = normalize(mix(N, puddle_n, puddle * 0.88));
        }
    }
    if (snow_w > 0.01) {
        float up_snow = smoothstep(0.55, 0.88, N.y) * snow_w;
        float s_noise = value_noise2(world_pos.xz * 0.35);
        float s_mask = clamp(up_snow * (0.55 + 0.65 * s_noise), 0.0, 0.92);
        albedo = mix(albedo, vec3(0.84, 0.88, 0.95), s_mask);
        roughness = mix(roughness, 0.72, s_mask);
        metallic *= (1.0 - s_mask);
    }

    vec3 V = normalize(-in_rel_pos);
    float ndv = max(dot(N, V), 0.001);
    vec3 F0 = mix(vec3(0.04), albedo, metallic);

    float skin_mask = (1.0 - metallic)
        * smoothstep(0.24, 0.58, roughness) * (1.0 - smoothstep(0.68, 0.90, roughness))
        * smoothstep(0.03, 0.18, albedo.r - albedo.b)
        * smoothstep(0.06, 0.35, albedo.r);
    float cloth_mask = (1.0 - metallic) * smoothstep(0.55, 0.85, roughness) * (1.0 - skin_mask);
    float coat_mask = max((1.0 - smoothstep(0.14, 0.32, roughness)) * (1.0 - skin_mask), wet_coat_boost * (1.0 - skin_mask));

    vec3 sun_L = normalize(ubo.sun_dir_int.xyz);
    vec3 sun_rad = ubo.sun_col_amb.rgb * ubo.sun_dir_int.w;
    float shadow = sample_csm_shadow(in_rel_pos, N, sun_L);
    vec3 Lo = eval_brdf_aaa(N, V, sun_L, sun_rad, albedo, metallic, roughness, F0, skin_mask, cloth_mask, coat_mask) * shadow;

    // Shadowed sky bounce fill
    if (shadow < 0.99) {
        vec3 bounce_L = normalize(vec3(-sun_L.x, 0.45, -sun_L.z));
        Lo += eval_brdf_aaa(N, V, bounce_L, ubo.sky_horizon_cnt.rgb * 0.22 * ao, albedo, metallic, roughness, F0, skin_mask, cloth_mask, 0.0) * (1.0 - shadow);
    }

    // Tiled Forward+ Dynamic Lighting (scales up to 1,024 point & spot lights via 32x32 screen tiles)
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
            vec3 to_light = lgt.pos_rad.xyz - in_rel_pos;
            float dist = length(to_light);
            float rad = max(lgt.pos_rad.w, 0.1);
            if (dist >= rad) continue;
            vec3 L = to_light / max(dist, 1e-4);
            float att = pow(clamp(1.0 - dist / rad, 0.0, 1.0), 2.0);
            if (lgt.dir_spot.w < 1.2) {
                float cd = dot(-L, normalize(lgt.dir_spot.xyz));
                float spot = clamp((cd - lgt.dir_spot.w) / max(lgt.params.x - lgt.dir_spot.w, 0.01), 0.0, 1.0);
                att *= spot;
            }
            vec3 rad_col = lgt.col_int.rgb * lgt.col_int.w * att;
            Lo += eval_brdf_aaa(N, V, L, rad_col, albedo, metallic, roughness, F0, skin_mask, cloth_mask, coat_mask);
        }
    }

    // Multi-band IBL irradiance + rough-aware Fresnel environment reflection + Lagarde specular AO
    vec3 kS_env = fresnel_schlick_roughness(ndv, F0, roughness);
    vec3 kD_env = (vec3(1.0) - kS_env) * (1.0 - metallic);
    vec3 irr = sample_procedural_ibl(N, sun_L, ubo.sun_col_amb.rgb * 0.35, 0.92);
    vec3 amb = (irr + ubo.amb_col_fog_start.rgb * 0.75) * ubo.sun_col_amb.w * albedo * kD_env * ao;

    vec3 R = reflect(-V, N);
    float spec_ao = clamp(pow(ndv + ao, exp2(-16.0 * roughness - 1.0)) - 1.0 + ao, 0.0, 1.0);
    vec3 env_refl = sample_procedural_ibl(R, sun_L, ubo.sun_col_amb.rgb * 0.65, roughness);
    vec3 spec_ibl = env_refl * kS_env * mix(0.95, 0.14, roughness) * (0.45 + 0.55 * ubo.sun_col_amb.w) * spec_ao;

    vec3 em_tex = pow(texture(u_emissive_tex, in_uv).rgb, vec3(2.2));
    vec3 emissive = obj.emissive_color.rgb * em_tex * obj.extra_params.z;

    vec3 color = amb + spec_ibl + Lo + emissive;

    // Height-aware exponential distance fog
    float dist = length(in_rel_pos);
    float fog_d = max(dist - ubo.amb_col_fog_start.w, 0.0);
    float height_factor = exp(-max(world_pos.y, 0.0) * 0.015);
    float fog_amt = 1.0 - exp(-fog_d * ubo.fog_col_density.w * (0.4 + 0.6 * height_factor));
    color = mix(color, ubo.fog_col_density.rgb, clamp(fog_amt, 0.0, 1.0));

    out_hdr = vec4(color, albedo_srgb.a);
}
