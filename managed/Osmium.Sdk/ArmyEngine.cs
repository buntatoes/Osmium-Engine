using System.Text.Json;

namespace Osmium.Sdk;

/// <summary>
/// High-level managed facade for the native SoA massive-scale army simulation,
/// brush deployment, tactical orders, selection, and paintable battlefield terrain.
/// </summary>
public static class ArmySim
{
    public static bool Configure(in ArmyConfig config) => World.ArmyConfigure(in config);

    public static bool RegisterArchetype(ushort archetypeId, in UnitArchetype archetype)
        => World.ArmyRegisterArchetype(archetypeId, in archetype);

    public static void Clear(bool clearTerrain = false) => World.ArmyClear(clearTerrain);

    public static uint SpawnUnit(in ArmyUnitDesc desc) => World.ArmySpawnUnit(in desc);

    public static uint PaintBrush(float centerX, float centerZ, float radius, float spacing,
                                  ushort archetypeId, byte team = 0, ArmyOrder order = ArmyOrder.March,
                                  uint groupId = 0, uint maxToSpawn = 0, bool respectDeployZone = false)
    {
        var desc = new BrushPaintDesc
        {
            CenterX = centerX,
            CenterZ = centerZ,
            Radius = radius,
            Spacing = spacing,
            GroupId = groupId,
            MaxToSpawn = maxToSpawn,
            ArchetypeId = archetypeId,
            Team = team,
            Order = (byte)order,
            RespectDeployZone = (byte)(respectDeployZone ? 1 : 0),
        };
        return World.ArmyPaintBrush(in desc);
    }

    public static uint EraseBrush(float centerX, float centerZ, float radius, int teamFilter = -1)
        => World.ArmyEraseBrush(centerX, centerZ, radius, teamFilter);

    public static uint SelectRect(float minX, float minZ, float maxX, float maxZ, int teamFilter = -1, bool additive = false)
        => World.ArmySelectRect(minX, minZ, maxX, maxZ, teamFilter, additive);

    public static uint MoveSelected(float dx, float dz, bool clampDeployZone = false)
        => World.ArmyMoveSelected(dx, dz, clampDeployZone);

    public static uint SetSelectedOrder(ArmyOrder order) => World.ArmySetSelectedOrder(order);

    public static uint SetOrderInRadius(float centerX, float centerZ, float radius, int teamFilter, ArmyOrder order)
        => World.ArmySetOrderInRadius(centerX, centerZ, radius, teamFilter, order);

    public static ArmyUnitSnapshot[] SnapshotUnits(int teamFilter = -1, bool selectedOnly = false)
    {
        uint total = World.ArmySnapshotUnits(teamFilter, selectedOnly, Span<ArmyUnitSnapshot>.Empty);
        if (total == 0) return Array.Empty<ArmyUnitSnapshot>();
        var arr = new ArmyUnitSnapshot[total];
        uint written = World.ArmySnapshotUnits(teamFilter, selectedOnly, arr);
        if (written < total) Array.Resize(ref arr, (int)written);
        return arr;
    }

    public static bool SetBattleRunning(bool running) => World.ArmySetBattleRunning(running);
    public static bool SetTimeScale(float timeScale) => World.ArmySetTimeScale(timeScale);
    public static ArmyStats GetStats() => World.ArmyGetStats();

    public static bool PaintTerrain(float centerX, float centerZ, float radius, TerrainCellType cellType)
        => World.ArmyPaintTerrain(centerX, centerZ, radius, cellType);

    public static TerrainCellType GetTerrainAt(float worldX, float worldZ)
        => World.ArmyGetTerrainAt(worldX, worldZ);

    public static bool SetTeamMultipliers(byte team, float hpMult = 1.0f, float dmgMult = 1.0f,
                                          float speedMult = 1.0f, float goldMult = 1.0f)
        => World.ArmySetTeamMultipliers(team, hpMult, dmgMult, speedMult, goldMult);
}

/// <summary>
/// Serializable formation slot storing relative offset, archetype, facing, and pre-battle tactical order.
/// </summary>
public sealed class FormationEntry
{
    public float OffsetX { get; set; }
    public float OffsetZ { get; set; }
    public float FacingRad { get; set; }
    public ushort ArchetypeId { get; set; }
    public byte Order { get; set; }
    public uint GroupId { get; set; }
}

