using Osmium.Sdk;

namespace Osmium.Ai;

/// <summary>
/// Dedicated Osmium Engine multi-sensory NPC AI perception, alert state machine,
/// acoustic stimulus propagation, and squad-comms coordinator.
/// </summary>
public static class AiPerceptionWorld
{
    private static readonly Dictionary<ulong, AiAgentState> _agents = new();
    private static readonly List<AiAgentState> _agentList = new();
    private static readonly List<AiSoundStimulus> _activeSounds = new();
    private static readonly List<AiStateTransitionEvent> _pendingEvents = new();
    private static AiTargetSnapshot _primaryTarget;
    private static float _worldTime;

    public static event Action<AiStateTransitionEvent>? OnStateChanged;

    public static IReadOnlyList<AiAgentState> Agents => _agentList;
    public static AiTargetSnapshot PrimaryTarget => _primaryTarget;
    public static float WorldTime => _worldTime;

    public static void Clear()
    {
        _agents.Clear();
        _agentList.Clear();
        _activeSounds.Clear();
        _pendingEvents.Clear();
        _primaryTarget = default;
        _worldTime = 0.0f;
    }

    public static AiAgentState RegisterAgent(
        ulong entityId,
        string displayName,
        string archetypeTag,
        AiPerceptionProfile profile,
        int factionId = 1,
        ulong visualEntityId = 0,
        ulong indicatorEntityId = 0)
    {
        if (_agents.TryGetValue(entityId, out var existing))
        {
            existing.DisplayName = displayName;
            existing.ArchetypeTag = archetypeTag;
            existing.Profile = profile;
            existing.FactionId = factionId;
            if (visualEntityId != 0) existing.VisualEntityId = visualEntityId;
            if (indicatorEntityId != 0) existing.IndicatorEntityId = indicatorEntityId;
            return existing;
        }

        var tx = World.GetTransform3D(entityId, out bool hasTx);
        Vec3d pos = hasTx ? tx.WorldPosition : Vec3d.Zero;
        var agent = new AiAgentState
        {
            EntityId = entityId,
            VisualEntityId = visualEntityId,
            IndicatorEntityId = indicatorEntityId,
            DisplayName = displayName,
            ArchetypeTag = archetypeTag,
            FactionId = factionId,
            Profile = profile,
            Position = pos,
            HomePosition = pos,
            Forward = new Vec3(0.0f, 0.0f, 1.0f),
        };
        _agents[entityId] = agent;
        _agentList.Add(agent);
        return agent;
    }

    public static void UnregisterAgent(ulong entityId)
    {
        if (_agents.Remove(entityId, out var agent))
        {
            _agentList.Remove(agent);
        }
    }

    public static AiAgentState? GetAgent(ulong entityId)
        => _agents.TryGetValue(entityId, out var a) ? a : null;

    public static void UpdateAgentPose(ulong entityId, Vec3d position, Vec3 forward)
    {
        if (!_agents.TryGetValue(entityId, out var a)) return;
        a.Position = position;
        float len = forward.Length;
        if (len > 1e-4f)
        {
            a.Forward = forward * (1.0f / len);
        }
    }

    public static void UpdatePrimaryTarget(in AiTargetSnapshot target)
    {
        _primaryTarget = target;
    }

    /// <summary>
    /// Broadcasts a physical acoustic stimulus into the AI perception world.
    /// Any NPC within radius + hearing range evaluates distance falloff and reacts.
    /// </summary>
    public static void EmitSound(Vec3d origin, float radius, float loudness, AiSoundKind kind, ulong sourceEntityId = 0)
    {
        if (radius <= 0.1f || loudness <= 0.01f) return;
        _activeSounds.Add(new AiSoundStimulus
        {
            Origin = origin,
            Radius = radius,
            Loudness = Math.Clamp(loudness, 0.05f, 2.0f),
            Kind = kind,
            SourceEntityId = sourceEntityId,
            AgeSec = 0.0f,
            LifetimeSec = kind is AiSoundKind.Explosion or AiSoundKind.Gunshot ? 0.55f : 0.35f,
        });

        // Immediate hearing impulse so single-frame transient events (shots, jumps, explosions)
        // never get missed between fixed ticks.
        for (int i = 0; i < _agentList.Count; ++i)
        {
            var agent = _agentList[i];
            if (agent.EntityId == sourceEntityId) continue;
            EvaluateSoundOnAgent(agent, origin, radius, loudness, kind, sourceEntityId);
        }
        FlushPendingEvents();
    }

