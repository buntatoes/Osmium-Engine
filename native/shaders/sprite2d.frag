#version 450

layout(push_constant) uniform CameraPush {
    mat4 view_proj;
    vec4 flags; // x = unlit_mode
} u_cam;

layout(set = 0, binding = 0) uniform sampler2D u_tex;

layout(std140, set = 0, binding = 2) uniform LightingBuffer {
    vec4 ambient_rgb_int;
    vec4 flags_and_count;     // x = lighting_enabled, y = light_count
    vec4 pos_rad_int[32];     // x, y, radius, intensity
    vec4 col_fall[32];        // r, g, b, falloff
} u_light;

layout(location = 0) in vec2 v_uv;
layout(location = 1) in vec4 v_color;
layout(location = 2) in vec2 v_world_pos;

layout(location = 0) out vec4 out_color;

void main() {
    vec4 texel = texture(u_tex, v_uv);
    vec4 final_col = texel * v_color;
    if (final_col.a < 0.004) {
        discard;
    }

    if (u_cam.flags.x < 0.5 && u_light.flags_and_count.x > 0.5) {
        vec3 light_sum = u_light.ambient_rgb_int.rgb * u_light.ambient_rgb_int.w;
        int count = int(u_light.flags_and_count.y + 0.5);
        for (int i = 0; i < 32; ++i) {
            if (i >= count) {
                break;
            }
            vec4 pr = u_light.pos_rad_int[i];
            vec4 cf = u_light.col_fall[i];
            float rad = max(pr.z, 0.001);
            float dist = length(pr.xy - v_world_pos);
            if (dist < rad) {
                float norm_d = clamp(1.0 - (dist / rad), 0.0, 1.0);
                float atten = pow(norm_d, max(cf.w, 0.25));
                light_sum += cf.rgb * (pr.w * atten);
            }
        }
        final_col.rgb *= light_sum;
    }

    out_color = final_col;
}
