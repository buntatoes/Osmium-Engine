#version 450

struct GpuObject3D {
    mat4 model;
    vec4 base_color;
    vec4 emissive_color;
    vec4 pbr_params;
    vec4 extra_params;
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
} ubo;

layout(set = 0, binding = 1, std430) readonly buffer ObjectsSSBO {
    GpuObject3D objects[];
};

layout(location = 0) in vec3 in_rel_pos;
layout(location = 1) in vec2 in_world_xz;
layout(location = 2) in vec2 in_uv;
layout(location = 3) in float in_wave_h;
layout(location = 4) flat in uint in_inst_id;

layout(location = 0) out vec4 out_hdr;

void main() {
    GpuObject3D obj = objects[in_inst_id];
    float t = ubo.cam_world_time.w;
    vec2 p = in_world_xz;

    float dx =
        cos(p.x * 0.42 + t * 1.65) * 0.055 +
        cos(p.x * 1.35 - p.y * 0.85 + t * 2.4) * 0.045 +
        sin(p.x * 2.9 + p.y * 2.1 - t * 3.1) * 0.028;
    float dz =
        -sin(p.y * 0.54 - t * 1.35) * 0.055 +
        sin(p.y * 1.45 + p.x * 0.72 + t * 2.2) * 0.045 +
        cos(p.y * 3.1 - p.x * 1.9 + t * 2.8) * 0.028;
    vec3 N = normalize(vec3(-dx, 1.0, -dz));

    vec3 V = normalize(-in_rel_pos);
    vec3 L = normalize(ubo.sun_dir_int.xyz);
    vec3 R = reflect(-V, N);

    float ndotv = max(dot(N, V), 0.0);
    float fresnel = 0.04 + 0.96 * pow(1.0 - ndotv, 5.0);

    float refl_y = clamp(R.y * 0.5 + 0.5, 0.0, 1.0);
    vec3 sky_refl = mix(ubo.sky_horizon_cnt.rgb, ubo.sky_zenith_exp.rgb, pow(refl_y, 0.72));
    float spec_broad = pow(max(dot(R, L), 0.0), 48.0) * 0.45;
    float spec_glint = pow(max(dot(R, L), 0.0), 256.0) * 2.8;
    vec3 sun_spec = ubo.sun_col_amb.rgb * ubo.sun_dir_int.w * (spec_broad + spec_glint);

    vec3 deep_col = obj.base_color.rgb * vec3(0.18, 0.42, 0.58);
    vec3 shallow_col = obj.base_color.rgb * vec3(0.32, 0.76, 0.82);
    float edge_dist = min(min(in_uv.x, 1.0 - in_uv.x), min(in_uv.y, 1.0 - in_uv.y));
    float shallow_t = smoothstep(0.16, 0.0, edge_dist);
    vec3 water_body = mix(deep_col, shallow_col, shallow_t * 0.75 + clamp(in_wave_h * 2.0 + 0.35, 0.0, 0.45));
    water_body *= (ubo.amb_col_fog_start.rgb * ubo.sun_col_amb.w * 0.65 + ubo.sun_col_amb.rgb * max(dot(N, L), 0.25) * ubo.sun_dir_int.w * 0.45);

    float foam_wave = sin(edge_dist * 46.0 - t * 3.4 + sin(p.x * 1.1 + p.y * 1.1) * 2.2) * 0.5 + 0.5;
    float shore_foam = smoothstep(0.055, 0.008, edge_dist) * (0.55 + 0.45 * foam_wave);
    float crest_foam = smoothstep(0.135, 0.20, in_wave_h) * 0.45;
    float foam = clamp(shore_foam + crest_foam, 0.0, 1.0);
    vec3 foam_col = mix(vec3(0.82, 0.93, 0.98), vec3(1.0), 0.6) * (0.45 + 0.55 * max(ubo.sun_dir_int.w, 0.25));

    vec3 col = mix(water_body, sky_refl, clamp(fresnel * 0.88, 0.08, 0.92)) + sun_spec;
    col = mix(col, foam_col, foam * 0.82);

    float dist = length(in_rel_pos);
    float fog_d = ubo.fog_col_density.w;
    if (fog_d > 1e-6 && dist > ubo.amb_col_fog_start.w) {
        float f = 1.0 - exp(-pow((dist - ubo.amb_col_fog_start.w) * fog_d, 1.35));
        col = mix(col, ubo.fog_col_density.rgb, clamp(f, 0.0, 0.92));
    }

    float alpha = clamp(mix(0.68, 0.95, fresnel) + foam * 0.35, 0.58, 0.98);
    out_hdr = vec4(col, alpha);
}