    /// <summary>
    /// Immediately alerts an NPC who took damage/impact and notifies nearby squadmates.
    /// </summary>
    public static void NotifyDamage(ulong agentEntityId, Vec3d attackerPos, ulong attackerEntityId = 0)
    {
        if (!_agents.TryGetValue(agentEntityId, out var agent)) return;
        agent.Suspicion01 = 1.0f;
        agent.PrimarySense = AiSenseKind.Damage;
        agent.LastKnownTargetPos = attackerPos;
        agent.LastKnownTargetId = attackerEntityId != 0 ? attackerEntityId : _primaryTarget.EntityId;
        agent.AlertMemoryTimer = agent.Profile.AlertMemorySec;
        agent.TimeSinceStimulus = 0.0f;
        TransitionState(agent, AiAlertState.Alerted, AiSenseKind.Damage, attackerPos);
        BroadcastSquadAlert(agent, attackerPos, agent.LastKnownTargetId, escalateToAlerted: true);
        FlushPendingEvents();
    }

    /// <summary>
    /// Advances multi-sensory perception, state transitions, memory decay, and 3D diegetic beacons.
    /// Call once per fixed physics step (e.g., from a game controller or scene host).
    /// </summary>
    public static void Step(float dt)
    {
        if (dt <= 0.0f) return;
        _worldTime += dt;

        // Age out short-lived sound pulses
        for (int i = _activeSounds.Count - 1; i >= 0; --i)
        {
            var s = _activeSounds[i];
            s.AgeSec += dt;
            if (s.AgeSec >= s.LifetimeSec)
            {
                _activeSounds.RemoveAt(i);
            }
            else
            {
                _activeSounds[i] = s;
            }
        }

        for (int i = 0; i < _agentList.Count; ++i)
        {
            StepAgent(_agentList[i], dt);
        }

        FlushPendingEvents();
    }

    public static AiAlertState GetHighestAlertState(out int curiousCount, out int alertedCount)
    {
        curiousCount = 0;
        alertedCount = 0;
        AiAlertState highest = AiAlertState.Unaware;
        for (int i = 0; i < _agentList.Count; ++i)
        {
            var st = _agentList[i].State;
            if (st > highest) highest = st;
            if (st is AiAlertState.Curious or AiAlertState.Investigating) curiousCount++;
            else if (st == AiAlertState.Alerted) alertedCount++;
        }
        return highest;
    }

