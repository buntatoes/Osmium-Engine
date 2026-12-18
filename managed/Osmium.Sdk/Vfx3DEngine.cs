namespace Osmium.Sdk;

/// <summary>
/// General-purpose GPU-instanced 3D Particle & Impact VFX Engine built on Osmium's native
/// Vulkan Hardware Mesh Instancer (single draw call for sparks, explosions, debris, shell casings & dust).
/// </summary>
public static class Vfx3DEngine
{
    private struct Particle3D
    {
        public Vec3d Position;
        public Vec3 Velocity;
        public float Age;
        public float Lifetime;
        public float StartScale;
        public float EndScale;
        public float Gravity;
        public float Drag;
        public float SpinRate;
        public float SpinPhase;
        public ColorRgba8 ColorStart;
        public ColorRgba8 ColorEnd;
        public bool BounceFloor;
    }

    private const int MaxParticles = 1024;
    private static readonly Particle3D[] _pool = new Particle3D[MaxParticles];
    private static readonly InstanceTransform3D[] _gpuInstances = new InstanceTransform3D[MaxParticles];
    private static readonly Random _rng = new(7711);

    private static int _activeCount;
    private static uint _instancerGroupId;
    private static bool _initialized;

    public static int ActiveParticleCount => _activeCount;

    public static void Reset()
    {
        if (_instancerGroupId != 0 && World.IsBound)
        {
            MeshInstancerApi.DestroyGroup(_instancerGroupId);
        }
        _instancerGroupId = 0;
        _activeCount = 0;
        _initialized = false;
    }

    private static void EnsureInitialized()
    {
        if (_initialized || !World.IsBound) return;
        _initialized = true;
        var desc = InstancerGroupDesc.Default(meshId: 0u);
        desc.MaxDrawDistance = 260.0f;
        desc.CastShadows = 0;
        desc.DoubleSided = 0;
        desc.FrustumCull = 1;
        _instancerGroupId = MeshInstancerApi.CreateGroup(in desc);
    }

    public static void Emit(
        Vec3d pos,
        Vec3 velocity,
        float lifetime,
        float startScale,
        float endScale,
        ColorRgba8 colorStart,
        ColorRgba8 colorEnd,
        float gravity = 9.8f,
        float drag = 1.2f,
        bool bounceFloor = true)
    {
        if (_activeCount >= MaxParticles) return;
        _pool[_activeCount++] = new Particle3D
        {
            Position = pos,
            Velocity = velocity,
            Age = 0.0f,
            Lifetime = MathF.Max(0.05f, lifetime),
            StartScale = startScale,
            EndScale = endScale,
            Gravity = gravity,
            Drag = drag,
            SpinRate = (float)(_rng.NextDouble() * 14.0 - 7.0),
            SpinPhase = (float)(_rng.NextDouble() * Math.PI * 2.0),
            ColorStart = colorStart,
            ColorEnd = colorEnd,
            BounceFloor = bounceFloor,
        };
    }

    public static void SpawnMetalSparks(Vec3d pos, Vec3 normal, int count = 18)
    {
        Vec3 n = normal.Length > 0.01f ? normal.Normalized() : new Vec3(0, 1, 0);
        for (int i = 0; i < count; ++i)
        {
            Vec3 randDir = new(
                (float)(_rng.NextDouble() * 2.0 - 1.0),
                (float)(_rng.NextDouble() * 1.4),
                (float)(_rng.NextDouble() * 2.0 - 1.0));
            Vec3 vel = (n * 4.5f + randDir * 6.5f);
            Emit(pos, vel,
                lifetime: 0.28f + (float)_rng.NextDouble() * 0.34f,
                startScale: 0.055f, endScale: 0.012f,
                new ColorRgba8(255, 240, 165, 255),
                new ColorRgba8(255, 110, 28, 255),
                gravity: 13.5f, drag: 0.8f, bounceFloor: true);
        }
    }

