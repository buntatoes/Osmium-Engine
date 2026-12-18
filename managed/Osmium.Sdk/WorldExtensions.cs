using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Osmium.Sdk;

/// <summary>
/// High-level facades for Osmium ABI v8 versatility systems:
/// Voxel Worlds, Hardware Mesh Instancer, Skeletal Animation, Dynamic 3D Environment, Pixel-Perfect 2D, and Job System.
/// </summary>
public static class VoxelWorldApi
{
    public static bool Configure(in VoxelConfig cfg) => World.VoxelConfigure(in cfg);
    public static bool RegisterBlock(ushort blockId, in VoxelBlockDef def) => World.VoxelRegisterBlock(blockId, in def);
    public static bool SetBlock(int x, int y, int z, ushort blockId) => World.VoxelSetBlock(x, y, z, blockId);
    public static ushort GetBlock(int x, int y, int z) => World.VoxelGetBlock(x, y, z);
    public static uint FillBox(int minX, int minY, int minZ, int maxX, int maxY, int maxZ, ushort blockId)
        => World.VoxelFillBox(minX, minY, minZ, maxX, maxY, maxZ, blockId);
    public static uint GenerateTerrain(int minCx, int maxCx, int minCz, int maxCz, uint seed = 1337u, int baseHeight = 8, float amplitude = 6.0f)
        => World.VoxelGenerateTerrain(minCx, maxCx, minCz, maxCz, seed, baseHeight, amplitude);
    public static bool Raycast(Vec3d origin, Vec3 dir, float maxDist, out VoxelHit hit)
        => World.VoxelRaycast(origin, dir, maxDist, out hit);
    public static uint RebuildDirty(uint maxChunks = 0) => World.VoxelRebuildDirty(maxChunks);
    public static void Clear() => World.VoxelClear();
    public static bool SaveFile(string path) => World.VoxelSaveFile(path);
    public static bool LoadFile(string path) => World.VoxelLoadFile(path);
    public static VoxelStats GetStats() => World.VoxelGetStats();
}

public static class Nav3DApi
{
    public static bool Configure(in NavConfig3D cfg) => World.Nav3DConfigure(in cfg);
    public static bool Bake() => World.Nav3DBake();
    public static uint FindPath(Vec3d start, Vec3d goal, Span<Vec3d> outPoints) => World.Nav3DFindPath(start, goal, outPoints);
    public static bool BuildFlowField(float goalX, float goalZ) => World.Nav3DBuildFlowField(goalX, goalZ);
    public static bool SampleFlow(float worldX, float worldZ, out Vec2 dir) => World.Nav3DSampleFlow(worldX, worldZ, out dir);
    public static NavStats3D GetStats() => World.Nav3DGetStats();
}

public static class Atmosphere3DApi
{
    public static bool Set(in AtmosphereQuality3D cfg) => World.SetAtmosphereQuality3D(in cfg);
    public static AtmosphereQuality3D Get() => World.GetAtmosphereQuality3D();
}

public static class MeshInstancerApi
{
    public static uint CreateGroup(in InstancerGroupDesc desc) => World.InstancerCreateGroup(in desc);
    public static void DestroyGroup(uint groupId) => World.InstancerDestroyGroup(groupId);
    public static bool SetInstances(uint groupId, ReadOnlySpan<InstanceTransform3D> instances) => World.InstancerSetInstances(groupId, instances);
    public static void ClearGroup(uint groupId) => World.InstancerClearGroup(groupId);
    public static InstancerStats GetStats() => World.InstancerGetStats();
}

public static class Environment3DApi
{
    public static bool Set(in Environment3D env) => World.SetEnvironment3D(in env);
    public static Environment3D Get() => World.GetEnvironment3D();

    public static bool SetTimeOfDay(float hours, bool autoCycle = false, float dayLengthSec = 600.0f)
    {
        Environment3D env = World.GetEnvironment3D();
        env.TimeOfDayHours = hours;
        env.AutoCycle = (byte)(autoCycle ? 1 : 0);
        env.DayLengthSec = MathF.Max(1.0f, dayLengthSec);
        env.Enabled = 1;
        return World.SetEnvironment3D(in env);
    }

    public static bool SetWeather(WeatherKind3D kind, float intensity = 0.7f, float windX = 0.0f, float windZ = 0.0f)
    {
        Environment3D env = World.GetEnvironment3D();
        env.WeatherKind = (byte)kind;
        env.WeatherIntensity = Math.Clamp(intensity, 0.0f, 1.0f);
        env.WindX = windX;
        env.WindZ = windZ;
        env.Enabled = 1;
        return World.SetEnvironment3D(in env);
    }
}

