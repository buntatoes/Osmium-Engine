// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 buntatoes
// Reusable GLSL snippet for box-projected local reflection probes.
// Matches ProbeGpuEntry (64B) and ProbeBlockGpuUbo (1040B) in
// native/h_engine/reflection_probes.hln byte-for-byte.
//
// Default descriptor bindings append cleanly to the existing global set 0
// (bindings 0..7 are already occupied by FrameUBO3D through u_skybox_tex).
// Override RP_PROBE_SET / RP_PROBE_UBO_BINDING / RP_PROBE_TEX_BINDING before
// #include, or define RP_SKIP_PROBE_BINDINGS if declaring them externally.

#ifndef RP_MAX_PROBES
#define RP_MAX_PROBES 16
#endif

#ifndef RP_PROBE_SET
#define RP_PROBE_SET 0
#endif

#ifndef RP_PROBE_UBO_BINDING
#define RP_PROBE_UBO_BINDING 8
#endif

#ifndef RP_PROBE_TEX_BINDING
#define RP_PROBE_TEX_BINDING 9
#endif

struct ProbeGpuEntry {
    vec4 pos_blend;    // xyz = capture_pos, w = blend_dist
    vec4 box_min_prio; // xyz = box_min,     w = priority
    vec4 box_max_imp;  // xyz = box_max,     w = importance
    vec4 meta;         // x = layer_idx, y = ready (1.0), z = max_mip_lod, w = tod_last_baked
};

#ifndef RP_SKIP_PROBE_BINDINGS
layout(set = RP_PROBE_SET, binding = RP_PROBE_UBO_BINDING, std140) uniform ProbeBlockUBO {
    vec4 header; // x = probe_count, y = max_mip_lod, z = intensity, w = sky_fallback_enabled
    ProbeGpuEntry probes[RP_MAX_PROBES];
} u_probe_ubo;

layout(set = RP_PROBE_SET, binding = RP_PROBE_TEX_BINDING) uniform samplerCubeArray u_probe_cubes;
#endif

const float RP_AXIS_EPS = 1e-6;
const float RP_DIR_EPS_SQ = 1e-12;
const float RP_HIT_EPS = 1e-5;
const float RP_MISS_BOUND = 1e29;
const float RP_INF_SLAB = 1e30;
const float RP_WEIGHT_EPS = 1e-5;

vec3 probe_safe_norm(vec3 v, vec3 fallback) {
    float l2 = dot(v, v);
    if (!(l2 > RP_DIR_EPS_SQ) || isnan(l2) || isinf(l2)) {
        return fallback;
    }
    vec3 n = v * inversesqrt(l2);
    if (any(isnan(n)) || any(isinf(n))) {
        return fallback;
    }
    return n;
}