    public static void SpawnMuzzleFlash(Vec3d pos, Vec3 forward)
    {
        Vec3 fwd = forward.Length > 0.01f ? forward.Normalized() : new Vec3(0, 0, -1);
        Vec3 right = new(-fwd.Z, 0.0f, fwd.X);
        if (right.Length < 0.01f) right = new Vec3(1, 0, 0);
        right = right.Normalized();

        // Bright plasma/gunpowder muzzle sparks
        for (int i = 0; i < 8; ++i)
        {
            Vec3 jitter = new((float)(_rng.NextDouble() - 0.5) * 2.4f, (float)(_rng.NextDouble() - 0.5) * 2.4f, (float)(_rng.NextDouble() - 0.5) * 2.4f);
            Emit(pos, fwd * (8.5f + (float)_rng.NextDouble() * 5.0f) + jitter,
                lifetime: 0.11f + (float)_rng.NextDouble() * 0.08f,
                startScale: 0.07f, endScale: 0.01f,
                new ColorRgba8(165, 248, 255, 255),
                new ColorRgba8(48, 175, 255, 255),
                gravity: 2.0f, drag: 3.5f, bounceFloor: false);
        }

        // Ejected spinning brass shell casing
        Emit(pos + right * 0.16f, right * 2.4f + new Vec3(0, 2.2f, 0) - fwd * 0.8f,
            lifetime: 0.85f, startScale: 0.036f, endScale: 0.032f,
            new ColorRgba8(238, 198, 92, 255),
            new ColorRgba8(190, 150, 62, 255),
            gravity: 12.5f, drag: 0.4f, bounceFloor: true);

        // Rising gunpowder smoke wisp
        for (int i = 0; i < 3; ++i)
        {
            Emit(pos + fwd * 0.15f, fwd * 1.2f + new Vec3((float)(_rng.NextDouble() - 0.5) * 0.8f, 0.8f, (float)(_rng.NextDouble() - 0.5) * 0.8f),
                lifetime: 0.42f, startScale: 0.09f, endScale: 0.24f,
                new ColorRgba8(190, 200, 212, 180),
                new ColorRgba8(95, 102, 115, 60),
                gravity: -0.9f, drag: 2.6f, bounceFloor: false);
        }
    }

    public static void SpawnExplosionBurst(Vec3d center, float radius = 6.0f)
    {
        float scaleBoost = Math.Clamp(radius / 6.0f, 0.6f, 2.2f);
        // Core fiery blast embers
        for (int i = 0; i < 42; ++i)
        {
            Vec3 dir = new(
                (float)(_rng.NextDouble() * 2.0 - 1.0),
                (float)(_rng.NextDouble() * 1.65 + 0.15),
                (float)(_rng.NextDouble() * 2.0 - 1.0));
            if (dir.Length > 0.01f) dir = dir.Normalized();
            float spd = (5.5f + (float)_rng.NextDouble() * 11.5f) * scaleBoost;
            Emit(center + new Vec3d(0, 0.3, 0), dir * spd,
                lifetime: 0.48f + (float)_rng.NextDouble() * 0.65f,
                startScale: 0.22f * scaleBoost, endScale: 0.04f,
                new ColorRgba8(255, 225, 110, 255),
                new ColorRgba8(235, 58, 18, 255),
                gravity: 11.0f, drag: 1.4f, bounceFloor: true);
        }
        // Rising dark smoke & shockwave chunks
        for (int i = 0; i < 24; ++i)
        {
            Vec3 dir = new(
                (float)(_rng.NextDouble() * 2.0 - 1.0),
                (float)(_rng.NextDouble() * 1.1 + 0.4),
                (float)(_rng.NextDouble() * 2.0 - 1.0));
            Emit(center + new Vec3d(0, 0.4, 0), dir * (3.2f * scaleBoost),
                lifetime: 0.95f + (float)_rng.NextDouble() * 0.85f,
                startScale: 0.28f * scaleBoost, endScale: 0.72f * scaleBoost,
                new ColorRgba8(110, 95, 85, 220),
                new ColorRgba8(38, 40, 46, 90),
                gravity: -1.8f, drag: 2.2f, bounceFloor: false);
        }
    }

