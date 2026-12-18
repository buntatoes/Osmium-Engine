#version 450

layout(set = 0, binding = 0) uniform sampler2D u_hdr_scene;
layout(set = 0, binding = 1) uniform sampler2D u_bloom_blur;
layout(set = 0, binding = 2) uniform sampler2D u_depth_tex;

layout(push_constant) uniform TonemapPush {
    vec4 params0;    // x = exposure, y = bloom_intensity, z = ssao_radius, w = ssao_strength
    vec4 params1;    // x = near_z, y = far_z, z = ssao_enabled, w = underwater_factor
    vec4 sun_screen; // xy = sun screen UV, z = sun visibility [0..1], w = viewport aspect
    vec4 post_fx;    // x = tan(fov_y * 0.5), y = god_ray_strength, z = ssr_strength, w = rain_wetness
    vec4 sun_view;   // xyz = sun dir in view space (+X right, +Y up, +Z forward), w = contact_shadow_strength
} pc;

layout(location = 0) in vec2 in_uv;
layout(location = 0) out vec4 out_color;

vec3 aces_filmic(vec3 x) {
    const float a = 2.51;
    const float b = 0.03;
    const float c = 2.43;
    const float d = 0.59;
    const float e = 0.14;
    return clamp((x * (a * x + b)) / (x * (c * x + d) + e), 0.0, 1.0);
}

float interleaved_noise(vec2 p) {
    return fract(52.9829189 * fract(dot(p, vec2(0.06711056, 0.00583715))));
}

float linearize_depth(float d, float near_z, float far_z) {
    return (near_z * far_z) / max(far_z - d * (far_z - near_z), 1e-4);
}

vec3 view_pos_from_uv(vec2 uv, float depth_raw) {
    float near_z = max(pc.params1.x, 0.05);
    float far_z  = max(pc.params1.y, 100.0);
    float z = linearize_depth(depth_raw, near_z, far_z);
    float tan_half = max(pc.post_fx.x, 0.15);
    float aspect = max(pc.sun_screen.w, 0.5);
    vec2 ndc = vec2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
    return vec3(ndc.x * z * tan_half * aspect, ndc.y * z * tan_half, z);
}

vec2 project_view_to_uv(vec3 vp) {
    float tan_half = max(pc.post_fx.x, 0.15);
    float aspect = max(pc.sun_screen.w, 0.5);
    float z = max(vp.z, 0.05);
    float ndc_x = vp.x / (z * tan_half * aspect);
    float ndc_y = vp.y / (z * tan_half);
    return vec2(ndc_x * 0.5 + 0.5, 0.5 - ndc_y * 0.5);
}

float compute_depth_ssao(vec2 uv, float center_d) {
    if (center_d >= 0.9998) return 1.0;
    float near_z = max(pc.params1.x, 0.05);
    float far_z = max(pc.params1.y, 100.0);
    float z0 = linearize_depth(center_d, near_z, far_z);

    vec2 texel = 1.0 / vec2(max(textureSize(u_depth_tex, 0), ivec2(1)));
    float px_rad = clamp((pc.params0.z * 28.0) / max(z0 * 0.25 + 1.0, 1.0), 2.5, 22.0);
    float base_ang = interleaved_noise(gl_FragCoord.xy) * 6.2831853;

    float occ = 0.0;
    const int kTaps = 12;
    for (int i = 0; i < kTaps; ++i) {
        float fi = (float(i) + 0.5) / float(kTaps);
        float ang = base_ang + fi * 23.999632;
        float r = sqrt(fi) * px_rad;
        vec2 suv = clamp(uv + vec2(cos(ang), sin(ang)) * r * texel, vec2(0.001), vec2(0.999));
        float sd = texture(u_depth_tex, suv).r;
        float zs = linearize_depth(sd, near_z, far_z);
        float dz = z0 - zs;
        float range_w = smoothstep(pc.params0.z * 2.2, 0.0, abs(dz));
        if (dz > 0.035 * max(z0 * 0.04, 1.0)) {
            occ += range_w;
        }
    }
    occ = clamp((occ / float(kTaps)) * pc.params0.w * 1.45, 0.0, 0.72);
    return 1.0 - occ;
}

