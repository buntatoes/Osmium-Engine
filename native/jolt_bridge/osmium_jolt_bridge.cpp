// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 buntatoes
// Osmium Engine - Jolt Physics 3D C-ABI bridge implementation.
// Wraps upstream Jolt Physics (MIT, third_party/jolt_physics) using
// Godot Engine 4 modules/jolt_physics (MIT) layer-mapping, group-filter,
// 6DOF/SwingTwist joint, and character-controller architecture idioms.

#define OSMIUM_JOLT_BUILD_DLL 1
#include "osmium_jolt_bridge.h"

#include <Jolt/Jolt.h>

#include <Jolt/RegisterTypes.h>
#include <Jolt/Core/Factory.h>
#include <Jolt/Core/JobSystemSingleThreaded.h>
#include <Jolt/Core/JobSystemThreadPool.h>
#include <Jolt/Core/TempAllocator.h>
#include <Jolt/Physics/PhysicsSettings.h>
#include <Jolt/Physics/PhysicsSystem.h>
#include <Jolt/Physics/Body/Body.h>
#include <Jolt/Physics/Body/BodyActivationListener.h>
#include <Jolt/Physics/Body/BodyCreationSettings.h>
#include <Jolt/Physics/Body/BodyFilter.h>
#include <Jolt/Physics/Body/BodyInterface.h>
#include <Jolt/Physics/Body/BodyLock.h>
#include <Jolt/Physics/Body/BodyLockMulti.h>
#include <Jolt/Physics/Character/CharacterVirtual.h>
#include <Jolt/Physics/Collision/CastResult.h>
#include <Jolt/Physics/Collision/CollideShape.h>
#include <Jolt/Physics/Collision/CollisionCollectorImpl.h>
#include <Jolt/Physics/Collision/ContactListener.h>
#include <Jolt/Physics/Collision/EstimateCollisionResponse.h>
#include <Jolt/Physics/Collision/GroupFilter.h>
#include <Jolt/Physics/Collision/NarrowPhaseQuery.h>
#include <Jolt/Physics/Collision/RayCast.h>
#include <Jolt/Physics/Collision/ShapeCast.h>
#include <Jolt/Physics/Collision/Shape/BoxShape.h>
#include <Jolt/Physics/Collision/Shape/CapsuleShape.h>
#include <Jolt/Physics/Collision/Shape/ConvexHullShape.h>
#include <Jolt/Physics/Collision/Shape/CylinderShape.h>
#include <Jolt/Physics/Collision/Shape/HeightFieldShape.h>
#include <Jolt/Physics/Collision/Shape/MeshShape.h>
#include <Jolt/Physics/Collision/Shape/SphereShape.h>
#include <Jolt/Physics/Constraints/DistanceConstraint.h>
#include <Jolt/Physics/Constraints/FixedConstraint.h>
#include <Jolt/Physics/Constraints/HingeConstraint.h>
#include <Jolt/Physics/Constraints/PointConstraint.h>
#include <Jolt/Physics/Constraints/SixDOFConstraint.h>
#include <Jolt/Physics/Constraints/SliderConstraint.h>
#include <Jolt/Physics/Constraints/SwingTwistConstraint.h>

#include <algorithm>
#include <array>
#include <atomic>
#include <cfloat>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <limits>
#include <memory>
#include <mutex>
#include <thread>
#include <unordered_map>
#include <unordered_set>
#include <vector>

namespace {

constexpr float kDegToRad = 0.01745329251994329577f;
constexpr uint32_t kMaxContactQueue = 2048u;
constexpr uint16_t kMaxEncodedObjectLayers = 1u << 13u;
constexpr uint32_t kMaxHeightfieldSide = 4096u;
constexpr uint32_t kMaxWorkerThreads = 64u;

namespace OsmBroadPhaseLayer {
constexpr JPH::BroadPhaseLayer BODY_STATIC(0);
constexpr JPH::BroadPhaseLayer BODY_STATIC_BIG(1);
constexpr JPH::BroadPhaseLayer BODY_DYNAMIC(2);
constexpr JPH::BroadPhaseLayer AREA_DETECTABLE(3);
constexpr JPH::BroadPhaseLayer AREA_UNDETECTABLE(4);
constexpr uint32_t COUNT = 5u;
} // namespace OsmBroadPhaseLayer

// Broadphase collision matrix adapted from Godot modules/jolt_physics/spaces/jolt_layers.cpp (MIT).
struct OsmBroadPhaseMatrix {
  uint8_t masks[OsmBroadPhaseLayer::COUNT] = {};

  OsmBroadPhaseMatrix() {
    using namespace OsmBroadPhaseLayer;
    allow(BODY_STATIC, BODY_DYNAMIC);
    allow(BODY_STATIC, AREA_DETECTABLE);
    allow(BODY_STATIC, AREA_UNDETECTABLE);

    allow(BODY_STATIC_BIG, BODY_DYNAMIC);
    allow(BODY_STATIC_BIG, AREA_DETECTABLE);
    allow(BODY_STATIC_BIG, AREA_UNDETECTABLE);

    allow(BODY_DYNAMIC, BODY_STATIC);
    allow(BODY_DYNAMIC, BODY_STATIC_BIG);
    allow(BODY_DYNAMIC, BODY_DYNAMIC);
    allow(BODY_DYNAMIC, AREA_DETECTABLE);
    allow(BODY_DYNAMIC, AREA_UNDETECTABLE);

    allow(AREA_DETECTABLE, BODY_STATIC);
    allow(AREA_DETECTABLE, BODY_STATIC_BIG);
    allow(AREA_DETECTABLE, BODY_DYNAMIC);
    allow(AREA_DETECTABLE, AREA_DETECTABLE);
    allow(AREA_DETECTABLE, AREA_UNDETECTABLE);

    allow(AREA_UNDETECTABLE, BODY_STATIC);
    allow(AREA_UNDETECTABLE, BODY_STATIC_BIG);
    allow(AREA_UNDETECTABLE, BODY_DYNAMIC);
    allow(AREA_UNDETECTABLE, AREA_DETECTABLE);
  }

  void allow(JPH::BroadPhaseLayer a, JPH::BroadPhaseLayer b) {
    masks[(JPH::BroadPhaseLayer::Type)a] |= uint8_t(1u << (JPH::BroadPhaseLayer::Type)b);
  }

  bool should_collide(JPH::BroadPhaseLayer a, JPH::BroadPhaseLayer b) const {
    const uint8_t ia = (JPH::BroadPhaseLayer::Type)a;
    const uint8_t ib = (JPH::BroadPhaseLayer::Type)b;
    if (ia >= OsmBroadPhaseLayer::COUNT || ib >= OsmBroadPhaseLayer::COUNT) return false;
    return (masks[ia] & uint8_t(1u << ib)) != 0;
  }
};

inline JPH::ObjectLayer encode_object_layer(JPH::BroadPhaseLayer bp, uint16_t slot) {
  return JPH::ObjectLayer(uint16_t(((uint16_t)(JPH::BroadPhaseLayer::Type)bp) << 13u) | (slot & 0x1FFFu));
}

inline void decode_object_layer(JPH::ObjectLayer encoded, JPH::BroadPhaseLayer &out_bp, uint16_t &out_slot) {
  out_bp = JPH::BroadPhaseLayer(uint8_t(encoded >> 13u));
  out_slot = uint16_t(encoded & 0x1FFFu);
}

inline uint64_t encode_layer_mask(uint32_t layer, uint32_t mask) {
  return (uint64_t(layer) << 32u) | uint64_t(mask);
}

inline void decode_layer_mask(uint64_t packed, uint32_t &out_layer, uint32_t &out_mask) {
  out_layer = uint32_t(packed >> 32u);
  out_mask = uint32_t(packed & 0xFFFFFFFFu);
}

inline uint64_t make_body_pair_key(uint32_t a, uint32_t b) {
  if (a > b) std::swap(a, b);
  return (uint64_t(a) << 32u) | uint64_t(b);
}

inline bool is_valid_raw_body_id(uint32_t raw) {
  return raw != OSMIUM_JOLT_INVALID_BODY_ID && (raw & JPH::BodyID::cBroadPhaseBit) == 0u;
}

inline bool is_finite_vec3(float x, float y, float z) {
  return std::isfinite(x) && std::isfinite(y) && std::isfinite(z);
}

inline bool is_finite_rvec3(double x, double y, double z) {
  return std::isfinite(x) && std::isfinite(y) && std::isfinite(z);
}

inline float sanitize_finite(float v, float fallback) {
  return std::isfinite(v) ? v : fallback;
}

inline JPH::Quat sanitize_quat(float rx, float ry, float rz, float rw) {
  const float len2 = rx * rx + ry * ry + rz * rz + rw * rw;
  if (!std::isfinite(len2) || len2 < 1e-8f) {
    return JPH::Quat::sIdentity();
  }
  const float inv = 1.0f / std::sqrt(len2);
  return JPH::Quat(rx * inv, ry * inv, rz * inv, rw * inv);
}

inline JPH::Vec3 sanitize_axis(const float a[3], const JPH::Vec3 &fallback) {
  const float len2 = a[0] * a[0] + a[1] * a[1] + a[2] * a[2];
  if (!std::isfinite(len2) || len2 < 1e-8f) {
    return fallback;
  }
  const float inv = 1.0f / std::sqrt(len2);
  return JPH::Vec3(a[0] * inv, a[1] * inv, a[2] * inv);
}

inline void orthonormalize_frame(const JPH::Vec3 &ax, JPH::Vec3 &ay) {
  JPH::Vec3 proj = ay - ax * ay.Dot(ax);
  const float len2 = proj.LengthSq();
  if (!std::isfinite(len2) || len2 < 1e-6f) {
    const JPH::Vec3 ref = (std::fabs(ax.GetX()) < 0.9f) ? JPH::Vec3::sAxisX() : JPH::Vec3::sAxisY();
    proj = ref - ax * ref.Dot(ax);
  }
  ay = proj.Normalized();
}

// 5-broadphase-layer + arbitrary 32-bit (collision_layer, collision_mask) mapper,
// adapted from Godot Engine modules/jolt_physics/spaces/jolt_layers.{h,cpp} (MIT).
class OsmiumLayers final
    : public JPH::BroadPhaseLayerInterface,
      public JPH::ObjectLayerPairFilter,
      public JPH::ObjectVsBroadPhaseLayerFilter {
public:
  OsmiumLayers() {
    for (auto &slot : collisions_by_slot) {
      slot.store(0u, std::memory_order_relaxed);
    }
    // Reserve slot 0 for (layer=0, mask=0) and slot 1 for default (layer=1, mask=0xFFFFFFFF).
    alloc_slot_locked(encode_layer_mask(0u, 0u));
    alloc_slot_locked(encode_layer_mask(1u, 0xFFFFFFFFu));
  }

  JPH::ObjectLayer to_object_layer(JPH::BroadPhaseLayer bp, uint32_t layer, uint32_t mask) {
    const uint64_t key = encode_layer_mask(layer, mask);
    std::lock_guard<std::mutex> lock(alloc_mutex);
    auto it = slot_by_collision.find(key);
    if (it != slot_by_collision.end()) {
      return encode_object_layer(bp, it->second);
    }
    const uint16_t slot = alloc_slot_locked(key);
    return encode_object_layer(bp, slot);
  }

  void from_object_layer(JPH::ObjectLayer encoded, JPH::BroadPhaseLayer &out_bp, uint32_t &out_layer, uint32_t &out_mask) const {
    uint16_t slot = 0;
    decode_object_layer(encoded, out_bp, slot);
    const uint64_t packed = collisions_by_slot[slot].load(std::memory_order_acquire);
    decode_layer_mask(packed, out_layer, out_mask);
  }

  uint32_t GetNumBroadPhaseLayers() const override {
    return OsmBroadPhaseLayer::COUNT;
  }

  JPH::BroadPhaseLayer GetBroadPhaseLayer(JPH::ObjectLayer inLayer) const override {
    JPH::BroadPhaseLayer bp = OsmBroadPhaseLayer::BODY_STATIC;
    uint16_t slot = 0;
    decode_object_layer(inLayer, bp, slot);
    return bp;
  }

#if defined(JPH_EXTERNAL_PROFILE) || defined(JPH_PROFILE_ENABLED)
  const char *GetBroadPhaseLayerName(JPH::BroadPhaseLayer inLayer) const override {
    switch ((JPH::BroadPhaseLayer::Type)inLayer) {
      case 0: return "BODY_STATIC";
      case 1: return "BODY_STATIC_BIG";
      case 2: return "BODY_DYNAMIC";
      case 3: return "AREA_DETECTABLE";
      case 4: return "AREA_UNDETECTABLE";
      default: return "UNKNOWN";
    }
  }
#endif

  bool ShouldCollide(JPH::ObjectLayer inLayer1, JPH::ObjectLayer inLayer2) const override {
    JPH::BroadPhaseLayer bp1, bp2;
    uint32_t l1 = 0, m1 = 0, l2 = 0, m2 = 0;
    from_object_layer(inLayer1, bp1, l1, m1);
    from_object_layer(inLayer2, bp2, l2, m2);
    if (!bp_matrix.should_collide(bp1, bp2)) {
      return false;
    }
    return ((m1 & l2) != 0u) || ((m2 & l1) != 0u);
  }

  bool ShouldCollide(JPH::ObjectLayer inLayer1, JPH::BroadPhaseLayer inLayer2) const override {
    JPH::BroadPhaseLayer bp1 = OsmBroadPhaseLayer::BODY_STATIC;
    uint16_t slot = 0;
    decode_object_layer(inLayer1, bp1, slot);
    return bp_matrix.should_collide(bp1, inLayer2);
  }

private:
  uint16_t alloc_slot_locked(uint64_t packed) {
    if (next_slot >= kMaxEncodedObjectLayers) {
      return 1u;
    }
    const uint16_t slot = next_slot++;
    collisions_by_slot[slot].store(packed, std::memory_order_release);
    slot_by_collision[packed] = slot;
    return slot;
  }

  OsmBroadPhaseMatrix bp_matrix;
  std::array<std::atomic<uint64_t>, kMaxEncodedObjectLayers> collisions_by_slot;
  std::unordered_map<uint64_t, uint16_t> slot_by_collision;
  uint16_t next_slot = 0;
  std::mutex alloc_mutex;
};

// Intra-ragdoll self-collision exclusion + explicit body-pair exception filter,
// combining Jolt GroupFilter with Godot modules/jolt_physics/objects/jolt_group_filter.cpp idioms.
class OsmiumGroupFilter final : public JPH::GroupFilter {
public:
  bool CanCollide(const JPH::CollisionGroup &inGroup1, const JPH::CollisionGroup &inGroup2) const override {
    const JPH::CollisionGroup::GroupID g1 = inGroup1.GetGroupID();
    const JPH::CollisionGroup::GroupID g2 = inGroup2.GetGroupID();
    if (g1 != 0u && g1 == g2) {
      return false;
    }
    if (exception_count.load(std::memory_order_relaxed) != 0u) {
      const uint32_t b1 = inGroup1.GetSubGroupID();
      const uint32_t b2 = inGroup2.GetSubGroupID();
      if (is_valid_raw_body_id(b1) && is_valid_raw_body_id(b2)) {
        const uint64_t key = make_body_pair_key(b1, b2);
        std::lock_guard<std::mutex> lock(exception_mutex);
        if (explicit_exceptions.find(key) != explicit_exceptions.end()
            || joint_exception_refs.find(key) != joint_exception_refs.end()) {
          return false;
        }
      }
    }
    return true;
  }

