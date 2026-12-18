using Osmium.Sdk;

namespace Osmium.Ai;

public enum AiCombatTactic
{
    Patrol = 0,
    InvestigatePath = 1,
    MoveToCover = 2,
    InCover = 3,
    PeekAndFire = 4,
    Flank = 5,
}

public readonly record struct AiWeaponFireEvent(
    ulong ShooterEntityId,
    Vec3d MuzzlePosition,
    Vec3d ImpactPosition,
    Vec3 Direction,
    ulong HitEntityId,
    bool HitTarget);

/// <summary>
/// NavMesh-guided tactical cover selector, A* path follower, and combat burst-fire controller
/// built directly into Osmium.Ai using Nav3DApi + Jolt 3D ballistic raycasts.
/// </summary>
public static class AiTacticalNavigator
{
    private sealed class CoverSlot
    {
        public Vec3d Position;
        public Vec3d ObstacleCenter;
        public ulong ClaimedByEntityId;
    }

    private sealed class ActiveTracer
    {
        public Vec3d Start;
        public Vec3d End;
        public ColorRgba8 Color;
        public float RemainingSec;
    }

    private static readonly List<CoverSlot> _coverSlots = new();
    private static readonly List<ActiveTracer> _tracers = new();
    private static readonly Random _rng = new(4242);
    private static bool _navBaked;

    public static event Action<AiWeaponFireEvent>? OnNpcFiredWeapon;

    public static int CoverSlotCount => _coverSlots.Count;
    public static bool IsNavMeshReady => _navBaked;

    public static void Clear()
    {
        _coverSlots.Clear();
        _tracers.Clear();
        _navBaked = false;
    }

    /// <summary>
    /// Configures and bakes Osmium's native Nav3D A* grid over the playable arena.
    /// </summary>
    public static bool InitializeNavMesh(float originX, float originZ, float cellSizeMeters = 1.5f, uint gridWidth = 56, uint gridHeight = 56)
    {
        if (!World.IsBound) return false;
        NavConfig3D cfg = NavConfig3D.Default;
        float cell = MathF.Max(0.5f, cellSizeMeters);
        cfg.MinX = originX;
        cfg.MinZ = originZ;
        cfg.MaxX = originX + Math.Max(8u, gridWidth) * cell;
        cfg.MaxZ = originZ + Math.Max(8u, gridHeight) * cell;
        cfg.CellSize = cell;
        cfg.AgentRadius = 0.45f;
        cfg.MaxSlopeDeg = 46.0f;
        Nav3DApi.Configure(in cfg);
        _navBaked = Nav3DApi.Bake();
        return _navBaked;
    }

    /// <summary>
    /// Registers a world obstacle (pillar, pedestal, crate stack, tower) as 4 tactical cover positions.
    /// </summary>
    public static void RegisterCoverObstacle(Vec3d center, float standoffRadius, float floorY = 0.95f)
    {
        float r = MathF.Max(1.0f, standoffRadius);
        Vec3d[] offsets =
        [
            new( r, 0.0,  0.0),
            new(-r, 0.0,  0.0),
            new( 0.0, 0.0,  r),
            new( 0.0, 0.0, -r),
        ];
        foreach (var off in offsets)
        {
            _coverSlots.Add(new CoverSlot
            {
                Position = new Vec3d(center.X + off.X, floorY, center.Z + off.Z),
                ObstacleCenter = new Vec3d(center.X, floorY, center.Z),
                ClaimedByEntityId = 0,
            });
        }
    }

    public static void ReleaseCover(ulong agentEntityId)
    {
        for (int i = 0; i < _coverSlots.Count; ++i)
        {
            if (_coverSlots[i].ClaimedByEntityId == agentEntityId)
            {
                _coverSlots[i].ClaimedByEntityId = 0;
            }
        }
    }

