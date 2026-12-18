using Osmium.Sdk;

namespace Osmium.Ai;

/// <summary>
/// Real-time procedural Head/Neck Look-At IK and Audio-Driven Jaw Lip-Sync controller
/// for skinned Osmium characters. Drives additive skeletal bone overrides directly on the GPU rig.
/// </summary>
public sealed class AiLookAtAndLipSync
{
    public uint NeckBoneIndex { get; set; } = 3u;
    public uint HeadBoneIndex { get; set; } = 4u;
    public uint JawBoneIndex { get; set; } = 19u;

    public float MaxYawDeg { get; set; } = 62.0f;
    public float MaxPitchDeg { get; set; } = 28.0f;
    public float MaxJawOpenDeg { get; set; } = 24.0f;
    public float LookSmoothSpeed { get; set; } = 8.5f;

    private float _currentYawRad;
    private float _currentPitchRad;
    private float _currentJawRad;
    private float _ambientScanPhase;

    public float CurrentYawDeg => _currentYawRad * (180.0f / MathF.PI);
    public float CurrentPitchDeg => _currentPitchRad * (180.0f / MathF.PI);
    public float CurrentJawDeg => _currentJawRad * (180.0f / MathF.PI);

    /// <summary>
    /// Updates smooth Head/Neck Look-At IK toward the AI agent's focus point and real-time Jaw Lip-Sync
    /// from the active speech amplitude envelope [0..1].
    /// </summary>
    public void Update(
        ulong visualEntityId,
        AiAgentState agent,
        float bodyYawDeg,
        float speechAmplitude01,
        float dt)
    {
        if (dt <= 0.0f) return;
        _ambientScanPhase += dt;

        float targetYawRad = 0.0f;
        float targetPitchRad = 0.0f;

        if (agent.State != AiAlertState.Unaware)
        {
            Vec3d eyePos = agent.Position + new Vec3d(0.0, agent.Profile.EyeHeightOffsetY, 0.0);
            Vec3d focusPos = agent.LastKnownTargetPos + new Vec3d(0.0, 0.55, 0.0);
            Vec3d delta = focusPos - eyePos;
            double horizDist = Math.Sqrt(delta.X * delta.X + delta.Z * delta.Z);

            if (horizDist > 0.25)
            {
                float worldYawDeg = (float)(Math.Atan2(delta.X, delta.Z) * (180.0 / Math.PI));
                float relYawDeg = ((worldYawDeg - bodyYawDeg + 540.0f) % 360.0f) - 180.0f;
                float clampedYaw = Math.Clamp(relYawDeg, -MaxYawDeg, MaxYawDeg);

                float worldPitchDeg = (float)(Math.Atan2(-delta.Y, horizDist) * (180.0 / Math.PI));
                float clampedPitch = Math.Clamp(worldPitchDeg, -MaxPitchDeg, MaxPitchDeg);

                targetYawRad = clampedYaw * (MathF.PI / 180.0f);
                targetPitchRad = clampedPitch * (MathF.PI / 180.0f);
            }
        }
        else
        {
            // Subtle lifelike ambient glance left/right while patrolling
            targetYawRad = MathF.Sin(_ambientScanPhase * 0.75f + (float)(agent.EntityId % 7)) * (16.0f * MathF.PI / 180.0f);
            targetPitchRad = MathF.Sin(_ambientScanPhase * 0.42f) * (4.0f * MathF.PI / 180.0f);
        }

        // Subtle expressive head emphasis nod while speaking
        float amp = Math.Clamp(speechAmplitude01, 0.0f, 1.0f);
        if (amp > 0.05f)
        {
            targetPitchRad += MathF.Sin(_ambientScanPhase * 11.0f) * amp * 0.065f;
        }

        float alpha = Math.Clamp(1.0f - MathF.Exp(-LookSmoothSpeed * dt), 0.05f, 1.0f);
        _currentYawRad += (targetYawRad - _currentYawRad) * alpha;
        _currentPitchRad += (targetPitchRad - _currentPitchRad) * alpha;

        float targetJawRad = amp * (MaxJawOpenDeg * (MathF.PI / 180.0f));
        float jawAlpha = Math.Clamp(1.0f - MathF.Exp(-26.0f * dt), 0.15f, 1.0f);
        _currentJawRad += (targetJawRad - _currentJawRad) * jawAlpha;

        if (!World.IsBound || visualEntityId == 0) return;
        uint boneCount = World.SkeletonGetBoneCount(visualEntityId);
        if (boneCount == 0) return;

        // Split anatomical gaze naturally: 35% Neck + 65% Head
        if (NeckBoneIndex < boneCount)
        {
            World.SkeletonSetBoneOverride(visualEntityId, NeckBoneIndex, Vec3.Zero,
                _currentPitchRad * 0.35f, _currentYawRad * 0.35f, 0.0f);
        }
        if (HeadBoneIndex < boneCount)
        {
            World.SkeletonSetBoneOverride(visualEntityId, HeadBoneIndex, Vec3.Zero,
                _currentPitchRad * 0.65f, _currentYawRad * 0.65f, 0.0f);
        }
        // Real-time jaw rotation + subtle mandible drop for visible lip-sync
        if (JawBoneIndex < boneCount)
        {
            float jawDropY = -amp * 0.012f;
            World.SkeletonSetBoneOverride(visualEntityId, JawBoneIndex, new Vec3(0.0f, jawDropY, 0.0f),
                _currentJawRad, 0.0f, 0.0f);
        }
    }
}
