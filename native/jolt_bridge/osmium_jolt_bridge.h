/* SPDX-License-Identifier: Apache-2.0 */
/* Copyright 2026 buntatoes */
/* Osmium Engine - Jolt Physics 3D C-ABI bridge header. */
/* Bridges upstream Jolt Physics (MIT) using Godot modules/jolt_physics (MIT) */
/* layer-mapping, group-filter, 6DOF/SwingTwist joint, and character idioms. */

#ifndef OSMIUM_JOLT_BRIDGE_H
#define OSMIUM_JOLT_BRIDGE_H

#include <stdint.h>
#include <stddef.h>

#if defined(_WIN32) || defined(_WIN64)
  #if defined(OSMIUM_JOLT_BUILD_DLL)
    #define OSMIUM_JOLT_API __declspec(dllexport)
  #else
    #define OSMIUM_JOLT_API __declspec(dllimport)
  #endif
#else
  #if defined(__GNUC__) || defined(__clang__)
    #define OSMIUM_JOLT_API __attribute__((visibility("default")))
  #else
    #define OSMIUM_JOLT_API
  #endif
#endif

#ifdef __cplusplus
extern "C" {
#endif

#define OSMIUM_JOLT_ABI_VERSION      1u
#define OSMIUM_JOLT_INVALID_BODY_ID  0xFFFFFFFFu
#define OSMIUM_JOLT_INVALID_HANDLE   0u

/* Shape types */
#define OSM_JOLT_SHAPE_BOX       0u
#define OSM_JOLT_SHAPE_SPHERE    1u
#define OSM_JOLT_SHAPE_CAPSULE   2u
#define OSM_JOLT_SHAPE_CYLINDER  3u

/* Motion types */
#define OSM_JOLT_MOTION_STATIC    0u
#define OSM_JOLT_MOTION_KINEMATIC 1u
#define OSM_JOLT_MOTION_DYNAMIC   2u

/* Motion quality */
#define OSM_JOLT_QUALITY_DISCRETE    0u
#define OSM_JOLT_QUALITY_LINEAR_CAST 1u

/* Body flags */
#define OSM_JOLT_BODY_FLAG_BIG_STATIC              (1u << 0)
#define OSM_JOLT_BODY_FLAG_ENHANCE_INTERNAL_EDGES  (1u << 1)
#define OSM_JOLT_BODY_FLAG_START_INACTIVE          (1u << 2)

/* Joint kinds */
#define OSM_JOLT_JOINT_FIXED       0u
#define OSM_JOLT_JOINT_HINGE       1u
#define OSM_JOLT_JOINT_SWING_TWIST 2u
#define OSM_JOLT_JOINT_SIX_DOF     3u
#define OSM_JOLT_JOINT_POINT       4u
#define OSM_JOLT_JOINT_SLIDER      5u
#define OSM_JOLT_JOINT_DISTANCE    6u

/* Joint flags */
#define OSM_JOLT_JOINT_FLAG_WORLD_SPACE       (1u << 0)
#define OSM_JOLT_JOINT_FLAG_DISABLE_COLLISION (1u << 1)

/* Character flags */
#define OSM_JOLT_CHAR_FLAG_CREATE_INNER_BODY  (1u << 0)

/* Character ground states (matching JPH::CharacterBase::EGroundState) */
#define OSM_JOLT_GROUND_ON_GROUND       0u
#define OSM_JOLT_GROUND_ON_STEEP_GROUND 1u
#define OSM_JOLT_GROUND_NOT_SUPPORTED   2u
#define OSM_JOLT_GROUND_IN_AIR          3u

/* Contact event types */
#define OSM_JOLT_CONTACT_ADDED     0u
#define OSM_JOLT_CONTACT_PERSISTED 1u

typedef struct OsmJoltWorld OsmJoltWorld;

typedef struct OsmJoltWorldConfig {
  uint32_t max_bodies;
  uint32_t num_body_mutexes;
  uint32_t max_body_pairs;
  uint32_t max_contact_constraints;
  uint32_t temp_allocator_bytes;
  uint32_t worker_threads;
  float    gravity_x;
  float    gravity_y;
  float    gravity_z;
  float    baumgarte;
  uint32_t num_velocity_steps;
  uint32_t num_position_steps;
} OsmJoltWorldConfig;

typedef struct OsmJoltBodyDesc {
  double   pos_x;
  double   pos_y;
  double   pos_z;
  float    rot_x;
  float    rot_y;
  float    rot_z;
  float    rot_w;
  float    lin_vel_x;
  float    lin_vel_y;
  float    lin_vel_z;
  float    ang_vel_x;
  float    ang_vel_y;
  float    ang_vel_z;
  float    half_x;
  float    half_y;
  float    half_z;
  float    radius;
  float    mass;
  float    friction;
  float    restitution;
  float    linear_damping;
  float    angular_damping;
  float    gravity_factor;
  uint32_t collision_layer;
  uint32_t collision_mask;
  uint32_t ragdoll_group_id;
  uint8_t  shape_type;
  uint8_t  motion_type;
  uint8_t  motion_quality;
  uint8_t  is_sensor;
  uint8_t  lock_rot_x;
  uint8_t  lock_rot_y;
  uint8_t  lock_rot_z;
  uint8_t  allow_sleeping;
  uint32_t flags;
  uint64_t user_data;
  float    max_linear_velocity;
  float    max_angular_velocity;
} OsmJoltBodyDesc;

typedef struct OsmJoltBodyState {
  double   pos_x;
  double   pos_y;
  double   pos_z;
  float    rot_x;
  float    rot_y;
  float    rot_z;
  float    rot_w;
  float    lin_vel_x;
  float    lin_vel_y;
  float    lin_vel_z;
  float    ang_vel_x;
  float    ang_vel_y;
  float    ang_vel_z;
  uint8_t  is_active;
  uint8_t  motion_type;
  uint8_t  is_sensor;
  uint8_t  pad0;
  uint32_t body_id;
} OsmJoltBodyState;

typedef struct OsmJoltJointDesc {
  uint32_t body_a;
  uint32_t body_b;
  uint32_t kind;
  uint32_t flags;
  double   anchor_a_x;
  double   anchor_a_y;
  double   anchor_a_z;
  double   anchor_b_x;
  double   anchor_b_y;
  double   anchor_b_z;
  float    axis_x_a[3];
  float    axis_y_a[3];
  float    axis_x_b[3];
  float    axis_y_b[3];
  float    linear_limit_min[3];
  float    linear_limit_max[3];
  float    angular_limit_min[3];
  float    angular_limit_max[3];
  float    spring_frequency;
  float    spring_damping;
} OsmJoltJointDesc;

typedef struct OsmJoltCharacterDesc {
  double   pos_x;
  double   pos_y;
  double   pos_z;
  float    radius;
  float    height;
  float    mass;
  float    max_slope_deg;
  float    max_strength;
  float    padding;
  float    step_up_height;
  float    stick_to_floor_dist;
  uint32_t collision_layer;
  uint32_t collision_mask;
  uint32_t ragdoll_group_id;
  uint32_t flags;
  uint64_t user_data;
} OsmJoltCharacterDesc;

typedef struct OsmJoltCharacterState {
  double   pos_x;
  double   pos_y;
  double   pos_z;
  float    vel_x;
  float    vel_y;
  float    vel_z;
  float    ground_normal_x;
  float    ground_normal_y;
  float    ground_normal_z;
  float    ground_vel_x;
  float    ground_vel_y;
  float    ground_vel_z;
  uint32_t ground_body_id;
  uint32_t ground_state;
  uint8_t  is_supported;
  uint8_t  hit_wall;
  uint8_t  hit_ceiling;
  uint8_t  pad0;
} OsmJoltCharacterState;

typedef struct OsmJoltRaycastHit {
  double   point_x;
  double   point_y;
  double   point_z;
  float    normal_x;
  float    normal_y;
  float    normal_z;
  float    fraction;
  uint32_t body_id;
  uint32_t sub_shape_id;
  uint64_t user_data;
} OsmJoltRaycastHit;

typedef struct OsmJoltContactEvent {
  double   point_x;
  double   point_y;
  double   point_z;
  float    normal_x;
  float    normal_y;
  float    normal_z;
  float    penetration_depth;
  float    impulse;
  uint32_t body_a;
  uint32_t body_b;
  uint8_t  event_type;
  uint8_t  is_sensor;
  uint8_t  pad0;
  uint8_t  pad1;
  uint64_t user_data_a;
} OsmJoltContactEvent;

#ifdef __cplusplus
static_assert(sizeof(OsmJoltWorldConfig) == 48, "OsmJoltWorldConfig size mismatch");
static_assert(sizeof(OsmJoltBodyDesc) == 144, "OsmJoltBodyDesc size mismatch");
static_assert(sizeof(OsmJoltBodyState) == 72, "OsmJoltBodyState size mismatch");
static_assert(sizeof(OsmJoltJointDesc) == 168, "OsmJoltJointDesc size mismatch");
static_assert(sizeof(OsmJoltCharacterDesc) == 80, "OsmJoltCharacterDesc size mismatch");
static_assert(sizeof(OsmJoltCharacterState) == 72, "OsmJoltCharacterState size mismatch");
static_assert(sizeof(OsmJoltRaycastHit) == 56, "OsmJoltRaycastHit size mismatch");
static_assert(sizeof(OsmJoltContactEvent) == 64, "OsmJoltContactEvent size mismatch");
#endif

/* Global lifecycle */
OSMIUM_JOLT_API uint32_t osmium_jolt_abi_version(void);
OSMIUM_JOLT_API uint32_t osmium_jolt_jolt_version(void);
OSMIUM_JOLT_API int32_t  osmium_jolt_global_init(void);
OSMIUM_JOLT_API void     osmium_jolt_global_shutdown(void);

/* World lifecycle & stepping */
OSMIUM_JOLT_API OsmJoltWorld* osmium_jolt_world_create(const OsmJoltWorldConfig* cfg);
OSMIUM_JOLT_API void          osmium_jolt_world_destroy(OsmJoltWorld* world);
OSMIUM_JOLT_API void          osmium_jolt_world_set_gravity(OsmJoltWorld* world, float gx, float gy, float gz);
OSMIUM_JOLT_API void          osmium_jolt_world_get_gravity(const OsmJoltWorld* world, float* out_gx, float* out_gy, float* out_gz);
OSMIUM_JOLT_API void          osmium_jolt_world_optimize_broadphase(OsmJoltWorld* world);
OSMIUM_JOLT_API uint32_t      osmium_jolt_world_step(OsmJoltWorld* world, float dt, int32_t collision_steps);
OSMIUM_JOLT_API uint32_t      osmium_jolt_world_body_count(const OsmJoltWorld* world);
OSMIUM_JOLT_API uint32_t      osmium_jolt_world_active_body_count(const OsmJoltWorld* world);

/* Bodies */
OSMIUM_JOLT_API uint32_t osmium_jolt_body_create(OsmJoltWorld* world, const OsmJoltBodyDesc* desc);
OSMIUM_JOLT_API uint32_t osmium_jolt_body_create_convex_hull(OsmJoltWorld* world, const OsmJoltBodyDesc* desc, const float* points_xyz, uint32_t point_count, float max_convex_radius);
OSMIUM_JOLT_API uint32_t osmium_jolt_body_create_mesh(OsmJoltWorld* world, const OsmJoltBodyDesc* desc, const float* vertices_xyz, uint32_t vertex_count, const uint32_t* indices, uint32_t index_count);
OSMIUM_JOLT_API uint32_t osmium_jolt_body_create_heightfield(OsmJoltWorld* world, const OsmJoltBodyDesc* desc, const float* samples, uint32_t sample_count_side, float scale_x, float scale_y, float scale_z);
OSMIUM_JOLT_API void     osmium_jolt_body_destroy(OsmJoltWorld* world, uint32_t body_id);
OSMIUM_JOLT_API int32_t  osmium_jolt_body_is_valid(const OsmJoltWorld* world, uint32_t body_id);
OSMIUM_JOLT_API int32_t  osmium_jolt_body_get_state(const OsmJoltWorld* world, uint32_t body_id, OsmJoltBodyState* out_state);
OSMIUM_JOLT_API void     osmium_jolt_body_set_transform(OsmJoltWorld* world, uint32_t body_id, double px, double py, double pz, float rx, float ry, float rz, float rw, int32_t activate);
OSMIUM_JOLT_API void     osmium_jolt_body_move_kinematic(OsmJoltWorld* world, uint32_t body_id, double px, double py, double pz, float rx, float ry, float rz, float rw, float dt);
OSMIUM_JOLT_API void     osmium_jolt_body_set_velocity(OsmJoltWorld* world, uint32_t body_id, float vx, float vy, float vz, float wx, float wy, float wz);
OSMIUM_JOLT_API void     osmium_jolt_body_add_force(OsmJoltWorld* world, uint32_t body_id, float fx, float fy, float fz);
OSMIUM_JOLT_API void     osmium_jolt_body_add_torque(OsmJoltWorld* world, uint32_t body_id, float tx, float ty, float tz);
OSMIUM_JOLT_API void     osmium_jolt_body_add_impulse(OsmJoltWorld* world, uint32_t body_id, float ix, float iy, float iz);
OSMIUM_JOLT_API void     osmium_jolt_body_add_impulse_at(OsmJoltWorld* world, uint32_t body_id, float ix, float iy, float iz, double px, double py, double pz);
OSMIUM_JOLT_API void     osmium_jolt_body_add_angular_impulse(OsmJoltWorld* world, uint32_t body_id, float ix, float iy, float iz);
OSMIUM_JOLT_API void     osmium_jolt_body_set_motion_type(OsmJoltWorld* world, uint32_t body_id, uint8_t motion_type, int32_t activate);
OSMIUM_JOLT_API void     osmium_jolt_body_activate(OsmJoltWorld* world, uint32_t body_id);
OSMIUM_JOLT_API void     osmium_jolt_body_deactivate(OsmJoltWorld* world, uint32_t body_id);
OSMIUM_JOLT_API uint64_t osmium_jolt_body_get_user_data(const OsmJoltWorld* world, uint32_t body_id);
OSMIUM_JOLT_API void     osmium_jolt_body_set_user_data(OsmJoltWorld* world, uint32_t body_id, uint64_t user_data);
OSMIUM_JOLT_API void     osmium_jolt_body_set_ragdoll_group(OsmJoltWorld* world, uint32_t body_id, uint32_t group_id);

/* Ragdoll groups & per-pair collision exceptions */
OSMIUM_JOLT_API uint32_t osmium_jolt_world_alloc_ragdoll_group(OsmJoltWorld* world);
OSMIUM_JOLT_API void     osmium_jolt_world_add_collision_exception(OsmJoltWorld* world, uint32_t body_a, uint32_t body_b);
OSMIUM_JOLT_API void     osmium_jolt_world_remove_collision_exception(OsmJoltWorld* world, uint32_t body_a, uint32_t body_b);

/* Joints / Constraints */
OSMIUM_JOLT_API uint32_t osmium_jolt_joint_create(OsmJoltWorld* world, const OsmJoltJointDesc* desc);
OSMIUM_JOLT_API void     osmium_jolt_joint_destroy(OsmJoltWorld* world, uint32_t joint_id);
OSMIUM_JOLT_API void     osmium_jolt_joint_set_enabled(OsmJoltWorld* world, uint32_t joint_id, int32_t enabled);
OSMIUM_JOLT_API void     osmium_jolt_joint_set_motor_target_angular_vel(OsmJoltWorld* world, uint32_t joint_id, float wx, float wy, float wz, float max_torque);
OSMIUM_JOLT_API float    osmium_jolt_joint_get_total_lambda(const OsmJoltWorld* world, uint32_t joint_id);

/* Virtual Character Controller (JPH::CharacterVirtual) */
OSMIUM_JOLT_API uint32_t osmium_jolt_char_create(OsmJoltWorld* world, const OsmJoltCharacterDesc* desc);
OSMIUM_JOLT_API void     osmium_jolt_char_destroy(OsmJoltWorld* world, uint32_t char_id);
OSMIUM_JOLT_API int32_t  osmium_jolt_char_update(OsmJoltWorld* world, uint32_t char_id, float dt, float vx, float vy, float vz, OsmJoltCharacterState* out_state);
OSMIUM_JOLT_API int32_t  osmium_jolt_char_get_state(const OsmJoltWorld* world, uint32_t char_id, OsmJoltCharacterState* out_state);
OSMIUM_JOLT_API void     osmium_jolt_char_set_position(OsmJoltWorld* world, uint32_t char_id, double px, double py, double pz);
OSMIUM_JOLT_API uint32_t osmium_jolt_char_get_inner_body_id(const OsmJoltWorld* world, uint32_t char_id);

/* Spatial queries, contact events & radial blasts */
OSMIUM_JOLT_API int32_t  osmium_jolt_raycast(const OsmJoltWorld* world, double ox, double oy, double oz, float dx, float dy, float dz, uint32_t layer_mask, uint32_t ignore_body_id, OsmJoltRaycastHit* out_hit);
OSMIUM_JOLT_API int32_t  osmium_jolt_sphere_cast(const OsmJoltWorld* world, double ox, double oy, double oz, float radius, float dx, float dy, float dz, uint32_t layer_mask, uint32_t ignore_body_id, OsmJoltRaycastHit* out_hit);
OSMIUM_JOLT_API uint32_t osmium_jolt_overlap_sphere(const OsmJoltWorld* world, double cx, double cy, double cz, float radius, uint32_t layer_mask, uint32_t* out_body_ids, uint32_t max_bodies);
OSMIUM_JOLT_API uint32_t osmium_jolt_apply_radial_impulse(OsmJoltWorld* world, double cx, double cy, double cz, float radius, float peak_impulse, float upward_lift, uint32_t layer_mask);
OSMIUM_JOLT_API uint32_t osmium_jolt_pop_contacts(OsmJoltWorld* world, OsmJoltContactEvent* out_events, uint32_t max_events);

#ifdef __cplusplus
}
#endif

#endif /* OSMIUM_JOLT_BRIDGE_H */