public static class PixelArt2DApi
{
    public static bool Apply(in PixelArtConfig2D cfg) => World.SetPixelArtConfig2D(in cfg);
    public static PixelArtConfig2D Current() => World.GetPixelArtConfig2D();

    public static bool EnableRetroPreset(uint virtualWidth = 320, uint virtualHeight = 180,
                                         PalettePreset2D palette = PalettePreset2D.None,
                                         bool crt = false, float posterizeLevels = 0.0f)
    {
        PixelArtConfig2D cfg = PixelArtConfig2D.Default;
        cfg.VirtualWidth = Math.Max(64u, virtualWidth);
        cfg.VirtualHeight = Math.Max(64u, virtualHeight);
        cfg.PaletteTintPreset = (uint)palette;
        cfg.PalettePosterizeLevels = posterizeLevels;
        cfg.CrtEnabled = (byte)(crt ? 1 : 0);
        cfg.Enabled = 1;
        return World.SetPixelArtConfig2D(in cfg);
    }

    public static bool Disable()
    {
        PixelArtConfig2D cfg = World.GetPixelArtConfig2D();
        cfg.Enabled = 0;
        return World.SetPixelArtConfig2D(in cfg);
    }
}

// ============================================================================
// Reusable Open-World RPG Gameplay Engine Modules (Data-Driven, Game-Agnostic)
// ============================================================================

public enum ItemCategory
{
    Consumable = 0,
    Weapon = 1,
    Armor = 2,
    Material = 3,
    Quest = 4,
    Key = 5,
}

public sealed record ItemDef(
    string Id,
    string DisplayName,
    ItemCategory Category,
    int MaxStack = 99,
    float Weight = 0.5f,
    int BaseValue = 10,
    string Description = "",
    Dictionary<string, float>? StatBonuses = null);

public sealed class ItemDatabase
{
    private readonly Dictionary<string, ItemDef> _defs = new(StringComparer.OrdinalIgnoreCase);

    public void Register(ItemDef def)
    {
        if (string.IsNullOrWhiteSpace(def.Id)) throw new ArgumentException("Item Id required.", nameof(def));
        _defs[def.Id] = def;
    }

    public bool TryGet(string itemId, out ItemDef def) => _defs.TryGetValue(itemId, out def!);
    public IReadOnlyCollection<ItemDef> All => _defs.Values;
}

public sealed class InventorySlot
{
    public string ItemId { get; set; } = string.Empty;
    public int Quantity { get; set; }
}

public sealed class Inventory
{
    private readonly ItemDatabase _db;
    private readonly List<InventorySlot> _slots = new();
    private readonly Dictionary<string, string> _equipped = new(StringComparer.OrdinalIgnoreCase);

    public int MaxSlots { get; }
    public float MaxWeight { get; }
    public long Currency { get; set; }
    public IReadOnlyList<InventorySlot> Slots => _slots;
    public IReadOnlyDictionary<string, string> Equipped => _equipped;