    public static void SpawnFootstepDust(Vec3d pos)
    {
        for (int i = 0; i < 4; ++i)
        {
            Emit(pos + new Vec3d((_rng.NextDouble() - 0.5) * 0.25, 0.06, (_rng.NextDouble() - 0.5) * 0.25),
                new Vec3((float)(_rng.NextDouble() - 0.5) * 1.1f, 0.55f + (float)_rng.NextDouble() * 0.5f, (float)(_rng.NextDouble() - 0.5) * 1.1f),
                lifetime: 0.34f, startScale: 0.055f, endScale: 0.14f,
                new ColorRgba8(168, 184, 202, 165),
                new ColorRgba8(92, 104, 122, 45),
                gravity: 0.8f, drag: 3.4f, bounceFloor: false);
        }
    }

    public static void SpawnPickupSparkle(Vec3d pos, ColorRgba8 color)
    {
        for (int i = 0; i < 16; ++i)
        {
            float ang = (i / 16.0f) * MathF.PI * 2.0f;
            Emit(pos, new Vec3(MathF.Cos(ang) * 2.6f, 2.2f + (float)_rng.NextDouble() * 2.4f, MathF.Sin(ang) * 2.6f),
                lifetime: 0.55f + (float)_rng.NextDouble() * 0.30f,
                startScale: 0.09f, endScale: 0.015f,
                color, new ColorRgba8(255, 255, 255, 180),
                gravity: 3.2f, drag: 2.0f, bounceFloor: false);
        }
    }

    public static void Step(float dt, double floorY = 0.02)
    {
        if (dt <= 0.0f) return;
        EnsureInitialized();

        int write = 0;
        for (int i = 0; i < _activeCount; ++i)
        {
            Particle3D p = _pool[i];
            p.Age += dt;
            if (p.Age >= p.Lifetime) continue;

            float damp = MathF.Exp(-p.Drag * dt);
            p.Velocity = new Vec3(p.Velocity.X * damp, (p.Velocity.Y - p.Gravity * dt) * damp, p.Velocity.Z * damp);
            p.Position = new Vec3d(
                p.Position.X + p.Velocity.X * dt,
                p.Position.Y + p.Velocity.Y * dt,
                p.Position.Z + p.Velocity.Z * dt);

            if (p.BounceFloor && p.Position.Y < floorY)
            {
                p.Position = new Vec3d(p.Position.X, floorY, p.Position.Z);
                p.Velocity = new Vec3(p.Velocity.X * 0.58f, MathF.Abs(p.Velocity.Y) * 0.42f, p.Velocity.Z * 0.58f);
            }

            p.SpinPhase += p.SpinRate * dt;
            _pool[write] = p;

            float u = Math.Clamp(p.Age / p.Lifetime, 0.0f, 1.0f);
            float sc = p.StartScale + (p.EndScale - p.StartScale) * u;
            byte r = (byte)(p.ColorStart.R + (p.ColorEnd.R - p.ColorStart.R) * u);
            byte g = (byte)(p.ColorStart.G + (p.ColorEnd.G - p.ColorStart.G) * u);
            byte b = (byte)(p.ColorStart.B + (p.ColorEnd.B - p.ColorStart.B) * u);
            byte a = (byte)(p.ColorStart.A * (1.0f - u * u));

            _gpuInstances[write] = InstanceTransform3D.Create(
                p.Position,
                Quat.FromEulerDeg(p.SpinPhase * 57.3f, p.SpinPhase * 34.0f, 0.0f),
                new Vec3(sc, sc, sc),
                new ColorRgba8(r, g, b, a),
                metallic: 0.2f,
                roughness: 0.35f);
            write++;
        }
        _activeCount = write;

        if (_instancerGroupId != 0 && World.IsBound)
        {
            if (_activeCount > 0)
            {
                MeshInstancerApi.SetInstances(_instancerGroupId, _gpuInstances.AsSpan(0, _activeCount));
            }
            else
            {
                MeshInstancerApi.ClearGroup(_instancerGroupId);
            }
        }
    }
}
