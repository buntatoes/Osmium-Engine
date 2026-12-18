namespace Osmium.Sdk;

public enum PickupKind
{
    Medkit = 0,
    ShieldCell = 1,
    AmmoPack = 2,
    Objective = 3,
}

public readonly record struct ExplosiveDetonationEvent(
    ulong PropEntityId,
    string PropName,
    Vec3d Position,
    float BlastRadius,
    uint PhysicsBodiesAffected);

public readonly record struct PickupCollectedEvent(
    ulong EntityId,
    string Name,
    PickupKind Kind,
    float Amount,
    Vec3d Position);

/// <summary>
/// General-purpose Interactive World Props, Chain-Reaction Explosives, Pickups,
/// and 3D Objective Waypoint Engine for any Osmium 3D project.
/// </summary>
public static class WorldInteractionEngine
{
    private sealed class ExplosiveProp
    {
        public ulong EntityId;
        public string Name = string.Empty;
        public float Health;
        public float BlastRadius;
        public float PeakImpulse;
        public bool FuseLit;
        public float FuseTimer;
        public bool Detonated;
    }

    private sealed class WorldPickup
    {
        public ulong EntityId;
        public string Name = string.Empty;
        public PickupKind Kind;
        public float Amount;
        public float CollectRadius;
        public double BaseY;
        public bool Collected;
    }

    public sealed class ObjectiveWaypoint
    {
        public string Id { get; init; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public Vec3d Position { get; set; }
        public ColorRgba8 Color { get; set; } = new(78, 240, 255, 255);
        public bool Active { get; set; } = true;
    }

    private static readonly Dictionary<ulong, ExplosiveProp> _explosives = new();
    private static readonly List<WorldPickup> _pickups = new();
    private static readonly List<ObjectiveWaypoint> _waypoints = new();
    private static float _elapsed;

    public static event Action<ExplosiveDetonationEvent>? OnExplosiveDetonated;
    public static event Action<PickupCollectedEvent>? OnPickupCollected;

    public static int ActiveExplosiveCount => _explosives.Values.Count(e => !e.Detonated);
    public static IReadOnlyList<ObjectiveWaypoint> Waypoints => _waypoints;

    public static void Clear()
    {
        _explosives.Clear();
        _pickups.Clear();
        _waypoints.Clear();
        _elapsed = 0.0f;
    }

    public static void RegisterExplosiveProp(ulong entityId, string name, float health = 25.0f, float blastRadius = 11.5f, float peakImpulse = 2600.0f)
    {
        if (entityId == 0) return;
        _explosives[entityId] = new ExplosiveProp
        {
            EntityId = entityId,
            Name = name,
            Health = MathF.Max(1.0f, health),
            BlastRadius = MathF.Max(2.0f, blastRadius),
            PeakImpulse = peakImpulse,
        };
    }

    public static bool IsExplosiveProp(ulong entityId)
        => _explosives.TryGetValue(entityId, out var p) && !p.Detonated;

    public static bool ApplyPropDamage(ulong entityId, float damage, float fuseDelaySec = 0.0f)
    {
        if (!_explosives.TryGetValue(entityId, out var prop) || prop.Detonated) return false;
        prop.Health -= damage;
        if (prop.Health <= 0.0f && !prop.FuseLit)
        {
            prop.FuseLit = true;
            prop.FuseTimer = MathF.Max(0.0f, fuseDelaySec);
            if (prop.FuseTimer <= 0.001f)
            {
                DetonateProp(prop);
            }
            return true;
        }
        return false;
    }

    public static void RegisterPickup(ulong entityId, string name, PickupKind kind, float amount, float collectRadius = 2.0f)
    {
        if (entityId == 0) return;
        var tx = World.GetTransform3D(entityId, out bool hasTx);
        _pickups.Add(new WorldPickup
        {
            EntityId = entityId,
            Name = name,
            Kind = kind,
            Amount = amount,
            CollectRadius = collectRadius,
            BaseY = hasTx ? tx.WorldPosition.Y : 0.75,
        });
    }