    public Inventory(ItemDatabase db, int maxSlots = 40, float maxWeight = 200.0f)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        MaxSlots = Math.Max(1, maxSlots);
        MaxWeight = MathF.Max(1.0f, maxWeight);
    }

    public float CurrentWeight
    {
        get
        {
            float w = 0.0f;
            foreach (var s in _slots)
            {
                if (_db.TryGet(s.ItemId, out var def)) w += def.Weight * s.Quantity;
            }
            return w;
        }
    }

    public int CountOf(string itemId)
    {
        int total = 0;
        foreach (var s in _slots)
        {
            if (string.Equals(s.ItemId, itemId, StringComparison.OrdinalIgnoreCase)) total += s.Quantity;
        }
        return total;
    }

    public int AddItem(string itemId, int quantity)
    {
        if (quantity <= 0 || !_db.TryGet(itemId, out var def)) return 0;
        int added = 0;
        int maxStack = Math.Max(1, def.MaxStack);

        // Fill existing stacks first
        foreach (var s in _slots)
        {
            if (quantity <= 0) break;
            if (!string.Equals(s.ItemId, def.Id, StringComparison.OrdinalIgnoreCase) || s.Quantity >= maxStack) continue;
            int room = maxStack - s.Quantity;
            int canAdd = Math.Min(room, quantity);
            if (def.Weight > 0.0f)
            {
                int weightCap = (int)MathF.Floor(MathF.Max(0.0f, MaxWeight - CurrentWeight) / def.Weight);
                canAdd = Math.Min(canAdd, weightCap);
            }
            if (canAdd <= 0) break;
            s.Quantity += canAdd;
            added += canAdd;
            quantity -= canAdd;
        }

        // Open new stacks if needed
        while (quantity > 0 && _slots.Count < MaxSlots)
        {
            int canAdd = Math.Min(maxStack, quantity);
            if (def.Weight > 0.0f)
            {
                int weightCap = (int)MathF.Floor(MathF.Max(0.0f, MaxWeight - CurrentWeight) / def.Weight);
                canAdd = Math.Min(canAdd, weightCap);
            }
            if (canAdd <= 0) break;
            _slots.Add(new InventorySlot { ItemId = def.Id, Quantity = canAdd });
            added += canAdd;
            quantity -= canAdd;
        }
        return added;
    }

    public bool RemoveItem(string itemId, int quantity)
    {
        if (quantity <= 0 || CountOf(itemId) < quantity) return false;
        for (int i = _slots.Count - 1; i >= 0 && quantity > 0; --i)
        {
            if (!string.Equals(_slots[i].ItemId, itemId, StringComparison.OrdinalIgnoreCase)) continue;
            int take = Math.Min(_slots[i].Quantity, quantity);
            _slots[i].Quantity -= take;
            quantity -= take;
            if (_slots[i].Quantity <= 0) _slots.RemoveAt(i);
        }
        return true;
    }

    public bool Equip(string equipSlot, string itemId)
    {
        if (string.IsNullOrWhiteSpace(equipSlot) || CountOf(itemId) <= 0) return false;
        _equipped[equipSlot] = itemId;
        return true;
    }

    public bool Unequip(string equipSlot) => _equipped.Remove(equipSlot);

    public float SumEquippedBonus(string statName)
    {
        float sum = 0.0f;
        foreach (string itemId in _equipped.Values)
        {
            if (_db.TryGet(itemId, out var def) && def.StatBonuses != null &&
                def.StatBonuses.TryGetValue(statName, out float bonus))
            {
                sum += bonus;
            }
        }
        return sum;
    }
}

public enum QuestStatus
{
    NotStarted = 0,
    Active = 1,
    Completed = 2,
    Failed = 3,
}

public sealed record QuestObjectiveDef(string Id, string Description, int TargetCount = 1);

public sealed record QuestDef(
    string Id,
    string Title,
    string Summary,
    List<QuestObjectiveDef> Objectives,
    int RewardXp = 0,
    int RewardCurrency = 0);

public sealed class QuestProgress
{
    public string QuestId { get; set; } = string.Empty;
    public QuestStatus Status { get; set; } = QuestStatus.Active;
    public Dictionary<string, int> ObjectiveCounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class QuestJournal
{
    private readonly Dictionary<string, QuestDef> _defs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, QuestProgress> _progress = new(StringComparer.OrdinalIgnoreCase);

    public event Action<QuestDef>? QuestCompleted;

    public void RegisterQuest(QuestDef def) => _defs[def.Id] = def;

    public bool StartQuest(string questId)
    {
        if (!_defs.TryGetValue(questId, out var def) || _progress.ContainsKey(questId)) return false;
        var prog = new QuestProgress { QuestId = def.Id, Status = QuestStatus.Active };
        foreach (var obj in def.Objectives) prog.ObjectiveCounts[obj.Id] = 0;
        _progress[def.Id] = prog;
        return true;
    }

    public bool AdvanceObjective(string questId, string objectiveId, int delta = 1)
    {
        if (delta <= 0 || !_defs.TryGetValue(questId, out var def) ||
            !_progress.TryGetValue(questId, out var prog) || prog.Status != QuestStatus.Active)
        {
            return false;
        }
        var obj = def.Objectives.FirstOrDefault(o => string.Equals(o.Id, objectiveId, StringComparison.OrdinalIgnoreCase));
        if (obj == null) return false;

        int cur = prog.ObjectiveCounts.TryGetValue(obj.Id, out int c) ? c : 0;
        prog.ObjectiveCounts[obj.Id] = Math.Min(obj.TargetCount, cur + delta);

        bool allDone = def.Objectives.All(o =>
            prog.ObjectiveCounts.TryGetValue(o.Id, out int v) && v >= o.TargetCount);
        if (allDone)
        {
            prog.Status = QuestStatus.Completed;
            QuestCompleted?.Invoke(def);
        }
        return true;
    }

    public QuestStatus GetStatus(string questId)
        => _progress.TryGetValue(questId, out var p) ? p.Status : QuestStatus.NotStarted;

    public IReadOnlyDictionary<string, QuestProgress> AllProgress => _progress;
}

public sealed record DialogueChoice(string Label, string? NextNodeId, string? RequiredFlag = null, string? SetFlag = null);
public sealed record DialogueNode(string Id, string Speaker, string Text, List<DialogueChoice> Choices);

public sealed class DialogueRunner
{
    private readonly Dictionary<string, DialogueNode> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _flags = new(StringComparer.OrdinalIgnoreCase);

