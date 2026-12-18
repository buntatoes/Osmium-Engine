#version 450

struct GpuDecal3D {
    mat4 model;
    mat4 inv_model;
    vec4 color;
    vec4 params;    // x=kind (0=bullet, 1=scorch, 2=splatter, 3=skid, 4=custom), y=fade, z=age, w=softness
    vec4 normal_up; // xyz=projection axis, w=normal_threshold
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

layout(set = 1, binding = 0) uniform sampler2D u_depth_tex;
layout(set = 1, binding = 1, std430) readonly buffer DecalsSSBO {
    GpuDecal3D decals[];
};

layout(location = 0) flat in uint in_decal_idx;
layout(location = 0) out vec4 out_hdr;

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

void main() {
    vec2 vp = max(ubo.tile_params.zw, vec2(1.0));
    vec2 suv = gl_FragCoord.xy / vp;
    float depth = texture(u_depth_tex, suv).r;
    if (depth >= 0.9998) discard;

    // Reconstruct exact camera-relative world position from scene depth
    vec4 clip = vec4(suv * 2.0 - 1.0, depth, 1.0);
    vec4 wp = ubo.inv_view_proj_rot * clip;
    vec3 rel_pos = wp.xyz / max(abs(wp.w), 1e-5);

    GpuDecal3D dec = decals[in_decal_idx];
    vec3 lp = (dec.inv_model * vec4(rel_pos, 1.0)).xyz;
    if (abs(lp.x) > 0.5 || abs(lp.y) > 0.5 || abs(lp.z) > 0.5) discard;

    vec2 uv = lp.xz + 0.5;
    vec2 centered = lp.xz * 2.0; // [-1, 1]
    float r = length(centered);
    float y_fade = 1.0 - smoothstep(0.28, 0.50, abs(lp.y));
    float age = dec.params.z;
    int kind = int(dec.params.x + 0.5);

    vec3 col = dec.color.rgb;
    float alpha = dec.color.a * dec.params.y * y_fade;

    if (kind == 0) {
        // Bullet impact crater: dark bore + chipped concrete/metal star cracks + powder ring
        float ang = atan(centered.y, centered.x);
        float crack = noise2(vec2(ang * 3.5 + float(in_decal_idx) * 1.7, r * 6.0));
        float hole = 1.0 - smoothstep(0.20, 0.34, r);
        float rim = smoothstep(0.24, 0.42, r) * (1.0 - smoothstep(0.45, 0.78 + crack * 0.18, r));
        float soot = (1.0 - smoothstep(0.35, 0.96, r)) * (0.45 + 0.55 * crack);
        vec3 bore_col = vec3(0.015, 0.015, 0.018);
        vec3 rim_col = dec.color.rgb * 0.45 + vec3(0.18, 0.17, 0.16);
        col = mix(rim_col, bore_col, clamp(hole * 1.15, 0.0, 1.0));
        alpha *= clamp(hole * 0.96 + rim * 0.78 + soot * 0.38, 0.0, 0.96);
    } else if (kind == 1) {
        // Explosion scorch crater: ragged carbon soot + hot glowing embers when fresh (< 4.5s)
        float n = noise2(centered * 4.5 + float(in_decal_idx) * 3.1) * 0.65 +
                  noise2(centered * 11.0) * 0.35;
        float blast = 1.0 - smoothstep(0.18, 0.98, r + (n - 0.5) * 0.36);
        vec3 soot_col = vec3(0.02, 0.02, 0.022) * dec.color.rgb;
        float ember_life = clamp(1.0 - age / 4.5, 0.0, 1.0);
        float ember_mask = (1.0 - smoothstep(0.05, 0.52, r)) * smoothstep(0.48, 0.78, n) * ember_life;
        vec3 ember_hdr = vec3(4.5, 1.25, 0.18) * ember_mask;
        col = soot_col + ember_hdr;
        alpha *= clamp(blast * 0.94, 0.0, 0.95);
    } else if (kind == 2) {
        // Organic splatter / oil / paint puddle
        float n = noise2(centered * 5.2 + float(in_decal_idx) * 2.3);
        float mask = 1.0 - smoothstep(0.38, 0.88, r + (n - 0.5) * 0.42);
        alpha *= clamp(mask * 0.90, 0.0, 0.92);
    } else if (kind == 3) {
        // Tire skidmark / dual rubber tread streaks
        float edge_x = 1.0 - smoothstep(0.35, 0.50, abs(lp.x));
        float edge_z = 1.0 - smoothstep(0.38, 0.50, abs(lp.z));
        float tread = 0.65 + 0.35 * sin(uv.x * 44.0) * cos(uv.y * 18.0);
        float gr = noise2(uv * vec2(12.0, 4.0));
        col = vec3(0.025, 0.025, 0.028) * dec.color.rgb;
        alpha *= edge_x * edge_z * tread * (0.55 + 0.45 * gr) * 0.78;
    } else {
        // Soft circular/box generic decal
        float box_fade = (1.0 - smoothstep(0.38, 0.50, abs(lp.x))) * (1.0 - smoothstep(0.38, 0.50, abs(lp.z)));
        alpha *= box_fade;
    }

    if (alpha < 0.015) discard;
    out_hdr = vec4(col, alpha);
}