/// <summary>
/// Reusable formation blueprint supporting capture, copy/paste, translate, rotate, mirror,
/// deploy, and JSON persistence for tactical auto-battlers and sandbox editors.
/// </summary>
public sealed class FormationBlueprint
{
    public string Name { get; set; } = "Formation";
    public List<FormationEntry> Entries { get; set; } = new();

    public int Count => Entries.Count;

    public static FormationBlueprint FromSnapshots(ReadOnlySpan<ArmyUnitSnapshot> snapshots, string name = "Formation")
    {
        var bp = new FormationBlueprint { Name = name };
        if (snapshots.IsEmpty) return bp;

        double cx = 0.0, cz = 0.0;
        for (int i = 0; i < snapshots.Length; ++i)
        {
            cx += snapshots[i].X;
            cz += snapshots[i].Z;
        }
        cx /= snapshots.Length;
        cz /= snapshots.Length;

        bp.Entries.Capacity = snapshots.Length;
        for (int i = 0; i < snapshots.Length; ++i)
        {
            ref readonly var s = ref snapshots[i];
            bp.Entries.Add(new FormationEntry
            {
                OffsetX = (float)(s.X - cx),
                OffsetZ = (float)(s.Z - cz),
                FacingRad = s.FacingRad,
                ArchetypeId = s.ArchetypeId,
                Order = s.Order,
                GroupId = s.GroupId,
            });
        }
        return bp;
    }

    public static FormationBlueprint CaptureTeam(byte team, string name = "Army")
        => FromSnapshots(ArmySim.SnapshotUnits(team, selectedOnly: false), name);

    public static FormationBlueprint CaptureSelected(string name = "Selection")
        => FromSnapshots(ArmySim.SnapshotUnits(teamFilter: -1, selectedOnly: true), name);

    public FormationBlueprint Clone(string? newName = null)
    {
        var copy = new FormationBlueprint { Name = newName ?? Name };
        copy.Entries.Capacity = Entries.Count;
        foreach (var e in Entries)
        {
            copy.Entries.Add(new FormationEntry
            {
                OffsetX = e.OffsetX,
                OffsetZ = e.OffsetZ,
                FacingRad = e.FacingRad,
                ArchetypeId = e.ArchetypeId,
                Order = e.Order,
                GroupId = e.GroupId,
            });
        }
        return copy;
    }

    public void Translate(float dx, float dz)
    {
        foreach (var e in Entries)
        {
            e.OffsetX += dx;
            e.OffsetZ += dz;
        }
    }

    public void Rotate(float angleRad)
    {
        float c = MathF.Cos(angleRad);
        float s = MathF.Sin(angleRad);
        foreach (var e in Entries)
        {
            float nx = e.OffsetX * c - e.OffsetZ * s;
            float nz = e.OffsetX * s + e.OffsetZ * c;
            e.OffsetX = nx;
            e.OffsetZ = nz;
            e.FacingRad += angleRad;
        }
    }

    public void MirrorZ()
    {
        foreach (var e in Entries)
        {
            e.OffsetZ = -e.OffsetZ;
            e.FacingRad = -e.FacingRad;
            if (e.Order == (byte)ArmyOrder.FlankLeft) e.Order = (byte)ArmyOrder.FlankRight;
            else if (e.Order == (byte)ArmyOrder.FlankRight) e.Order = (byte)ArmyOrder.FlankLeft;
        }
    }

    public uint DeployTo(float centerX, float centerZ, byte team = 0, int maxUnits = int.MaxValue, uint groupIdOverride = 0)
    {
        uint spawned = 0;
        int limit = Math.Min(Entries.Count, Math.Max(0, maxUnits));
        for (int i = 0; i < limit; ++i)
        {
            var e = Entries[i];
            var desc = new ArmyUnitDesc
            {
                X = centerX + e.OffsetX,
                Z = centerZ + e.OffsetZ,
                FacingRad = team == 0 ? e.FacingRad : (MathF.PI - e.FacingRad),
                GroupId = groupIdOverride != 0 ? groupIdOverride : e.GroupId,
                ArchetypeId = e.ArchetypeId,
                Team = team,
                Order = e.Order,
            };
            if (ArmySim.SpawnUnit(in desc) != 0) ++spawned;
        }
        return spawned;
    }

