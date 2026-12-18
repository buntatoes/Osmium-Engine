#version 450

layout(location = 0) out vec2 out_ndc;

void main() {
    vec2 verts[3] = vec2[](
        vec2(-1.0, -1.0),
        vec2( 3.0, -1.0),
        vec2(-1.0,  3.0)
    );
    out_ndc = verts[gl_VertexIndex];
    gl_Position = vec4(out_ndc, 0.99999, 1.0);
}
