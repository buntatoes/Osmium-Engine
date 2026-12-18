#version 450

layout(push_constant) uniform CameraPush {
    mat4 view_proj;
    vec4 flags; // x = unlit_mode (0 = lit if enabled, 1 = always unlit)
} u_cam;

struct SpriteInstance {
    vec4 pos_size;     // xy = center pos, zw = width/height
    vec4 pivot_rot;    // xy = pivot (0..1), z = rotation_rad, w = z_depth
    vec4 uv_rect;      // xy = uv min, zw = uv size
    vec4 color;        // rgba 0..1
};

layout(std430, set = 0, binding = 1) readonly buffer SpriteBuffer {
    SpriteInstance instances[];
} u_sprites;

layout(location = 0) out vec2 v_uv;
layout(location = 1) out vec4 v_color;
layout(location = 2) out vec2 v_world_pos;

void main() {
    const vec2 corners[6] = vec2[6](
        vec2(0.0, 0.0),
        vec2(1.0, 0.0),
        vec2(1.0, 1.0),
        vec2(0.0, 0.0),
        vec2(1.0, 1.0),
        vec2(0.0, 1.0)
    );

    uint vert_id = uint(gl_VertexIndex) % 6u;
    SpriteInstance s = u_sprites.instances[gl_InstanceIndex];
    vec2 corner = corners[vert_id];

    vec2 local = (corner - s.pivot_rot.xy) * s.pos_size.zw;
    float c = cos(s.pivot_rot.z);
    float sn = sin(s.pivot_rot.z);
    vec2 rotated = vec2(local.x * c - local.y * sn, local.x * sn + local.y * c);
    vec2 world = s.pos_size.xy + rotated;

    v_uv = s.uv_rect.xy + vec2(corner.x, 1.0 - corner.y) * s.uv_rect.zw;
    v_color = s.color;
    v_world_pos = world;
    gl_Position = u_cam.view_proj * vec4(world, s.pivot_rot.w, 1.0);
}