// Engine-Native Screen-Space Contact Shadows (8-step micro-shadow grounding toward sun)
float compute_contact_shadow(vec2 uv, float center_d, float noise) {
    float strength = pc.sun_view.w;
    if (strength <= 0.01 || center_d >= 0.9995) return 1.0;

    float near_z = max(pc.params1.x, 0.05);
    float far_z  = max(pc.params1.y, 100.0);
    vec3 p0 = view_pos_from_uv(uv, center_d);
    if (p0.z > 32.0 || p0.z < 0.25) return 1.0;

    vec3 ldir = normalize(pc.sun_view.xyz);
    const int kSteps = 8;
    float ray_len = mix(0.28, 0.95, clamp(p0.z / 28.0, 0.0, 1.0));
    float step_len = ray_len / float(kSteps);
    vec3 cur = p0 + ldir * (step_len * (0.45 + 0.55 * noise));

    float occ = 0.0;
    for (int i = 0; i < kSteps; ++i) {
        if (cur.z <= near_z || cur.z >= far_z) break;
        vec2 suv = project_view_to_uv(cur);
        if (suv.x <= 0.003 || suv.x >= 0.997 || suv.y <= 0.003 || suv.y >= 0.997) break;
        float sd = texture(u_depth_tex, suv).r;
        float sz = linearize_depth(sd, near_z, far_z);
        float diff = cur.z - sz;
        if (diff > 0.025 && diff < 0.34) {
            occ = max(occ, 1.0 - (float(i) / float(kSteps)) * 0.45);
            break;
        }
        cur += ldir * step_len;
    }
    float dist_fade = smoothstep(32.0, 18.0, p0.z);
    return 1.0 - occ * strength * dist_fade * 0.42;
}

// Engine-Native Screen-Space Reflections (SSR) with rain-wetness horizontal mirror boost
vec3 compute_ssr(vec2 uv, float center_d, vec3 base_hdr, float noise) {
    float rain_w = clamp(pc.post_fx.w, 0.0, 1.0);
    float ssr_str = pc.post_fx.z * (1.0 + rain_w * 0.72);
    if (ssr_str <= 0.01 || center_d >= 0.9996) return vec3(0.0);
    vec2 texel = 1.0 / vec2(max(textureSize(u_depth_tex, 0), ivec2(1)));
    vec3 p0 = view_pos_from_uv(uv, center_d);
    if (p0.z > 85.0 || p0.z < 0.35) return vec3(0.0);

    float dR = texture(u_depth_tex, clamp(uv + vec2(texel.x, 0.0), vec2(0.001), vec2(0.999))).r;
    float dL = texture(u_depth_tex, clamp(uv - vec2(texel.x, 0.0), vec2(0.001), vec2(0.999))).r;
    float dU = texture(u_depth_tex, clamp(uv - vec2(0.0, texel.y), vec2(0.001), vec2(0.999))).r;
    float dD = texture(u_depth_tex, clamp(uv + vec2(0.0, texel.y), vec2(0.001), vec2(0.999))).r;

    vec3 pX = (abs(dR - center_d) < abs(dL - center_d))
        ? (view_pos_from_uv(uv + vec2(texel.x, 0.0), dR) - p0)
        : (p0 - view_pos_from_uv(uv - vec2(texel.x, 0.0), dL));
    vec3 pY = (abs(dU - center_d) < abs(dD - center_d))
        ? (view_pos_from_uv(uv - vec2(0.0, texel.y), dU) - p0)
        : (p0 - view_pos_from_uv(uv + vec2(0.0, texel.y), dD));

    vec3 n = normalize(cross(pX, pY));
    if (dot(n, -p0) < 0.0) n = -n;

    vec3 V = normalize(-p0);
    float ndv = clamp(dot(n, V), 0.0, 1.0);
    float fresnel = 0.05 + 0.95 * pow(1.0 - ndv, 4.0);
    float horiz = smoothstep(0.45, 0.92, abs(n.y));
    float refl_weight = ssr_str * mix(0.24, 0.92, horiz) * fresnel;
    if (refl_weight < 0.025) return vec3(0.0);

    vec3 R = normalize(reflect(-V, n));
    if (R.z < -0.25) return vec3(0.0);

    float near_z = max(pc.params1.x, 0.05);
    float far_z  = max(pc.params1.y, 100.0);
    float step_len = mix(0.32, 1.15, clamp(p0.z / 45.0, 0.0, 1.0));
    vec3 ray_p = p0 + n * 0.05 + R * (step_len * (0.4 + 0.6 * noise));
    vec3 prev_p = p0;

    bool hit = false;
    vec2 hit_uv = uv;
    const int kSteps = 22;
    for (int i = 0; i < kSteps; ++i) {
        if (ray_p.z <= near_z || ray_p.z >= far_z) break;
        vec2 suv = project_view_to_uv(ray_p);
        if (suv.x <= 0.005 || suv.x >= 0.995 || suv.y <= 0.005 || suv.y >= 0.995) break;

        float sd = texture(u_depth_tex, suv).r;
        float scene_z = linearize_depth(sd, near_z, far_z);
        float diff = ray_p.z - scene_z;
        float thick = max(0.38, step_len * 1.35);
        if (diff > 0.02 && diff < thick && sd < 0.9997) {
            vec3 lo = prev_p;
            vec3 hi = ray_p;
            for (int b = 0; b < 3; ++b) {
                vec3 mid = 0.5 * (lo + hi);
                vec2 muv = project_view_to_uv(mid);
                float mz = linearize_depth(texture(u_depth_tex, clamp(muv, vec2(0.002), vec2(0.998))).r, near_z, far_z);
                if (mid.z > mz) hi = mid; else lo = mid;
            }
            hit_uv = project_view_to_uv(hi);
            hit = true;
            break;
        }
        prev_p = ray_p;
        step_len *= 1.09;
        ray_p += R * step_len;
    }

    if (!hit) return vec3(0.0);
    vec2 edge = smoothstep(vec2(0.0), vec2(0.10), hit_uv) * smoothstep(vec2(0.0), vec2(0.10), vec2(1.0) - hit_uv);
    float fade = edge.x * edge.y * smoothstep(85.0, 35.0, p0.z);
    vec3 refl_hdr = min(texture(u_hdr_scene, hit_uv).rgb, vec3(6.0));
    float base_luma = dot(base_hdr, vec3(0.299, 0.587, 0.114));
    float dark_boost = mix(1.20, 0.65, clamp(base_luma * 0.7, 0.0, 1.0));
    return refl_hdr * (refl_weight * fade * dark_boost);
}

