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
    vec4 weather_params;
    vec4 tile_params;
    vec4 fsr_vp;
    mat4 spot_vp[4];
    vec4 skybox_params;
    mat4 unjit_view_proj;
    mat4 prev_unjit_view_proj;
    vec4 cam_delta_ibl;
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

layout(set = 0, binding = 8) uniform samplerCube u_ibl_prefilter;
layout(set = 0, binding = 9) uniform samplerCube u_ibl_irradiance;
layout(set = 0, binding = 10) uniform sampler2D u_ibl_brdf_lut;

layout(set = 1, binding = 0) uniform sampler2D u_splat_tex;
layout(set = 1, binding = 1) uniform sampler2D u_layer_albedo_0;
layout(set = 1, binding = 2) uniform sampler2D u_layer_albedo_1;
layout(set = 1, binding = 3) uniform sampler2D u_layer_albedo_2;
layout(set = 1, binding = 4) uniform sampler2D u_layer_albedo_3;

layout(location = 0) in vec3 in_rel_pos;
layout(location = 1) in vec3 in_normal;
layout(location = 2) in vec2 in_uv;
layout(location = 3) in vec2 in_detail_uv;
layout(location = 4) flat in uint in_inst_id;
layout(location = 5) in vec4 in_curr_clip;
layout(location = 6) in vec4 in_prev_clip;

layout(location = 0) out vec4 out_hdr;
layout(location = 1) out vec4 out_gbuf_mat;
layout(location = 2) out vec2 out_vel;
layout(location = 3) out vec4 out_gbuf_albedo;

const float PI = 3.14159265359;

vec3 safe_norm3(vec3 v, vec3 fallback) {
    float l2 = dot(v, v);
    return (l2 > 1e-10) ? (v * inversesqrt(l2)) : fallback;
}

vec2 oct_encode(vec3 n) {
    float inv_l1 = 1.0 / max(abs(n.x) + abs(n.y) + abs(n.z), 1e-6);
    vec2 p = n.xy * inv_l1;
    if (n.z < 0.0) {
        vec2 s = vec2(p.x >= 0.0 ? 1.0 : -1.0, p.y >= 0.0 ? 1.0 : -1.0);
        p = (1.0 - abs(p.yx)) * s;
    }
    return p;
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

float dist_ggx(float ndh, float roughness) {
    float a = roughness * roughness;
    float a2 = a * a;
    float d = ndh * ndh * (a2 - 1.0) + 1.0;
    return a2 / max(PI * d * d, 1e-5);
}

float v_smith_ggx_correlated(float ndv, float ndl, float roughness) {
    float a = roughness * roughness;
    float a2 = a * a;
    float gv = ndl * sqrt(ndv * ndv * (1.0 - a2) + a2);
    float gl = ndv * sqrt(ndl * ndl * (1.0 - a2) + a2);
    return 0.5 / max(gv + gl, 1e-5);
}

vec3 eval_terrain_pbr(vec3 N, vec3 V, vec3 L, vec3 radiance, vec3 albedo, float roughness) {
    float ndl = max(dot(N, L), 0.0);
    if (ndl <= 0.0) return vec3(0.0);
    vec3 H = safe_norm3(V + L, N);
    float ndv = max(dot(N, V), 0.001);
    float ndh = max(dot(N, H), 0.0);
    float hdv = max(dot(H, V), 0.0);
    float omh = clamp(1.0 - hdv, 0.0, 1.0);
    float omh5 = omh * omh * omh * omh * omh;
    vec3 F = vec3(0.04) + vec3(0.96) * omh5;
    vec3 spec = (dist_ggx(ndh, roughness) * v_smith_ggx_correlated(ndv, ndl, roughness)) * F;
    vec3 diff = (vec3(1.0) - F) * (albedo / PI);
    return (diff + spec) * ndl * radiance;
}

float sample_csm_shadow(vec3 rel_pos, vec3 N, vec3 sun_dir) {
    if (ubo.flags.x < 0.5) return 1.0;
    float dist = length(rel_pos);
    if (dist > ubo.cascade_splits.w) return 1.0;

    int c = 3;
    if (dist < ubo.cascade_splits.x) c = 0;
    else if (dist < ubo.cascade_splits.y) c = 1;
    else if (dist < ubo.cascade_splits.z) c = 2;

    vec4 sc = ubo.cascade_vp[c] * vec4(rel_pos + N * (0.015 + float(c) * 0.018), 1.0);
    vec3 proj = sc.xyz / max(sc.w, 1e-5);
    vec2 uv = proj.xy * 0.5 + 0.5;
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0 || proj.z < 0.0 || proj.z > 1.0) {
        return 1.0;
    }

    float base_bias = max(ubo.weather_params.z, 0.0009);
    float bias = max(base_bias * (1.0 - max(dot(N, sun_dir), 0.0)), base_bias * 0.30) * (1.0 + float(c) * 0.50);
    float depth_cmp = proj.z - bias;
    vec2 texel = 1.5 / vec2(max(textureSize(u_shadow_cascades, 0).xy, ivec2(1)));
    float lit = 0.0;
    for (int y = -1; y <= 1; ++y) {
        for (int x = -1; x <= 1; ++x) {
            float d = textureLod(u_shadow_cascades, vec3(uv + vec2(x, y) * texel, float(c)), 0.0).r;
            lit += (depth_cmp <= d) ? 1.0 : 0.0;
        }
    }
    return lit / 9.0;
}

