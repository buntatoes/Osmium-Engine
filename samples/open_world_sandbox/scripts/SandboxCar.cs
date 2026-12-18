using Osmium.Sdk;

namespace Sandbox3D;

public sealed class SandboxCar : OsmiumScript
{
    public override void OnStart()
    {
        Log("SandboxCar initialized (4-wheel suspension + surface tire grip)");
    }

    public override void OnCollisionEnter3D(Collision3D hit)
    {
        if (hit.IsBreak)
        {
            Log($"SportsCar broke constraint on {hit.OtherName}!");
        }
    }
}