// Parallax-corrected box projection via exact ray-AABB slab intersection.
// Handles rays originating inside or slightly outside [bmin, bmax],
// axis-parallel zero-component rays, degenerate boxes, and NaN/Inf safety.
vec3 probe_box_project(vec3 world_pos, vec3 R, vec3 probe_pos, vec3 bmin, vec3 bmax) {
    vec3 r = probe_safe_norm(R, vec3(0.0, 1.0, 0.0));
    if (any(isnan(world_pos)) || any(isinf(world_pos)) ||
        any(isnan(probe_pos)) || any(isinf(probe_pos)) ||
        any(isnan(bmin)) || any(isinf(bmin)) ||
        any(isnan(bmax)) || any(isinf(bmax))) {
        return r;
    }

    vec3 lo = min(bmin, bmax);
    vec3 hi = max(bmin, bmax);

    float t_enter = -RP_INF_SLAB;
    float t_exit = RP_INF_SLAB;
    bool missed = false;

    if (abs(r.x) > RP_AXIS_EPS) {
        float inv_x = 1.0 / r.x;
        float tx0 = (lo.x - world_pos.x) * inv_x;
        float tx1 = (hi.x - world_pos.x) * inv_x;
        t_enter = max(t_enter, min(tx0, tx1));
        t_exit = min(t_exit, max(tx0, tx1));
    } else if (world_pos.x < lo.x || world_pos.x > hi.x) {
        missed = true;
    }

    if (abs(r.y) > RP_AXIS_EPS) {
        float inv_y = 1.0 / r.y;
        float ty0 = (lo.y - world_pos.y) * inv_y;
        float ty1 = (hi.y - world_pos.y) * inv_y;
        t_enter = max(t_enter, min(ty0, ty1));
        t_exit = min(t_exit, max(ty0, ty1));
    } else if (world_pos.y < lo.y || world_pos.y > hi.y) {
        missed = true;
    }

    if (abs(r.z) > RP_AXIS_EPS) {
        float inv_z = 1.0 / r.z;
        float tz0 = (lo.z - world_pos.z) * inv_z;
        float tz1 = (hi.z - world_pos.z) * inv_z;
        t_enter = max(t_enter, min(tz0, tz1));
        t_exit = min(t_exit, max(tz0, tz1));
    } else if (world_pos.z < lo.z || world_pos.z > hi.z) {
        missed = true;
    }

    if (missed || !(t_exit > RP_HIT_EPS) || t_exit < t_enter ||
        t_exit >= RP_MISS_BOUND || isnan(t_exit) || isinf(t_exit)) {
        return r;
    }

    vec3 hit_pos = world_pos + r * t_exit;
    return probe_safe_norm(hit_pos - probe_pos, r);
}

// Smooth cubic Hermite falloff inside [bmin, bmax].
// Returns 0.0 outside or on the boundary and 1.0 at >= blend_dist inside.
float probe_blend_weight(vec3 world_pos, vec3 bmin, vec3 bmax, float blend_dist) {
    if (any(isnan(world_pos)) || any(isinf(world_pos)) ||
        any(isnan(bmin)) || any(isinf(bmin)) ||
        any(isnan(bmax)) || any(isinf(bmax)) ||
        isnan(blend_dist) || isinf(blend_dist)) {
        return 0.0;
    }

    vec3 lo = min(bmin, bmax);
    vec3 hi = max(bmin, bmax);
    vec3 d_lo = world_pos - lo;
    vec3 d_hi = hi - world_pos;
    float dx = min(d_lo.x, d_hi.x);
    float dy = min(d_lo.y, d_hi.y);
    float dz = min(d_lo.z, d_hi.z);
    float d_in = min(dx, min(dy, dz));
    if (!(d_in > 0.0)) {
        return 0.0;
    }
    if (!(blend_dist > RP_WEIGHT_EPS)) {
        return 1.0;
    }
    float t = clamp(d_in / blend_dist, 0.0, 1.0);
    return t * t * (3.0 - 2.0 * t);
}

bool probe_candidate_beats(
    float prio, float rw, float imp,
    int best_idx, float best_prio, float best_rw, float best_imp
) {
    if (best_idx < 0) return true;
    if (abs(prio - best_prio) > 0.25) return prio > best_prio;
    if (abs(rw - best_rw) > RP_WEIGHT_EPS) return rw > best_rw;
    return imp > best_imp;
}