    public string ToJson(bool indented = true)
        => JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = indented });

    public static FormationBlueprint? FromJson(string json)
        => JsonSerializer.Deserialize<FormationBlueprint>(json);
}

/// <summary>
/// Serializable paintable battlefield terrain grid asset for custom maps and sandbox editors.
/// </summary>
public sealed class BattlefieldMapAsset
{
    public string Name { get; set; } = "Battlefield";
    public uint Cols { get; set; }
    public uint Rows { get; set; }
    public byte[] Cells { get; set; } = Array.Empty<byte>();

    public static BattlefieldMapAsset CaptureFromSim(string name = "Battlefield")
    {
        World.ArmyGetTerrainGrid(Span<byte>.Empty, out uint cols, out uint rows);
        var asset = new BattlefieldMapAsset { Name = name, Cols = cols, Rows = rows };
        if (cols > 0 && rows > 0)
        {
            asset.Cells = new byte[cols * rows];
            World.ArmyGetTerrainGrid(asset.Cells, out _, out _);
        }
        return asset;
    }

    public bool ApplyToSim()
    {
        if (Cols == 0 || Rows == 0 || Cells.Length < Cols * Rows) return false;
        return World.ArmySetTerrainGrid(Cells, Cols, Rows);
    }

    public string ToJson(bool indented = false)
        => JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = indented });

    public static BattlefieldMapAsset? FromJson(string json)
        => JsonSerializer.Deserialize<BattlefieldMapAsset>(json);
}

/// <summary>
/// Reusable multi-angle strategy camera controller supporting Isometric, Top-Down,
/// and Free Fly-Through perspectives with pan, orbit, scroll-zoom, and ground picking.
/// </summary>
public sealed class StrategyCamera3D
{
    public Camera3DMode Mode { get; set; } = Camera3DMode.Isometric;
    public Vec3d FocusPoint { get; set; } = new(0.0, 0.0, 0.0);
    public float YawRad { get; set; } = 0.0f;
    public float PitchRad { get; set; } = -0.85f;
    public float Distance { get; set; } = 75.0f;
    public float MinDistance { get; set; } = 12.0f;
    public float MaxDistance { get; set; } = 240.0f;
    public float PanSpeed { get; set; } = 55.0f;
    public float FlySpeed { get; set; } = 42.0f;
    public float OrbitSpeed { get; set; } = 1.8f;
    public float ZoomStep { get; set; } = 9.0f;
    public Vec3d FreePosition { get; set; } = new(0.0, 48.0, 58.0);

    public void CycleMode()
    {
        SetMode(Mode switch
        {
            Camera3DMode.Isometric => Camera3DMode.TopDown,
            Camera3DMode.TopDown => Camera3DMode.Free,
            _ => Camera3DMode.Isometric,
        });
    }

    public void SetMode(Camera3DMode mode)
    {
        Mode = mode;
        if (mode == Camera3DMode.Isometric)
        {
            PitchRad = -0.82f;
        }
        else if (mode == Camera3DMode.TopDown)
        {
            PitchRad = -1.48f;
        }
        else if (mode == Camera3DMode.Free)
        {
            FreePosition = ComputeOrbitEyePosition();
        }
    }

    public Vec3d ComputeOrbitEyePosition()
    {
        float cp = MathF.Cos(PitchRad);
        Vec3 fwd = new(MathF.Sin(YawRad) * cp, MathF.Sin(PitchRad), -MathF.Cos(YawRad) * cp);
        return FocusPoint - fwd * Distance;
    }