    private static void StepAgent(AiAgentState agent, float dt)
    {
        agent.IconPulsePhase += dt * (agent.State == AiAlertState.Alerted ? 7.5f : 3.8f);
        agent.TimeSinceStimulus += dt;
        agent.HasDirectVisual = false;

        if (_primaryTarget.IsActive)
        {
            Vec3d toTarget = _primaryTarget.Position - agent.Position;
            double distSq = toTarget.X * toTarget.X + toTarget.Y * toTarget.Y + toTarget.Z * toTarget.Z;
            float dist = (float)Math.Sqrt(Math.Max(0.0001, distSq));
            agent.DistanceToTarget = dist;

            float gain = 0.0f;
            AiSenseKind bestSense = AiSenseKind.None;

            // 1. Vision Cone Check (Primary + Peripheral + Distance Falloff + Jolt 3D LOS Occlusion)
            if (dist <= agent.Profile.VisionRange)
            {
                Vec3 dirFlat = new Vec3((float)toTarget.X, 0.0f, (float)toTarget.Z);
                float flatLen = dirFlat.Length;
                if (flatLen > 1e-4f) dirFlat *= (1.0f / flatLen);

                Vec3 fwdFlat = new Vec3(agent.Forward.X, 0.0f, agent.Forward.Z);
                float fwdLen = fwdFlat.Length;
                if (fwdLen > 1e-4f) fwdFlat *= (1.0f / fwdLen);
                else fwdFlat = new Vec3(0.0f, 0.0f, 1.0f);

                float dot = Math.Clamp(dirFlat.X * fwdFlat.X + dirFlat.Z * fwdFlat.Z, -1.0f, 1.0f);
                float angleDeg = MathF.Acos(dot) * (180.0f / MathF.PI);

                bool inPrimary = angleDeg <= agent.Profile.PrimaryFovDeg * 0.5f;
                bool inPeripheral = angleDeg <= agent.Profile.PeripheralFovDeg * 0.5f;

                if ((inPrimary || inPeripheral) && HasLineOfSight(agent, _primaryTarget))
                {
                    float distFactor = Math.Clamp(1.18f - (dist / MathF.Max(1.0f, agent.Profile.VisionRange)), 0.18f, 1.15f);
                    float baseRate = inPrimary ? agent.Profile.PrimaryVisionGainRate : agent.Profile.PeripheralVisionGainRate;
                    // Close-range direct eye contact escalates much faster
                    if (inPrimary && dist < 8.5f) baseRate *= 1.65f;
                    gain = baseRate * distFactor * _primaryTarget.VisibilityMultiplier;
                    bestSense = AiSenseKind.Vision;
                    agent.HasDirectVisual = true;
                }
            }

            // 2. Proximity / Sixth-Sense Awareness (behind or right next to NPC)
            if (dist <= agent.Profile.ProximityRange)
            {
                float proxFactor = Math.Clamp(1.0f - (dist / MathF.Max(0.5f, agent.Profile.ProximityRange)), 0.25f, 1.0f);
                float proxGain = agent.Profile.ProximityGainRate * proxFactor * MathF.Max(0.8f, _primaryTarget.VisibilityMultiplier);
                if (proxGain > gain)
                {
                    gain = proxGain;
                    bestSense = AiSenseKind.Proximity;
                }
            }

            if (gain > 0.0f)
            {
                agent.Suspicion01 = Math.Clamp(agent.Suspicion01 + gain * dt, 0.0f, 1.0f);
                agent.PrimarySense = bestSense;
                agent.LastKnownTargetPos = _primaryTarget.Position;
                agent.LastKnownTargetId = _primaryTarget.EntityId;
                agent.TimeSinceStimulus = 0.0f;

                if (agent.Suspicion01 >= 1.0f)
                {
                    agent.AlertMemoryTimer = agent.Profile.AlertMemorySec;
                    bool newlyAlerted = agent.State != AiAlertState.Alerted;
                    TransitionState(agent, AiAlertState.Alerted, bestSense, _primaryTarget.Position);
                    if (newlyAlerted)
                    {
                        BroadcastSquadAlert(agent, _primaryTarget.Position, _primaryTarget.EntityId, escalateToAlerted: true);
                    }
                }
                else if (agent.State == AiAlertState.Alerted)
                {
                    agent.AlertMemoryTimer = agent.Profile.AlertMemorySec;
                }
                else if (agent.Suspicion01 >= 0.45f)
                {
                    agent.InvestigateTimer = agent.Profile.InvestigateHoldSec;
                    TransitionState(agent, AiAlertState.Investigating, bestSense, _primaryTarget.Position);
                }
                else if (agent.Suspicion01 >= 0.10f)
                {
                    TransitionState(agent, AiAlertState.Curious, bestSense, _primaryTarget.Position);
                }
            }
            else
            {
                ApplyDecay(agent, dt);
            }
        }
        else
        {
            ApplyDecay(agent, dt);
        }

        SyncDiegeticIndicator(agent);
    }