    /// <summary>
    /// Finds the highest-scoring unclaimed cover position where the cover obstacle sits cleanly
    /// between the NPC and the threat (verified via dot-product geometry + 3D occlusion raycast).
    /// </summary>
    public static bool TryAcquireCover(
        ulong agentEntityId,
        Vec3d agentPos,
        Vec3d threatPos,
        float minDistFromThreat,
        float maxDistFromAgent,
        out Vec3d outCoverPos,
        out Vec3d outPeekOffset)
    {
        outCoverPos = agentPos;
        outPeekOffset = Vec3d.Zero;

        CoverSlot? best = null;
        float bestScore = float.MinValue;

        for (int i = 0; i < _coverSlots.Count; ++i)
        {
            var slot = _coverSlots[i];
            if (slot.ClaimedByEntityId != 0 && slot.ClaimedByEntityId != agentEntityId) continue;

            double distThreat = slot.Position.DistanceTo(threatPos);
            if (distThreat < minDistFromThreat || distThreat > 32.0) continue;

            double distAgent = slot.Position.DistanceTo(agentPos);
            if (distAgent > maxDistFromAgent) continue;

            // Verify obstacle sits between slot and threat
            Vec3d slotToObs = slot.ObstacleCenter - slot.Position;
            Vec3d slotToThreat = threatPos - slot.Position;
            double lenO = Math.Sqrt(slotToObs.X * slotToObs.X + slotToObs.Z * slotToObs.Z);
            double lenT = Math.Sqrt(slotToThreat.X * slotToThreat.X + slotToThreat.Z * slotToThreat.Z);
            if (lenO < 0.1 || lenT < 0.1) continue;

            float shieldDot = (float)((slotToObs.X * slotToThreat.X + slotToObs.Z * slotToThreat.Z) / (lenO * lenT));
            if (shieldDot < 0.35f) continue;

            // Bonus if real Jolt raycast confirms cover blocks threat LOS
            float losShieldBonus = 0.0f;
            if (World.IsBound)
            {
                Vec3 dir = new((float)(slotToThreat.X / lenT), 0.0f, (float)(slotToThreat.Z / lenT));
                if (Physics3D.Raycast(slot.Position + new Vec3d(0.0, 0.35, 0.0), dir, (float)lenT - 0.6f, out RaycastHit3D hit) && hit.Hit != 0)
                {
                    losShieldBonus = 8.0f;
                }
            }

            float idealDistPenalty = MathF.Abs((float)distThreat - 11.5f) * 0.45f;
            float score = shieldDot * 12.0f + losShieldBonus - (float)distAgent * 0.55f - idealDistPenalty;
            if (score > bestScore)
            {
                bestScore = score;
                best = slot;
            }
        }

        if (best == null) return false;

        ReleaseCover(agentEntityId);
        best.ClaimedByEntityId = agentEntityId;
        outCoverPos = best.Position;

        // Lateral peek vector perpendicular to obstacle-to-slot direction so NPC steps out cleanly to fire
        Vec3d toObs = best.ObstacleCenter - best.Position;
        double len = Math.Sqrt(toObs.X * toObs.X + toObs.Z * toObs.Z);
        if (len > 0.1)
        {
            double side = (agentEntityId % 2 == 0) ? 1.0 : -1.0;
            outPeekOffset = new Vec3d((-toObs.Z / len) * 1.35 * side, 0.0, (toObs.X / len) * 1.35 * side);
        }
        return true;
    }

    /// <summary>
    /// Computes an A* Nav3D path from start to goal, gracefully falling back to direct waypoint if NavMesh is unbaked.
    /// </summary>
    public static int ComputePath(Vec3d start, Vec3d goal, List<Vec3d> outWaypoints)
    {
        outWaypoints.Clear();
        if (_navBaked && World.IsBound)
        {
            Span<Vec3d> buf = stackalloc Vec3d[32];
            uint count = Nav3DApi.FindPath(start, goal, buf);
            if (count > 0)
            {
                for (int i = 0; i < (int)count; ++i)
                {
                    outWaypoints.Add(new Vec3d(buf[i].X, start.Y, buf[i].Z));
                }
                return outWaypoints.Count;
            }
        }
        outWaypoints.Add(new Vec3d(goal.X, start.Y, goal.Z));
        return 1;
    }