    public DialogueNode? CurrentNode { get; private set; }
    public bool IsActive => CurrentNode != null;
    public IReadOnlySet<string> Flags => _flags;

    public void AddNode(DialogueNode node) => _nodes[node.Id] = node;
    public void SetFlag(string flag) => _flags.Add(flag);
    public bool HasFlag(string flag) => _flags.Contains(flag);

    public bool Start(string startNodeId)
    {
        if (!_nodes.TryGetValue(startNodeId, out var node)) return false;
        CurrentNode = node;
        return true;
    }

    public List<DialogueChoice> GetAvailableChoices()
    {
        if (CurrentNode == null) return new List<DialogueChoice>();
        return CurrentNode.Choices
            .Where(c => string.IsNullOrEmpty(c.RequiredFlag) || _flags.Contains(c.RequiredFlag))
            .ToList();
    }

    public bool Choose(int visibleIndex)
    {
        var choices = GetAvailableChoices();
        if (visibleIndex < 0 || visibleIndex >= choices.Count) return false;
        var picked = choices[visibleIndex];
        if (!string.IsNullOrWhiteSpace(picked.SetFlag)) _flags.Add(picked.SetFlag);
        if (string.IsNullOrWhiteSpace(picked.NextNodeId) || !_nodes.TryGetValue(picked.NextNodeId, out var next))
        {
            CurrentNode = null;
            return true;
        }
        CurrentNode = next;
        return true;
    }
}

public sealed class StatusEffect
{
    public string Id { get; init; } = string.Empty;
    public string StatName { get; init; } = string.Empty;
    public float AdditiveDelta { get; init; }
    public float Multiplier { get; init; } = 1.0f;
    public float RemainingSec { get; set; }
}

public sealed class CharacterStats
{
    private readonly Dictionary<string, float> _baseStats = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<StatusEffect> _effects = new();

    public int Level { get; private set; } = 1;
    public int Experience { get; private set; }
    public int XpToNextLevel => 100 * Level * Level;

    public void SetBase(string stat, float value) => _baseStats[stat] = value;
    public float GetBase(string stat) => _baseStats.TryGetValue(stat, out float v) ? v : 0.0f;

    public void AddEffect(StatusEffect effect)
    {
        _effects.RemoveAll(e => string.Equals(e.Id, effect.Id, StringComparison.OrdinalIgnoreCase));
        _effects.Add(effect);
    }

    public void TickEffects(float dt)
    {
        if (dt <= 0.0f) return;
        for (int i = _effects.Count - 1; i >= 0; --i)
        {
            _effects[i].RemainingSec -= dt;
            if (_effects[i].RemainingSec <= 0.0f) _effects.RemoveAt(i);
        }
    }

    public float GetEffective(string stat, Inventory? equipment = null)
    {
        float v = GetBase(stat);
        if (equipment != null) v += equipment.SumEquippedBonus(stat);
        float mult = 1.0f;
        foreach (var e in _effects)
        {
            if (string.Equals(e.StatName, stat, StringComparison.OrdinalIgnoreCase))
            {
                v += e.AdditiveDelta;
                mult *= e.Multiplier;
            }
        }
        return v * mult;
    }

    public int AddExperience(int xp)
    {
        if (xp <= 0) return 0;
        Experience += xp;
        int levelsGained = 0;
        while (Experience >= XpToNextLevel)
        {
            Experience -= XpToNextLevel;
            Level++;
            levelsGained++;
        }
        return levelsGained;
    }
}

public sealed class SaveSlotPayload
{
    public int FormatVersion { get; set; } = 1;
    public string SlotName { get; set; } = "slot_0";
    public string SceneName { get; set; } = string.Empty;
    public double PlayerX { get; set; }
    public double PlayerY { get; set; }
    public double PlayerZ { get; set; }
    public float TimeOfDayHours { get; set; } = 12.0f;
    public int Level { get; set; } = 1;
    public int Experience { get; set; }
    public long Currency { get; set; }
    public List<InventorySlot> Inventory { get; set; } = new();
    public Dictionary<string, QuestProgress> Quests { get; set; } = new();
    public List<string> WorldFlags { get; set; } = new();
}

public static class SaveSlotManager
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static void Save(string filePath, SaveSlotPayload payload)
    {
        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string json = JsonSerializer.Serialize(payload, JsonOpts);
        File.WriteAllText(filePath, json);
    }

    public static SaveSlotPayload? Load(string filePath)
    {
        if (!File.Exists(filePath)) return null;
        string json = File.ReadAllText(filePath);
        return JsonSerializer.Deserialize<SaveSlotPayload>(json, JsonOpts);
    }
}