    private static void ApplyDecay(AiAgentState agent, float dt)
    {
        if (agent.State == AiAlertState.Alerted)
        {
            agent.AlertMemoryTimer -= dt;
            if (agent.AlertMemoryTimer <= 0.0f)
            {
                agent.Suspicion01 = 0.72f;
                agent.InvestigateTimer = agent.Profile.InvestigateHoldSec;
                TransitionState(agent, AiAlertState.Investigating, agent.PrimarySense, agent.LastKnownTargetPos);
            }
        }
        else if (agent.State == AiAlertState.Investigating)
        {
            agent.InvestigateTimer -= dt;
            if (agent.InvestigateTimer <= 0.0f)
            {
                agent.Suspicion01 = MathF.Max(0.0f, agent.Suspicion01 - agent.Profile.SuspicionDecayRate * dt);
                if (agent.Suspicion01 <= 0.02f)
                {
                    agent.Suspicion01 = 0.0f;
                    agent.PrimarySense = AiSenseKind.None;
                    TransitionState(agent, AiAlertState.Unaware, AiSenseKind.None, agent.HomePosition);
                }
                else if (agent.Suspicion01 < 0.38f)
                {
                    TransitionState(agent, AiAlertState.Curious, agent.PrimarySense, agent.LastKnownTargetPos);
                }
            }
        }
        else if (agent.State == AiAlertState.Curious)
        {
            if (agent.TimeSinceStimulus > 0.65f)
            {
                agent.Suspicion01 = MathF.Max(0.0f, agent.Suspicion01 - agent.Profile.SuspicionDecayRate * 1.15f * dt);
                if (agent.Suspicion01 <= 0.02f)
                {
                    agent.Suspicion01 = 0.0f;
                    agent.PrimarySense = AiSenseKind.None;
                    TransitionState(agent, AiAlertState.Unaware, AiSenseKind.None, agent.HomePosition);
                }
            }
        }
    }

    private static void EvaluateSoundOnAgent(
        AiAgentState agent,
        Vec3d origin,
        float soundRadius,
        float loudness,
        AiSoundKind kind,
        ulong sourceEntityId)
    {
        if (kind == AiSoundKind.VoiceCallout && sourceEntityId != 0 &&
            _agents.TryGetValue(sourceEntityId, out var speaker) && speaker.FactionId == agent.FactionId)
        {
            // Handled via structured SquadComms broadcast rather than mistaking ally voice for a player
            return;
        }

        double dist = agent.Position.DistanceTo(origin);
        float effectiveRange = MathF.Min(soundRadius, agent.Profile.HearingRange * (kind is AiSoundKind.Gunshot or AiSoundKind.Explosion ? 1.85f : 1.0f));
        if (dist > effectiveRange) return;

        float atten = Math.Clamp(1.0f - (float)(dist / MathF.Max(0.5f, effectiveRange)), 0.08f, 1.0f);
        // Acoustic occlusion dampens quiet sounds through solid walls
        if (agent.Profile.UseLineOfSightRaycast && World.IsBound && dist > 2.2)
        {
            Vec3d ear = agent.Position + new Vec3d(0.0, agent.Profile.EyeHeightOffsetY, 0.0);
            Vec3d delta = origin - ear;
            float len = (float)Math.Sqrt(delta.X * delta.X + delta.Y * delta.Y + delta.Z * delta.Z);
            if (len > 0.5f)
            {
                Vec3 dir = new((float)(delta.X / len), (float)(delta.Y / len), (float)(delta.Z / len));
                if (Physics3D.Raycast(ear, dir, len - 0.5f, out RaycastHit3D hit) &&
                    hit.Hit != 0 && hit.Entity != agent.EntityId && hit.Entity != sourceEntityId)
                {
                    atten *= 0.58f;
                }
            }
        }

        float impulse = loudness * atten;
        if (impulse < 0.06f) return;

        agent.Suspicion01 = Math.Clamp(agent.Suspicion01 + impulse, 0.0f, 1.0f);
        agent.PrimarySense = AiSenseKind.Hearing;
        agent.LastKnownTargetPos = origin;
        if (sourceEntityId != 0) agent.LastKnownTargetId = sourceEntityId;
        agent.TimeSinceStimulus = 0.0f;

        if (agent.Suspicion01 >= 0.96f || (kind is AiSoundKind.Explosion or AiSoundKind.Gunshot && dist < 14.0))
        {
            agent.Suspicion01 = 1.0f;
            agent.AlertMemoryTimer = agent.Profile.AlertMemorySec;
            bool newlyAlerted = agent.State != AiAlertState.Alerted;
            TransitionState(agent, AiAlertState.Alerted, AiSenseKind.Hearing, origin);
            if (newlyAlerted)
            {
                BroadcastSquadAlert(agent, origin, agent.LastKnownTargetId, escalateToAlerted: false);
            }
        }
        else if (agent.Suspicion01 >= 0.42f)
        {
            agent.InvestigateTimer = agent.Profile.InvestigateHoldSec;
            TransitionState(agent, AiAlertState.Investigating, AiSenseKind.Hearing, origin);
        }
        else if (agent.State == AiAlertState.Unaware)
        {
            TransitionState(agent, AiAlertState.Curious, AiSenseKind.Hearing, origin);
        }
    }

