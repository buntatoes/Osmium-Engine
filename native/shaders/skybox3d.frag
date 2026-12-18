#version 450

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

layout(location = 0) in vec2 in_ndc;
layout(location = 0) out vec4 out_hdr;

float hash21(vec2 p) {
    p = fract(p * vec2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return fract(p.x * p.y);
}

float noise2d(vec2 p) {
    vec2 i = floor(p);
    vec2 f = fract(p);
    vec2 u = f * f * (3.0 - 2.0 * f);
    float a = hash21(i);
    float b = hash21(i + vec2(1.0, 0.0));
    float c = hash21(i + vec2(0.0, 1.0));
    float d = hash21(i + vec2(1.0, 1.0));
    return mix(mix(a, b, u.x), mix(c, d, u.x), u.y);
}

float fbm_clouds(vec2 p) {
    float v = 0.0;
    float a = 0.52;
    for (int i = 0; i < 4; ++i) {
        v += a * noise2d(p);
        p = p * 2.07 + vec2(13.1, 7.4);
        a *= 0.5;
    }
    return v;
}

void main() {
    vec4 far_pt = ubo.inv_view_proj_rot * vec4(in_ndc, 1.0, 1.0);
    vec3 dir = normalize(far_pt.xyz / max(abs(far_pt.w), 1e-5));
    vec3 sun_dir = normalize(ubo.sun_dir_int.xyz);

    float up = clamp(dir.y, 0.0, 1.0);
    float horizon_t = pow(1.0 - up, 2.6);
    vec3 rayleigh = mix(ubo.sky_zenith_exp.rgb, ubo.sky_horizon_cnt.rgb, horizon_t);

    // Below horizon blends smoothly into muted ground atmospheric bounce
    float below = clamp(-dir.y * 4.0, 0.0, 1.0);
    rayleigh = mix(rayleigh, ubo.fog_col_density.rgb * 0.55, below);

    // Darken sky slightly under heavy rainstorm overcast
    float rain_w = clamp(ubo.weather_params.x, 0.0, 1.0);
    rayleigh = mix(rayleigh, ubo.fog_col_density.rgb * 0.85, rain_w * 0.42);

    // Nighttime starfield (fades in smoothly when sun_intensity is low / sky zenith is dark)
    float star_str = ubo.flags.w * (1.0 - rain_w * 0.85);
    if (star_str > 0.01 && dir.y > 0.03) {
        float sky_luma = dot(ubo.sky_zenith_exp.rgb, vec3(0.299, 0.587, 0.114));
        float night_mask = clamp((0.16 - sky_luma) / 0.14, 0.0, 1.0) * smoothstep(0.03, 0.25, dir.y);
        if (night_mask > 0.01) {
            vec2 star_uv = floor(dir.xz / max(dir.y + 0.15, 0.15) * 140.0);
            float h = hash21(star_uv);
            float twinkle = 0.72 + 0.28 * sin(ubo.cam_world_time.w * 2.5 + h * 40.0);
            float star = smoothstep(0.994, 0.9995, h) * twinkle * night_mask * star_str * 1.4;
            rayleigh += vec3(0.86, 0.92, 1.0) * star;
        }
    }

    // Mie forward sun scatter + crisp solar disc
    float cos_theta = max(dot(dir, sun_dir), 0.0);
    float mie_halo = pow(cos_theta, 12.0) * 0.35 + pow(cos_theta, 96.0) * 0.9;
    float sun_disc = smoothstep(0.99945, 0.99985, dot(dir, sun_dir)) * 18.0 * (1.0 - rain_w * 0.75);

    vec3 sun_col = ubo.sun_col_amb.rgb * max(ubo.sun_dir_int.w, 0.5);
    vec3 color = rayleigh + sun_col * (mie_halo * (1.0 - rain_w * 0.45) + sun_disc);

    // Procedural animated FBM cloud layer projected onto sky dome
    float cloud_cov = max(ubo.flags.y, rain_w * 0.82);
    if (cloud_cov > 0.01 && dir.y > 0.02) {
        float cloud_speed = max(ubo.flags.z, 0.01) * (1.0 + rain_w * 0.65);
        vec2 dome_uv = dir.xz / (dir.y + 0.18) * 1.45;
        dome_uv += vec2(ubo.cam_world_time.w * 0.025 * cloud_speed, ubo.cam_world_time.w * 0.011 * cloud_speed);
        float n = fbm_clouds(dome_uv);
        float thresh = mix(0.76, 0.34, clamp(cloud_cov, 0.0, 1.0));
        float density = smoothstep(thresh, thresh + 0.26, n) * smoothstep(0.02, 0.22, dir.y);
        float silver_lining = pow(cos_theta, 6.0) * 0.45 * (1.0 - rain_w * 0.6);
        vec3 cloud_lit = mix(ubo.sky_horizon_cnt.rgb * 0.65, vec3(1.0), 0.55) * max(ubo.sun_dir_int.w * 0.55, 0.22)
                       + ubo.sun_col_amb.rgb * silver_lining;
        vec3 cloud_dark = ubo.fog_col_density.rgb * mix(0.55, 0.36, rain_w);
        vec3 cloud_col = mix(cloud_dark, cloud_lit, clamp(0.4 + 0.6 * n, 0.0, 1.0));
        color = mix(color, cloud_col, clamp(density * 0.88, 0.0, 0.94));
    }

    out_hdr = vec4(color, 1.0);
}