  void add_exception(uint32_t body_a, uint32_t body_b) {
    if (!is_valid_raw_body_id(body_a) || !is_valid_raw_body_id(body_b) || body_a == body_b) {
      return;
    }
    std::lock_guard<std::mutex> lock(exception_mutex);
    if (explicit_exceptions.insert(make_body_pair_key(body_a, body_b)).second) {
      update_count_locked();
    }
  }

  void remove_exception(uint32_t body_a, uint32_t body_b) {
    if (!is_valid_raw_body_id(body_a) || !is_valid_raw_body_id(body_b)) {
      return;
    }
    std::lock_guard<std::mutex> lock(exception_mutex);
    if (explicit_exceptions.erase(make_body_pair_key(body_a, body_b)) > 0) {
      update_count_locked();
    }
  }

  void add_joint_exception(uint32_t body_a, uint32_t body_b) {
    if (!is_valid_raw_body_id(body_a) || !is_valid_raw_body_id(body_b) || body_a == body_b) {
      return;
    }
    std::lock_guard<std::mutex> lock(exception_mutex);
    uint32_t &ref = joint_exception_refs[make_body_pair_key(body_a, body_b)];
    ++ref;
    update_count_locked();
  }

  void remove_joint_exception(uint32_t body_a, uint32_t body_b) {
    if (!is_valid_raw_body_id(body_a) || !is_valid_raw_body_id(body_b)) {
      return;
    }
    std::lock_guard<std::mutex> lock(exception_mutex);
    auto it = joint_exception_refs.find(make_body_pair_key(body_a, body_b));
    if (it == joint_exception_refs.end()) {
      return;
    }
    if (it->second <= 1u) {
      joint_exception_refs.erase(it);
    } else {
      --it->second;
    }
    update_count_locked();
  }

  void remove_all_for_body(uint32_t body_id) {
    if (exception_count.load(std::memory_order_relaxed) == 0u) return;
    std::lock_guard<std::mutex> lock(exception_mutex);
    for (auto it = explicit_exceptions.begin(); it != explicit_exceptions.end(); ) {
      const uint32_t a = uint32_t(*it >> 32u);
      const uint32_t b = uint32_t(*it & 0xFFFFFFFFu);
      if (a == body_id || b == body_id) {
        it = explicit_exceptions.erase(it);
      } else {
        ++it;
      }
    }
    for (auto it = joint_exception_refs.begin(); it != joint_exception_refs.end(); ) {
      const uint32_t a = uint32_t(it->first >> 32u);
      const uint32_t b = uint32_t(it->first & 0xFFFFFFFFu);
      if (a == body_id || b == body_id) {
        it = joint_exception_refs.erase(it);
      } else {
        ++it;
      }
    }
    update_count_locked();
  }

private:
  void update_count_locked() {
    exception_count.store(
        static_cast<uint32_t>(explicit_exceptions.size() + joint_exception_refs.size()),
        std::memory_order_relaxed);
  }

  mutable std::mutex exception_mutex;
  std::unordered_set<uint64_t> explicit_exceptions;
  std::unordered_map<uint64_t, uint32_t> joint_exception_refs;
  std::atomic<uint32_t> exception_count{0u};
};

class OsmiumContactListener final : public JPH::ContactListener {
public:
  void OnContactAdded(
      const JPH::Body &inBody1,
      const JPH::Body &inBody2,
      const JPH::ContactManifold &inManifold,
      JPH::ContactSettings &ioSettings) override {
    const bool is_sensor = inBody1.IsSensor() || inBody2.IsSensor() || ioSettings.mIsSensor;
    float total_imp = 0.0f;
    if (!is_sensor) {
      JPH::CollisionEstimationResult est;
      JPH::EstimateCollisionResponse(inBody1, inBody2, inManifold, est, ioSettings, 1.0f, 3u);
      for (float imp : est.mContactImpulse) {
        total_imp += std::fabs(imp);
      }
    }

    OsmJoltContactEvent ev{};
    const JPH::RVec3 pt = inManifold.mRelativeContactPointsOn1.empty()
        ? inManifold.mBaseOffset
        : inManifold.GetWorldSpaceContactPointOn1(0);
    ev.point_x = static_cast<double>(pt.GetX());
    ev.point_y = static_cast<double>(pt.GetY());
    ev.point_z = static_cast<double>(pt.GetZ());
    ev.normal_x = inManifold.mWorldSpaceNormal.GetX();
    ev.normal_y = inManifold.mWorldSpaceNormal.GetY();
    ev.normal_z = inManifold.mWorldSpaceNormal.GetZ();
    ev.penetration_depth = inManifold.mPenetrationDepth;
    ev.impulse = total_imp;
    ev.body_a = inBody1.GetID().GetIndexAndSequenceNumber();
    ev.body_b = inBody2.GetID().GetIndexAndSequenceNumber();
    ev.event_type = OSM_JOLT_CONTACT_ADDED;
    ev.is_sensor = is_sensor ? 1u : 0u;
    ev.user_data_a = inBody1.GetUserData();

    try {
      std::lock_guard<std::mutex> lock(queue_mutex);
      if (events.size() < kMaxContactQueue) {
        events.push_back(ev);
      }
    } catch (...) {
    }
  }

  uint32_t pop_events(OsmJoltContactEvent *out_events, uint32_t max_events) {
    std::lock_guard<std::mutex> lock(queue_mutex);
    if (events.empty()) return 0u;
    if (!out_events || max_events == 0u) {
      const uint32_t n = static_cast<uint32_t>(events.size());
      events.clear();
      return n;
    }
    const uint32_t count = std::min<uint32_t>(static_cast<uint32_t>(events.size()), max_events);
    std::memcpy(out_events, events.data(), count * sizeof(OsmJoltContactEvent));
    if (count == events.size()) {
      events.clear();
    } else {
      events.erase(events.begin(), events.begin() + count);
    }
    return count;
  }

  void clear() {
    std::lock_guard<std::mutex> lock(queue_mutex);
    events.clear();
  }

private:
  std::mutex queue_mutex;
  std::vector<OsmJoltContactEvent> events;
};

class OsmiumMaskObjectLayerFilter final : public JPH::ObjectLayerFilter {
public:
  OsmiumMaskObjectLayerFilter(const OsmiumLayers *in_layers, uint32_t in_mask)
      : layers(in_layers), mask(in_mask) {}

  bool ShouldCollide(JPH::ObjectLayer inLayer) const override {
    if (mask == 0xFFFFFFFFu) return true;
    JPH::BroadPhaseLayer bp;
    uint32_t obj_layer = 0, obj_mask = 0;
    layers->from_object_layer(inLayer, bp, obj_layer, obj_mask);
    return (obj_layer & mask) != 0u;
  }

private:
  const OsmiumLayers *layers;
  uint32_t mask;
};

class OsmiumIgnoreBodyFilter final : public JPH::BodyFilter {
public:
  explicit OsmiumIgnoreBodyFilter(uint32_t ignore_raw, bool ignore_sensors = true)
      : ignore_id(ignore_raw), skip_sensors(ignore_sensors) {}

  bool ShouldCollide(const JPH::BodyID &inBodyID) const override {
    if (ignore_id != OSMIUM_JOLT_INVALID_BODY_ID && inBodyID.GetIndexAndSequenceNumber() == ignore_id) {
      return false;
    }
    return true;
  }