    private static void BroadcastSquadAlert(AiAgentState sender, Vec3d targetPos, ulong targetId, bool escalateToAlerted)
    {
        float rad = sender.Profile.SquadBroadcastRadius;
        if (rad <= 0.1f) return;

        for (int i = 0; i < _agentList.Count; ++i)
        {
            var ally = _agentList[i];
            if (ally.EntityId == sender.EntityId || ally.FactionId != sender.FactionId) continue;
            double dist = ally.Position.DistanceTo(sender.Position);
            if (dist > rad) continue;

            ally.LastKnownTargetPos = targetPos;
            if (targetId != 0) ally.LastKnownTargetId = targetId;
            ally.TimeSinceStimulus = 0.0f;

            if (escalateToAlerted && dist <= rad * 0.75)
            {
                ally.Suspicion01 = 1.0f;
                ally.PrimarySense = AiSenseKind.SquadComms;
                ally.AlertMemoryTimer = ally.Profile.AlertMemorySec;
                TransitionState(ally, AiAlertState.Alerted, AiSenseKind.SquadComms, targetPos);
            }
            else if (ally.State < AiAlertState.Investigating)
            {
                ally.Suspicion01 = MathF.Max(ally.Suspicion01, 0.65f);
                ally.PrimarySense = AiSenseKind.SquadComms;
                ally.InvestigateTimer = ally.Profile.InvestigateHoldSec;
                TransitionState(ally, AiAlertState.Investigating, AiSenseKind.SquadComms, targetPos);
            }
        }
    }

    private static bool HasLineOfSight(AiAgentState agent, in AiTargetSnapshot target)
    {
        if (!agent.Profile.UseLineOfSightRaycast || !World.IsBound) return true;
        Vec3d eye = agent.Position + new Vec3d(0.0, agent.Profile.EyeHeightOffsetY, 0.0);
        Vec3d targetChest = target.Position + new Vec3d(0.0, 0.45, 0.0);
        Vec3d delta = targetChest - eye;
        float dist = (float)Math.Sqrt(delta.X * delta.X + delta.Y * delta.Y + delta.Z * delta.Z);
        if (dist <= 0.6f) return true;

        Vec3 dir = new((float)(delta.X / dist), (float)(delta.Y / dist), (float)(delta.Z / dist));
        if (!Physics3D.Raycast(eye + dir * 0.55f, dir, dist - 0.65f, out RaycastHit3D hit) || hit.Hit == 0)
        {
            return true;
        }
        return hit.Entity == target.EntityId || hit.Entity == agent.EntityId || hit.Entity == agent.VisualEntityId;
    }