    public static void SetWaypoint(string id, string label, Vec3d pos, ColorRgba8 color, bool active = true)
    {
        for (int i = 0; i < _waypoints.Count; ++i)
        {
            if (_waypoints[i].Id == id)
            {
                _waypoints[i].Label = label;
                _waypoints[i].Position = pos;
                _waypoints[i].Color = color;
                _waypoints[i].Active = active;
                return;
            }
        }
        _waypoints.Add(new ObjectiveWaypoint { Id = id, Label = label, Position = pos, Color = color, Active = active });
    }

    public static void ClearWaypoint(string id)
    {
        _waypoints.RemoveAll(w => w.Id == id);
    }

    public static List<Vec3d> GetActiveExplosivePositions()
    {
        var list = new List<Vec3d>();
        foreach (var kv in _explosives)
        {
            if (kv.Value.Detonated) continue;
            var tx = World.GetTransform3D(kv.Key, out bool ok);
            if (ok) list.Add(tx.WorldPosition);
        }
        return list;
    }

    public static void Tick(float dt, Vec3d collectorPos, CombatVitalsComponent? collectorVitals = null)
    {
        if (dt <= 0.0f) return;
        _elapsed += dt;

        // 1. Advance chain-reaction explosive fuses
        var pendingDetonate = new List<ExplosiveProp>();
        foreach (var kv in _explosives)
        {
            var prop = kv.Value;
            if (prop.Detonated || !prop.FuseLit) continue;
            prop.FuseTimer -= dt;
            if (prop.FuseTimer <= 0.0f) pendingDetonate.Add(prop);
        }
        foreach (var prop in pendingDetonate)
        {
            DetonateProp(prop);
        }

        // 2. Animate & collect world pickups
        for (int i = 0; i < _pickups.Count; ++i)
        {
            var p = _pickups[i];
            if (p.Collected || p.EntityId == 0) continue;

            if (World.IsBound)
            {
                var tx = World.GetTransform3D(p.EntityId, out bool ok);
                if (!ok) { p.Collected = true; continue; }

                tx.WorldPosition = new Vec3d(tx.WorldPosition.X, p.BaseY + Math.Sin(_elapsed * 3.0 + i) * 0.14, tx.WorldPosition.Z);
                tx.Rotation = Quat.FromEulerDeg(0.0f, _elapsed * 85.0f + i * 45.0f, 0.0f);
                World.SetTransform3D(p.EntityId, in tx);

                if (collectorPos.DistanceTo(tx.WorldPosition) <= p.CollectRadius)
                {
                    bool consumed = true;
                    if (collectorVitals != null)
                    {
                        if (p.Kind == PickupKind.Medkit)
                            consumed = collectorVitals.RestoreHealth(p.Amount) > 0.1f;
                        else if (p.Kind == PickupKind.ShieldCell)
                            consumed = collectorVitals.RestoreShield(p.Amount) > 0.1f;
                    }
                    if (!consumed) continue;

                    p.Collected = true;
                    Vec3d colPos = tx.WorldPosition;
                    World.Destroy(p.EntityId);
                    var sparkCol = p.Kind switch
                    {
                        PickupKind.Medkit => new ColorRgba8(92, 248, 152, 255),
                        PickupKind.ShieldCell => new ColorRgba8(72, 232, 255, 255),
                        PickupKind.AmmoPack => new ColorRgba8(255, 206, 78, 255),
                        _ => new ColorRgba8(165, 245, 255, 255),
                    };
                    Vfx3DEngine.SpawnPickupSparkle(colPos, sparkCol);
                    OnPickupCollected?.Invoke(new PickupCollectedEvent(p.EntityId, p.Name, p.Kind, p.Amount, colPos));
                }
            }
        }
    }

