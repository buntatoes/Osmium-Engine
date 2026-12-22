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

layout(location = 0) out vec4 out_hdr;

const float PI = 3.14159265359;

vec3 safe_norm3(vec3 v, vec3 fallback) {
    float l2 = dot(v, v);
    return (l2 > 1e-10) ? (v * inversesqrt(l2)) : fallback;
}

float sample_csm_shadow(vec3 rel_pos, vec3 N, vec3 sun_dir) {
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
    float bias = max(base_bias * (1.0 - dot(N, sun_dir)), base_bias * 0.35) * (1.0 + float(c) * 0.55);
    float depth_cmp = proj.z - bias;
    vec2 texel = 1.0 / vec2(textureSize(u_shadow_cascades, 0).xy);
    float lit = 0.0;
    for (int y = -1; y <= 1; ++y) {
        for (int x = -1; x <= 1; ++x) {
            float d = texture(u_shadow_cascades, vec3(uv + vec2(x, y) * texel, float(c))).r;
            lit += (depth_cmp <= d) ? 1.0 : 0.0;
        }
    }
    return lit / 9.0;
}

void main() {
    GpuObject3D obj = objects[in_inst_id];
    vec3 N = safe_norm3(in_normal, vec3(0.0, 1.0, 0.0));
    vec4 splat = texture(u_splat_tex, in_uv);

    vec4 w = splat;
    if (splat.r > 0.98 && splat.g > 0.98 && splat.b > 0.98 && splat.a > 0.98) {
        float slope = 1.0 - clamp(N.y, 0.0, 1.0);
        float rock_w = smoothstep(0.14, 0.38, slope);
        float wy = ubo.cam_world_time.y + in_rel_pos.y;
        float sand_w = 1.0 - smoothstep(1.2, 4.5, wy);
        float grass_w = max(0.0, 1.0 - rock_w - sand_w);
        w = vec4(grass_w, rock_w * 0.75, sand_w, rock_w * 0.25);
    }
    float wsum = max(w.r + w.g + w.b + w.a, 1e-4);
    w /= wsum;

    vec3 c0 = pow(max(texture(u_layer_albedo_0, in_detail_uv).rgb * vec3(0.24, 0.42, 0.18), vec3(1e-6)), vec3(2.2));
    vec3 c1 = pow(max(texture(u_layer_albedo_1, in_detail_uv).rgb * vec3(0.45, 0.43, 0.41), vec3(1e-6)), vec3(2.2));
    vec3 c2 = pow(max(texture(u_layer_albedo_2, in_detail_uv).rgb * vec3(0.62, 0.56, 0.40), vec3(1e-6)), vec3(2.2));
    vec3 c3 = pow(max(texture(u_layer_albedo_3, in_detail_uv).rgb * vec3(0.18, 0.19, 0.21), vec3(1e-6)), vec3(2.2));
    vec3 albedo = (c0 * w.r + c1 * w.g + c2 * w.b + c3 * w.a) * pow(max(obj.base_color.rgb, vec3(1e-6)), vec3(2.2));

    // Weather response on terrain
    float rain_w = clamp(ubo.weather_params.x, 0.0, 1.0);
    float snow_w = clamp(ubo.weather_params.y, 0.0, 1.0);
    albedo *= mix(1.0, 0.62, rain_w * 0.75);
    albedo = mix(albedo, vec3(0.84, 0.88, 0.95), smoothstep(0.55, 0.90, N.y) * snow_w * 0.85);

    vec3 sun_L = safe_norm3(ubo.sun_dir_int.xyz, vec3(0.0, 1.0, 0.0));
    float shadow = sample_csm_shadow(in_rel_pos, N, sun_L);
    float ndl = max(dot(N, sun_L), 0.0);
    vec3 Lo = (albedo / PI) * ubo.sun_col_amb.rgb * ubo.sun_dir_int.w * ndl * shadow;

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
            Lo += (albedo / PI) * lgt.col_int.rgb * lgt.col_int.w * att * max(dot(N, L), 0.0);
        }
    }

    float hemi = N.y * 0.5 + 0.5;
    vec3 sky_env = mix(ubo.sky_horizon_cnt.rgb * 0.35, ubo.sky_zenith_exp.rgb, hemi);
    vec3 amb = (sky_env + ubo.amb_col_fog_start.rgb) * ubo.sun_col_amb.w * albedo;
    vec3 color = amb + Lo;

    float dist = length(in_rel_pos);
    float fog_d = max(dist - ubo.amb_col_fog_start.w, 0.0);
    float height_factor = exp(-max(ubo.cam_world_time.y + in_rel_pos.y, 0.0) * 0.015);
    float fog_amt = 1.0 - exp(-fog_d * ubo.fog_col_density.w * (0.4 + 0.6 * height_factor));
    color = mix(color, ubo.fog_col_density.rgb, clamp(fog_amt, 0.0, 1.0));

    out_hdr = vec4(color, 1.0);
}