    /// <summary>
    /// Fires a realistic ballistic return-fire round from an alerted NPC with spread, Jolt ballistic raycast,
    /// and a glowing 3D enemy tracer line rendered via DrawActiveTracers().
    /// </summary>
    public static AiWeaponFireEvent FireNpcRound(
        ulong shooterEntityId,
        Vec3d shooterPos,
        Vec3d targetPos,
        float spreadRad = 0.045f,
        ulong ignoreVisualId = 0)
    {
        Vec3d muzzle = shooterPos + new Vec3d(0.0, 0.45, 0.0);
        Vec3d aimTarget = targetPos + new Vec3d(0.0, 0.35, 0.0);
        Vec3d delta = aimTarget - muzzle;
        float dist = (float)Math.Sqrt(delta.X * delta.X + delta.Y * delta.Y + delta.Z * delta.Z);
        Vec3 dir = dist > 0.01f
            ? new Vec3((float)(delta.X / dist), (float)(delta.Y / dist), (float)(delta.Z / dist))
            : new Vec3(0.0f, 0.0f, 1.0f);

        // Apply realistic tactical burst spread
        float sx = ((float)_rng.NextDouble() * 2.0f - 1.0f) * spreadRad;
        float sy = ((float)_rng.NextDouble() * 2.0f - 1.0f) * spreadRad * 0.7f;
        float sz = ((float)_rng.NextDouble() * 2.0f - 1.0f) * spreadRad;
        dir = (dir + new Vec3(sx, sy, sz)).Normalized();

        Vec3d muzzleOut = muzzle + dir * 0.65f;
        Vec3d impactPos = muzzleOut + dir * 55.0f;
        ulong hitEnt = 0;
        bool hitTarget = false;

        if (World.IsBound)
        {
            Span<BallisticHit3D> hits = stackalloc BallisticHit3D[2];
            int count = World.FireBallisticRay3D(muzzleOut, dir, 360.0f, 0.025f, 95.0f, hits);
            for (int i = 0; i < count; ++i)
            {
                if (hits[i].Entity == shooterEntityId || hits[i].Entity == ignoreVisualId) continue;
                impactPos = hits[i].Point;
                hitEnt = hits[i].Entity;
                hitTarget = (hitEnt != 0 && hitEnt == AiPerceptionWorld.PrimaryTarget.EntityId);
                break;
            }
        }

        // Queue vivid crimson-orange enemy tracer streak + muzzle flash cross
        _tracers.Add(new ActiveTracer
        {
            Start = muzzleOut,
            End = impactPos,
            Color = new ColorRgba8(255, 86, 48, 255),
            RemainingSec = 0.14f,
        });

        var evt = new AiWeaponFireEvent(shooterEntityId, muzzleOut, impactPos, dir, hitEnt, hitTarget);
        OnNpcFiredWeapon?.Invoke(evt);
        return evt;
    }

    public static void TickTracers(float dt)
    {
        for (int i = _tracers.Count - 1; i >= 0; --i)
        {
            _tracers[i].RemainingSec -= dt;
            if (_tracers[i].RemainingSec <= 0.0f)
            {
                _tracers.RemoveAt(i);
            }
        }
    }

    public static void DrawActiveTracers()
    {
        if (!World.IsBound) return;
        for (int i = 0; i < _tracers.Count; ++i)
        {
            var tr = _tracers[i];
            Debug3D.Line(tr.Start, tr.End, tr.Color);
            // Bright muzzle flash starburst at origin
            Vec3d m = tr.Start;
            Debug3D.Line(m + new Vec3d(-0.18, 0, 0), m + new Vec3d(0.18, 0, 0), new ColorRgba8(255, 224, 120, 255));
            Debug3D.Line(m + new Vec3d(0, -0.18, 0), m + new Vec3d(0, 0.18, 0), new ColorRgba8(255, 224, 120, 255));
        }
    }
}