  bool ShouldCollideLocked(const JPH::Body &inBody) const override {
    if (skip_sensors && inBody.IsSensor()) return false;
    return true;
  }

private:
  uint32_t ignore_id;
  bool skip_sensors;
};

struct OsmJointRecord {
  JPH::Ref<JPH::TwoBodyConstraint> constraint;
  uint32_t kind = 0;
  uint32_t body_a = OSMIUM_JOLT_INVALID_BODY_ID;
  uint32_t body_b = OSMIUM_JOLT_INVALID_BODY_ID;
  bool disabled_collision = false;
};

struct OsmCharacterRecord {
  JPH::Ref<JPH::CharacterVirtual> character;
  JPH::ObjectLayer obj_layer = 0;
  uint32_t collision_layer = 1u;
  uint32_t collision_mask = 0xFFFFFFFFu;
  float max_slope_rad = 45.0f * kDegToRad;
  float step_up_height = 0.4f;
  float stick_to_floor_dist = 0.5f;
};

std::mutex g_init_mutex;
uint32_t g_init_refcount = 0u;

JPH::EMotionType to_jolt_motion_type(uint8_t mt) {
  switch (mt) {
    case OSM_JOLT_MOTION_STATIC: return JPH::EMotionType::Static;
    case OSM_JOLT_MOTION_KINEMATIC: return JPH::EMotionType::Kinematic;
    default: return JPH::EMotionType::Dynamic;
  }
}

uint8_t from_jolt_motion_type(JPH::EMotionType mt) {
  switch (mt) {
    case JPH::EMotionType::Static: return OSM_JOLT_MOTION_STATIC;
    case JPH::EMotionType::Kinematic: return OSM_JOLT_MOTION_KINEMATIC;
    default: return OSM_JOLT_MOTION_DYNAMIC;
  }
}

JPH::BroadPhaseLayer choose_broadphase_layer(uint8_t motion_type, uint8_t is_sensor, uint32_t flags) {
  if (is_sensor) {
    return OsmBroadPhaseLayer::AREA_DETECTABLE;
  }
  if (motion_type == OSM_JOLT_MOTION_STATIC) {
    return (flags & OSM_JOLT_BODY_FLAG_BIG_STATIC)
        ? OsmBroadPhaseLayer::BODY_STATIC_BIG
        : OsmBroadPhaseLayer::BODY_STATIC;
  }
  return OsmBroadPhaseLayer::BODY_DYNAMIC;
}

JPH::RefConst<JPH::Shape> build_primitive_shape(const OsmJoltBodyDesc *desc) {
  switch (desc->shape_type) {
    case OSM_JOLT_SHAPE_SPHERE: {
      if (!std::isfinite(desc->radius)) return nullptr;
      const float r = std::max(0.01f, desc->radius);
      JPH::SphereShapeSettings ss(r);
      auto res = ss.Create();
      return res.IsValid() ? res.Get() : nullptr;
    }
    case OSM_JOLT_SHAPE_CAPSULE: {
      if (!std::isfinite(desc->radius) || !std::isfinite(desc->half_y)) return nullptr;
      const float r = std::max(0.01f, desc->radius);
      const float half_h = std::max(0.005f, desc->half_y);
      JPH::CapsuleShapeSettings cs(half_h, r);
      auto res = cs.Create();
      return res.IsValid() ? res.Get() : nullptr;
    }
    case OSM_JOLT_SHAPE_CYLINDER: {
      if (!std::isfinite(desc->radius) || !std::isfinite(desc->half_y)) return nullptr;
      const float r = std::max(0.01f, desc->radius);
      const float half_h = std::max(0.01f, desc->half_y);
      const float convex_r = std::min(0.05f, std::min(r, half_h) * 0.5f);
      JPH::CylinderShapeSettings cy(half_h, r, convex_r);
      auto res = cy.Create();
      return res.IsValid() ? res.Get() : nullptr;
    }
    case OSM_JOLT_SHAPE_BOX:
    default: {
      if (!is_finite_vec3(desc->half_x, desc->half_y, desc->half_z)) return nullptr;
      const float hx = std::max(0.01f, desc->half_x);
      const float hy = std::max(0.01f, desc->half_y);
      const float hz = std::max(0.01f, desc->half_z);
      const float min_h = std::min(hx, std::min(hy, hz));
      const float convex_r = std::min(0.05f, min_h * 0.25f);
      JPH::BoxShapeSettings bs(JPH::Vec3(hx, hy, hz), convex_r);
      auto res = bs.Create();
      return res.IsValid() ? res.Get() : nullptr;
    }
  }
}

} // namespace

struct OsmJoltWorld {
  std::unique_ptr<JPH::TempAllocatorImpl> temp_allocator;
  std::unique_ptr<JPH::JobSystem> job_system;
  OsmiumLayers layers;
  JPH::Ref<OsmiumGroupFilter> group_filter;
  OsmiumContactListener contact_listener;
  JPH::PhysicsSystem physics_system;

  uint32_t next_ragdoll_group = 1u;
  uint32_t next_joint_id = 1u;
  uint32_t next_char_id = 1u;
  std::unordered_map<uint32_t, OsmJointRecord> joints;
  std::unordered_map<uint32_t, OsmCharacterRecord> characters;
  JPH::CharacterVsCharacterCollisionSimple char_vs_char;
};

namespace {

uint32_t create_body_with_shape(OsmJoltWorld *world, const OsmJoltBodyDesc *desc, JPH::RefConst<JPH::Shape> shape) {
  if (!world || !desc || !shape || !is_finite_rvec3(desc->pos_x, desc->pos_y, desc->pos_z)) {
    return OSMIUM_JOLT_INVALID_BODY_ID;
  }

  const uint32_t layer = desc->collision_layer != 0u ? desc->collision_layer : 1u;
  const uint32_t mask = desc->collision_mask;
  const JPH::BroadPhaseLayer bp = choose_broadphase_layer(desc->motion_type, desc->is_sensor, desc->flags);
  const JPH::ObjectLayer obj_layer = world->layers.to_object_layer(bp, layer, mask);
  const JPH::EMotionType mt = to_jolt_motion_type(desc->motion_type);

  JPH::BodyCreationSettings bcs(
      shape,
      JPH::RVec3(desc->pos_x, desc->pos_y, desc->pos_z),
      sanitize_quat(desc->rot_x, desc->rot_y, desc->rot_z, desc->rot_w),
      mt,
      obj_layer);

  bcs.mLinearVelocity = is_finite_vec3(desc->lin_vel_x, desc->lin_vel_y, desc->lin_vel_z)
      ? JPH::Vec3(desc->lin_vel_x, desc->lin_vel_y, desc->lin_vel_z)
      : JPH::Vec3::sZero();
  bcs.mAngularVelocity = is_finite_vec3(desc->ang_vel_x, desc->ang_vel_y, desc->ang_vel_z)
      ? JPH::Vec3(desc->ang_vel_x, desc->ang_vel_y, desc->ang_vel_z)
      : JPH::Vec3::sZero();
  bcs.mMotionQuality = (desc->motion_quality == OSM_JOLT_QUALITY_LINEAR_CAST)
      ? JPH::EMotionQuality::LinearCast
      : JPH::EMotionQuality::Discrete;
  bcs.mIsSensor = (desc->is_sensor != 0u);
  bcs.mAllowSleeping = (desc->allow_sleeping != 0u);
  bcs.mFriction = (std::isfinite(desc->friction) && desc->friction >= 0.0f) ? desc->friction : 0.5f;
  bcs.mRestitution = std::isfinite(desc->restitution) ? std::clamp(desc->restitution, 0.0f, 1.0f) : 0.0f;
  bcs.mLinearDamping = std::isfinite(desc->linear_damping) ? std::max(0.0f, desc->linear_damping) : 0.0f;
  bcs.mAngularDamping = std::isfinite(desc->angular_damping) ? std::max(0.0f, desc->angular_damping) : 0.0f;
  bcs.mGravityFactor = sanitize_finite(desc->gravity_factor, 1.0f);
  bcs.mUserData = desc->user_data;
  bcs.mEnhancedInternalEdgeRemoval = (desc->flags & OSM_JOLT_BODY_FLAG_ENHANCE_INTERNAL_EDGES) != 0u;
  if (std::isfinite(desc->max_linear_velocity) && desc->max_linear_velocity > 0.0f) {
    bcs.mMaxLinearVelocity = desc->max_linear_velocity;
  }
  if (std::isfinite(desc->max_angular_velocity) && desc->max_angular_velocity > 0.0f) {
    bcs.mMaxAngularVelocity = desc->max_angular_velocity;
  }

  if (mt == JPH::EMotionType::Dynamic) {
    JPH::EAllowedDOFs dofs = JPH::EAllowedDOFs::TranslationX | JPH::EAllowedDOFs::TranslationY | JPH::EAllowedDOFs::TranslationZ;
    if (!desc->lock_rot_x) dofs |= JPH::EAllowedDOFs::RotationX;
    if (!desc->lock_rot_y) dofs |= JPH::EAllowedDOFs::RotationY;
    if (!desc->lock_rot_z) dofs |= JPH::EAllowedDOFs::RotationZ;
    bcs.mAllowedDOFs = dofs;

    if (std::isfinite(desc->mass) && desc->mass > 0.0f) {
      bcs.mOverrideMassProperties = JPH::EOverrideMassProperties::CalculateInertia;
      bcs.mMassPropertiesOverride.mMass = desc->mass;
    }
  }

  JPH::BodyInterface &bi = world->physics_system.GetBodyInterface();
  JPH::Body *body = bi.CreateBody(bcs);
  if (!body) {
    return OSMIUM_JOLT_INVALID_BODY_ID;
  }

  const uint32_t raw_id = body->GetID().GetIndexAndSequenceNumber();
  body->SetCollisionGroup(JPH::CollisionGroup(world->group_filter.GetPtr(), desc->ragdoll_group_id, raw_id));

  const bool start_active = (mt != JPH::EMotionType::Static) && ((desc->flags & OSM_JOLT_BODY_FLAG_START_INACTIVE) == 0u);
  bi.AddBody(body->GetID(), start_active ? JPH::EActivation::Activate : JPH::EActivation::DontActivate);
  return raw_id;
}

void fill_char_state(const OsmCharacterRecord &rec, OsmJoltCharacterState *out_state) {
  if (!out_state || !rec.character) return;
  const JPH::CharacterVirtual *ch = rec.character.GetPtr();
  const JPH::RVec3 pos = ch->GetPosition();
  const JPH::Vec3 vel = ch->GetLinearVelocity();
  const JPH::Vec3 gn = ch->GetGroundNormal();
  const JPH::Vec3 gv = ch->GetGroundVelocity();

  out_state->pos_x = static_cast<double>(pos.GetX());
  out_state->pos_y = static_cast<double>(pos.GetY());
  out_state->pos_z = static_cast<double>(pos.GetZ());
  out_state->vel_x = vel.GetX();
  out_state->vel_y = vel.GetY();
  out_state->vel_z = vel.GetZ();
  out_state->ground_normal_x = gn.GetX();
  out_state->ground_normal_y = gn.GetY();
  out_state->ground_normal_z = gn.GetZ();
  out_state->ground_vel_x = gv.GetX();
  out_state->ground_vel_y = gv.GetY();
  out_state->ground_vel_z = gv.GetZ();
  out_state->ground_body_id = ch->GetGroundBodyID().GetIndexAndSequenceNumber();
  out_state->ground_state = static_cast<uint32_t>(ch->GetGroundState());
  out_state->is_supported = ch->IsSupported() ? 1u : 0u;

  bool hit_wall = false;
  bool hit_ceiling = false;
  const float cos_max_slope = std::cos(rec.max_slope_rad);
  for (const auto &c : ch->GetActiveContacts()) {
    if (!c.mHadCollision || c.mIsSensorB) continue;
    const float ny = c.mContactNormal.GetY();
    if (ny < -0.5f) {
      hit_ceiling = true;
    } else if (ny < cos_max_slope) {
      hit_wall = true;
    }
  }
  out_state->hit_wall = hit_wall ? 1u : 0u;
  out_state->hit_ceiling = hit_ceiling ? 1u : 0u;
  out_state->pad0 = 0u;
}

} // namespace

