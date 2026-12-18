using Osmium.Sdk;

namespace Sandbox3D;

public sealed class SandboxNpc : OsmiumScript
{
    private RagdollMode3D _lastMode = RagdollMode3D.Kinematic;

    public override void OnStart()
    {
        Log("SandboxNpc active ragdoll initialized");
    }

    public override void OnFixedUpdate(float dt)
    {
        if (Ragdoll3D.GetState(EntityId, out var st))
        {
            var mode = (RagdollMode3D)st.Mode;
            if (mode != _lastMode)
            {
                Log($"CrashTestNpc ragdoll mode: {_lastMode} -> {mode} (balanceErr={st.BalanceError:0.00})");
                _lastMode = mode;
            }
        }
    }
}