    public Camera3D UpdateFromInput(float dt, Camera3D current)
    {
        float moveFwd = (Input.IsKeyDown(KeyCode.W) || Input.IsKeyDown(KeyCode.Up) ? 1.0f : 0.0f)
                      - (Input.IsKeyDown(KeyCode.S) || Input.IsKeyDown(KeyCode.Down) ? 1.0f : 0.0f);
        float moveRight = (Input.IsKeyDown(KeyCode.D) || Input.IsKeyDown(KeyCode.Right) ? 1.0f : 0.0f)
                        - (Input.IsKeyDown(KeyCode.A) || Input.IsKeyDown(KeyCode.Left) ? 1.0f : 0.0f);
        float yawDelta = (Input.IsKeyDown(KeyCode.E) ? 1.0f : 0.0f) - (Input.IsKeyDown(KeyCode.Q) ? 1.0f : 0.0f);
        float wheel = Input.MouseWheel;
        Vec2 mdelta = Input.MouseDelta;
        float speedMult = Input.IsKeyDown(KeyCode.Shift) ? 2.0f : 1.0f;

        if (Mode == Camera3DMode.Free)
        {
            if (Input.IsMouseDown(MouseButton.Right))
            {
                YawRad += mdelta.X * 0.0045f;
                PitchRad = Math.Clamp(PitchRad - mdelta.Y * 0.0045f, -1.52f, 1.45f);
            }
            YawRad += yawDelta * OrbitSpeed * dt;
            float cp = MathF.Cos(PitchRad);
            Vec3 fwd = new(MathF.Sin(YawRad) * cp, MathF.Sin(PitchRad), -MathF.Cos(YawRad) * cp);
            Vec3 right = new(MathF.Cos(YawRad), 0.0f, MathF.Sin(YawRad));
            float lift = (Input.IsKeyDown(KeyCode.Space) ? 1.0f : 0.0f) - (Input.IsKeyDown(KeyCode.Ctrl) ? 1.0f : 0.0f);
            float step = FlySpeed * speedMult * dt;
            FreePosition = FreePosition + fwd * (moveFwd * step) + right * (moveRight * step) + new Vec3d(0.0, lift * step, 0.0);
            if (MathF.Abs(wheel) > 0.01f)
            {
                FreePosition = FreePosition + fwd * (wheel * ZoomStep * 0.6f);
            }
            current.Position = FreePosition;
            current.OrbitTarget = FreePosition + fwd * 12.0f;
        }
        else
        {
            YawRad += yawDelta * OrbitSpeed * dt;
            if (Input.IsMouseDown(MouseButton.Middle))
            {
                YawRad += mdelta.X * 0.005f;
                if (Mode == Camera3DMode.Isometric)
                {
                    PitchRad = Math.Clamp(PitchRad - mdelta.Y * 0.004f, -1.45f, -0.35f);
                }
            }
            if (MathF.Abs(wheel) > 0.01f)
            {
                Distance = Math.Clamp(Distance - wheel * ZoomStep, MinDistance, MaxDistance);
            }
            Vec3 flatFwd = new(MathF.Sin(YawRad), 0.0f, -MathF.Cos(YawRad));
            Vec3 flatRight = new(MathF.Cos(YawRad), 0.0f, MathF.Sin(YawRad));
            float panScale = PanSpeed * speedMult * (Distance / 65.0f) * dt;
            FocusPoint = FocusPoint + flatFwd * (moveFwd * panScale) + flatRight * (moveRight * panScale);
            current.Position = ComputeOrbitEyePosition();
            current.OrbitTarget = FocusPoint;
            current.OrbitDistance = Distance;
        }

        current.YawRad = YawRad;
        current.PitchRad = PitchRad;
        current.Mode = (uint)Mode;
        return current;
    }

    public bool TryPickGround(float planeY, out Vec3d worldPos)
    {
        Vec2 m = Input.MousePos;
        return Input.ScreenToGroundPlane3D(m.X, m.Y, planeY, out worldPos);
    }
}

/// <summary>
/// Data-driven upgrade node definition for incremental progression / skill-tree systems.
/// </summary>
public sealed class UpgradeNode
{
    public string Id { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Category { get; set; } = "General";
    public int MaxRank { get; set; } = 1;
    public ulong BaseCost { get; set; } = 100;
    public double CostGrowth { get; set; } = 1.5;
    public List<string> Prerequisites { get; set; } = new();
    public string? UnlockTag { get; set; }
    public float HpBonusPerRank { get; set; }
    public float DamageBonusPerRank { get; set; }
    public float SpeedBonusPerRank { get; set; }
    public float GoldBonusPerRank { get; set; }
    public int CapacityBonusPerRank { get; set; }
    public int StartingSquadBonusPerRank { get; set; }

    public ulong GetCostForNextRank(int currentRank)
    {
        if (currentRank <= 0) return BaseCost;
        double scaled = BaseCost * Math.Pow(Math.Max(CostGrowth, 1.0), currentRank);
        return (ulong)Math.Max(1.0, Math.Round(scaled));
    }
}

public readonly struct UpgradeModifiers
{
    public float HpMultiplier { get; init; }
    public float DamageMultiplier { get; init; }
    public float SpeedMultiplier { get; init; }
    public float GoldMultiplier { get; init; }
    public int CapacityBonus { get; init; }
    public int StartingSquadBonus { get; init; }
}

/// <summary>
/// Reusable branching upgrade/skill tree supporting prerequisites, scaling gold costs,
/// unlock tags, stat modifier aggregation, ArmySim team application, and JSON persistence.
/// </summary>
public sealed class UpgradeTree
{
    private readonly Dictionary<string, UpgradeNode> _nodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _ranks = new(StringComparer.Ordinal);