// Engine-Native Screen-Space Volumetric Sun God-Rays (Crepuscular Light Shafts)
vec3 compute_god_rays(vec2 uv, float noise) {
    float sun_vis = pc.sun_screen.z;
    float strength = pc.post_fx.y * sun_vis;
    if (strength <= 0.005) return vec3(0.0);

    vec2 sun_uv = pc.sun_screen.xy;
    vec2 delta = (uv - sun_uv);
    float dist_sun = length(delta * vec2(max(pc.sun_screen.w, 1.0), 1.0));
    if (dist_sun > 1.85) return vec3(0.0);

    const int kRaySamples = 24;
    vec2 step_uv = delta * (0.92 / float(kRaySamples));
    vec2 cur_uv = uv - step_uv * noise;

    float decay = 0.945;
    float weight = 1.0;
    vec3 accum = vec3(0.0);
    for (int i = 0; i < kRaySamples; ++i) {
        cur_uv -= step_uv;
        if (cur_uv.x >= 0.0 && cur_uv.x <= 1.0 && cur_uv.y >= 0.0 && cur_uv.y <= 1.0) {
            float d = texture(u_depth_tex, cur_uv).r;
            if (d >= 0.9992) {
                vec3 sky_c = min(texture(u_hdr_scene, cur_uv).rgb, vec3(3.5));
                accum += sky_c * weight;
            }
        }
        weight *= decay;
    }

    float radial_falloff = exp(-dist_sun * 1.45);
    vec3 sun_tint = vec3(1.00, 0.90, 0.72);
    return (accum / float(kRaySamples)) * sun_tint * (strength * radial_falloff * 1.35);
}

vec3 sample_cinematic_bloom(vec2 uv) {
    vec2 texel = 1.0 / vec2(max(textureSize(u_bloom_blur, 0), ivec2(1)));
    vec3 core = texture(u_bloom_blur, uv).rgb;
    vec3 halo =
        texture(u_bloom_blur, clamp(uv + vec2( 2.5,  1.5) * texel, vec2(0.002), vec2(0.998))).rgb +
        texture(u_bloom_blur, clamp(uv + vec2(-2.5,  1.5) * texel, vec2(0.002), vec2(0.998))).rgb +
        texture(u_bloom_blur, clamp(uv + vec2( 1.5, -2.5) * texel, vec2(0.002), vec2(0.998))).rgb +
        texture(u_bloom_blur, clamp(uv + vec2(-1.5, -2.5) * texel, vec2(0.002), vec2(0.998))).rgb;
    return core * 0.65 + halo * 0.145;
}

void main() {
    float center_d = texture(u_depth_tex, in_uv).r;
    float noise = interleaved_noise(gl_FragCoord.xy);

    vec3 scene_hdr = texture(u_hdr_scene, in_uv).rgb;
    if (pc.params1.z > 0.5 && pc.params0.w > 0.01) {
        scene_hdr *= compute_depth_ssao(in_uv, center_d);
    }
    scene_hdr *= compute_contact_shadow(in_uv, center_d, noise);

    vec3 ssr_hdr = compute_ssr(in_uv, center_d, scene_hdr, noise);
    vec3 rays_hdr = compute_god_rays(in_uv, noise);
    vec3 bloom_hdr = sample_cinematic_bloom(in_uv) * max(pc.params0.y, 0.0);

    vec3 hdr = (scene_hdr + ssr_hdr + rays_hdr + bloom_hdr) * max(pc.params0.x, 0.1);

    if (pc.params1.w > 0.01) {
        float uw = clamp(pc.params1.w, 0.0, 1.0);
        vec3 uw_tint = vec3(0.06, 0.28, 0.40);
        float caustic = 0.04 * sin(in_uv.x * 38.0 + in_uv.y * 26.0) * sin(in_uv.y * 42.0 - in_uv.x * 19.0);
        hdr = mix(hdr, hdr * vec3(0.45, 0.82, 0.95) + uw_tint + caustic, uw * 0.65);
    }

    vec3 mapped = aces_filmic(hdr);
    vec3 srgb = pow(mapped, vec3(1.0 / 2.2));
    out_color = vec4(srgb, 1.0);
}
