#version 450

layout(location = 0) in vec4 in_color;
layout(location = 0) out vec4 out_hdr;

void main() {
    out_hdr = in_color;
}