extern "C" {

OSMIUM_JOLT_API uint32_t osmium_jolt_abi_version(void) {
  return OSMIUM_JOLT_ABI_VERSION;
}

OSMIUM_JOLT_API uint32_t osmium_jolt_jolt_version(void) {
  return (uint32_t(JPH_VERSION_MAJOR) << 16u) | (uint32_t(JPH_VERSION_MINOR) << 8u) | uint32_t(JPH_VERSION_PATCH);
}

OSMIUM_JOLT_API int32_t osmium_jolt_global_init(void) {
  std::lock_guard<std::mutex> lock(g_init_mutex);
  if (g_init_refcount == 0u) {
    bool created_factory = false;
    try {
      JPH::RegisterDefaultAllocator();
      if (JPH::Factory::sInstance == nullptr) {
        JPH::Factory::sInstance = new JPH::Factory();
        created_factory = true;
      }
      JPH::RegisterTypes();
    } catch (...) {
      if (created_factory) {
        delete JPH::Factory::sInstance;
        JPH::Factory::sInstance = nullptr;
      }
      return 0;
    }
  }
  ++g_init_refcount;
  return 1;
}

OSMIUM_JOLT_API void osmium_jolt_global_shutdown(void) {
  std::lock_guard<std::mutex> lock(g_init_mutex);
  if (g_init_refcount == 0u) return;
  --g_init_refcount;
  if (g_init_refcount == 0u) {
    JPH::UnregisterTypes();
    delete JPH::Factory::sInstance;
    JPH::Factory::sInstance = nullptr;
  }
}

OSMIUM_JOLT_API OsmJoltWorld *osmium_jolt_world_create(const OsmJoltWorldConfig *cfg) {
  if (!osmium_jolt_global_init()) {
    return nullptr;
  }

  OsmJoltWorldConfig c{};
  c.max_bodies = 8192u;
  c.num_body_mutexes = 0u;
  c.max_body_pairs = 16384u;
  c.max_contact_constraints = 8192u;
  c.temp_allocator_bytes = 16u * 1024u * 1024u;
  c.worker_threads = 0u;
  c.gravity_x = 0.0f;
  c.gravity_y = -9.81f;
  c.gravity_z = 0.0f;
  c.baumgarte = 0.2f;
  c.num_velocity_steps = 10u;
  c.num_position_steps = 2u;

  if (cfg) {
    if (cfg->max_bodies > 0u) c.max_bodies = std::min<uint32_t>(cfg->max_bodies, JPH::BodyID::cMaxBodyIndex);
    c.num_body_mutexes = cfg->num_body_mutexes;
    if (cfg->max_body_pairs > 0u) c.max_body_pairs = cfg->max_body_pairs;
    if (cfg->max_contact_constraints > 0u) c.max_contact_constraints = cfg->max_contact_constraints;
    if (cfg->temp_allocator_bytes >= 1024u * 1024u) c.temp_allocator_bytes = cfg->temp_allocator_bytes;
    c.worker_threads = std::min<uint32_t>(cfg->worker_threads, kMaxWorkerThreads);
    if (is_finite_vec3(cfg->gravity_x, cfg->gravity_y, cfg->gravity_z)) {
      c.gravity_x = cfg->gravity_x;
      c.gravity_y = cfg->gravity_y;
      c.gravity_z = cfg->gravity_z;
    }
    if (std::isfinite(cfg->baumgarte) && cfg->baumgarte > 0.0f) c.baumgarte = cfg->baumgarte;
    if (cfg->num_velocity_steps > 0u) c.num_velocity_steps = cfg->num_velocity_steps;
    if (cfg->num_position_steps > 0u) c.num_position_steps = cfg->num_position_steps;
  }

  OsmJoltWorld *world = nullptr;
  try {
    world = new OsmJoltWorld();
    world->temp_allocator = std::make_unique<JPH::TempAllocatorImpl>(c.temp_allocator_bytes);

    if (c.worker_threads == 1u) {
      world->job_system = std::make_unique<JPH::JobSystemSingleThreaded>(JPH::cMaxPhysicsJobs);
    } else {
      uint32_t nthreads = c.worker_threads;
      if (nthreads == 0u) {
        const unsigned hw = std::thread::hardware_concurrency();
        nthreads = hw > 1u ? std::min<uint32_t>(hw - 1u, 4u) : 1u;
      }
      world->job_system = std::make_unique<JPH::JobSystemThreadPool>(
          JPH::cMaxPhysicsJobs, JPH::cMaxPhysicsBarriers, static_cast<int>(nthreads));
    }

    world->group_filter = new OsmiumGroupFilter();
    world->physics_system.Init(
        c.max_bodies,
        c.num_body_mutexes,
        c.max_body_pairs,
        c.max_contact_constraints,
        world->layers,
        world->layers,
        world->layers);

    JPH::PhysicsSettings ps = world->physics_system.GetPhysicsSettings();
    ps.mBaumgarte = c.baumgarte;
    ps.mNumVelocitySteps = c.num_velocity_steps;
    ps.mNumPositionSteps = c.num_position_steps;
    world->physics_system.SetPhysicsSettings(ps);
    world->physics_system.SetGravity(JPH::Vec3(c.gravity_x, c.gravity_y, c.gravity_z));
    world->physics_system.SetContactListener(&world->contact_listener);
  } catch (...) {
    delete world;
    osmium_jolt_global_shutdown();
    return nullptr;
  }

  return world;
}

OSMIUM_JOLT_API void osmium_jolt_world_destroy(OsmJoltWorld *world) {
  if (!world) return;
  for (auto &kv : world->joints) {
    if (kv.second.constraint) {
      world->physics_system.RemoveConstraint(kv.second.constraint.GetPtr());
    }
  }
  world->joints.clear();
  for (auto &kv : world->characters) {
    if (kv.second.character) {
      world->char_vs_char.Remove(kv.second.character.GetPtr());
    }
  }
  world->characters.clear();
  world->physics_system.SetContactListener(nullptr);
  delete world;
  osmium_jolt_global_shutdown();
}

OSMIUM_JOLT_API void osmium_jolt_world_set_gravity(OsmJoltWorld *world, float gx, float gy, float gz) {
  if (!world || !is_finite_vec3(gx, gy, gz)) return;
  world->physics_system.SetGravity(JPH::Vec3(gx, gy, gz));
}

OSMIUM_JOLT_API void osmium_jolt_world_get_gravity(const OsmJoltWorld *world, float *out_gx, float *out_gy, float *out_gz) {
  if (!world) return;
  const JPH::Vec3 g = world->physics_system.GetGravity();
  if (out_gx) *out_gx = g.GetX();
  if (out_gy) *out_gy = g.GetY();
  if (out_gz) *out_gz = g.GetZ();
}

OSMIUM_JOLT_API void osmium_jolt_world_optimize_broadphase(OsmJoltWorld *world) {
  if (!world) return;
  world->physics_system.OptimizeBroadPhase();
}

OSMIUM_JOLT_API uint32_t osmium_jolt_world_step(OsmJoltWorld *world, float dt, int32_t collision_steps) {
  if (!world || !std::isfinite(dt) || dt <= 0.0f) return 0u;
  const int steps = collision_steps > 0 ? collision_steps : 1;
  try {
    const JPH::EPhysicsUpdateError err = world->physics_system.Update(
        dt, steps, world->temp_allocator.get(), world->job_system.get());
    return static_cast<uint32_t>(err);
  } catch (...) {
    return 0xFFFFFFFFu;
  }
}

OSMIUM_JOLT_API uint32_t osmium_jolt_world_body_count(const OsmJoltWorld *world) {
  if (!world) return 0u;
  return world->physics_system.GetNumBodies();
}

OSMIUM_JOLT_API uint32_t osmium_jolt_world_active_body_count(const OsmJoltWorld *world) {
  if (!world) return 0u;
  return world->physics_system.GetNumActiveBodies(JPH::EBodyType::RigidBody);
}

OSMIUM_JOLT_API uint32_t osmium_jolt_body_create(OsmJoltWorld *world, const OsmJoltBodyDesc *desc) {
  if (!world || !desc) return OSMIUM_JOLT_INVALID_BODY_ID;
  try {
    auto shape = build_primitive_shape(desc);
    return create_body_with_shape(world, desc, shape);
  } catch (...) {
    return OSMIUM_JOLT_INVALID_BODY_ID;
  }
}

OSMIUM_JOLT_API uint32_t osmium_jolt_body_create_convex_hull(
    OsmJoltWorld *world,
    const OsmJoltBodyDesc *desc,
    const float *points_xyz,
    uint32_t point_count,
    float max_convex_radius) {
  if (!world || !desc || !points_xyz || point_count < 4u
      || point_count > (std::numeric_limits<uint32_t>::max() / 3u)
      || !std::isfinite(max_convex_radius)) {
    return OSMIUM_JOLT_INVALID_BODY_ID;
  }
  try {
    JPH::Array<JPH::Vec3> pts;
    pts.reserve(point_count);
    for (uint32_t i = 0u; i < point_count; ++i) {
      const float x = points_xyz[i * 3u + 0u];
      const float y = points_xyz[i * 3u + 1u];
      const float z = points_xyz[i * 3u + 2u];
      if (!is_finite_vec3(x, y, z)) return OSMIUM_JOLT_INVALID_BODY_ID;
      pts.push_back(JPH::Vec3(x, y, z));
    }
    JPH::ConvexHullShapeSettings chs(pts, max_convex_radius > 0.0f ? max_convex_radius : JPH::cDefaultConvexRadius);
    auto res = chs.Create();
    if (!res.IsValid()) return OSMIUM_JOLT_INVALID_BODY_ID;
    return create_body_with_shape(world, desc, res.Get());
  } catch (...) {
    return OSMIUM_JOLT_INVALID_BODY_ID;
  }
}

OSMIUM_JOLT_API uint32_t osmium_jolt_body_create_mesh(
    OsmJoltWorld *world,
    const OsmJoltBodyDesc *desc,
    const float *vertices_xyz,
    uint32_t vertex_count,
    const uint32_t *indices,
    uint32_t index_count) {
  if (!world || !desc || !vertices_xyz || !indices || vertex_count < 3u || index_count < 3u
      || vertex_count > (std::numeric_limits<uint32_t>::max() / 3u)
      || index_count > (std::numeric_limits<uint32_t>::max() / 3u)) {
    return OSMIUM_JOLT_INVALID_BODY_ID;
  }
  try {
    JPH::VertexList verts;
    verts.reserve(vertex_count);
    for (uint32_t i = 0u; i < vertex_count; ++i) {
      const float x = vertices_xyz[i * 3u + 0u];
      const float y = vertices_xyz[i * 3u + 1u];
      const float z = vertices_xyz[i * 3u + 2u];
      if (!is_finite_vec3(x, y, z)) return OSMIUM_JOLT_INVALID_BODY_ID;
      verts.push_back(JPH::Float3(x, y, z));
    }
    const uint32_t tri_count = index_count / 3u;
    JPH::IndexedTriangleList tris;
    tris.reserve(tri_count);
    for (uint32_t t = 0u; t < tri_count; ++t) {
      const uint32_t i0 = indices[t * 3u + 0u];
      const uint32_t i1 = indices[t * 3u + 1u];
      const uint32_t i2 = indices[t * 3u + 2u];
      if (i0 < vertex_count && i1 < vertex_count && i2 < vertex_count) {
        tris.push_back(JPH::IndexedTriangle(i0, i1, i2));
      }
    }
    if (tris.empty()) return OSMIUM_JOLT_INVALID_BODY_ID;
    JPH::MeshShapeSettings ms(std::move(verts), std::move(tris));
    auto res = ms.Create();
    if (!res.IsValid()) return OSMIUM_JOLT_INVALID_BODY_ID;

    OsmJoltBodyDesc static_desc = *desc;
    static_desc.motion_type = OSM_JOLT_MOTION_STATIC;
    return create_body_with_shape(world, &static_desc, res.Get());
  } catch (...) {
    return OSMIUM_JOLT_INVALID_BODY_ID;
  }
}

OSMIUM_JOLT_API uint32_t osmium_jolt_body_create_heightfield(
    OsmJoltWorld *world,
    const OsmJoltBodyDesc *desc,
    const float *samples,
    uint32_t sample_count_side,
    float scale_x,
    float scale_y,
    float scale_z) {
  if (!world || !desc || !samples || sample_count_side < 4u || sample_count_side > kMaxHeightfieldSide
      || !is_finite_vec3(scale_x, scale_y, scale_z)) {
    return OSMIUM_JOLT_INVALID_BODY_ID;
  }
  const size_t total_samples = static_cast<size_t>(sample_count_side) * static_cast<size_t>(sample_count_side);
  for (size_t i = 0u; i < total_samples; ++i) {
    if (!std::isfinite(samples[i])) {
      return OSMIUM_JOLT_INVALID_BODY_ID;
    }
  }
  try {
    JPH::HeightFieldShapeSettings hfs(
        samples,
        JPH::Vec3::sZero(),
        JPH::Vec3(scale_x != 0.0f ? scale_x : 1.0f, scale_y != 0.0f ? scale_y : 1.0f, scale_z != 0.0f ? scale_z : 1.0f),
        sample_count_side);
    auto res = hfs.Create();
    if (!res.IsValid()) return OSMIUM_JOLT_INVALID_BODY_ID;

    OsmJoltBodyDesc static_desc = *desc;
    static_desc.motion_type = OSM_JOLT_MOTION_STATIC;
    static_desc.flags |= OSM_JOLT_BODY_FLAG_BIG_STATIC;
    return create_body_with_shape(world, &static_desc, res.Get());
  } catch (...) {
    return OSMIUM_JOLT_INVALID_BODY_ID;
  }
}

OSMIUM_JOLT_API void osmium_jolt_body_destroy(OsmJoltWorld *world, uint32_t body_id) {
  if (!world || !is_valid_raw_body_id(body_id)) return;
  for (const auto &kv : world->characters) {
    if (kv.second.character && kv.second.character->GetInnerBodyID().GetIndexAndSequenceNumber() == body_id) {
      return;
    }
  }
  const JPH::BodyID bid(body_id);
  {
    JPH::BodyLockRead lock(world->physics_system.GetBodyLockInterface(), bid);
    if (!lock.Succeeded()) return;
  }
  for (auto it = world->joints.begin(); it != world->joints.end(); ) {
    if (it->second.body_a == body_id || it->second.body_b == body_id) {
      if (it->second.constraint) {
        world->physics_system.RemoveConstraint(it->second.constraint.GetPtr());
      }
      if (it->second.disabled_collision) {
        world->group_filter->remove_joint_exception(it->second.body_a, it->second.body_b);
      }
      it = world->joints.erase(it);
    } else {
      ++it;
    }
  }
  world->group_filter->remove_all_for_body(body_id);
  JPH::BodyInterface &bi = world->physics_system.GetBodyInterface();
  if (bi.IsAdded(bid)) {
    bi.RemoveBody(bid);
  }
  bi.DestroyBody(bid);
}

OSMIUM_JOLT_API int32_t osmium_jolt_body_is_valid(const OsmJoltWorld *world, uint32_t body_id) {
  if (!world || !is_valid_raw_body_id(body_id)) return 0;
  const JPH::BodyID bid(body_id);
  return world->physics_system.GetBodyInterface().IsAdded(bid) ? 1 : 0;
}

OSMIUM_JOLT_API int32_t osmium_jolt_body_get_state(const OsmJoltWorld *world, uint32_t body_id, OsmJoltBodyState *out_state) {
  if (!world || !out_state || !is_valid_raw_body_id(body_id)) return 0;
  const JPH::BodyID bid(body_id);
  JPH::BodyLockRead lock(world->physics_system.GetBodyLockInterface(), bid);
  if (!lock.Succeeded()) return 0;
  const JPH::Body &body = lock.GetBody();
  const JPH::RVec3 pos = body.GetPosition();
  const JPH::Quat rot = body.GetRotation();
  const JPH::Vec3 lv = body.GetLinearVelocity();
  const JPH::Vec3 av = body.GetAngularVelocity();

  out_state->pos_x = static_cast<double>(pos.GetX());
  out_state->pos_y = static_cast<double>(pos.GetY());
  out_state->pos_z = static_cast<double>(pos.GetZ());
  out_state->rot_x = rot.GetX();
  out_state->rot_y = rot.GetY();
  out_state->rot_z = rot.GetZ();
  out_state->rot_w = rot.GetW();
  out_state->lin_vel_x = lv.GetX();
  out_state->lin_vel_y = lv.GetY();
  out_state->lin_vel_z = lv.GetZ();
  out_state->ang_vel_x = av.GetX();
  out_state->ang_vel_y = av.GetY();
  out_state->ang_vel_z = av.GetZ();
  out_state->is_active = body.IsActive() ? 1u : 0u;
  out_state->motion_type = from_jolt_motion_type(body.GetMotionType());
  out_state->is_sensor = body.IsSensor() ? 1u : 0u;
  out_state->pad0 = 0u;
  out_state->body_id = body_id;
  return 1;
}

OSMIUM_JOLT_API void osmium_jolt_body_set_transform(
    OsmJoltWorld *world,
    uint32_t body_id,
    double px, double py, double pz,
    float rx, float ry, float rz, float rw,
    int32_t activate) {
  if (!world || !is_valid_raw_body_id(body_id) || !is_finite_rvec3(px, py, pz)) return;
  world->physics_system.GetBodyInterface().SetPositionAndRotation(
      JPH::BodyID(body_id),
      JPH::RVec3(px, py, pz),
      sanitize_quat(rx, ry, rz, rw),
      activate ? JPH::EActivation::Activate : JPH::EActivation::DontActivate);
}

OSMIUM_JOLT_API void osmium_jolt_body_move_kinematic(
    OsmJoltWorld *world,
    uint32_t body_id,
    double px, double py, double pz,
    float rx, float ry, float rz, float rw,
    float dt) {
  if (!world || !is_valid_raw_body_id(body_id) || !is_finite_rvec3(px, py, pz) || !std::isfinite(dt) || dt <= 0.0f) return;
  world->physics_system.GetBodyInterface().MoveKinematic(
      JPH::BodyID(body_id),
      JPH::RVec3(px, py, pz),
      sanitize_quat(rx, ry, rz, rw),
      dt);
}

OSMIUM_JOLT_API void osmium_jolt_body_set_velocity(
    OsmJoltWorld *world,
    uint32_t body_id,
    float vx, float vy, float vz,
    float wx, float wy, float wz) {
  if (!world || !is_valid_raw_body_id(body_id) || !is_finite_vec3(vx, vy, vz) || !is_finite_vec3(wx, wy, wz)) return;
  world->physics_system.GetBodyInterface().SetLinearAndAngularVelocity(
      JPH::BodyID(body_id),
      JPH::Vec3(vx, vy, vz),
      JPH::Vec3(wx, wy, wz));
}

OSMIUM_JOLT_API void osmium_jolt_body_add_force(OsmJoltWorld *world, uint32_t body_id, float fx, float fy, float fz) {
  if (!world || !is_valid_raw_body_id(body_id) || !is_finite_vec3(fx, fy, fz)) return;
  world->physics_system.GetBodyInterface().AddForce(JPH::BodyID(body_id), JPH::Vec3(fx, fy, fz));
}

OSMIUM_JOLT_API void osmium_jolt_body_add_torque(OsmJoltWorld *world, uint32_t body_id, float tx, float ty, float tz) {
  if (!world || !is_valid_raw_body_id(body_id) || !is_finite_vec3(tx, ty, tz)) return;
  world->physics_system.GetBodyInterface().AddTorque(JPH::BodyID(body_id), JPH::Vec3(tx, ty, tz));
}

OSMIUM_JOLT_API void osmium_jolt_body_add_impulse(OsmJoltWorld *world, uint32_t body_id, float ix, float iy, float iz) {
  if (!world || !is_valid_raw_body_id(body_id) || !is_finite_vec3(ix, iy, iz)) return;
  world->physics_system.GetBodyInterface().AddImpulse(JPH::BodyID(body_id), JPH::Vec3(ix, iy, iz));
}

OSMIUM_JOLT_API void osmium_jolt_body_add_impulse_at(
    OsmJoltWorld *world, uint32_t body_id,
    float ix, float iy, float iz,
    double px, double py, double pz) {
  if (!world || !is_valid_raw_body_id(body_id) || !is_finite_vec3(ix, iy, iz) || !is_finite_rvec3(px, py, pz)) return;
  world->physics_system.GetBodyInterface().AddImpulse(
      JPH::BodyID(body_id), JPH::Vec3(ix, iy, iz), JPH::RVec3(px, py, pz));
}

OSMIUM_JOLT_API void osmium_jolt_body_add_angular_impulse(OsmJoltWorld *world, uint32_t body_id, float ix, float iy, float iz) {
  if (!world || !is_valid_raw_body_id(body_id) || !is_finite_vec3(ix, iy, iz)) return;
  world->physics_system.GetBodyInterface().AddAngularImpulse(JPH::BodyID(body_id), JPH::Vec3(ix, iy, iz));
}

OSMIUM_JOLT_API void osmium_jolt_body_set_motion_type(OsmJoltWorld *world, uint32_t body_id, uint8_t motion_type, int32_t activate) {
  if (!world || !is_valid_raw_body_id(body_id)) return;
  const JPH::BodyID bid(body_id);
  const JPH::EMotionType target = to_jolt_motion_type(motion_type);
  if (target != JPH::EMotionType::Static) {
    JPH::BodyLockRead lock(world->physics_system.GetBodyLockInterface(), bid);
    if (!lock.Succeeded() || !lock.GetBody().CanBeKinematicOrDynamic()) return;
  }
  world->physics_system.GetBodyInterface().SetMotionType(
      bid,
      target,
      activate ? JPH::EActivation::Activate : JPH::EActivation::DontActivate);
}

OSMIUM_JOLT_API void osmium_jolt_body_activate(OsmJoltWorld *world, uint32_t body_id) {
  if (!world || !is_valid_raw_body_id(body_id)) return;
  world->physics_system.GetBodyInterface().ActivateBody(JPH::BodyID(body_id));
}

OSMIUM_JOLT_API void osmium_jolt_body_deactivate(OsmJoltWorld *world, uint32_t body_id) {
  if (!world || !is_valid_raw_body_id(body_id)) return;
  world->physics_system.GetBodyInterface().DeactivateBody(JPH::BodyID(body_id));
}

OSMIUM_JOLT_API uint64_t osmium_jolt_body_get_user_data(const OsmJoltWorld *world, uint32_t body_id) {
  if (!world || !is_valid_raw_body_id(body_id)) return 0u;
  return world->physics_system.GetBodyInterface().GetUserData(JPH::BodyID(body_id));
}

OSMIUM_JOLT_API void osmium_jolt_body_set_user_data(OsmJoltWorld *world, uint32_t body_id, uint64_t user_data) {
  if (!world || !is_valid_raw_body_id(body_id)) return;
  world->physics_system.GetBodyInterface().SetUserData(JPH::BodyID(body_id), user_data);
}

OSMIUM_JOLT_API void osmium_jolt_body_set_ragdoll_group(OsmJoltWorld *world, uint32_t body_id, uint32_t group_id) {
  if (!world || !is_valid_raw_body_id(body_id)) return;
  JPH::BodyLockWrite lock(world->physics_system.GetBodyLockInterface(), JPH::BodyID(body_id));
  if (!lock.Succeeded()) return;
  lock.GetBody().SetCollisionGroup(JPH::CollisionGroup(world->group_filter.GetPtr(), group_id, body_id));
}

OSMIUM_JOLT_API uint32_t osmium_jolt_world_alloc_ragdoll_group(OsmJoltWorld *world) {
  if (!world) return 0u;
  uint32_t g = world->next_ragdoll_group++;
  if (g == 0u) g = world->next_ragdoll_group++;
  return g;
}

OSMIUM_JOLT_API void osmium_jolt_world_add_collision_exception(OsmJoltWorld *world, uint32_t body_a, uint32_t body_b) {
  if (!world) return;
  try {
    world->group_filter->add_exception(body_a, body_b);
  } catch (...) {
  }
}

OSMIUM_JOLT_API void osmium_jolt_world_remove_collision_exception(OsmJoltWorld *world, uint32_t body_a, uint32_t body_b) {
  if (!world) return;
  world->group_filter->remove_exception(body_a, body_b);
}

OSMIUM_JOLT_API uint32_t osmium_jolt_joint_create(OsmJoltWorld *world, const OsmJoltJointDesc *desc) {
  if (!world || !desc || !is_valid_raw_body_id(desc->body_a)) {
    return OSMIUM_JOLT_INVALID_HANDLE;
  }
  const bool fixed_to_world = (desc->body_b == OSMIUM_JOLT_INVALID_BODY_ID);
  if (!fixed_to_world && (!is_valid_raw_body_id(desc->body_b) || desc->body_a == desc->body_b)) {
    return OSMIUM_JOLT_INVALID_HANDLE;
  }
  if (!is_finite_rvec3(desc->anchor_a_x, desc->anchor_a_y, desc->anchor_a_z)
      || !is_finite_rvec3(desc->anchor_b_x, desc->anchor_b_y, desc->anchor_b_z)) {
    return OSMIUM_JOLT_INVALID_HANDLE;
  }

  const JPH::BodyID id_a(desc->body_a);
  const JPH::BodyID id_b(fixed_to_world ? OSMIUM_JOLT_INVALID_BODY_ID : desc->body_b);

  const JPH::BodyLockInterface &bli = world->physics_system.GetBodyLockInterface();
  JPH::Body *body_a = nullptr;
  JPH::Body *body_b = nullptr;

  JPH::BodyID lock_ids[2] = { id_a, id_b };
  JPH::BodyLockMultiWrite multi_lock(bli, lock_ids, fixed_to_world ? 1 : 2);
  body_a = multi_lock.GetBody(0);
  body_b = fixed_to_world ? &JPH::Body::sFixedToWorld : multi_lock.GetBody(1);
  if (!body_a || !body_b) {
    return OSMIUM_JOLT_INVALID_HANDLE;
  }

  const JPH::EConstraintSpace space = (desc->flags & OSM_JOLT_JOINT_FLAG_WORLD_SPACE)
      ? JPH::EConstraintSpace::WorldSpace
      : JPH::EConstraintSpace::LocalToBodyCOM;
  const JPH::RVec3 p1(desc->anchor_a_x, desc->anchor_a_y, desc->anchor_a_z);
  const JPH::RVec3 p2(desc->anchor_b_x, desc->anchor_b_y, desc->anchor_b_z);
  const JPH::Vec3 ax1 = sanitize_axis(desc->axis_x_a, JPH::Vec3::sAxisX());
  JPH::Vec3 ay1 = sanitize_axis(desc->axis_y_a, JPH::Vec3::sAxisY());
  orthonormalize_frame(ax1, ay1);
  const JPH::Vec3 ax2 = sanitize_axis(desc->axis_x_b, ax1);
  JPH::Vec3 ay2 = sanitize_axis(desc->axis_y_b, ay1);
  orthonormalize_frame(ax2, ay2);

  const float spring_freq = (std::isfinite(desc->spring_frequency) && desc->spring_frequency > 0.0f)
      ? desc->spring_frequency
      : 0.0f;
  const float spring_damp = (std::isfinite(desc->spring_damping) && desc->spring_damping >= 0.0f)
      ? desc->spring_damping
      : 0.0f;

  JPH::TwoBodyConstraint *raw_con = nullptr;
  try {
    switch (desc->kind) {
      case OSM_JOLT_JOINT_FIXED: {
        JPH::FixedConstraintSettings s;
        s.mSpace = space;
        s.mPoint1 = p1;
        s.mAxisX1 = ax1;
        s.mAxisY1 = ay1;
        s.mPoint2 = p2;
        s.mAxisX2 = ax2;
        s.mAxisY2 = ay2;
        raw_con = s.Create(*body_a, *body_b);
        break;
      }
      case OSM_JOLT_JOINT_HINGE: {
        JPH::HingeConstraintSettings s;
        s.mSpace = space;
        s.mPoint1 = p1;
        s.mHingeAxis1 = ax1;
        s.mNormalAxis1 = ay1;
        s.mPoint2 = p2;
        s.mHingeAxis2 = ax2;
        s.mNormalAxis2 = ay2;
        const float lo = desc->angular_limit_min[0];
        const float hi = desc->angular_limit_max[0];
        if (std::isfinite(lo) && std::isfinite(hi) && lo <= hi) {
          s.mLimitsMin = std::clamp(lo, -JPH::JPH_PI, 0.0f);
          s.mLimitsMax = std::clamp(hi, 0.0f, JPH::JPH_PI);
        }
        if (spring_freq > 0.0f) {
          s.mLimitsSpringSettings.mMode = JPH::ESpringMode::FrequencyAndDamping;
          s.mLimitsSpringSettings.mFrequency = spring_freq;
          s.mLimitsSpringSettings.mDamping = spring_damp;
        }
        raw_con = s.Create(*body_a, *body_b);
        break;
      }
      case OSM_JOLT_JOINT_SWING_TWIST: {
        JPH::SwingTwistConstraintSettings s;
        s.mSpace = space;
        s.mPosition1 = p1;
        s.mTwistAxis1 = ax1;
        s.mPlaneAxis1 = ay1;
        s.mPosition2 = p2;
        s.mTwistAxis2 = ax2;
        s.mPlaneAxis2 = ay2;
        s.mSwingType = JPH::ESwingType::Cone;
        s.mNormalHalfConeAngle = std::clamp(sanitize_finite(desc->angular_limit_max[0], 0.0f), 0.0f, JPH::JPH_PI);
        s.mPlaneHalfConeAngle = std::clamp(sanitize_finite(desc->angular_limit_max[1], 0.0f), 0.0f, JPH::JPH_PI);
        s.mTwistMinAngle = std::clamp(sanitize_finite(desc->angular_limit_min[2], 0.0f), -JPH::JPH_PI, JPH::JPH_PI);
        s.mTwistMaxAngle = std::clamp(sanitize_finite(desc->angular_limit_max[2], 0.0f), s.mTwistMinAngle, JPH::JPH_PI);
        raw_con = s.Create(*body_a, *body_b);
        break;
      }
      case OSM_JOLT_JOINT_SIX_DOF: {
        JPH::SixDOFConstraintSettings s;
        s.mSpace = space;
        s.mPosition1 = p1;
        s.mAxisX1 = ax1;
        s.mAxisY1 = ay1;
        s.mPosition2 = p2;
        s.mAxisX2 = ax2;
        s.mAxisY2 = ay2;
        s.mSwingType = JPH::ESwingType::Pyramid;

        for (int axis = 0; axis < 3; ++axis) {
          const auto lin_axis = static_cast<JPH::SixDOFConstraintSettings::EAxis>(
              static_cast<int>(JPH::SixDOFConstraintSettings::EAxis::TranslationX) + axis);
          const float lo = desc->linear_limit_min[axis];
          const float hi = desc->linear_limit_max[axis];
          if (!std::isfinite(lo) || !std::isfinite(hi) || lo > hi) {
            s.MakeFreeAxis(lin_axis);
          } else if (lo == hi) {
            s.MakeFixedAxis(lin_axis);
          } else {
            s.SetLimitedAxis(lin_axis, lo, hi);
            if (spring_freq > 0.0f) {
              s.mLimitsSpringSettings[axis].mMode = JPH::ESpringMode::FrequencyAndDamping;
              s.mLimitsSpringSettings[axis].mFrequency = spring_freq;
              s.mLimitsSpringSettings[axis].mDamping = spring_damp;
            }
          }

          const auto ang_axis = static_cast<JPH::SixDOFConstraintSettings::EAxis>(
              static_cast<int>(JPH::SixDOFConstraintSettings::EAxis::RotationX) + axis);
          const float alo = desc->angular_limit_min[axis];
          const float ahi = desc->angular_limit_max[axis];
          if (!std::isfinite(alo) || !std::isfinite(ahi) || alo > ahi) {
            s.MakeFreeAxis(ang_axis);
          } else if (alo == ahi) {
            s.MakeFixedAxis(ang_axis);
          } else {
            s.SetLimitedAxis(ang_axis, alo, ahi);
          }
        }
        raw_con = s.Create(*body_a, *body_b);
        break;
      }
      case OSM_JOLT_JOINT_POINT: {
        JPH::PointConstraintSettings s;
        s.mSpace = space;
        s.mPoint1 = p1;
        s.mPoint2 = p2;
        raw_con = s.Create(*body_a, *body_b);
        break;
      }
      case OSM_JOLT_JOINT_SLIDER: {
        JPH::SliderConstraintSettings s;
        s.mSpace = space;
        s.mPoint1 = p1;
        s.mSliderAxis1 = ax1;
        s.mNormalAxis1 = ay1;
        s.mPoint2 = p2;
        s.mSliderAxis2 = ax2;
        s.mNormalAxis2 = ay2;
        const float lo = desc->linear_limit_min[0];
        const float hi = desc->linear_limit_max[0];
        if (std::isfinite(lo) && std::isfinite(hi) && lo <= hi) {
          s.mLimitsMin = std::min(lo, 0.0f);
          s.mLimitsMax = std::max(hi, 0.0f);
        }
        if (spring_freq > 0.0f) {
          s.mLimitsSpringSettings.mMode = JPH::ESpringMode::FrequencyAndDamping;
          s.mLimitsSpringSettings.mFrequency = spring_freq;
          s.mLimitsSpringSettings.mDamping = spring_damp;
        }
        raw_con = s.Create(*body_a, *body_b);
        break;
      }
      case OSM_JOLT_JOINT_DISTANCE: {
        JPH::DistanceConstraintSettings s;
        s.mSpace = space;
        s.mPoint1 = p1;
        s.mPoint2 = p2;
        const float min_d = std::max(0.0f, sanitize_finite(desc->linear_limit_min[0], 0.0f));
        const float max_d = std::max(min_d, sanitize_finite(desc->linear_limit_max[0], min_d));
        s.mMinDistance = min_d;
        s.mMaxDistance = max_d;
        if (spring_freq > 0.0f) {
          s.mLimitsSpringSettings.mMode = JPH::ESpringMode::FrequencyAndDamping;
          s.mLimitsSpringSettings.mFrequency = spring_freq;
          s.mLimitsSpringSettings.mDamping = spring_damp;
        }
        raw_con = s.Create(*body_a, *body_b);
        break;
      }
      default:
        return OSMIUM_JOLT_INVALID_HANDLE;
    }
  } catch (...) {
    return OSMIUM_JOLT_INVALID_HANDLE;
  }

  if (!raw_con) {
    return OSMIUM_JOLT_INVALID_HANDLE;
  }

  multi_lock.ReleaseLocks();

  OsmJointRecord rec;
  rec.constraint = raw_con;
  rec.kind = desc->kind;
  rec.body_a = desc->body_a;
  rec.body_b = desc->body_b;
  rec.disabled_collision = (!fixed_to_world) && ((desc->flags & OSM_JOLT_JOINT_FLAG_DISABLE_COLLISION) != 0u);
  bool added_exception = false;
  try {
    if (rec.disabled_collision) {
      world->group_filter->add_joint_exception(desc->body_a, desc->body_b);
      added_exception = true;
    }
    uint32_t jid = world->next_joint_id++;
    if (jid == OSMIUM_JOLT_INVALID_HANDLE) jid = world->next_joint_id++;
    world->joints.emplace(jid, std::move(rec));
    world->physics_system.AddConstraint(raw_con);
    return jid;
  } catch (...) {
    if (added_exception) {
      world->group_filter->remove_joint_exception(desc->body_a, desc->body_b);
    }
    return OSMIUM_JOLT_INVALID_HANDLE;
  }
}

OSMIUM_JOLT_API void osmium_jolt_joint_destroy(OsmJoltWorld *world, uint32_t joint_id) {
  if (!world || joint_id == OSMIUM_JOLT_INVALID_HANDLE) return;
  auto it = world->joints.find(joint_id);
  if (it == world->joints.end()) return;
  if (it->second.constraint) {
    world->physics_system.RemoveConstraint(it->second.constraint.GetPtr());
  }
  if (it->second.disabled_collision) {
    world->group_filter->remove_joint_exception(it->second.body_a, it->second.body_b);
  }
  world->joints.erase(it);
}

OSMIUM_JOLT_API void osmium_jolt_joint_set_enabled(OsmJoltWorld *world, uint32_t joint_id, int32_t enabled) {
  if (!world || joint_id == OSMIUM_JOLT_INVALID_HANDLE) return;
  auto it = world->joints.find(joint_id);
  if (it == world->joints.end() || !it->second.constraint) return;
  it->second.constraint->SetEnabled(enabled != 0);
}

OSMIUM_JOLT_API void osmium_jolt_joint_set_motor_target_angular_vel(
    OsmJoltWorld *world,
    uint32_t joint_id,
    float wx, float wy, float wz,
    float max_torque) {
  if (!world || joint_id == OSMIUM_JOLT_INVALID_HANDLE
      || !is_finite_vec3(wx, wy, wz) || !std::isfinite(max_torque)) {
    return;
  }
  auto it = world->joints.find(joint_id);
  if (it == world->joints.end() || !it->second.constraint) return;

  const float tlim = std::max(0.0f, max_torque);
  switch (it->second.kind) {
    case OSM_JOLT_JOINT_HINGE: {
      auto *hc = static_cast<JPH::HingeConstraint *>(it->second.constraint.GetPtr());
      if (tlim > 0.0f) {
        hc->GetMotorSettings().SetTorqueLimit(tlim);
        hc->SetMotorState(JPH::EMotorState::Velocity);
        hc->SetTargetAngularVelocity(wx);
      } else {
        hc->SetMotorState(JPH::EMotorState::Off);
      }
      break;
    }
    case OSM_JOLT_JOINT_SWING_TWIST: {
      auto *st = static_cast<JPH::SwingTwistConstraint *>(it->second.constraint.GetPtr());
      if (tlim > 0.0f) {
        st->GetSwingMotorSettings().SetTorqueLimit(tlim);
        st->GetTwistMotorSettings().SetTorqueLimit(tlim);
        st->SetSwingMotorState(JPH::EMotorState::Velocity);
        st->SetTwistMotorState(JPH::EMotorState::Velocity);
        st->SetTargetAngularVelocityCS(JPH::Vec3(wx, wy, wz));
      } else {
        st->SetSwingMotorState(JPH::EMotorState::Off);
        st->SetTwistMotorState(JPH::EMotorState::Off);
      }
      break;
    }
    case OSM_JOLT_JOINT_SIX_DOF: {
      auto *sd = static_cast<JPH::SixDOFConstraint *>(it->second.constraint.GetPtr());
      const JPH::EMotorState ms = tlim > 0.0f ? JPH::EMotorState::Velocity : JPH::EMotorState::Off;
      for (int a = 0; a < 3; ++a) {
        const auto axis = static_cast<JPH::SixDOFConstraint::EAxis>(
            static_cast<int>(JPH::SixDOFConstraint::EAxis::RotationX) + a);
        sd->GetMotorSettings(axis).SetTorqueLimit(tlim);
        sd->SetMotorState(axis, ms);
      }
      if (tlim > 0.0f) {
        sd->SetTargetAngularVelocityCS(JPH::Vec3(wx, wy, wz));
      }
      break;
    }
    default:
      break;
  }
}

OSMIUM_JOLT_API float osmium_jolt_joint_get_total_lambda(const OsmJoltWorld *world, uint32_t joint_id) {
  if (!world || joint_id == OSMIUM_JOLT_INVALID_HANDLE) return 0.0f;
  auto it = world->joints.find(joint_id);
  if (it == world->joints.end() || !it->second.constraint) return 0.0f;

  switch (it->second.kind) {
    case OSM_JOLT_JOINT_FIXED: {
      const auto *c = static_cast<const JPH::FixedConstraint *>(it->second.constraint.GetPtr());
      return c->GetTotalLambdaPosition().Length() + c->GetTotalLambdaRotation().Length();
    }
    case OSM_JOLT_JOINT_HINGE: {
      const auto *c = static_cast<const JPH::HingeConstraint *>(it->second.constraint.GetPtr());
      return c->GetTotalLambdaPosition().Length()
          + c->GetTotalLambdaRotation().Length()
          + std::fabs(c->GetTotalLambdaRotationLimits())
          + std::fabs(c->GetTotalLambdaMotor());
    }
    case OSM_JOLT_JOINT_SWING_TWIST: {
      const auto *c = static_cast<const JPH::SwingTwistConstraint *>(it->second.constraint.GetPtr());
      return c->GetTotalLambdaPosition().Length()
          + std::fabs(c->GetTotalLambdaTwist())
          + std::fabs(c->GetTotalLambdaSwingY())
          + std::fabs(c->GetTotalLambdaSwingZ())
          + c->GetTotalLambdaMotor().Length();
    }
    case OSM_JOLT_JOINT_SIX_DOF: {
      const auto *c = static_cast<const JPH::SixDOFConstraint *>(it->second.constraint.GetPtr());
      return c->GetTotalLambdaPosition().Length()
          + c->GetTotalLambdaRotation().Length()
          + c->GetTotalLambdaMotorTranslation().Length()
          + c->GetTotalLambdaMotorRotation().Length();
    }
    case OSM_JOLT_JOINT_POINT: {
      const auto *c = static_cast<const JPH::PointConstraint *>(it->second.constraint.GetPtr());
      return c->GetTotalLambdaPosition().Length();
    }
    case OSM_JOLT_JOINT_SLIDER: {
      const auto *c = static_cast<const JPH::SliderConstraint *>(it->second.constraint.GetPtr());
      return c->GetTotalLambdaPosition().Length()
          + std::fabs(c->GetTotalLambdaPositionLimits())
          + c->GetTotalLambdaRotation().Length()
          + std::fabs(c->GetTotalLambdaMotor());
    }
    case OSM_JOLT_JOINT_DISTANCE: {
      const auto *c = static_cast<const JPH::DistanceConstraint *>(it->second.constraint.GetPtr());
      return std::fabs(c->GetTotalLambdaPosition());
    }
    default:
      return 0.0f;
  }
}

OSMIUM_JOLT_API uint32_t osmium_jolt_char_create(OsmJoltWorld *world, const OsmJoltCharacterDesc *desc) {
  if (!world || !desc || !is_finite_rvec3(desc->pos_x, desc->pos_y, desc->pos_z)
      || !std::isfinite(desc->radius) || !std::isfinite(desc->height)) {
    return OSMIUM_JOLT_INVALID_HANDLE;
  }

  const float r = std::max(0.05f, desc->radius);
  const float total_h = std::max(desc->height, r * 2.0f + 0.02f);
  const float half_cyl = std::max(0.01f, 0.5f * total_h - r);

  JPH::Ref<JPH::CharacterVirtual> ch_ref;
  bool added_to_vs_char = false;
  try {
    JPH::CapsuleShapeSettings cap_settings(half_cyl, r);
    auto shape_res = cap_settings.Create();
    if (!shape_res.IsValid()) return OSMIUM_JOLT_INVALID_HANDLE;

    const float mass = (std::isfinite(desc->mass) && desc->mass > 0.0f) ? desc->mass : 70.0f;
    const float max_strength = (std::isfinite(desc->max_strength) && desc->max_strength > 0.0f) ? desc->max_strength : 100.0f;
    const float max_slope_deg = (std::isfinite(desc->max_slope_deg) && desc->max_slope_deg > 0.0f) ? desc->max_slope_deg : 45.0f;
    const float padding = (std::isfinite(desc->padding) && desc->padding > 0.0f) ? desc->padding : 0.02f;
    const float step_up = (std::isfinite(desc->step_up_height) && desc->step_up_height >= 0.0f) ? desc->step_up_height : 0.4f;
    const float stick_down = (std::isfinite(desc->stick_to_floor_dist) && desc->stick_to_floor_dist >= 0.0f) ? desc->stick_to_floor_dist : 0.5f;

    JPH::Ref<JPH::CharacterVirtualSettings> cvs = new JPH::CharacterVirtualSettings();
    cvs->mShape = shape_res.Get();
    cvs->mMass = mass;
    cvs->mMaxStrength = max_strength;
    cvs->mMaxSlopeAngle = std::clamp(max_slope_deg, 1.0f, 89.0f) * kDegToRad;
    cvs->mCharacterPadding = padding;
    // Centered capsule bottom hemisphere center lies at local y = -half_cyl;
    // Jolt plane equation is y + constant <= 0, so constant = +half_cyl.
    cvs->mSupportingVolume = JPH::Plane(JPH::Vec3::sAxisY(), half_cyl);
    cvs->mEnhancedInternalEdgeRemoval = true;

    const uint32_t layer = desc->collision_layer != 0u ? desc->collision_layer : 1u;
    const uint32_t mask = desc->collision_mask != 0u ? desc->collision_mask : 0xFFFFFFFFu;
    const JPH::ObjectLayer obj_layer = world->layers.to_object_layer(OsmBroadPhaseLayer::BODY_DYNAMIC, layer, mask);
    if ((desc->flags & OSM_JOLT_CHAR_FLAG_CREATE_INNER_BODY) != 0u) {
      cvs->mInnerBodyShape = shape_res.Get();
      cvs->mInnerBodyLayer = obj_layer;
    }

    ch_ref = new JPH::CharacterVirtual(
        cvs.GetPtr(),
        JPH::RVec3(desc->pos_x, desc->pos_y, desc->pos_z),
        JPH::Quat::sIdentity(),
        desc->user_data,
        &world->physics_system);
    ch_ref->SetCharacterVsCharacterCollision(&world->char_vs_char);
    world->char_vs_char.Add(ch_ref.GetPtr());
    added_to_vs_char = true;

    if (desc->ragdoll_group_id != 0u && !ch_ref->GetInnerBodyID().IsInvalid()) {
      const uint32_t inner_raw = ch_ref->GetInnerBodyID().GetIndexAndSequenceNumber();
      JPH::BodyLockWrite lock(world->physics_system.GetBodyLockInterface(), ch_ref->GetInnerBodyID());
      if (lock.Succeeded()) {
        lock.GetBody().SetCollisionGroup(JPH::CollisionGroup(world->group_filter.GetPtr(), desc->ragdoll_group_id, inner_raw));
      }
    }

    OsmCharacterRecord rec;
    rec.character = ch_ref;
    rec.obj_layer = obj_layer;
    rec.collision_layer = layer;
    rec.collision_mask = mask;
    rec.max_slope_rad = cvs->mMaxSlopeAngle;
    rec.step_up_height = step_up;
    rec.stick_to_floor_dist = stick_down;

    uint32_t cid = world->next_char_id++;
    if (cid == OSMIUM_JOLT_INVALID_HANDLE) cid = world->next_char_id++;
    world->characters.emplace(cid, std::move(rec));
    return cid;
  } catch (...) {
    if (added_to_vs_char && ch_ref) {
      world->char_vs_char.Remove(ch_ref.GetPtr());
    }
    return OSMIUM_JOLT_INVALID_HANDLE;
  }
}

OSMIUM_JOLT_API void osmium_jolt_char_destroy(OsmJoltWorld *world, uint32_t char_id) {
  if (!world || char_id == OSMIUM_JOLT_INVALID_HANDLE) return;
  auto it = world->characters.find(char_id);
  if (it == world->characters.end()) return;
  if (it->second.character) {
    world->char_vs_char.Remove(it->second.character.GetPtr());
  }
  world->characters.erase(it);
}

OSMIUM_JOLT_API int32_t osmium_jolt_char_update(
    OsmJoltWorld *world,
    uint32_t char_id,
    float dt,
    float vx, float vy, float vz,
    OsmJoltCharacterState *out_state) {
  if (!world || char_id == OSMIUM_JOLT_INVALID_HANDLE || !std::isfinite(dt) || dt <= 0.0f
      || !is_finite_vec3(vx, vy, vz)) {
    return 0;
  }
  auto it = world->characters.find(char_id);
  if (it == world->characters.end() || !it->second.character) return 0;

  try {
    OsmCharacterRecord &rec = it->second;
    JPH::CharacterVirtual *ch = rec.character.GetPtr();
    ch->SetLinearVelocity(JPH::Vec3(vx, vy, vz));

    JPH::CharacterVirtual::ExtendedUpdateSettings eus;
    eus.mStickToFloorStepDown = JPH::Vec3(0.0f, -rec.stick_to_floor_dist, 0.0f);
    eus.mWalkStairsStepUp = JPH::Vec3(0.0f, rec.step_up_height, 0.0f);

    const auto bp_filter = world->physics_system.GetDefaultBroadPhaseLayerFilter(rec.obj_layer);
    OsmiumMaskObjectLayerFilter ol_filter(&world->layers, rec.collision_mask);
    OsmiumIgnoreBodyFilter body_filter(ch->GetInnerBodyID().GetIndexAndSequenceNumber(), true);
    JPH::ShapeFilter shape_filter;

    ch->ExtendedUpdate(
        dt,
        world->physics_system.GetGravity(),
        eus,
        bp_filter,
        ol_filter,
        body_filter,
        shape_filter,
        *world->temp_allocator);

    fill_char_state(rec, out_state);
    return 1;
  } catch (...) {
    return 0;
  }
}

OSMIUM_JOLT_API int32_t osmium_jolt_char_get_state(
    const OsmJoltWorld *world, uint32_t char_id, OsmJoltCharacterState *out_state) {
  if (!world || !out_state || char_id == OSMIUM_JOLT_INVALID_HANDLE) return 0;
  auto it = world->characters.find(char_id);
  if (it == world->characters.end() || !it->second.character) return 0;
  fill_char_state(it->second, out_state);
  return 1;
}

OSMIUM_JOLT_API void osmium_jolt_char_set_position(
    OsmJoltWorld *world, uint32_t char_id, double px, double py, double pz) {
  if (!world || char_id == OSMIUM_JOLT_INVALID_HANDLE || !is_finite_rvec3(px, py, pz)) return;
  auto it = world->characters.find(char_id);
  if (it == world->characters.end() || !it->second.character) return;
  it->second.character->SetPosition(JPH::RVec3(px, py, pz));
}

OSMIUM_JOLT_API uint32_t osmium_jolt_char_get_inner_body_id(const OsmJoltWorld *world, uint32_t char_id) {
  if (!world || char_id == OSMIUM_JOLT_INVALID_HANDLE) return OSMIUM_JOLT_INVALID_BODY_ID;
  auto it = world->characters.find(char_id);
  if (it == world->characters.end() || !it->second.character) return OSMIUM_JOLT_INVALID_BODY_ID;
  return it->second.character->GetInnerBodyID().GetIndexAndSequenceNumber();
}

OSMIUM_JOLT_API int32_t osmium_jolt_raycast(
    const OsmJoltWorld *world,
    double ox, double oy, double oz,
    float dx, float dy, float dz,
    uint32_t layer_mask,
    uint32_t ignore_body_id,
    OsmJoltRaycastHit *out_hit) {
  if (!world || !out_hit || !is_finite_rvec3(ox, oy, oz) || !is_finite_vec3(dx, dy, dz)) return 0;

  const JPH::RRayCast ray(JPH::RVec3(ox, oy, oz), JPH::Vec3(dx, dy, dz));
  JPH::RayCastResult hit;
  JPH::BroadPhaseLayerFilter bp_filter;
  OsmiumMaskObjectLayerFilter ol_filter(&world->layers, layer_mask);
  OsmiumIgnoreBodyFilter body_filter(ignore_body_id, true);

  if (!world->physics_system.GetNarrowPhaseQuery().CastRay(ray, hit, bp_filter, ol_filter, body_filter)) {
    return 0;
  }

  const JPH::RVec3 pt = ray.GetPointOnRay(hit.mFraction);
  JPH::Vec3 normal = JPH::Vec3::sAxisY();
  uint64_t user_data = 0u;
  {
    JPH::BodyLockRead lock(world->physics_system.GetBodyLockInterface(), hit.mBodyID);
    if (lock.Succeeded()) {
      normal = lock.GetBody().GetWorldSpaceSurfaceNormal(hit.mSubShapeID2, pt);
      user_data = lock.GetBody().GetUserData();
    }
  }

  out_hit->point_x = static_cast<double>(pt.GetX());
  out_hit->point_y = static_cast<double>(pt.GetY());
  out_hit->point_z = static_cast<double>(pt.GetZ());
  out_hit->normal_x = normal.GetX();
  out_hit->normal_y = normal.GetY();
  out_hit->normal_z = normal.GetZ();
  out_hit->fraction = hit.mFraction;
  out_hit->body_id = hit.mBodyID.GetIndexAndSequenceNumber();
  out_hit->sub_shape_id = hit.mSubShapeID2.GetValue();
  out_hit->user_data = user_data;
  return 1;
}

OSMIUM_JOLT_API int32_t osmium_jolt_sphere_cast(
    const OsmJoltWorld *world,
    double ox, double oy, double oz,
    float radius,
    float dx, float dy, float dz,
    uint32_t layer_mask,
    uint32_t ignore_body_id,
    OsmJoltRaycastHit *out_hit) {
  if (!world || !out_hit || !is_finite_rvec3(ox, oy, oz) || !is_finite_vec3(dx, dy, dz)
      || !std::isfinite(radius) || radius <= 0.0f) {
    return 0;
  }

  JPH::SphereShape sphere(std::max(0.01f, radius));
  const JPH::RVec3 start(ox, oy, oz);
  const JPH::RShapeCast sc = JPH::RShapeCast::sFromWorldTransform(
      &sphere, JPH::Vec3::sOne(), JPH::RMat44::sTranslation(start), JPH::Vec3(dx, dy, dz));
  JPH::ShapeCastSettings settings;
  JPH::ClosestHitCollisionCollector<JPH::CastShapeCollector> collector;
  JPH::BroadPhaseLayerFilter bp_filter;
  OsmiumMaskObjectLayerFilter ol_filter(&world->layers, layer_mask);
  OsmiumIgnoreBodyFilter body_filter(ignore_body_id, true);

  world->physics_system.GetNarrowPhaseQuery().CastShape(
      sc, settings, start, collector, bp_filter, ol_filter, body_filter);
  if (!collector.HadHit()) return 0;

  const JPH::ShapeCastResult &r = collector.mHit;
  const JPH::RVec3 pt = start + JPH::RVec3(r.mContactPointOn2);
  const JPH::Vec3 n = -r.mPenetrationAxis.NormalizedOr(JPH::Vec3::sAxisY());
  uint64_t user_data = 0u;
  {
    JPH::BodyLockRead lock(world->physics_system.GetBodyLockInterface(), r.mBodyID2);
    if (lock.Succeeded()) {
      user_data = lock.GetBody().GetUserData();
    }
  }

  out_hit->point_x = static_cast<double>(pt.GetX());
  out_hit->point_y = static_cast<double>(pt.GetY());
  out_hit->point_z = static_cast<double>(pt.GetZ());
  out_hit->normal_x = n.GetX();
  out_hit->normal_y = n.GetY();
  out_hit->normal_z = n.GetZ();
  out_hit->fraction = r.mFraction;
  out_hit->body_id = r.mBodyID2.GetIndexAndSequenceNumber();
  out_hit->sub_shape_id = r.mSubShapeID2.GetValue();
  out_hit->user_data = user_data;
  return 1;
}

OSMIUM_JOLT_API uint32_t osmium_jolt_overlap_sphere(
    const OsmJoltWorld *world,
    double cx, double cy, double cz,
    float radius,
    uint32_t layer_mask,
    uint32_t *out_body_ids,
    uint32_t max_bodies) {
  if (!world || !is_finite_rvec3(cx, cy, cz) || !std::isfinite(radius) || radius <= 0.0f) return 0u;

  try {
    JPH::SphereShape sphere(std::max(0.01f, radius));
    const JPH::RVec3 center(cx, cy, cz);
    JPH::CollideShapeSettings settings;
    JPH::AllHitCollisionCollector<JPH::CollideShapeCollector> collector;
    JPH::BroadPhaseLayerFilter bp_filter;
    OsmiumMaskObjectLayerFilter ol_filter(&world->layers, layer_mask);

    world->physics_system.GetNarrowPhaseQuery().CollideShape(
        &sphere, JPH::Vec3::sOne(), JPH::RMat44::sTranslation(center), settings, center, collector, bp_filter, ol_filter);

    std::unordered_set<uint32_t> unique_ids;
    uint32_t written = 0u;
    for (const auto &h : collector.mHits) {
      const uint32_t raw = h.mBodyID2.GetIndexAndSequenceNumber();
      if (!unique_ids.insert(raw).second) continue;
      if (out_body_ids && written < max_bodies) {
        out_body_ids[written] = raw;
      }
      ++written;
    }
    return out_body_ids ? std::min(written, max_bodies) : written;
  } catch (...) {
    return 0u;
  }
}

OSMIUM_JOLT_API uint32_t osmium_jolt_apply_radial_impulse(
    OsmJoltWorld *world,
    double cx, double cy, double cz,
    float radius,
    float peak_impulse,
    float upward_lift,
    uint32_t layer_mask) {
  if (!world || !is_finite_rvec3(cx, cy, cz) || !std::isfinite(radius) || radius <= 0.0f
      || !std::isfinite(peak_impulse) || !std::isfinite(upward_lift)) {
    return 0u;
  }

  try {
    JPH::SphereShape sphere(radius);
    const JPH::RVec3 center(cx, cy, cz);
    JPH::CollideShapeSettings settings;
    JPH::AllHitCollisionCollector<JPH::CollideShapeCollector> collector;
    JPH::BroadPhaseLayerFilter bp_filter;
    OsmiumMaskObjectLayerFilter ol_filter(&world->layers, layer_mask);

    world->physics_system.GetNarrowPhaseQuery().CollideShape(
        &sphere, JPH::Vec3::sOne(), JPH::RMat44::sTranslation(center), settings, center, collector, bp_filter, ol_filter);

    std::unordered_set<uint32_t> visited;
    JPH::BodyInterface &bi = world->physics_system.GetBodyInterface();
    uint32_t affected = 0u;

    for (const auto &h : collector.mHits) {
      const uint32_t raw = h.mBodyID2.GetIndexAndSequenceNumber();
      if (!visited.insert(raw).second) continue;

      if (bi.GetMotionType(h.mBodyID2) != JPH::EMotionType::Dynamic) continue;
      const JPH::RVec3 pos = bi.GetCenterOfMassPosition(h.mBodyID2);
      const JPH::Vec3 delta(
          static_cast<float>(pos.GetX() - cx),
          static_cast<float>(pos.GetY() - cy),
          static_cast<float>(pos.GetZ() - cz));
      const float dist = delta.Length();
      if (dist > radius) continue;

      const float falloff = 1.0f - (dist / radius);
      const JPH::Vec3 dir = dist > 1e-4f ? (delta / dist) : JPH::Vec3::sAxisY();
      const JPH::Vec3 imp = dir * (peak_impulse * falloff) + JPH::Vec3(0.0f, upward_lift * falloff, 0.0f);
      bi.AddImpulse(h.mBodyID2, imp);
      ++affected;
    }
    return affected;
  } catch (...) {
    return 0u;
  }
}

OSMIUM_JOLT_API uint32_t osmium_jolt_pop_contacts(
    OsmJoltWorld *world, OsmJoltContactEvent *out_events, uint32_t max_events) {
  if (!world) return 0u;
  return world->contact_listener.pop_events(out_events, max_events);
}

} // extern "C"