void probe_select_top2(
    vec3 world_pos,
    out int idx0,
    out int idx1,
    out float w0,
    out float w1,
    out float sky_w
) {
    idx0 = -1;
    idx1 = -1;
    float prio0 = -1e9;
    float prio1 = -1e9;
    float rw0 = 0.0;
    float rw1 = 0.0;
    float imp0 = 0.0;
    float imp1 = 0.0;

    int count = clamp(int(u_probe_ubo.header.x + 0.5), 0, RP_MAX_PROBES);
    for (int i = 0; i < count; ++i) {
        ProbeGpuEntry p = u_probe_ubo.probes[i];
        if (p.meta.y < 0.5) continue;

        float rw = probe_blend_weight(world_pos, p.box_min_prio.xyz, p.box_max_imp.xyz, p.pos_blend.w);
        if (!(rw > RP_WEIGHT_EPS)) continue;

        float pr = p.box_min_prio.w;
        float im = p.box_max_imp.w;
        if (probe_candidate_beats(pr, rw, im, idx0, prio0, rw0, imp0)) {
            idx1 = idx0;
            prio1 = prio0;
            rw1 = rw0;
            imp1 = imp0;
            idx0 = i;
            prio0 = pr;
            rw0 = rw;
            imp0 = im;
        } else if (probe_candidate_beats(pr, rw, im, idx1, prio1, rw1, imp1)) {
            idx1 = i;
            prio1 = pr;
            rw1 = rw;
            imp1 = im;
        }
    }

    if (idx0 < 0) {
        w0 = 0.0;
        w1 = 0.0;
        sky_w = 1.0;
        return;
    }

    if (idx1 < 0) {
        w0 = clamp(rw0, 0.0, 1.0);
        w1 = 0.0;
        sky_w = max(0.0, 1.0 - w0);
        return;
    }

    if (prio0 > prio1 + 0.25) {
        w0 = clamp(rw0, 0.0, 1.0);
        w1 = clamp((1.0 - w0) * rw1, 0.0, 1.0 - w0);
    } else {
        float raw_sum = rw0 + rw1;
        float cov = clamp(raw_sum, 0.0, 1.0);
        if (raw_sum > RP_WEIGHT_EPS) {
            w0 = cov * (rw0 / raw_sum);
            w1 = clamp(cov - w0, 0.0, 1.0 - w0);
        } else {
            w0 = 0.0;
            w1 = 0.0;
        }
    }
    sky_w = max(0.0, 1.0 - w0 - w1);
}

// Blends up to 2 box-projected local reflection probes plus skybox fallback.
// Uses explicit textureLod exclusively so dynamic branching never triggers
// undefined implicit screen-space derivatives.
vec3 probe_sample_blended(vec3 world_pos, vec3 R, float roughness, vec3 sky_fallback) {
    int idx0;
    int idx1;
    float w0;
    float w1;
    float sky_w;
    probe_select_top2(world_pos, idx0, idx1, w0, w1, sky_w);

    float rough = clamp(roughness, 0.0, 1.0);
    float global_inten = max(u_probe_ubo.header.z, 0.0);
    vec3 sky_term = (u_probe_ubo.header.w >= 0.5) ? (max(sky_fallback, vec3(0.0)) * sky_w) : vec3(0.0);
    vec3 accum = sky_term;

    if (idx0 >= 0 && w0 > RP_WEIGHT_EPS) {
        ProbeGpuEntry p0 = u_probe_ubo.probes[idx0];
        vec3 dir0 = probe_box_project(world_pos, R, p0.pos_blend.xyz, p0.box_min_prio.xyz, p0.box_max_imp.xyz);
        float lod0 = rough * max(p0.meta.z, 0.0);
        vec3 c0 = max(textureLod(u_probe_cubes, vec4(dir0, p0.meta.x), lod0).rgb, vec3(0.0));
        if (!any(isnan(c0)) && !any(isinf(c0))) {
            accum += c0 * (w0 * global_inten);
        }
    }

    if (idx1 >= 0 && w1 > RP_WEIGHT_EPS) {
        ProbeGpuEntry p1 = u_probe_ubo.probes[idx1];
        vec3 dir1 = probe_box_project(world_pos, R, p1.pos_blend.xyz, p1.box_min_prio.xyz, p1.box_max_imp.xyz);
        float lod1 = rough * max(p1.meta.z, 0.0);
        vec3 c1 = max(textureLod(u_probe_cubes, vec4(dir1, p1.meta.x), lod1).rgb, vec3(0.0));
        if (!any(isnan(c1)) && !any(isinf(c1))) {
            accum += c1 * (w1 * global_inten);
        }
    }

    return accum;
}
