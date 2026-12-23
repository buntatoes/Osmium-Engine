#version 450

// SPDX-License-Identifier: Apache-2.0
// Flat silhouette outline fragment shader for Osmium Engine's inverted-hull
// outline pass (supports hit-flash tint via extra_params.z).
// Paired with outline3d.vert; MIT attribution for Godot Engine 4 grow-outline
// convention is recorded in THIRD_PARTY_LICENSES.md.

struct GpuObject3D {
    mat4 model;
    vec4 base_color;
    vec4 emissive_color;
    vec4 pbr_params;
    vec4 extra_params;
};

layout(set = 0, binding = 1, std430) readonly buffer ObjectsSSBO {
    GpuObject3D objects[];
};

layout(location = 0) flat in uint in_inst_id;
layout(location = 0) out vec4 out_color;

void main() {
    GpuObject3D obj = objects[in_inst_id];
    float flash_amt = clamp(obj.extra_params.z, 0.0, 1.0);
    vec3 outline_rgb = vec3(0.04, 0.04, 0.06);
    vec3 flash_rgb = (dot(obj.emissive_color.rgb, obj.emissive_color.rgb) > 0.01)
                   ? obj.emissive_color.rgb
                   : vec3(1.0, 0.92, 0.85);
    out_color = vec4(mix(outline_rgb, flash_rgb, flash_amt), obj.base_color.a);
}