    public IReadOnlyCollection<UpgradeNode> Nodes => _nodes.Values;

    public void Register(UpgradeNode node)
    {
        if (string.IsNullOrWhiteSpace(node.Id)) throw new ArgumentException("UpgradeNode.Id is required");
        _nodes[node.Id] = node;
        _ranks.TryAdd(node.Id, 0);
    }

    public int GetRank(string nodeId) => _ranks.TryGetValue(nodeId, out int r) ? r : 0;

    public bool IsUnlocked(string nodeId)
    {
        if (!_nodes.TryGetValue(nodeId, out var node)) return false;
        foreach (string prereq in node.Prerequisites)
        {
            if (GetRank(prereq) <= 0) return false;
        }
        return true;
    }

    public bool HasUnlockTag(string tag)
    {
        foreach (var kv in _nodes)
        {
            if (string.Equals(kv.Value.UnlockTag, tag, StringComparison.Ordinal) && GetRank(kv.Key) > 0)
            {
                return true;
            }
        }
        return false;
    }

    public ulong GetNextCost(string nodeId)
    {
        if (!_nodes.TryGetValue(nodeId, out var node)) return ulong.MaxValue;
        return node.GetCostForNextRank(GetRank(nodeId));
    }

    public bool CanPurchase(string nodeId, ulong availableGold)
    {
        if (!_nodes.TryGetValue(nodeId, out var node)) return false;
        int rank = GetRank(nodeId);
        if (rank >= node.MaxRank || !IsUnlocked(nodeId)) return false;
        return availableGold >= node.GetCostForNextRank(rank);
    }

    public bool TryPurchase(string nodeId, ref ulong gold)
    {
        if (!CanPurchase(nodeId, gold)) return false;
        var node = _nodes[nodeId];
        int rank = GetRank(nodeId);
        ulong cost = node.GetCostForNextRank(rank);
        gold -= cost;
        _ranks[nodeId] = rank + 1;
        return true;
    }

    public UpgradeModifiers EvaluateModifiers()
    {
        float hp = 1.0f, dmg = 1.0f, spd = 1.0f, gold = 1.0f;
        int cap = 0, squad = 0;
        foreach (var kv in _nodes)
        {
            int rank = GetRank(kv.Key);
            if (rank <= 0) continue;
            var n = kv.Value;
            hp += n.HpBonusPerRank * rank;
            dmg += n.DamageBonusPerRank * rank;
            spd += n.SpeedBonusPerRank * rank;
            gold += n.GoldBonusPerRank * rank;
            cap += n.CapacityBonusPerRank * rank;
            squad += n.StartingSquadBonusPerRank * rank;
        }
        return new UpgradeModifiers
        {
            HpMultiplier = MathF.Max(0.1f, hp),
            DamageMultiplier = MathF.Max(0.1f, dmg),
            SpeedMultiplier = MathF.Max(0.1f, spd),
            GoldMultiplier = MathF.Max(0.1f, gold),
            CapacityBonus = cap,
            StartingSquadBonus = squad,
        };
    }

    public bool ApplyToArmyTeam(byte team)
    {
        var m = EvaluateModifiers();
        return ArmySim.SetTeamMultipliers(team, m.HpMultiplier, m.DamageMultiplier, m.SpeedMultiplier, m.GoldMultiplier);
    }

    public string ExportRanksJson() => JsonSerializer.Serialize(_ranks);

    public void ImportRanksJson(string json)
    {
        var loaded = JsonSerializer.Deserialize<Dictionary<string, int>>(json);
        if (loaded == null) return;
        foreach (var kv in loaded)
        {
            if (_nodes.TryGetValue(kv.Key, out var node))
            {
                _ranks[kv.Key] = Math.Clamp(kv.Value, 0, node.MaxRank);
            }
        }
    }
}
