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
    vec4 fsr_vp; // xy = scaled viewport, zw = full attachment extent
    mat4 spot_vp[4];
    vec4 skybox_params;
} ubo;

layout(set = 1, binding = 0) uniform sampler2D u_depth_tex;

layout(location = 0) in vec2 in_uv;      // [-1, 1]
layout(location = 1) in vec4 in_color;   // linear HDR rgb, a
layout(location = 2) in vec4 in_params;  // x=kind, y=life_t, z=stretch, w=softness
layout(location = 3) in vec3 in_rel_pos; // camera-relative world pos
layout(location = 4) flat in uint in_seed;

layout(location = 0) out vec4 out_hdr;

vec3 safe_norm3(vec3 v, vec3 fallback) {
    float l2 = dot(v, v);
    return (l2 > 1e-10) ? (v * inversesqrt(l2)) : fallback;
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

float fbm3(vec2 p) {
    float v = 0.0;
    float a = 0.55;
    for (int i = 0; i < 3; ++i) {
        v += a * noise2(p);
        p = p * 2.07 + vec2(13.1, 7.7);
        a *= 0.48;
    }
    return v;
}

void main() {
    // Depth occlusion + soft-particle depth fading against opaque scene depth buffer
    vec2 vp_full = max(ubo.fsr_vp.zw, vec2(1.0));
    vec2 vp_scaled = max(ubo.fsr_vp.xy, vec2(1.0));
    vec2 suv = gl_FragCoord.xy / vp_full;
    float scene_depth = texture(u_depth_tex, suv).r;
    if (gl_FragCoord.z >= scene_depth) discard;

    float depth_fade = 1.0;
    float softness = in_params.w;
    if (softness > 0.005 && scene_depth < 0.9998) {
        vec2 ndc = (gl_FragCoord.xy / vp_scaled) * 2.0 - 1.0;
        vec4 sclip = vec4(ndc, scene_depth, 1.0);
        vec4 swp = ubo.inv_view_proj_rot * sclip;
        vec3 scene_rel = swp.xyz / max(abs(swp.w), 1e-5);
        float scene_dist = length(scene_rel);
        float frag_dist = length(in_rel_pos);
        depth_fade = smoothstep(0.0, softness, scene_dist - frag_dist);
        if (depth_fade <= 0.004) discard;
    }

    float r = length(in_uv);
    if (r > 1.0) discard;

    int kind = int(in_params.x + 0.5);
    float life_t = clamp(in_params.y, 0.0, 1.0);
    float seed = float(in_seed % 251u) * 1.73;
    float t_anim = ubo.cam_world_time.w;

    vec3 col = in_color.rgb;
    float mask = 0.0;

    if (kind == 0) {
        // SoftGlow: bright radial HDR energy/ember/magic orb
        float core = exp(-r * r * 6.5);
        float halo = pow(max(clamp(1.0 - r, 0.0, 1.0), 1e-6), 2.2) * 0.55;
        mask = clamp(core + halo, 0.0, 1.0);
        col *= (0.75 + core * 1.35);
    } else if (kind == 1) {
        // SmokeCloud: volumetric FBM billowing puff with directional sun shading
        float n = fbm3(in_uv * 2.1 + vec2(seed, -life_t * 1.15));
        float edge = 1.0 - smoothstep(0.22, 0.98, r + (n - 0.5) * 0.42);
        vec3 sun_neg = safe_norm3(-ubo.sun_dir_int.xyz, vec3(0.0, -1.0, 0.0));
        float fake_lit = clamp(0.55 + 0.45 * dot(normalize(vec3(in_uv, 0.65)), sun_neg), 0.25, 1.15);
        col = col * (ubo.amb_col_fog_start.rgb * 0.65 + ubo.sun_col_amb.rgb * fake_lit * 0.65);
        mask = edge * (0.68 + 0.32 * n);
    } else if (kind == 2) {
        // Flame: turbulent rising fire tongue with hot white-gold core
        vec2 fuv = in_uv * vec2(1.35, 1.05) + vec2(seed, -t_anim * 2.8 - life_t * 1.8);
        float turb = fbm3(fuv * 2.4);
        float shape = 1.0 - smoothstep(0.18, 0.96, r + (turb - 0.52) * 0.48);
        float hot = (1.0 - smoothstep(0.0, 0.52, r)) * (1.0 - life_t * 0.7);
        col = mix(col, col * 1.65 + vec3(1.8, 1.35, 0.55), hot * 0.65);
        mask = shape;
    } else if (kind == 3) {
        // SparkStreak: razor-sharp bright core + soft glowing streak tail
        float dx = abs(in_uv.x);
        float dy = abs(in_uv.y);
        float core = exp(-dx * dx * 18.0) * (1.0 - smoothstep(0.25, 1.0, dy));
        float glow = (1.0 - smoothstep(0.0, 1.0, r)) * 0.35;
        col *= (0.85 + core * 1.6);
        mask = clamp(core + glow, 0.0, 1.0);
    } else if (kind == 4) {
        // BloodDroplet: organic wet crimson splatter blob + subtle gloss highlight
        float n = noise2(in_uv * 3.8 + seed);
        float blob = 1.0 - smoothstep(0.32, 0.88, r + (n - 0.5) * 0.34);
        float sheen = (1.0 - smoothstep(0.0, 0.36, length(in_uv - vec2(-0.22, 0.24)))) * 0.22;
        col = col * (0.78 + 0.35 * (1.0 - r)) + vec3(0.45, 0.14, 0.14) * sheen;
        mask = blob;
    } else if (kind == 5) {
        // RingWave: expanding shockwave / ripple ring
        float ring_r = 0.78;
        float thickness = mix(0.24, 0.10, life_t);
        float d = abs(r - ring_r);
        mask = 1.0 - smoothstep(0.0, thickness, d);
        mask *= (1.0 - smoothstep(0.88, 1.0, r));
    } else if (kind == 6) {
        // DustMote: tiny soft atmospheric speck
        mask = pow(max(clamp(1.0 - r, 0.0, 1.0), 1e-6), 1.8) * (0.7 + 0.3 * sin(t_anim * 2.5 + seed));
    } else {
        // DebrisChunk (kind == 7): faceted spinning chunk with crisp silhouette & sun lighting
        float ang = atan(in_uv.y, in_uv.x);
        float facet = 0.68 + 0.24 * cos(ang * 5.0 + seed);
        if (r > facet) discard;
        vec3 nrm = normalize(vec3(in_uv * 1.2, sqrt(max(0.05, 1.0 - r * r))));
        vec3 sun_neg = safe_norm3(-ubo.sun_dir_int.xyz, vec3(0.0, -1.0, 0.0));
        float ndl = clamp(dot(nrm, sun_neg) * 0.55 + 0.45, 0.25, 1.0);
        col *= ndl;
        mask = 1.0 - smoothstep(facet - 0.08, facet, r);
    }

    float alpha = clamp(in_color.a * mask * depth_fade, 0.0, 1.0);
    if (alpha <= 0.004) discard;

    // Gentle distance fog blend on alpha particles so they integrate into outdoor haze
    float fog_dens = ubo.fog_col_density.w;
    if (fog_dens > 0.0001) {
        float dist = length(in_rel_pos);
        float fog_f = 1.0 - exp(-max(0.0, dist - ubo.amb_col_fog_start.w) * fog_dens);
        col = mix(col, ubo.fog_col_density.rgb, clamp(fog_f * 0.65, 0.0, 0.85));
    }

    out_hdr = vec4(col, alpha);
}