    private static void TransitionState(AiAgentState agent, AiAlertState newState, AiSenseKind sense, Vec3d stimulusPos)
    {
        if (agent.State == newState) return;
        AiAlertState old = agent.State;
        agent.PreviousState = old;
        agent.State = newState;
        _pendingEvents.Add(new AiStateTransitionEvent(agent, old, newState, sense, stimulusPos));
    }

    private static void FlushPendingEvents()
    {
        if (_pendingEvents.Count == 0) return;
        var handler = OnStateChanged;
        if (handler == null)
        {
            _pendingEvents.Clear();
            return;
        }
        // Snapshot so re-entrant listeners can safely emit sounds
        var batch = _pendingEvents.ToArray();
        _pendingEvents.Clear();
        foreach (var evt in batch)
        {
            handler(evt);
        }
    }

    /// <summary>
    /// Synchronizes an optional 3D overhead indicator entity (e.g., octahedron/beacon above an NPC's head)
    /// so detection status is visible even in pure 3D captures.
    /// </summary>
    private static void SyncDiegeticIndicator(AiAgentState agent)
    {
        if (agent.IndicatorEntityId == 0 || !World.IsBound) return;
        var mesh = World.GetMesh3D(agent.IndicatorEntityId, out bool hasMesh);
        var tx = World.GetTransform3D(agent.IndicatorEntityId, out bool hasTx);
        if (!hasMesh || !hasTx) return;

        float bob = MathF.Sin(agent.IconPulsePhase) * 0.055f;
        float scale = agent.State switch
        {
            AiAlertState.Unaware => 0.08f,
            AiAlertState.Curious => 0.16f + agent.Suspicion01 * 0.08f,
            AiAlertState.Investigating => 0.22f + MathF.Abs(MathF.Sin(agent.IconPulsePhase)) * 0.05f,
            AiAlertState.Alerted => 0.28f + MathF.Abs(MathF.Sin(agent.IconPulsePhase)) * 0.08f,
            _ => 0.08f,
        };

        tx.WorldPosition = new Vec3d(0.0, agent.Profile.HeadIconOffsetY + bob, 0.0);
        tx.Scale = new Vec3(scale, scale * (agent.State == AiAlertState.Alerted ? 1.55f : 1.15f), scale);
        tx.Rotation = Quat.FromEulerDeg(0.0f, _worldTime * (agent.State == AiAlertState.Alerted ? 220.0f : 75.0f), 0.0f);
        World.SetTransform3D(agent.IndicatorEntityId, in tx);

        switch (agent.State)
        {
            case AiAlertState.Unaware:
                mesh.Material.BaseColor = new ColorRgba8(72, 210, 238, 255);
                mesh.Material.EmissiveColor = new ColorRgba8(38, 175, 220, 255);
                mesh.Material.EmissiveIntensity = 0.85f;
                break;
            case AiAlertState.Curious:
                mesh.Material.BaseColor = new ColorRgba8(255, 214, 62, 255);
                mesh.Material.EmissiveColor = new ColorRgba8(255, 198, 42, 255);
                mesh.Material.EmissiveIntensity = 2.6f;
                break;
            case AiAlertState.Investigating:
                mesh.Material.BaseColor = new ColorRgba8(255, 146, 36, 255);
                mesh.Material.EmissiveColor = new ColorRgba8(255, 128, 28, 255);
                mesh.Material.EmissiveIntensity = 3.2f;
                break;
            case AiAlertState.Alerted:
                mesh.Material.BaseColor = new ColorRgba8(255, 48, 42, 255);
                mesh.Material.EmissiveColor = new ColorRgba8(255, 34, 34, 255);
                mesh.Material.EmissiveIntensity = 4.4f;
                break;
        }
        World.AttachMesh3D(agent.IndicatorEntityId, in mesh);
    }
}