void main() {
    GpuObject3D obj = objects[in_inst_id];
    vec3 geom_N = safe_norm3(in_normal, vec3(0.0, 1.0, 0.0));
    vec3 world_pos = ubo.cam_world_time.xyz + in_rel_pos;
    float dist = length(in_rel_pos);
    vec3 V = safe_norm3(-in_rel_pos, vec3(0.0, 0.0, 1.0));
    uint render_bits = uint(max(ubo.cam_delta_ibl.w, 0.0) + 0.5);
    bool has_ibl = (render_bits & 1u) != 0u;
    bool pt_active = (render_bits & 2u) != 0u;

    vec4 splat = texture(u_splat_tex, in_uv);
    vec4 w = splat;
    if (splat.r > 0.98 && splat.g > 0.98 && splat.b > 0.98 && splat.a > 0.98) {
        float slope = 1.0 - clamp(geom_N.y, 0.0, 1.0);
        float rock_w = smoothstep(0.14, 0.38, slope);
        float sand_w = 1.0 - smoothstep(1.2, 4.5, world_pos.y);
        float grass_w = max(0.0, 1.0 - rock_w - sand_w);
        w = vec4(grass_w, rock_w * 0.75, sand_w, rock_w * 0.25);
    }
    w /= max(w.r + w.g + w.b + w.a, 1e-4);

    vec3 c0 = pow(max(texture(u_layer_albedo_0, in_detail_uv).rgb * vec3(0.24, 0.42, 0.18), vec3(1e-5)), vec3(2.2));
    vec3 c1 = pow(max(texture(u_layer_albedo_1, in_detail_uv).rgb * vec3(0.45, 0.43, 0.41), vec3(1e-5)), vec3(2.2));
    vec3 c2 = pow(max(texture(u_layer_albedo_2, in_detail_uv).rgb * vec3(0.62, 0.56, 0.40), vec3(1e-5)), vec3(2.2));
    vec3 c3 = pow(max(texture(u_layer_albedo_3, in_detail_uv).rgb * vec3(0.18, 0.19, 0.21), vec3(1e-5)), vec3(2.2));
    vec3 albedo = (c0 * w.r + c1 * w.g + c2 * w.b + c3 * w.a) * pow(max(obj.base_color.rgb, vec3(1e-5)), vec3(2.2));
    float roughness = clamp(w.r * 0.88 + w.g * 0.84 + w.b * 0.90 + w.a * 0.76, 0.15, 0.98);

    // Procedural micro-relief normal perturbation for crisp terrain surface detail
    float eps = 0.06;
    float h0 = noise2(world_pos.xz * 2.4) * 0.65 + noise2(world_pos.xz * 7.8) * 0.35;
    float hx = noise2((world_pos.xz + vec2(eps, 0.0)) * 2.4) * 0.65 + noise2((world_pos.xz + vec2(eps, 0.0)) * 7.8) * 0.35;
    float hz = noise2((world_pos.xz + vec2(0.0, eps)) * 2.4) * 0.65 + noise2((world_pos.xz + vec2(0.0, eps)) * 7.8) * 0.35;
    float micro_fade = 1.0 - smoothstep(14.0, 48.0, dist);
    vec3 N = safe_norm3(geom_N + vec3((h0 - hx) * 1.4, 0.0, (h0 - hz) * 1.4) * micro_fade, geom_N);

    float rain_w = clamp(ubo.weather_params.x, 0.0, 1.0);
    float snow_w = clamp(ubo.weather_params.y, 0.0, 1.0);
    albedo *= mix(1.0, 0.64, rain_w * 0.72);
    roughness = mix(roughness, max(roughness * 0.60, 0.24), rain_w * smoothstep(0.6, 0.95, geom_N.y));
    albedo = mix(albedo, vec3(0.84, 0.88, 0.95), smoothstep(0.55, 0.90, N.y) * snow_w * 0.85);
    roughness = mix(roughness, 0.72, smoothstep(0.55, 0.90, N.y) * snow_w * 0.85);

    vec3 sun_L = safe_norm3(ubo.sun_dir_int.xyz, vec3(0.0, 1.0, 0.0));
    vec3 Lo = vec3(0.0);
    if (!pt_active) {
        float shadow = sample_csm_shadow(in_rel_pos, geom_N, sun_L);
        Lo = eval_terrain_pbr(N, V, sun_L, ubo.sun_col_amb.rgb * ubo.sun_dir_int.w, albedo, roughness) * shadow;
    }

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
            float l_dist = length(to_light);
            float rad = max(lgt.pos_rad.w, 0.1);
            if (l_dist >= rad) continue;
            vec3 L = to_light / max(l_dist, 1e-4);
            float dr = l_dist / rad;
            float win = clamp(1.0 - dr * dr * dr * dr, 0.0, 1.0);
            float att = (win * win) / (1.0 + 0.18 * l_dist + 0.11 * l_dist * l_dist);
            Lo += eval_terrain_pbr(N, V, L, lgt.col_int.rgb * lgt.col_int.w * att, albedo, roughness);
        }
    }

    // HDRI IBL diffuse + specular
    float ndv = max(dot(N, V), 0.001);
    vec2 brdf = has_ibl ? textureLod(u_ibl_brdf_lut, vec2(ndv, roughness), 0.0).rg : vec2(0.04, 0.02);
    vec3 F_env = clamp(vec3(0.04) * brdf.x + brdf.y, vec3(0.0), vec3(1.0));
    vec3 irr = has_ibl
        ? textureLod(u_ibl_irradiance, N, 0.0).rgb
        : mix(ubo.sky_horizon_cnt.rgb * 0.35, ubo.sky_zenith_exp.rgb, clamp(N.y * 0.5 + 0.5, 0.0, 1.0));
    vec3 env_spec = has_ibl
        ? textureLod(u_ibl_prefilter, reflect(-V, N), roughness * 5.0).rgb
        : ubo.sky_horizon_cnt.rgb;
    float amb_w = max(ubo.sun_col_amb.w, 0.22);
    vec3 amb = (irr * 0.85 + ubo.amb_col_fog_start.rgb * 0.75) * amb_w * albedo * (vec3(1.0) - F_env)
             + env_spec * F_env * amb_w * 0.72;
    vec3 color = pt_active ? Lo : (amb + Lo);

    // Height-integrated aerial perspective matching pbr3d.frag (deferred to PT compose when PT active)
    if (!pt_active) {
        float fog_d = max(dist - ubo.amb_col_fog_start.w, 0.0);
        if (fog_d > 0.0 && ubo.fog_col_density.w > 1e-6) {
            float h_factor = exp(-max(world_pos.y + 2.8, 0.0) * 0.072);
            float fog_amt = clamp(1.0 - exp(-fog_d * ubo.fog_col_density.w * (0.28 + 0.62 * h_factor)), 0.0, 0.88);
            vec3 hdir = safe_norm3(vec3(in_rel_pos.x, max(in_rel_pos.y * 0.14, 0.025), in_rel_pos.z), vec3(0.0, 0.025, 1.0));
            vec3 fog_col = has_ibl ? mix(ubo.fog_col_density.rgb, textureLod(u_ibl_prefilter, hdir, 4.0).rgb, 0.45) : ubo.fog_col_density.rgb;
            color = mix(color, fog_col, fog_amt);
        }
    }

    vec2 vel = vec2(0.0);
    if (in_curr_clip.w > 1e-4 && in_prev_clip.w > 1e-4) {
        vel = clamp(((in_prev_clip.xy / in_prev_clip.w) - (in_curr_clip.xy / in_curr_clip.w)) * 0.5, vec2(-2.0), vec2(2.0));
    }

    out_hdr = vec4(clamp(color, vec3(0.0), vec3(65000.0)), 1.0);
    out_gbuf_mat = vec4(oct_encode(N), roughness, 0.02 + 0.98 * mix(0.04, 0.24, rain_w));
    out_vel = vel;
    out_gbuf_albedo = vec4(sqrt(clamp(albedo, vec3(0.0), vec3(1.0))), 0.0);
}