    private static void DetonateProp(ExplosiveProp prop)
    {
        if (prop.Detonated) return;
        prop.Detonated = true;

        Vec3d center = Vec3d.Zero;
        if (World.IsBound)
        {
            var tx = World.GetTransform3D(prop.EntityId, out bool ok);
            if (ok) center = tx.WorldPosition;
            World.Destroy(prop.EntityId);
        }

        uint affected = 0;
        if (World.IsBound)
        {
            var desc = ExplosionDesc3D.Default(center, radius: prop.BlastRadius, peakImpulse: prop.PeakImpulse);
            affected = World.ApplyRadialExplosion3D(in desc);
            World.AddCameraShake(0.72f, 3.8f);
            // Automatically stamp a persistent GPU-projected explosion scorch crater on the ground
            float scorchR = Math.Clamp(prop.BlastRadius * 0.42f, 1.2f, 5.5f);
            World.SpawnDecal3D(
                new Vec3d(center.X, Math.Max(0.02, center.Y - 0.35), center.Z),
                new Vec3(0.0f, 1.0f, 0.0f),
                new Vec3(scorchR, 0.75f, scorchR),
                new ColorRgba8(240, 225, 210, 245),
                DecalKind3D.ScorchMark,
                lifetimeSec: 0.0f);
        }

        Vfx3DEngine.SpawnExplosionBurst(center, prop.BlastRadius * 0.75f);

        // Chain-react any neighboring explosive props within blast radius (staggered 0.14s fuse!)
        foreach (var kv in _explosives)
        {
            var other = kv.Value;
            if (other.Detonated || other.FuseLit || other.EntityId == prop.EntityId) continue;
            if (!World.IsBound) continue;
            var otx = World.GetTransform3D(other.EntityId, out bool ook);
            if (ook && center.DistanceTo(otx.WorldPosition) <= prop.BlastRadius * 0.88)
            {
                other.FuseLit = true;
                other.FuseTimer = 0.14f;
            }
        }

        OnExplosiveDetonated?.Invoke(new ExplosiveDetonationEvent(prop.EntityId, prop.Name, center, prop.BlastRadius, affected));
    }

    /// <summary>Projects active 3D objective waypoints onto screen space with live meter distance.</summary>
    public static void DrawWaypointsHud(Vec3d playerPos, float viewportW, float viewportH)
    {
        if (!World.IsBound || _waypoints.Count == 0) return;
        var cam = World.GetCamera3D();
        float cp = MathF.Cos(cam.PitchRad);
        Vec3 forward = new(MathF.Sin(cam.YawRad) * cp, MathF.Sin(cam.PitchRad), -MathF.Cos(cam.YawRad) * cp);
        Vec3 right = new(MathF.Cos(cam.YawRad), 0.0f, MathF.Sin(cam.YawRad));
        Vec3 up = new(
            right.Y * forward.Z - right.Z * forward.Y,
            right.Z * forward.X - right.X * forward.Z,
            right.X * forward.Y - right.Y * forward.X);

        float fovRad = Math.Clamp(cam.FovYDeg, 15.0f, 120.0f) * (MathF.PI / 180.0f);
        float tanHalf = MathF.Tan(fovRad * 0.5f);
        float aspect = viewportW / MathF.Max(1.0f, viewportH);

        for (int i = 0; i < _waypoints.Count; ++i)
        {
            var wp = _waypoints[i];
            if (!wp.Active) continue;
            double distM = playerPos.DistanceTo(wp.Position);

            Vec3 rel = new(
                (float)(wp.Position.X - cam.Position.X),
                (float)(wp.Position.Y + 1.45 - cam.Position.Y),
                (float)(wp.Position.Z - cam.Position.Z));
            float zCam = rel.X * forward.X + rel.Y * forward.Y + rel.Z * forward.Z;
            float xCam = rel.X * right.X + rel.Y * right.Y + rel.Z * right.Z;
            float yCam = rel.X * up.X + rel.Y * up.Y + rel.Z * up.Z;

            bool inFront = zCam > 0.25f;
            float denom = MathF.Max(0.25f, MathF.Abs(zCam));
            float ndcX = xCam / (denom * tanHalf * aspect);
            float ndcY = yCam / (denom * tanHalf);
            if (!inFront) { ndcX = -ndcX; ndcY = -1.1f; }

            float sx = Math.Clamp((ndcX * 0.5f + 0.5f) * viewportW, 44.0f, viewportW - 44.0f);
            float sy = Math.Clamp((0.5f - ndcY * 0.5f) * viewportH, 112.0f, viewportH - 122.0f);

            UiCanvas.DrawPanel(sx - 9.0f, sy - 9.0f, 18.0f, 18.0f,
                new ColorRgba8(10, 22, 34, 210), wp.Color, 2.0f);
            UiCanvas.DrawRect(sx - 3.0f, sy - 3.0f, 6.0f, 6.0f, wp.Color);
            string txt = $"{wp.Label} {distM:0}M";
            UiCanvas.DrawText(sx - txt.Length * 3.4f, sy + 13.0f, 0.98f, wp.Color, txt);
        }
    }
}
