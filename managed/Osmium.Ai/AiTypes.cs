using Osmium.Sdk;

namespace Osmium.Ai;

public enum AiAlertState
{
    Unaware = 0,
    Curious = 1,
    Investigating = 2,
    Alerted = 3,
}

public enum AiSenseKind
{
    None = 0,
    Vision = 1,
    Hearing = 2,
    Proximity = 3,
    Damage = 4,
    SquadComms = 5,
}

public enum AiSoundKind
{
    Footstep = 0,
    Sprint = 1,
    Jump = 2,
    Gunshot = 3,
    Explosion = 4,
    Vehicle = 5,
    VoiceCallout = 6,
    Impact = 7,
}

public struct AiTargetSnapshot
{
    public ulong EntityId;
    public Vec3d Position;
    public Vec3 Velocity;
    public float VisibilityMultiplier; // 0.35 = crouching, 1.0 = walking, 1.35 = sprinting/firing
    public bool IsActive;

    public static AiTargetSnapshot FromPlayer(ulong entityId, Vec3d pos, Vec3 velocity, float visibilityMultiplier = 1.0f) => new()
    {
        EntityId = entityId,
        Position = pos,
        Velocity = velocity,
        VisibilityMultiplier = Math.Clamp(visibilityMultiplier, 0.1f, 2.5f),
        IsActive = entityId != 0,
    };
}

public struct AiPerceptionProfile
{
    public float VisionRange;
    public float PrimaryFovDeg;
    public float PeripheralFovDeg;
    public float PrimaryVisionGainRate;
    public float PeripheralVisionGainRate;
    public float HearingRange;
    public float ProximityRange;
    public float ProximityGainRate;
    public float SuspicionDecayRate;
    public float AlertMemorySec;
    public float InvestigateHoldSec;
    public float SquadBroadcastRadius;
    public float EyeHeightOffsetY;
    public float HeadIconOffsetY;
    public bool UseLineOfSightRaycast;

    public static AiPerceptionProfile DefaultGuard => new()
    {
        VisionRange = 24.0f,
        PrimaryFovDeg = 76.0f,
        PeripheralFovDeg = 136.0f,
        PrimaryVisionGainRate = 0.92f,
        PeripheralVisionGainRate = 0.42f,
        HearingRange = 28.0f,
        ProximityRange = 3.2f,
        ProximityGainRate = 0.85f,
        SuspicionDecayRate = 0.18f,
        AlertMemorySec = 7.5f,
        InvestigateHoldSec = 5.0f,
        SquadBroadcastRadius = 22.0f,
        EyeHeightOffsetY = 0.65f,
        HeadIconOffsetY = 1.25f,
        UseLineOfSightRaycast = true,
    };

    public static AiPerceptionProfile TacticalScout => new()
    {
        VisionRange = 29.0f,
        PrimaryFovDeg = 86.0f,
        PeripheralFovDeg = 152.0f,
        PrimaryVisionGainRate = 1.10f,
        PeripheralVisionGainRate = 0.52f,
        HearingRange = 32.0f,
        ProximityRange = 3.8f,
        ProximityGainRate = 0.95f,
        SuspicionDecayRate = 0.15f,
        AlertMemorySec = 8.5f,
        InvestigateHoldSec = 5.5f,
        SquadBroadcastRadius = 26.0f,
        EyeHeightOffsetY = 0.65f,
        HeadIconOffsetY = 1.25f,
        UseLineOfSightRaycast = true,
    };
}

public struct AiSoundStimulus
{
    public Vec3d Origin;
    public float Radius;
    public float Loudness; // 0.15 = footstep, 0.45 = sprint, 0.95 = gunshot, 1.35 = explosion
    public AiSoundKind Kind;
    public ulong SourceEntityId;
    public float AgeSec;
    public float LifetimeSec;
}

public sealed class AiAgentState
{
    public ulong EntityId { get; init; }
    public ulong VisualEntityId { get; set; }
    public ulong IndicatorEntityId { get; set; }
    public string DisplayName { get; set; } = "NPC";
    public string ArchetypeTag { get; set; } = "guard";
    public int FactionId { get; set; } = 1;
    public AiPerceptionProfile Profile { get; set; } = AiPerceptionProfile.DefaultGuard;

    public Vec3d Position { get; set; }
    public Vec3 Forward { get; set; } = new(0.0f, 0.0f, 1.0f);
    public Vec3d HomePosition { get; set; }

    public AiAlertState State { get; internal set; } = AiAlertState.Unaware;
    public AiAlertState PreviousState { get; internal set; } = AiAlertState.Unaware;
    public AiSenseKind PrimarySense { get; internal set; } = AiSenseKind.None;

    /// <summary>Normalized awareness level [0..1] for Curious/Investigating, 1.0 when Alerted.</summary>
    public float Suspicion01 { get; internal set; }
    public float AlertMemoryTimer { get; internal set; }
    public float InvestigateTimer { get; internal set; }
    public float TimeSinceStimulus { get; internal set; }
    public float IconPulsePhase { get; internal set; }

    public bool HasDirectVisual { get; internal set; }
    public float DistanceToTarget { get; internal set; } = 999.0f;
    public Vec3d LastKnownTargetPos { get; internal set; }
    public ulong LastKnownTargetId { get; internal set; }

    /// <summary>Projected viewport coordinates updated by AiDetectionIconRenderer.</summary>
    public bool IsOnScreen { get; internal set; }
    public float ScreenX { get; internal set; }
    public float ScreenY { get; internal set; }
}

public readonly record struct AiStateTransitionEvent(
    AiAgentState Agent,
    AiAlertState OldState,
    AiAlertState NewState,
    AiSenseKind TriggerSense,
    Vec3d StimulusPosition);
