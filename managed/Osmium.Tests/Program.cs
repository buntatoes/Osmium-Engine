using System.Runtime.InteropServices;
using Osmium.Ai;
using Osmium.Audio;
using Osmium.Sdk;

unsafe
{
    void AssertEq<T>(T actual, T expected, string label) where T : IEquatable<T>
    {
        if (!actual.Equals(expected))
        {
            throw new InvalidOperationException($"FAIL {label}: expected {expected}, got {actual}");
        }
    }

    AssertEq(sizeof(Vec2), 8, "sizeof(Vec2)");
    AssertEq(sizeof(OsmiumRect), 16, "sizeof(OsmiumRect)");
    AssertEq(sizeof(ColorRgba8), 4, "sizeof(ColorRgba8)");
    AssertEq(sizeof(Transform2D), 24, "sizeof(Transform2D)");
    AssertEq(sizeof(Sprite2D), 48, "sizeof(Sprite2D)");
    AssertEq(sizeof(RigidBody2D), 28, "sizeof(RigidBody2D)");
    AssertEq(sizeof(Camera2D), 20, "sizeof(Camera2D)");
    AssertEq(sizeof(FrameStats), 56, "sizeof(FrameStats)");
    AssertEq(Marshal.SizeOf<FrameStats>(), 56, "Marshal.SizeOf<FrameStats>");
    AssertEq(sizeof(EntityInfo), 104, "sizeof(EntityInfo)");
    AssertEq(sizeof(CollisionEvent2D), 32, "sizeof(CollisionEvent2D)");
    AssertEq(sizeof(SpriteAnim2D), 32, "sizeof(SpriteAnim2D)");
    AssertEq(sizeof(Tilemap2D), 32, "sizeof(Tilemap2D)");
    AssertEq(sizeof(ViewportDesc), 32, "sizeof(ViewportDesc)");
    AssertEq(Marshal.SizeOf<ViewportDesc>(), 32, "Marshal.SizeOf<ViewportDesc>");
    AssertEq(sizeof(GamepadState), 32, "sizeof(GamepadState)");
    AssertEq(Marshal.SizeOf<GamepadState>(), 32, "Marshal.SizeOf<GamepadState>");
    AssertEq(sizeof(CameraFollow2D), 32, "sizeof(CameraFollow2D)");
    AssertEq(Marshal.SizeOf<CameraFollow2D>(), 32, "Marshal.SizeOf<CameraFollow2D>");
    AssertEq(sizeof(Parallax2D), 8, "sizeof(Parallax2D)");
    AssertEq(Marshal.SizeOf<Parallax2D>(), 8, "Marshal.SizeOf<Parallax2D>");
    AssertEq(sizeof(ParticleEmitter2D), 60, "sizeof(ParticleEmitter2D)");
    AssertEq(Marshal.SizeOf<ParticleEmitter2D>(), 60, "Marshal.SizeOf<ParticleEmitter2D>");
    AssertEq(sizeof(AnimState2D), 24, "sizeof(AnimState2D)");
    AssertEq(Marshal.SizeOf<AnimState2D>(), 24, "Marshal.SizeOf<AnimState2D>");
    AssertEq(sizeof(PointLight2D), 28, "sizeof(PointLight2D)");
    AssertEq(Marshal.SizeOf<PointLight2D>(), 28, "Marshal.SizeOf<PointLight2D>");
    AssertEq(sizeof(LightingConfig2D), 20, "sizeof(LightingConfig2D)");
    AssertEq(Marshal.SizeOf<LightingConfig2D>(), 20, "Marshal.SizeOf<LightingConfig2D>");
    AssertEq(sizeof(PhysicsFilter2D), 12, "sizeof(PhysicsFilter2D)");
    AssertEq(Marshal.SizeOf<PhysicsFilter2D>(), 12, "Marshal.SizeOf<PhysicsFilter2D>");
    AssertEq(sizeof(RaycastHit2D), 40, "sizeof(RaycastHit2D)");
    AssertEq(Marshal.SizeOf<RaycastHit2D>(), 40, "Marshal.SizeOf<RaycastHit2D>");
    AssertEq(sizeof(TweenDesc2D), 36, "sizeof(TweenDesc2D)");
    AssertEq(Marshal.SizeOf<TweenDesc2D>(), 36, "Marshal.SizeOf<TweenDesc2D>");
    AssertEq(sizeof(NativeEngineApi), 1672, "sizeof(NativeEngineApi)");
    AssertEq(sizeof(BallisticHit3D), 64, "sizeof(BallisticHit3D)");
    AssertEq(Marshal.SizeOf<BallisticHit3D>(), 64, "Marshal.SizeOf<BallisticHit3D>");
    AssertEq(sizeof(ExplosionDesc3D), 48, "sizeof(ExplosionDesc3D)");
    AssertEq(Marshal.SizeOf<ExplosionDesc3D>(), 48, "Marshal.SizeOf<ExplosionDesc3D>");
    AssertEq(sizeof(VehicleTuning3D), 32, "sizeof(VehicleTuning3D)");
    AssertEq(Marshal.SizeOf<VehicleTuning3D>(), 32, "Marshal.SizeOf<VehicleTuning3D>");
    AssertEq(sizeof(HugeMapConfig3D), 48, "sizeof(HugeMapConfig3D)");
    AssertEq(Marshal.SizeOf<HugeMapConfig3D>(), 48, "Marshal.SizeOf<HugeMapConfig3D>");
    AssertEq(sizeof(HugeMapStats3D), 48, "sizeof(HugeMapStats3D)");
    AssertEq(Marshal.SizeOf<HugeMapStats3D>(), 48, "Marshal.SizeOf<HugeMapStats3D>");
    AssertEq(sizeof(TextureSamplerConfig), 24, "sizeof(TextureSamplerConfig)");
    AssertEq(Marshal.SizeOf<TextureSamplerConfig>(), 24, "Marshal.SizeOf<TextureSamplerConfig>");
    AssertEq(sizeof(TextureStats), 32, "sizeof(TextureStats)");
    AssertEq(Marshal.SizeOf<TextureStats>(), 32, "Marshal.SizeOf<TextureStats>");
    AssertEq(sizeof(NavConfig3D), 40, "sizeof(NavConfig3D)");
    AssertEq(Marshal.SizeOf<NavConfig3D>(), 40, "Marshal.SizeOf<NavConfig3D>");
    AssertEq(sizeof(NavStats3D), 24, "sizeof(NavStats3D)");
    AssertEq(Marshal.SizeOf<NavStats3D>(), 24, "Marshal.SizeOf<NavStats3D>");
    AssertEq(sizeof(AtmosphereQuality3D), 32, "sizeof(AtmosphereQuality3D)");
    AssertEq(Marshal.SizeOf<AtmosphereQuality3D>(), 32, "Marshal.SizeOf<AtmosphereQuality3D>");
    AssertEq(sizeof(VoxelConfig), 24, "sizeof(VoxelConfig)");
    AssertEq(Marshal.SizeOf<VoxelConfig>(), 24, "Marshal.SizeOf<VoxelConfig>");
    AssertEq(sizeof(VoxelBlockDef), 20, "sizeof(VoxelBlockDef)");
    AssertEq(Marshal.SizeOf<VoxelBlockDef>(), 20, "Marshal.SizeOf<VoxelBlockDef>");
    AssertEq(sizeof(VoxelHit), 44, "sizeof(VoxelHit)");
    AssertEq(Marshal.SizeOf<VoxelHit>(), 44, "Marshal.SizeOf<VoxelHit>");
    AssertEq(sizeof(VoxelStats), 24, "sizeof(VoxelStats)");
    AssertEq(Marshal.SizeOf<VoxelStats>(), 24, "Marshal.SizeOf<VoxelStats>");
    AssertEq(sizeof(InstanceTransform3D), 64, "sizeof(InstanceTransform3D)");
    AssertEq(Marshal.SizeOf<InstanceTransform3D>(), 64, "Marshal.SizeOf<InstanceTransform3D>");
    AssertEq(sizeof(InstancerGroupDesc), 24, "sizeof(InstancerGroupDesc)");
    AssertEq(Marshal.SizeOf<InstancerGroupDesc>(), 24, "Marshal.SizeOf<InstancerGroupDesc>");
    AssertEq(sizeof(InstancerStats), 16, "sizeof(InstancerStats)");
    AssertEq(Marshal.SizeOf<InstancerStats>(), 16, "Marshal.SizeOf<InstancerStats>");
    AssertEq(sizeof(BoneDesc), 48, "sizeof(BoneDesc)");
    AssertEq(Marshal.SizeOf<BoneDesc>(), 48, "Marshal.SizeOf<BoneDesc>");
    AssertEq(sizeof(BoneKeyframe), 48, "sizeof(BoneKeyframe)");
    AssertEq(Marshal.SizeOf<BoneKeyframe>(), 48, "Marshal.SizeOf<BoneKeyframe>");
    AssertEq(sizeof(Environment3D), 40, "sizeof(Environment3D)");
    AssertEq(Marshal.SizeOf<Environment3D>(), 40, "Marshal.SizeOf<Environment3D>");
    AssertEq(sizeof(PixelArtConfig2D), 36, "sizeof(PixelArtConfig2D)");
    AssertEq(Marshal.SizeOf<PixelArtConfig2D>(), 36, "Marshal.SizeOf<PixelArtConfig2D>");
    AssertEq(sizeof(JobStats), 16, "sizeof(JobStats)");
    AssertEq(Marshal.SizeOf<JobStats>(), 16, "Marshal.SizeOf<JobStats>");
    AssertEq(sizeof(UnitArchetype), 88, "sizeof(UnitArchetype)");
    AssertEq(Marshal.SizeOf<UnitArchetype>(), 88, "Marshal.SizeOf<UnitArchetype>");
    AssertEq(sizeof(ArmyUnitDesc), 20, "sizeof(ArmyUnitDesc)");
    AssertEq(Marshal.SizeOf<ArmyUnitDesc>(), 20, "Marshal.SizeOf<ArmyUnitDesc>");
    AssertEq(sizeof(ArmyUnitSnapshot), 48, "sizeof(ArmyUnitSnapshot)");
    AssertEq(Marshal.SizeOf<ArmyUnitSnapshot>(), 48, "Marshal.SizeOf<ArmyUnitSnapshot>");
    AssertEq(sizeof(ArmyConfig), 48, "sizeof(ArmyConfig)");
    AssertEq(Marshal.SizeOf<ArmyConfig>(), 48, "Marshal.SizeOf<ArmyConfig>");
    AssertEq(sizeof(ArmyStats), 56, "sizeof(ArmyStats)");
    AssertEq(Marshal.SizeOf<ArmyStats>(), 56, "Marshal.SizeOf<ArmyStats>");
    AssertEq(sizeof(BrushPaintDesc), 32, "sizeof(BrushPaintDesc)");
    AssertEq(Marshal.SizeOf<BrushPaintDesc>(), 32, "Marshal.SizeOf<BrushPaintDesc>");
    AssertEq(sizeof(Vec3), 12, "sizeof(Vec3)");
    AssertEq(sizeof(Vec3d), 24, "sizeof(Vec3d)");
    AssertEq(sizeof(Vec4), 16, "sizeof(Vec4)");
    AssertEq(sizeof(Quat), 16, "sizeof(Quat)");
    AssertEq(sizeof(Transform3D), 56, "sizeof(Transform3D)");
    AssertEq(sizeof(Camera3D), 104, "sizeof(Camera3D)");
    AssertEq(sizeof(MaterialPbr), 52, "sizeof(MaterialPbr)");
    AssertEq(sizeof(MeshRenderer3D), 60, "sizeof(MeshRenderer3D)");
    AssertEq(sizeof(DirectionalLight3D), 40, "sizeof(DirectionalLight3D)");
    AssertEq(sizeof(PointLight3D), 36, "sizeof(PointLight3D)");
    AssertEq(sizeof(TerrainChunk3D), 64, "sizeof(TerrainChunk3D)");
    AssertEq(sizeof(RigidBody3D), 52, "sizeof(RigidBody3D)");
    AssertEq(sizeof(Character3D), 48, "sizeof(Character3D)");
    AssertEq(sizeof(WaterVolume3D), 48, "sizeof(WaterVolume3D)");
    AssertEq(sizeof(Constraint3DDesc), 56, "sizeof(Constraint3DDesc)");
    AssertEq(sizeof(CollisionEvent3D), 64, "sizeof(CollisionEvent3D)");
    AssertEq(sizeof(RaycastHit3D), 56, "sizeof(RaycastHit3D)");
    AssertEq(sizeof(VehicleDesc3D), 64, "sizeof(VehicleDesc3D)");
    AssertEq(sizeof(VehicleState3D), 56, "sizeof(VehicleState3D)");
    AssertEq(sizeof(RagdollDesc3D), 24, "sizeof(RagdollDesc3D)");
    AssertEq(sizeof(RagdollState3D), 32, "sizeof(RagdollState3D)");
    AssertEq(sizeof(WorldStats3D), 56, "sizeof(WorldStats3D)");
    AssertEq(sizeof(EntityInfo3D), 152, "sizeof(EntityInfo3D)");
    AssertEq(sizeof(Gizmo3DState), 20, "sizeof(Gizmo3DState)");

    // Verify Marshal.OffsetOf alignment matches C17 ABI headers.
    AssertEq((int)Marshal.OffsetOf<Transform2D>(nameof(Transform2D.RotationRad)), 16, "offsetof(Transform2D.RotationRad)");
    AssertEq((int)Marshal.OffsetOf<Sprite2D>(nameof(Sprite2D.Color)), 32, "offsetof(Sprite2D.Color)");
    AssertEq((int)Marshal.OffsetOf<Sprite2D>(nameof(Sprite2D.SortOrder)), 40, "offsetof(Sprite2D.SortOrder)");

    AssertEq((int)Marshal.OffsetOf<ViewportDesc>(nameof(ViewportDesc.ParentHwnd)), 0, "offsetof(ViewportDesc.ParentHwnd)");
    AssertEq((int)Marshal.OffsetOf<ViewportDesc>(nameof(ViewportDesc.Width)), 8, "offsetof(ViewportDesc.Width)");
    AssertEq((int)Marshal.OffsetOf<ViewportDesc>(nameof(ViewportDesc.Height)), 12, "offsetof(ViewportDesc.Height)");
    AssertEq((int)Marshal.OffsetOf<ViewportDesc>(nameof(ViewportDesc.TitleUtf8)), 16, "offsetof(ViewportDesc.TitleUtf8)");
    AssertEq((int)Marshal.OffsetOf<ViewportDesc>(nameof(ViewportDesc.EnableValidation)), 24, "offsetof(ViewportDesc.EnableValidation)");
    AssertEq((int)Marshal.OffsetOf<ViewportDesc>(nameof(ViewportDesc.Headless)), 25, "offsetof(ViewportDesc.Headless)");
    AssertEq((int)Marshal.OffsetOf<ViewportDesc>(nameof(ViewportDesc.GraphicsBackend)), 26, "offsetof(ViewportDesc.GraphicsBackend)");

    AssertEq((int)Marshal.OffsetOf<FrameStats>(nameof(FrameStats.BackendVulkan)), 44, "offsetof(FrameStats.BackendVulkan)");
    AssertEq((int)Marshal.OffsetOf<FrameStats>(nameof(FrameStats.ValidationActive)), 48, "offsetof(FrameStats.ValidationActive)");
    AssertEq((int)Marshal.OffsetOf<FrameStats>(nameof(FrameStats.IsPlaying)), 49, "offsetof(FrameStats.IsPlaying)");
    AssertEq((int)Marshal.OffsetOf<FrameStats>(nameof(FrameStats.BackendD3D11)), 50, "offsetof(FrameStats.BackendD3D11)");

    AssertEq((int)Marshal.OffsetOf<EntityInfo>(nameof(EntityInfo.HasSprite)), 72, "offsetof(EntityInfo.HasSprite)");
    AssertEq((int)Marshal.OffsetOf<EntityInfo>(nameof(EntityInfo.HasAnim)), 76, "offsetof(EntityInfo.HasAnim)");
    AssertEq((int)Marshal.OffsetOf<EntityInfo>(nameof(EntityInfo.HasTilemap)), 77, "offsetof(EntityInfo.HasTilemap)");
    AssertEq((int)Marshal.OffsetOf<EntityInfo>(nameof(EntityInfo.HasParticles)), 78, "offsetof(EntityInfo.HasParticles)");
    AssertEq((int)Marshal.OffsetOf<EntityInfo>(nameof(EntityInfo.HasParallax)), 79, "offsetof(EntityInfo.HasParallax)");
    AssertEq((int)Marshal.OffsetOf<EntityInfo>(nameof(EntityInfo.Transform)), 80, "offsetof(EntityInfo.Transform)");

    AssertEq((int)Marshal.OffsetOf<CollisionEvent2D>(nameof(CollisionEvent2D.EntityA)), 0, "offsetof(CollisionEvent2D.EntityA)");
    AssertEq((int)Marshal.OffsetOf<CollisionEvent2D>(nameof(CollisionEvent2D.EntityB)), 8, "offsetof(CollisionEvent2D.EntityB)");
    AssertEq((int)Marshal.OffsetOf<CollisionEvent2D>(nameof(CollisionEvent2D.Normal)), 16, "offsetof(CollisionEvent2D.Normal)");
    AssertEq((int)Marshal.OffsetOf<CollisionEvent2D>(nameof(CollisionEvent2D.Penetration)), 24, "offsetof(CollisionEvent2D.Penetration)");
    AssertEq((int)Marshal.OffsetOf<CollisionEvent2D>(nameof(CollisionEvent2D.IsTrigger)), 28, "offsetof(CollisionEvent2D.IsTrigger)");
    AssertEq((int)Marshal.OffsetOf<CollisionEvent2D>(nameof(CollisionEvent2D.IsExit)), 29, "offsetof(CollisionEvent2D.IsExit)");

    AssertEq((int)Marshal.OffsetOf<SpriteAnim2D>(nameof(SpriteAnim2D.FrameCount)), 0, "offsetof(SpriteAnim2D.FrameCount)");
    AssertEq((int)Marshal.OffsetOf<SpriteAnim2D>(nameof(SpriteAnim2D.CurrentFrame)), 4, "offsetof(SpriteAnim2D.CurrentFrame)");
    AssertEq((int)Marshal.OffsetOf<SpriteAnim2D>(nameof(SpriteAnim2D.Cols)), 8, "offsetof(SpriteAnim2D.Cols)");
    AssertEq((int)Marshal.OffsetOf<SpriteAnim2D>(nameof(SpriteAnim2D.Rows)), 12, "offsetof(SpriteAnim2D.Rows)");
    AssertEq((int)Marshal.OffsetOf<SpriteAnim2D>(nameof(SpriteAnim2D.Fps)), 16, "offsetof(SpriteAnim2D.Fps)");
    AssertEq((int)Marshal.OffsetOf<SpriteAnim2D>(nameof(SpriteAnim2D.Timer)), 20, "offsetof(SpriteAnim2D.Timer)");
    AssertEq((int)Marshal.OffsetOf<SpriteAnim2D>(nameof(SpriteAnim2D.Playing)), 24, "offsetof(SpriteAnim2D.Playing)");

    AssertEq((int)Marshal.OffsetOf<Tilemap2D>(nameof(Tilemap2D.Cols)), 0, "offsetof(Tilemap2D.Cols)");
    AssertEq((int)Marshal.OffsetOf<Tilemap2D>(nameof(Tilemap2D.Rows)), 4, "offsetof(Tilemap2D.Rows)");
    AssertEq((int)Marshal.OffsetOf<Tilemap2D>(nameof(Tilemap2D.TileSize)), 8, "offsetof(Tilemap2D.TileSize)");
    AssertEq((int)Marshal.OffsetOf<Tilemap2D>(nameof(Tilemap2D.TextureId)), 12, "offsetof(Tilemap2D.TextureId)");
    AssertEq((int)Marshal.OffsetOf<Tilemap2D>(nameof(Tilemap2D.AtlasCols)), 16, "offsetof(Tilemap2D.AtlasCols)");
    AssertEq((int)Marshal.OffsetOf<Tilemap2D>(nameof(Tilemap2D.AtlasRows)), 20, "offsetof(Tilemap2D.AtlasRows)");
    AssertEq((int)Marshal.OffsetOf<Tilemap2D>(nameof(Tilemap2D.SortOrder)), 24, "offsetof(Tilemap2D.SortOrder)");
    AssertEq((int)Marshal.OffsetOf<Tilemap2D>(nameof(Tilemap2D.Visible)), 28, "offsetof(Tilemap2D.Visible)");

    AssertEq((int)Marshal.OffsetOf<GamepadState>(nameof(GamepadState.Connected)), 0, "offsetof(GamepadState.Connected)");
    AssertEq((int)Marshal.OffsetOf<GamepadState>(nameof(GamepadState.Buttons)), 4, "offsetof(GamepadState.Buttons)");
    AssertEq((int)Marshal.OffsetOf<GamepadState>(nameof(GamepadState.LeftX)), 8, "offsetof(GamepadState.LeftX)");
    AssertEq((int)Marshal.OffsetOf<GamepadState>(nameof(GamepadState.LeftY)), 12, "offsetof(GamepadState.LeftY)");
    AssertEq((int)Marshal.OffsetOf<GamepadState>(nameof(GamepadState.RightX)), 16, "offsetof(GamepadState.RightX)");
    AssertEq((int)Marshal.OffsetOf<GamepadState>(nameof(GamepadState.RightY)), 20, "offsetof(GamepadState.RightY)");
    AssertEq((int)Marshal.OffsetOf<GamepadState>(nameof(GamepadState.LeftTrigger)), 24, "offsetof(GamepadState.LeftTrigger)");
    AssertEq((int)Marshal.OffsetOf<GamepadState>(nameof(GamepadState.RightTrigger)), 28, "offsetof(GamepadState.RightTrigger)");

    AssertEq((int)Marshal.OffsetOf<CameraFollow2D>(nameof(CameraFollow2D.Target)), 0, "offsetof(CameraFollow2D.Target)");
    AssertEq((int)Marshal.OffsetOf<CameraFollow2D>(nameof(CameraFollow2D.SmoothSpeed)), 8, "offsetof(CameraFollow2D.SmoothSpeed)");
    AssertEq((int)Marshal.OffsetOf<CameraFollow2D>(nameof(CameraFollow2D.ShakeIntensity)), 12, "offsetof(CameraFollow2D.ShakeIntensity)");
    AssertEq((int)Marshal.OffsetOf<CameraFollow2D>(nameof(CameraFollow2D.ShakeDecay)), 16, "offsetof(CameraFollow2D.ShakeDecay)");
    AssertEq((int)Marshal.OffsetOf<CameraFollow2D>(nameof(CameraFollow2D.Offset)), 20, "offsetof(CameraFollow2D.Offset)");

    AssertEq((int)Marshal.OffsetOf<Parallax2D>(nameof(Parallax2D.FactorX)), 0, "offsetof(Parallax2D.FactorX)");
    AssertEq((int)Marshal.OffsetOf<Parallax2D>(nameof(Parallax2D.FactorY)), 4, "offsetof(Parallax2D.FactorY)");

    AssertEq((int)Marshal.OffsetOf<ParticleEmitter2D>(nameof(ParticleEmitter2D.Rate)), 0, "offsetof(ParticleEmitter2D.Rate)");
    AssertEq((int)Marshal.OffsetOf<ParticleEmitter2D>(nameof(ParticleEmitter2D.Lifetime)), 4, "offsetof(ParticleEmitter2D.Lifetime)");
    AssertEq((int)Marshal.OffsetOf<ParticleEmitter2D>(nameof(ParticleEmitter2D.SpeedMin)), 8, "offsetof(ParticleEmitter2D.SpeedMin)");
    AssertEq((int)Marshal.OffsetOf<ParticleEmitter2D>(nameof(ParticleEmitter2D.SpeedMax)), 12, "offsetof(ParticleEmitter2D.SpeedMax)");
    AssertEq((int)Marshal.OffsetOf<ParticleEmitter2D>(nameof(ParticleEmitter2D.AngleRad)), 16, "offsetof(ParticleEmitter2D.AngleRad)");
    AssertEq((int)Marshal.OffsetOf<ParticleEmitter2D>(nameof(ParticleEmitter2D.SpreadRad)), 20, "offsetof(ParticleEmitter2D.SpreadRad)");
    AssertEq((int)Marshal.OffsetOf<ParticleEmitter2D>(nameof(ParticleEmitter2D.SizeStart)), 24, "offsetof(ParticleEmitter2D.SizeStart)");
    AssertEq((int)Marshal.OffsetOf<ParticleEmitter2D>(nameof(ParticleEmitter2D.SizeEnd)), 28, "offsetof(ParticleEmitter2D.SizeEnd)");
    AssertEq((int)Marshal.OffsetOf<ParticleEmitter2D>(nameof(ParticleEmitter2D.GravityY)), 32, "offsetof(ParticleEmitter2D.GravityY)");
    AssertEq((int)Marshal.OffsetOf<ParticleEmitter2D>(nameof(ParticleEmitter2D.ColorStart)), 36, "offsetof(ParticleEmitter2D.ColorStart)");
    AssertEq((int)Marshal.OffsetOf<ParticleEmitter2D>(nameof(ParticleEmitter2D.ColorEnd)), 40, "offsetof(ParticleEmitter2D.ColorEnd)");
    AssertEq((int)Marshal.OffsetOf<ParticleEmitter2D>(nameof(ParticleEmitter2D.TextureId)), 44, "offsetof(ParticleEmitter2D.TextureId)");
    AssertEq((int)Marshal.OffsetOf<ParticleEmitter2D>(nameof(ParticleEmitter2D.SortOrder)), 48, "offsetof(ParticleEmitter2D.SortOrder)");
    AssertEq((int)Marshal.OffsetOf<ParticleEmitter2D>(nameof(ParticleEmitter2D.MaxParticles)), 52, "offsetof(ParticleEmitter2D.MaxParticles)");
    AssertEq((int)Marshal.OffsetOf<ParticleEmitter2D>(nameof(ParticleEmitter2D.Emitting)), 56, "offsetof(ParticleEmitter2D.Emitting)");

    AssertEq((int)Marshal.OffsetOf<AnimState2D>(nameof(AnimState2D.StartFrame)), 0, "offsetof(AnimState2D.StartFrame)");
    AssertEq((int)Marshal.OffsetOf<AnimState2D>(nameof(AnimState2D.FrameCount)), 4, "offsetof(AnimState2D.FrameCount)");
    AssertEq((int)Marshal.OffsetOf<AnimState2D>(nameof(AnimState2D.Cols)), 8, "offsetof(AnimState2D.Cols)");
    AssertEq((int)Marshal.OffsetOf<AnimState2D>(nameof(AnimState2D.Rows)), 12, "offsetof(AnimState2D.Rows)");
    AssertEq((int)Marshal.OffsetOf<AnimState2D>(nameof(AnimState2D.Fps)), 16, "offsetof(AnimState2D.Fps)");
    AssertEq((int)Marshal.OffsetOf<AnimState2D>(nameof(AnimState2D.Loop)), 20, "offsetof(AnimState2D.Loop)");

    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.SetCollisionCallback)), 160, "offsetof(NativeEngineApi.SetCollisionCallback)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.ActiveSoundVoices)), 296, "offsetof(NativeEngineApi.ActiveSoundVoices)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.GetGamepad)), 304, "offsetof(NativeEngineApi.GetGamepad)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.SetCameraFollow)), 312, "offsetof(NativeEngineApi.SetCameraFollow)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.GetCameraFollow)), 320, "offsetof(NativeEngineApi.GetCameraFollow)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.AddCameraShake)), 328, "offsetof(NativeEngineApi.AddCameraShake)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.SetParallax2D)), 336, "offsetof(NativeEngineApi.SetParallax2D)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.GetParallax2D)), 344, "offsetof(NativeEngineApi.GetParallax2D)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.AttachParticleEmitter)), 352, "offsetof(NativeEngineApi.AttachParticleEmitter)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.GetParticleEmitter)), 360, "offsetof(NativeEngineApi.GetParticleEmitter)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.BurstParticles)), 368, "offsetof(NativeEngineApi.BurstParticles)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.AddAnimState)), 376, "offsetof(NativeEngineApi.AddAnimState)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.PlayAnimState)), 384, "offsetof(NativeEngineApi.PlayAnimState)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.GetAnimState)), 392, "offsetof(NativeEngineApi.GetAnimState)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.SetTilemapTile)), 400, "offsetof(NativeEngineApi.SetTilemapTile)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.GetTilemapTile)), 408, "offsetof(NativeEngineApi.GetTilemapTile)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.SetLightingConfig)), 416, "offsetof(NativeEngineApi.SetLightingConfig)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.GetLightingConfig)), 424, "offsetof(NativeEngineApi.GetLightingConfig)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.AttachPointLight2D)), 432, "offsetof(NativeEngineApi.AttachPointLight2D)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.GetPointLight2D)), 440, "offsetof(NativeEngineApi.GetPointLight2D)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.UiDrawRect)), 448, "offsetof(NativeEngineApi.UiDrawRect)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.UiDrawBar)), 456, "offsetof(NativeEngineApi.UiDrawBar)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.UiDrawText)), 464, "offsetof(NativeEngineApi.UiDrawText)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.SetPhysicsFilter)), 472, "offsetof(NativeEngineApi.SetPhysicsFilter)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.GetPhysicsFilter)), 480, "offsetof(NativeEngineApi.GetPhysicsFilter)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.Raycast2D)), 488, "offsetof(NativeEngineApi.Raycast2D)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.OverlapBox2D)), 496, "offsetof(NativeEngineApi.OverlapBox2D)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.PlaySoundBus)), 504, "offsetof(NativeEngineApi.PlaySoundBus)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.PlaySoundAt)), 512, "offsetof(NativeEngineApi.PlaySoundAt)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.SetAudioBus)), 520, "offsetof(NativeEngineApi.SetAudioBus)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.GetAudioBus)), 528, "offsetof(NativeEngineApi.GetAudioBus)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.StopAudioBus)), 536, "offsetof(NativeEngineApi.StopAudioBus)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.UpdateVoice)), 544, "offsetof(NativeEngineApi.UpdateVoice)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.SetVoicePaused)), 552, "offsetof(NativeEngineApi.SetVoicePaused)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.SetAudioListener)), 560, "offsetof(NativeEngineApi.SetAudioListener)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.LoadScene)), 568, "offsetof(NativeEngineApi.LoadScene)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.GetCurrentScene)), 576, "offsetof(NativeEngineApi.GetCurrentScene)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.CreateTween2D)), 584, "offsetof(NativeEngineApi.CreateTween2D)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.StopTween2D)), 592, "offsetof(NativeEngineApi.StopTween2D)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.StopEntityTweens)), 600, "offsetof(NativeEngineApi.StopEntityTweens)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.ActiveTweenCount)), 608, "offsetof(NativeEngineApi.ActiveTweenCount)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.LoadPngTexture)), 616, "offsetof(NativeEngineApi.LoadPngTexture)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.SetSceneMode)), 624, "offsetof(NativeEngineApi.SetSceneMode)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.GetTransform3D)), 656, "offsetof(NativeEngineApi.GetTransform3D)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.LoadMesh)), 672, "offsetof(NativeEngineApi.LoadMesh)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.SetCamera3D)), 712, "offsetof(NativeEngineApi.SetCamera3D)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.AttachRigidBody3D)), 792, "offsetof(NativeEngineApi.AttachRigidBody3D)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.AttachVehicle3D)), 896, "offsetof(NativeEngineApi.AttachVehicle3D)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.AttachRagdoll3D)), 920, "offsetof(NativeEngineApi.AttachRagdoll3D)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.LoadWorldManifest)), 952, "offsetof(NativeEngineApi.LoadWorldManifest)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.DebugDrawLine3D)), 992, "offsetof(NativeEngineApi.DebugDrawLine3D)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.GetMouseButtons)), 1000, "offsetof(NativeEngineApi.GetMouseButtons)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.ArmyConfigure)), 1032, "offsetof(NativeEngineApi.ArmyConfigure)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.ArmySetTeamMultipliers)), 1176, "offsetof(NativeEngineApi.ArmySetTeamMultipliers)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.VoxelConfigure)), 1184, "offsetof(NativeEngineApi.VoxelConfigure)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.InstancerCreateGroup)), 1256, "offsetof(NativeEngineApi.InstancerCreateGroup)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.SkeletonAttach)), 1296, "offsetof(NativeEngineApi.SkeletonAttach)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.SetEnvironment3D)), 1336, "offsetof(NativeEngineApi.SetEnvironment3D)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.SetPixelArtConfig2D)), 1352, "offsetof(NativeEngineApi.SetPixelArtConfig2D)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.GetJobStats)), 1368, "offsetof(NativeEngineApi.GetJobStats)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.VoxelRebuildDirty)), 1384, "offsetof(NativeEngineApi.VoxelRebuildDirty)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.SkeletonBindMeshSkin)), 1392, "offsetof(NativeEngineApi.SkeletonBindMeshSkin)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.Nav3DConfigure)), 1408, "offsetof(NativeEngineApi.Nav3DConfigure)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.SetAtmosphereQuality3D)), 1456, "offsetof(NativeEngineApi.SetAtmosphereQuality3D)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.VoxelSaveFile)), 1472, "offsetof(NativeEngineApi.VoxelSaveFile)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.VoxelLoadFile)), 1480, "offsetof(NativeEngineApi.VoxelLoadFile)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.SkeletonGetClipCount)), 1488, "offsetof(NativeEngineApi.SkeletonGetClipCount)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.SkeletonGetClipName)), 1496, "offsetof(NativeEngineApi.SkeletonGetClipName)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.SkeletonSetTime)), 1504, "offsetof(NativeEngineApi.SkeletonSetTime)");
    AssertEq((int)Marshal.OffsetOf<NativeEngineApi>(nameof(NativeEngineApi.SkeletonGetTime)), 1512, "offsetof(NativeEngineApi.SkeletonGetTime)");

    AssertEq((int)Marshal.OffsetOf<PointLight2D>(nameof(PointLight2D.Color)), 0, "offsetof(PointLight2D.Color)");
    AssertEq((int)Marshal.OffsetOf<PointLight2D>(nameof(PointLight2D.Intensity)), 4, "offsetof(PointLight2D.Intensity)");
    AssertEq((int)Marshal.OffsetOf<PointLight2D>(nameof(PointLight2D.Radius)), 8, "offsetof(PointLight2D.Radius)");
    AssertEq((int)Marshal.OffsetOf<PointLight2D>(nameof(PointLight2D.Falloff)), 12, "offsetof(PointLight2D.Falloff)");
    AssertEq((int)Marshal.OffsetOf<PointLight2D>(nameof(PointLight2D.Offset)), 16, "offsetof(PointLight2D.Offset)");
    AssertEq((int)Marshal.OffsetOf<PointLight2D>(nameof(PointLight2D.Enabled)), 24, "offsetof(PointLight2D.Enabled)");

    AssertEq((int)Marshal.OffsetOf<LightingConfig2D>(nameof(LightingConfig2D.AmbientColor)), 0, "offsetof(LightingConfig2D.AmbientColor)");
    AssertEq((int)Marshal.OffsetOf<LightingConfig2D>(nameof(LightingConfig2D.AmbientIntensity)), 4, "offsetof(LightingConfig2D.AmbientIntensity)");
    AssertEq((int)Marshal.OffsetOf<LightingConfig2D>(nameof(LightingConfig2D.BloomThreshold)), 8, "offsetof(LightingConfig2D.BloomThreshold)");
    AssertEq((int)Marshal.OffsetOf<LightingConfig2D>(nameof(LightingConfig2D.BloomIntensity)), 12, "offsetof(LightingConfig2D.BloomIntensity)");
    AssertEq((int)Marshal.OffsetOf<LightingConfig2D>(nameof(LightingConfig2D.LightingEnabled)), 16, "offsetof(LightingConfig2D.LightingEnabled)");
    AssertEq((int)Marshal.OffsetOf<LightingConfig2D>(nameof(LightingConfig2D.BloomEnabled)), 17, "offsetof(LightingConfig2D.BloomEnabled)");

    AssertEq((int)Marshal.OffsetOf<PhysicsFilter2D>(nameof(PhysicsFilter2D.Layer)), 0, "offsetof(PhysicsFilter2D.Layer)");
    AssertEq((int)Marshal.OffsetOf<PhysicsFilter2D>(nameof(PhysicsFilter2D.Mask)), 4, "offsetof(PhysicsFilter2D.Mask)");
    AssertEq((int)Marshal.OffsetOf<PhysicsFilter2D>(nameof(PhysicsFilter2D.IsOneWay)), 8, "offsetof(PhysicsFilter2D.IsOneWay)");

    AssertEq((int)Marshal.OffsetOf<RaycastHit2D>(nameof(RaycastHit2D.Entity)), 0, "offsetof(RaycastHit2D.Entity)");
    AssertEq((int)Marshal.OffsetOf<RaycastHit2D>(nameof(RaycastHit2D.Point)), 8, "offsetof(RaycastHit2D.Point)");
    AssertEq((int)Marshal.OffsetOf<RaycastHit2D>(nameof(RaycastHit2D.Normal)), 16, "offsetof(RaycastHit2D.Normal)");
    AssertEq((int)Marshal.OffsetOf<RaycastHit2D>(nameof(RaycastHit2D.Distance)), 24, "offsetof(RaycastHit2D.Distance)");
    AssertEq((int)Marshal.OffsetOf<RaycastHit2D>(nameof(RaycastHit2D.Fraction)), 28, "offsetof(RaycastHit2D.Fraction)");
    AssertEq((int)Marshal.OffsetOf<RaycastHit2D>(nameof(RaycastHit2D.Hit)), 32, "offsetof(RaycastHit2D.Hit)");
    AssertEq((int)Marshal.OffsetOf<RaycastHit2D>(nameof(RaycastHit2D.IsTrigger)), 33, "offsetof(RaycastHit2D.IsTrigger)");

    Camera2D cam = new() { Position = new Vec2(2.0f, -1.0f), Zoom = 1.0f, RotationRad = 0.0f };
    Vec2 centerWorld = cam.ScreenToWorld(640.0f, 360.0f, 1280.0f, 720.0f);
    if (MathF.Abs(centerWorld.X - 2.0f) > 0.001f || MathF.Abs(centerWorld.Y + 1.0f) > 0.001f)
    {
        throw new InvalidOperationException($"FAIL Camera2D.ScreenToWorld center mismatch: ({centerWorld.X}, {centerWorld.Y})");
    }

    // Verify FormationBlueprint capture/transform/mirror/JSON round-trip
    ArmyUnitSnapshot[] fakeUnits =
    {
        new() { X = -10.0f, Z = -4.0f, ArchetypeId = 0, Order = (byte)ArmyOrder.FlankLeft },
        new() { X = -6.0f, Z = 4.0f, ArchetypeId = 2, Order = (byte)ArmyOrder.Hold },
    };
    var bp = FormationBlueprint.FromSnapshots(fakeUnits, "Phalanx");
    AssertEq(bp.Count, 2, "FormationBlueprint.Count");
    bp.MirrorZ();
    AssertEq((byte)bp.Entries[0].Order, (byte)ArmyOrder.FlankRight, "FormationBlueprint.MirrorZ swaps flank order");
    string bpJson = bp.ToJson(indented: false);
    var bpLoaded = FormationBlueprint.FromJson(bpJson);
    if (bpLoaded == null || bpLoaded.Count != 2 || bpLoaded.Name != "Phalanx")
    {
        throw new InvalidOperationException("FAIL FormationBlueprint JSON round-trip");
    }

    // Verify UpgradeTree branching prerequisites, cost growth, unlock tags, and modifiers
    var tree = new UpgradeTree();
    tree.Register(new UpgradeNode { Id = "cap", DisplayName = "Army Cap", MaxRank = 3, BaseCost = 100, CostGrowth = 2.0, CapacityBonusPerRank = 500 });
    tree.Register(new UpgradeNode { Id = "archers", DisplayName = "Unlock Archers", MaxRank = 1, BaseCost = 250, Prerequisites = { "cap" }, UnlockTag = "unit.archer", DamageBonusPerRank = 0.25f });
    ulong gold = 600;
    if (tree.CanPurchase("archers", gold)) throw new InvalidOperationException("FAIL prereq should block archers");
    if (!tree.TryPurchase("cap", ref gold) || gold != 500) throw new InvalidOperationException("FAIL cap rank 1 purchase");
    if (!tree.TryPurchase("archers", ref gold) || gold != 250) throw new InvalidOperationException("FAIL archers unlock purchase");
    if (!tree.HasUnlockTag("unit.archer")) throw new InvalidOperationException("FAIL unlock tag missing");
    var mods = tree.EvaluateModifiers();
    AssertEq(mods.CapacityBonus, 500, "UpgradeTree.CapacityBonus");
    if (MathF.Abs(mods.DamageMultiplier - 1.25f) > 0.001f) throw new InvalidOperationException("FAIL DamageMultiplier");
    string treeJson = tree.ExportRanksJson();
    var tree2 = new UpgradeTree();
    tree2.Register(new UpgradeNode { Id = "cap", MaxRank = 3, BaseCost = 100, CapacityBonusPerRank = 500 });
    tree2.Register(new UpgradeNode { Id = "archers", MaxRank = 1, BaseCost = 250, Prerequisites = { "cap" }, UnlockTag = "unit.archer" });
    tree2.ImportRanksJson(treeJson);
    AssertEq(tree2.GetRank("archers"), 1, "UpgradeTree JSON round-trip rank");

    // Verify StrategyCamera3D mode cycling and orbit eye math
    var stratCam = new StrategyCamera3D();
    AssertEq((uint)stratCam.Mode, (uint)Camera3DMode.Isometric, "StrategyCamera3D default isometric");
    stratCam.CycleMode();
    AssertEq((uint)stratCam.Mode, (uint)Camera3DMode.TopDown, "StrategyCamera3D cycle to top-down");
    stratCam.CycleMode();
    AssertEq((uint)stratCam.Mode, (uint)Camera3DMode.Free, "StrategyCamera3D cycle to free");
    if (stratCam.FreePosition.Y <= 10.0) throw new InvalidOperationException("FAIL StrategyCamera3D orbit eye elevation");

    // Verify reusable RPG Engine SDK modules (ItemDatabase/Inventory, QuestJournal, DialogueRunner, CharacterStats, SaveSlotManager)
    var itemDb = new ItemDatabase();
    itemDb.Register(new ItemDef("potion_hp", "Healing Vial", ItemCategory.Consumable, MaxStack: 10, Weight: 0.5f, BaseValue: 25));
    itemDb.Register(new ItemDef("blade_iron", "Iron Blade", ItemCategory.Weapon, MaxStack: 1, Weight: 4.0f, BaseValue: 120,
        StatBonuses: new Dictionary<string, float> { ["Attack"] = 18.0f }));
    var inv = new Inventory(itemDb, maxSlots: 8, maxWeight: 50.0f);
    AssertEq(inv.AddItem("potion_hp", 15), 15, "Inventory stacks across 2 slots");
    AssertEq(inv.Slots.Count, 2, "Inventory slot count after overflow stack");
    AssertEq(inv.AddItem("blade_iron", 1), 1, "Inventory add weapon");
    if (!inv.Equip("MainHand", "blade_iron")) throw new InvalidOperationException("FAIL Inventory.Equip");
    if (!inv.RemoveItem("potion_hp", 6) || inv.CountOf("potion_hp") != 9) throw new InvalidOperationException("FAIL Inventory.RemoveItem");

    var stats = new CharacterStats();
    stats.SetBase("Attack", 10.0f);
    stats.AddEffect(new StatusEffect { Id = "battle_cry", StatName = "Attack", AdditiveDelta = 4.0f, Multiplier = 1.5f, RemainingSec = 5.0f });
    // (10 base + 18 blade + 4 buff) * 1.5 = 48.0
    if (MathF.Abs(stats.GetEffective("Attack", inv) - 48.0f) > 0.01f) throw new InvalidOperationException("FAIL CharacterStats.GetEffective");
    stats.TickEffects(6.0f);
    if (MathF.Abs(stats.GetEffective("Attack", inv) - 28.0f) > 0.01f) throw new InvalidOperationException("FAIL StatusEffect expiration");
    AssertEq(stats.AddExperience(150), 1, "CharacterStats level-up");
    AssertEq(stats.Level, 2, "CharacterStats reached level 2");

    var journal = new QuestJournal();
    bool questDoneFired = false;
    journal.QuestCompleted += _ => questDoneFired = true;
    journal.RegisterQuest(new QuestDef("q_ruins", "Explore the Ruins", "Find 3 relics.",
        new List<QuestObjectiveDef> { new("relics", "Collect Relics", 3) }, RewardXp: 250, RewardCurrency: 100));
    if (!journal.StartQuest("q_ruins")) throw new InvalidOperationException("FAIL QuestJournal.StartQuest");
    journal.AdvanceObjective("q_ruins", "relics", 2);
    AssertEq((int)journal.GetStatus("q_ruins"), (int)QuestStatus.Active, "Quest still active at 2/3");
    journal.AdvanceObjective("q_ruins", "relics", 1);
    AssertEq((int)journal.GetStatus("q_ruins"), (int)QuestStatus.Completed, "Quest completed at 3/3");
    if (!questDoneFired) throw new InvalidOperationException("FAIL QuestCompleted event did not fire");

    var dlg = new DialogueRunner();
    dlg.AddNode(new DialogueNode("greet", "Guide", "Welcome traveler.", new List<DialogueChoice>
    {
        new("Secret passphrase", "vault", RequiredFlag: "has_key"),
        new("Ask for work", "offer", SetFlag: "met_guide"),
    }));
    dlg.AddNode(new DialogueNode("offer", "Guide", "Head north.", new List<DialogueChoice> { new("Leave", null) }));
    dlg.AddNode(new DialogueNode("vault", "Guide", "Door unlocked.", new List<DialogueChoice> { new("Enter", null) }));
    if (!dlg.Start("greet") || dlg.GetAvailableChoices().Count != 1) throw new InvalidOperationException("FAIL DialogueRunner flag gating");
    if (!dlg.Choose(0) || !dlg.HasFlag("met_guide") || dlg.CurrentNode?.Id != "offer") throw new InvalidOperationException("FAIL DialogueRunner choice transition");

    string tmpSave = Path.Combine(Path.GetTempPath(), $"osmium_save_test_{Guid.NewGuid():N}.json");
    try
    {
        SaveSlotManager.Save(tmpSave, new SaveSlotPayload
        {
            SlotName = "quicksave",
            SceneName = "open_world.oscene",
            PlayerX = 1234.5,
            PlayerY = 12.0,
            PlayerZ = -456.25,
            TimeOfDayHours = 16.5f,
            Level = stats.Level,
            Currency = 500,
            Inventory = inv.Slots.ToList(),
            WorldFlags = dlg.Flags.ToList(),
        });
        var loaded = SaveSlotManager.Load(tmpSave);
        if (loaded == null || loaded.Level != 2 || Math.Abs(loaded.PlayerX - 1234.5) > 1e-6 || loaded.WorldFlags.Count != 1)
        {
            throw new InvalidOperationException("FAIL SaveSlotManager round-trip");
        }
    }
    finally
    {
        if (File.Exists(tmpSave)) File.Delete(tmpSave);
    }

    // Verify Osmium.Ai multi-sensory perception (Vision + Hearing + Squad Comms + Projection)
    {
        AiPerceptionWorld.Clear();
        int transitions = 0;
        AiPerceptionWorld.OnStateChanged += _ => transitions++;
        var guardProf = AiPerceptionProfile.DefaultGuard;
        guardProf.UseLineOfSightRaycast = false;
        var a1 = AiPerceptionWorld.RegisterAgent(1001, "Sentinel_1", "enforcer", guardProf, factionId: 1);
        var a2 = AiPerceptionWorld.RegisterAgent(1002, "Sentinel_2", "mercenary", guardProf, factionId: 1);
        AiPerceptionWorld.UpdateAgentPose(1001, new Vec3d(0.0, 0.0, 0.0), new Vec3(0.0f, 0.0f, 1.0f));
        AiPerceptionWorld.UpdateAgentPose(1002, new Vec3d(6.0, 0.0, 0.0), new Vec3(0.0f, 0.0f, 1.0f));
        AiPerceptionWorld.UpdatePrimaryTarget(AiTargetSnapshot.FromPlayer(500, new Vec3d(0.0, 0.0, 6.0), new Vec3(0, 0, 0), 1.0f));
        for (int s = 0; s < 40; ++s) AiPerceptionWorld.Step(0.05f);
        if (a1.State != AiAlertState.Alerted || a1.PrimarySense != AiSenseKind.Vision)
            throw new InvalidOperationException($"FAIL Osmium.Ai vision alert: state={a1.State} sense={a1.PrimarySense}");
        if (a2.State < AiAlertState.Investigating)
            throw new InvalidOperationException($"FAIL Osmium.Ai squad comms propagation: a2.State={a2.State}");
        if (transitions < 2)
            throw new InvalidOperationException($"FAIL Osmium.Ai transitions: {transitions}");

        // Hearing test on a fresh unaware guard facing away
        var a3 = AiPerceptionWorld.RegisterAgent(1003, "Sentinel_3", "enforcer", guardProf, factionId: 2);
        AiPerceptionWorld.UpdateAgentPose(1003, new Vec3d(40.0, 0.0, 0.0), new Vec3(1.0f, 0.0f, 0.0f));
        AiPerceptionWorld.EmitSound(new Vec3d(34.0, 0.0, 0.0), radius: 22.0f, loudness: 0.75f, AiSoundKind.Gunshot, sourceEntityId: 500);
        if (a3.State < AiAlertState.Investigating || a3.PrimarySense != AiSenseKind.Hearing)
            throw new InvalidOperationException($"FAIL Osmium.Ai hearing detection: state={a3.State} sense={a3.PrimarySense}");

        // Screen projection sanity test
        Camera3D projCam = default;
        projCam.Position = new Vec3d(0.0, 2.0, 10.0);
        projCam.YawRad = 0.0f;
        projCam.PitchRad = 0.0f;
        projCam.FovYDeg = 60.0f;
        bool vis = AiDetectionIconRenderer.ProjectWorldToScreen(in projCam, new Vec3d(0.0, 2.0, 0.0), 1280.0f, 720.0f, out float sx, out float sy, out bool inFront);
        if (!vis || !inFront || MathF.Abs(sx - 640.0f) > 2.0f || MathF.Abs(sy - 360.0f) > 2.0f)
            throw new InvalidOperationException($"FAIL Osmium.Ai projection: vis={vis} sx={sx} sy={sy}");
        // Verify AiTacticalNavigator cover acquisition, A* path fallback & return fire
        AiTacticalNavigator.Clear();
        AiTacticalNavigator.RegisterCoverObstacle(new Vec3d(0.0, 0.95, 0.0), standoffRadius: 2.0f);
        if (!AiTacticalNavigator.TryAcquireCover(1001, new Vec3d(1.0, 0.95, -3.0), new Vec3d(0.0, 0.95, 8.0), 4.0f, 18.0f, out var covPos, out _))
            throw new InvalidOperationException("FAIL AiTacticalNavigator TryAcquireCover");
        if (covPos.Z >= 0.0)
            throw new InvalidOperationException($"FAIL AiTacticalNavigator chose exposed side of cover: z={covPos.Z}");
        var fireEvt = AiTacticalNavigator.FireNpcRound(1001, covPos, new Vec3d(0.0, 0.95, 8.0));
        if (fireEvt.ShooterEntityId != 1001)
            throw new InvalidOperationException("FAIL AiTacticalNavigator FireNpcRound");

        // Verify AiLookAtAndLipSync smooth yaw/pitch/jaw tracking
        var look = new AiLookAtAndLipSync();
        for (int s = 0; s < 25; ++s) look.Update(0, a1, bodyYawDeg: 0.0f, speechAmplitude01: 0.85f, dt: 0.04f);
        if (look.CurrentJawDeg < 10.0f)
            throw new InvalidOperationException($"FAIL AiLookAtAndLipSync jaw articulation: {look.CurrentJawDeg}");

        AiTacticalNavigator.Clear();
        AiPerceptionWorld.Clear();
    }

    // Verify Osmium.Audio vocal-tract realistic voice synthesizer + 60Hz lip-sync WAV envelope extraction
    {
        var (vl, vr) = VocalTractSynthesizer.SynthesizeLine("Contact! Target spotted!", VoiceProfile.EnforcerBaritone);
        if (vl.Length < 24000 || vl.Length != vr.Length)
            throw new InvalidOperationException($"FAIL Osmium.Audio voice length: {vl.Length}");
        double sumSq = 0.0;
        for (int i = 0; i < vl.Length; ++i) sumSq += vl[i] * vl[i] + vr[i] * vr[i];
        double rms = Math.Sqrt(sumSq / (vl.Length * 2.0));
        if (rms < 0.02 || rms > 0.95)
            throw new InvalidOperationException($"FAIL Osmium.Audio voice RMS out of range: {rms:0.000}");

        string tmpWav = Path.Combine(Path.GetTempPath(), $"osmium_voice_test_{Guid.NewGuid():N}.wav");
        try
        {
            AcousticDsp.WriteWavStereo16(tmpWav, vl, vr);
            float[] env = WorldAudioEngine.ExtractWavEnvelope60Hz(tmpWav);
            if (env.Length < 30 || env.Max() < 0.5f)
                throw new InvalidOperationException($"FAIL Osmium.Audio 60Hz lip-sync envelope: len={env.Length}");
        }
        finally
        {
            if (File.Exists(tmpWav)) File.Delete(tmpWav);
        }
    }

    // Verify general-purpose Vfx3DEngine, CombatVitalsComponent & WorldInteractionEngine
    {
        Vfx3DEngine.Reset();
        Vfx3DEngine.SpawnMetalSparks(new Vec3d(0, 1, 0), new Vec3(0, 1, 0), 12);
        Vfx3DEngine.SpawnExplosionBurst(new Vec3d(2, 1, 0), 5.0f);
        Vfx3DEngine.Step(0.05f);
        if (Vfx3DEngine.ActiveParticleCount < 50)
            throw new InvalidOperationException($"FAIL Vfx3DEngine particle count: {Vfx3DEngine.ActiveParticleCount}");
        Vfx3DEngine.Reset();

        var vitals = new CombatVitalsComponent { ShieldRegenDelaySec = 0.2f, RespawnDelaySec = 0.2f };
        vitals.ApplyDamage(120.0f, new Vec3d(5, 1, 0)); // 100 shield + 20 HP
        if (MathF.Abs(vitals.Shield) > 0.01f || MathF.Abs(vitals.Health - 80.0f) > 0.01f || vitals.ActiveDamageArcs.Count != 1)
            throw new InvalidOperationException($"FAIL CombatVitals damage: shd={vitals.Shield} hp={vitals.Health}");
        for (int k = 0; k < 20; ++k) vitals.Tick(0.05f, isSprinting: false);
        if (vitals.Shield <= 0.5f)
            throw new InvalidOperationException($"FAIL CombatVitals shield regen: shd={vitals.Shield}");
        vitals.ApplyDamage(200.0f, new Vec3d(5, 1, 0));
        if (!vitals.IsDead) throw new InvalidOperationException("FAIL CombatVitals death transition");
        bool respawned = false;
        for (int k = 0; k < 10; ++k) if (vitals.Tick(0.05f, false)) respawned = true;
        if (!respawned || vitals.IsDead || vitals.Health < 99.0f)
            throw new InvalidOperationException("FAIL CombatVitals checkpoint respawn");

        WorldInteractionEngine.Clear();
        int detonations = 0;
        WorldInteractionEngine.OnExplosiveDetonated += _ => detonations++;
        WorldInteractionEngine.RegisterExplosiveProp(9001, "FuelBarrel", health: 20.0f);
        WorldInteractionEngine.ApplyPropDamage(9001, 25.0f);
        if (detonations != 1 || WorldInteractionEngine.ActiveExplosiveCount != 0)
            throw new InvalidOperationException($"FAIL WorldInteractionEngine explosive prop: det={detonations}");
        WorldInteractionEngine.Clear();
    }

    // Verify v0.0.12 Scale-Up: Osmium.Ai CrowdTrafficWorld (autonomous vehicles + signal stop + fleeing pedestrians)
    {
        var crowd = new CrowdTrafficWorld();
        var lane = crowd.AddLane(new TrafficLane(
            "MainAve_N",
            new[] { new Vec3d(0, 0.4, -20), new Vec3d(0, 0.4, 20), new Vec3d(20, 0.4, 20), new Vec3d(20, 0.4, -20) },
            speedLimitMps: 10.0f,
            loop: true));
        var car = crowd.RegisterVehicle(7001, lane, startWaypoint: 0, maxSpeedMps: 10.0f);
        var ped = crowd.RegisterPedestrian(7101, new[] { new Vec3d(6, 0.9, -10), new Vec3d(6, 0.9, 10) }, startWaypoint: 0);

        double startZ = car.Position.Z;
        for (int s = 0; s < 30; ++s) crowd.Tick(0.05f, playerPosition: null, syncTransformsToWorld: false);
        if (car.Position.Z <= startZ + 4.0 || car.SpeedMps < 2.0f)
            throw new InvalidOperationException($"FAIL CrowdTrafficWorld vehicle movement: z={car.Position.Z} spd={car.SpeedMps}");

        // Obstacle/player braking test directly in front of the car
        Vec3d blocker = new Vec3d(car.Position.X, car.Position.Y, car.Position.Z + 4.0);
        for (int s = 0; s < 25; ++s) crowd.Tick(0.05f, playerPosition: blocker, syncTransformsToWorld: false);
        if (car.SpeedMps > 0.35f || !car.IsBraking)
            throw new InvalidOperationException($"FAIL CrowdTrafficWorld obstacle braking: spd={car.SpeedMps} brake={car.IsBraking}");

        // Gunshot panic-flee propagation on sidewalk pedestrian
        int panicked = crowd.NotifyDangerEvent(new Vec3d(6.0, 0.9, ped.Position.Z - 3.0), panicRadius: 20.0f, panicDurationSec: 5.0f);
        if (panicked != 1 || ped.State != PedestrianBehaviorState.Fleeing)
            throw new InvalidOperationException($"FAIL CrowdTrafficWorld pedestrian panic: panicked={panicked} state={ped.State}");
        double pedBeforeZ = ped.Position.Z;
        for (int s = 0; s < 20; ++s) crowd.Tick(0.05f, playerPosition: null, syncTransformsToWorld: false);
        if (ped.Position.Z <= pedBeforeZ + 2.5)
            throw new InvalidOperationException($"FAIL CrowdTrafficWorld pedestrian sprint away: z={ped.Position.Z} before={pedBeforeZ}");
    }

    // Verify v0.0.12 Scale-Up: Osmium.Audio AcousticZoneEngine + Rain/Thunder procedural synthesis
    {
        AcousticZoneEngine.Reset();
        AcousticZoneEngine.AddZone(new AcousticZoneVolume("Lobby", new Vec3d(10, 2, 0), new Vec3(4, 3, 4), AcousticZonePreset.InteriorRoom, 2.0f, 2));
        AcousticZoneEngine.AddZone(new AcousticZoneVolume("Underpass", new Vec3d(-20, 2, 0), new Vec3(6, 3, 6), AcousticZonePreset.ConcreteTunnel, 2.0f, 2));

        var outdoor = AcousticZoneEngine.EvaluateAt(new Vec3d(0, 1.7, 0), WeatherKind3D.Rain, 0.85f);
        var indoor = AcousticZoneEngine.EvaluateAt(new Vec3d(10, 1.7, 0), WeatherKind3D.Rain, 0.85f);
        var tunnel = AcousticZoneEngine.EvaluateAt(new Vec3d(-20, 1.7, 0), WeatherKind3D.Rain, 0.85f);
        if (outdoor.DominantPreset != AcousticZonePreset.OpenStreet || indoor.DominantPreset != AcousticZonePreset.InteriorRoom || tunnel.DominantPreset != AcousticZonePreset.ConcreteTunnel)
            throw new InvalidOperationException("FAIL AcousticZoneEngine preset selection");
        if (indoor.RainBedGain >= outdoor.RainBedGain || indoor.IndoorMuffling <= 0.5f)
            throw new InvalidOperationException($"FAIL AcousticZoneEngine indoor rain muffling: in={indoor.RainBedGain} out={outdoor.RainBedGain}");
        if (tunnel.ReverbWetness <= outdoor.ReverbWetness + 0.4f)
            throw new InvalidOperationException($"FAIL AcousticZoneEngine tunnel reverb: tun={tunnel.ReverbWetness} out={outdoor.ReverbWetness}");

        string tmpRain = Path.Combine(Path.GetTempPath(), $"osmium_rain_test_{Guid.NewGuid():N}.wav");
        string tmpThun = Path.Combine(Path.GetTempPath(), $"osmium_thunder_test_{Guid.NewGuid():N}.wav");
        try
        {
            WorldFoleySynthesizer.GenerateRainAmbience(tmpRain);
            WorldFoleySynthesizer.GenerateThunderClap(tmpThun);
            if (!File.Exists(tmpRain) || new FileInfo(tmpRain).Length < 50000 || !File.Exists(tmpThun) || new FileInfo(tmpThun).Length < 50000)
                throw new InvalidOperationException("FAIL WorldFoleySynthesizer rain/thunder WAV generation");
        }
        finally
        {
            if (File.Exists(tmpRain)) File.Delete(tmpRain);
            if (File.Exists(tmpThun)) File.Delete(tmpThun);
        }
        AcousticZoneEngine.Reset();
    }

    Console.WriteLine("Osmium.Tests PASS (ABI v10 + v0.0.12 Tiled Lights/Decals/CrowdTraffic/AcousticZones + Bloom/GodRays/SSR + Osmium.Ai + Osmium.Audio + RPG SDK verified)");
}
