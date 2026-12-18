using Osmium.Sdk;

namespace Osmium.Ai;

/// <summary>
/// Directed road lane composed of world waypoints for autonomous city/highway traffic.
/// </summary>
public sealed class TrafficLane
{
    public string Name { get; }
    public Vec3d[] Waypoints { get; }
    public float SpeedLimitMps { get; }
    public bool Loop { get; }
    public int SignalGroup { get; }
    public Vec3d? StopLineCenter { get; }
    public float StopLineRadius { get; }

    public TrafficLane(
        string name,
        Vec3d[] waypoints,
        float speedLimitMps = 11.0f,
        bool loop = true,
        int signalGroup = 0,
        Vec3d? stopLineCenter = null,
        float stopLineRadius = 4.2f)
    {
        Name = name;
        Waypoints = waypoints;
        SpeedLimitMps = MathF.Max(1.0f, speedLimitMps);
        Loop = loop;
        SignalGroup = signalGroup;
        StopLineCenter = stopLineCenter;
        StopLineRadius = stopLineRadius;
    }
}

public sealed class TrafficVehicleAgent
{
    public ulong EntityId { get; }
    public TrafficLane Lane { get; set; }
    public int WaypointIndex { get; set; }
    public Vec3d Position { get; set; }
    public float YawRad { get; set; }
    public float SpeedMps { get; set; }
    public float MaxSpeedMps { get; set; }
    public float VehicleLength { get; set; }
    public float WheelSpinRad { get; set; }
    public bool IsBraking { get; set; }
    public bool StoppedAtSignal { get; set; }

    public TrafficVehicleAgent(ulong entityId, TrafficLane lane, int startWaypoint, float maxSpeedMps = 12.0f, float vehicleLength = 4.6f)
    {
        EntityId = entityId;
        Lane = lane;
        WaypointIndex = Math.Clamp(startWaypoint, 0, Math.Max(0, lane.Waypoints.Length - 1));
        Position = lane.Waypoints.Length > 0 ? lane.Waypoints[WaypointIndex] : default;
        MaxSpeedMps = maxSpeedMps;
        VehicleLength = vehicleLength;
    }
}

public enum PedestrianBehaviorState
{
    Walking = 0,
    IdlePause = 1,
    Fleeing = 2,
    CrouchingCover = 3,
}

public sealed class CrowdPedestrianAgent
{
    public ulong EntityId { get; }
    public Vec3d[] SidewalkLoop { get; }
    public int WaypointIndex { get; set; }
    public Vec3d Position { get; set; }
    public float YawRad { get; set; }
    public float WalkSpeedMps { get; set; }
    public float SprintSpeedMps { get; set; }
    public PedestrianBehaviorState State { get; set; } = PedestrianBehaviorState.Walking;
    public float StateTimerSec { get; set; }
    public float PanicTimerSec { get; set; }
    public Vec3d PanicOrigin { get; set; }
    public float StridePhase { get; set; }

    public CrowdPedestrianAgent(ulong entityId, Vec3d[] sidewalkLoop, int startWaypoint, float walkSpeed = 1.45f, float sprintSpeed = 4.8f)
    {
        EntityId = entityId;
        SidewalkLoop = sidewalkLoop;
        WaypointIndex = Math.Clamp(startWaypoint, 0, Math.Max(0, sidewalkLoop.Length - 1));
        Position = sidewalkLoop.Length > 0 ? sidewalkLoop[WaypointIndex] : default;
        WalkSpeedMps = walkSpeed;
        SprintSpeedMps = sprintSpeed;
    }
}

/// <summary>
/// General-purpose Osmium.Ai Autonomous Vehicle Traffic & Reactive Sidewalk Crowd Simulation Engine.
/// Drives lane-following cars with signal phases + obstacle/headway braking and sidewalk pedestrians
/// that walk, pause, and sprint/flee dynamically when gunshots or explosions occur nearby.
/// </summary>
public sealed class CrowdTrafficWorld
{
    private readonly List<TrafficLane> _lanes = new();
    private readonly List<TrafficVehicleAgent> _vehicles = new();
    private readonly List<CrowdPedestrianAgent> _pedestrians = new();

    private float _signalClockSec;
    private float _signalCycleSec = 14.0f;

    public IReadOnlyList<TrafficLane> Lanes => _lanes;
    public IReadOnlyList<TrafficVehicleAgent> Vehicles => _vehicles;
    public IReadOnlyList<CrowdPedestrianAgent> Pedestrians => _pedestrians;
    public int ActiveGreenSignalGroup => ((int)(_signalClockSec / MathF.Max(2.0f, _signalCycleSec * 0.5f))) & 1;

    public void Clear()
    {
        _lanes.Clear();
        _vehicles.Clear();
        _pedestrians.Clear();
        _signalClockSec = 0.0f;
    }

    public void SetSignalCycleSeconds(float cycleSec) => _signalCycleSec = MathF.Max(4.0f, cycleSec);

    public TrafficLane AddLane(TrafficLane lane)
    {
        _lanes.Add(lane);
        return lane;
    }

    public TrafficVehicleAgent RegisterVehicle(ulong entityId, TrafficLane lane, int startWaypoint = 0, float maxSpeedMps = 11.5f, float vehicleLength = 4.6f)
    {
        var v = new TrafficVehicleAgent(entityId, lane, startWaypoint, maxSpeedMps, vehicleLength);
        if (lane.Waypoints.Length >= 2)
        {
            int nextIdx = (v.WaypointIndex + 1) % lane.Waypoints.Length;
            Vec3d d = lane.Waypoints[nextIdx] - v.Position;
            v.YawRad = MathF.Atan2((float)d.X, (float)d.Z);
        }
        _vehicles.Add(v);
        return v;
    }

    public CrowdPedestrianAgent RegisterPedestrian(ulong entityId, Vec3d[] sidewalkLoop, int startWaypoint = 0, float walkSpeed = 1.42f, float sprintSpeed = 4.75f)
    {
        var p = new CrowdPedestrianAgent(entityId, sidewalkLoop, startWaypoint, walkSpeed, sprintSpeed);
        if (sidewalkLoop.Length >= 2)
        {
            int nextIdx = (p.WaypointIndex + 1) % sidewalkLoop.Length;
            Vec3d d = sidewalkLoop[nextIdx] - p.Position;
            p.YawRad = MathF.Atan2((float)d.X, (float)d.Z);
        }
        _pedestrians.Add(p);
        return p;
    }

    /// <summary>
    /// Broadcasts a gunshot, explosion, or loud impact so nearby pedestrians enter panic/flee state.
    /// </summary>
    public int NotifyDangerEvent(Vec3d origin, float panicRadius = 32.0f, float panicDurationSec = 9.0f)
    {
        int alerted = 0;
        double r2 = (double)panicRadius * panicRadius;
        for (int i = 0; i < _pedestrians.Count; ++i)
        {
            var ped = _pedestrians[i];
            double dx = ped.Position.X - origin.X;
            double dz = ped.Position.Z - origin.Z;
            if (dx * dx + dz * dz <= r2)
            {
                ped.State = PedestrianBehaviorState.Fleeing;
                ped.PanicOrigin = origin;
                ped.PanicTimerSec = MathF.Max(ped.PanicTimerSec, panicDurationSec);
                alerted++;
            }
        }
        return alerted;
    }

    /// <summary>
    /// Steps all autonomous vehicles and pedestrians and optionally pushes updated transforms to World.
    /// </summary>
    public void Tick(float dt, Vec3d? playerPosition = null, bool syncTransformsToWorld = true)
    {
        if (dt <= 0.0f) return;
        _signalClockSec += dt;
        int greenGroup = ActiveGreenSignalGroup;

        TickVehicles(dt, greenGroup, playerPosition, syncTransformsToWorld);
        TickPedestrians(dt, syncTransformsToWorld);
    }

    private void TickVehicles(float dt, int greenGroup, Vec3d? playerPosition, bool syncWorld)
    {
        for (int i = 0; i < _vehicles.Count; ++i)
        {
            var v = _vehicles[i];
            var wps = v.Lane.Waypoints;
            if (wps.Length < 2) continue;

            int nextIdx = (v.WaypointIndex + 1) % wps.Length;
            Vec3d target = wps[nextIdx];
            double dx = target.X - v.Position.X;
            double dz = target.Z - v.Position.Z;
            double dist = Math.Sqrt(dx * dx + dz * dz);
            if (dist < 1.6)
            {
                if (v.Lane.Loop)
                {
                    v.WaypointIndex = nextIdx;
                    nextIdx = (v.WaypointIndex + 1) % wps.Length;
                    target = wps[nextIdx];
                    dx = target.X - v.Position.X;
                    dz = target.Z - v.Position.Z;
                    dist = Math.Sqrt(dx * dx + dz * dz);
                }
            }

            float targetYaw = dist > 1e-3 ? MathF.Atan2((float)dx, (float)dz) : v.YawRad;
            v.YawRad = MoveAngleTowards(v.YawRad, targetYaw, dt * 3.8f);
            float fwdX = MathF.Sin(v.YawRad);
            float fwdZ = MathF.Cos(v.YawRad);

            float desiredSpeed = MathF.Min(v.MaxSpeedMps, v.Lane.SpeedLimitMps);
            v.StoppedAtSignal = false;

            // 1. Traffic signal stop-line check
            if (v.Lane.StopLineCenter.HasValue && v.Lane.SignalGroup != greenGroup)
            {
                Vec3d sl = v.Lane.StopLineCenter.Value;
                double sdx = sl.X - v.Position.X;
                double sdz = sl.Z - v.Position.Z;
                double ahead = sdx * fwdX + sdz * fwdZ;
                double lat = Math.Abs(sdx * fwdZ - sdz * fwdX);
                if (ahead > 0.2 && ahead < v.Lane.StopLineRadius + 5.0f && lat < 3.5)
                {
                    desiredSpeed = 0.0f;
                    v.StoppedAtSignal = true;
                }
            }

            // 2. Forward headway check against other traffic vehicles
            for (int j = 0; j < _vehicles.Count; ++j)
            {
                if (i == j) continue;
                var other = _vehicles[j];
                double odx = other.Position.X - v.Position.X;
                double odz = other.Position.Z - v.Position.Z;
                double ahead = odx * fwdX + odz * fwdZ;
                double lat = Math.Abs(odx * fwdZ - odz * fwdX);
                double safeDist = (v.VehicleLength + other.VehicleLength) * 0.5 + 3.2;
                if (ahead > 0.0 && ahead < safeDist + 5.5 && lat < 2.2)
                {
                    float t = (float)Math.Clamp((ahead - safeDist) / 5.5, 0.0, 1.0);
                    desiredSpeed = MathF.Min(desiredSpeed, other.SpeedMps * t);
                }
            }

            // 3. Yield for player or crossing pedestrians directly ahead
            if (playerPosition.HasValue)
            {
                double pdx = playerPosition.Value.X - v.Position.X;
                double pdz = playerPosition.Value.Z - v.Position.Z;
                double ahead = pdx * fwdX + pdz * fwdZ;
                double lat = Math.Abs(pdx * fwdZ - pdz * fwdX);
                if (ahead > 0.5 && ahead < v.VehicleLength * 0.5 + 6.5 && lat < 2.1)
                {
                    desiredSpeed = 0.0f;
                }
            }
            for (int p = 0; p < _pedestrians.Count; ++p)
            {
                var ped = _pedestrians[p];
                double pdx = ped.Position.X - v.Position.X;
                double pdz = ped.Position.Z - v.Position.Z;
                double ahead = pdx * fwdX + pdz * fwdZ;
                double lat = Math.Abs(pdx * fwdZ - pdz * fwdX);
                if (ahead > 0.5 && ahead < v.VehicleLength * 0.5 + 5.5 && lat < 1.9)
                {
                    desiredSpeed = 0.0f;
                    break;
                }
            }

            // 4. Smooth acceleration & braking
            if (desiredSpeed < v.SpeedMps)
            {
                v.SpeedMps = MathF.Max(desiredSpeed, v.SpeedMps - 14.0f * dt);
                v.IsBraking = true;
            }
            else
            {
                v.SpeedMps = MathF.Min(desiredSpeed, v.SpeedMps + 5.2f * dt);
                v.IsBraking = v.SpeedMps < 0.25f;
            }

            v.Position = new Vec3d(
                v.Position.X + fwdX * v.SpeedMps * dt,
                v.Position.Y,
                v.Position.Z + fwdZ * v.SpeedMps * dt);
            v.WheelSpinRad += (v.SpeedMps * dt) / 0.36f;

            if (syncWorld && World.IsBound && v.EntityId != 0)
            {
                var tx = World.GetTransform3D(v.EntityId, out bool exists);
                if (exists)
                {
                    tx.WorldPosition = v.Position;
                    tx.Rotation = new Quat(0.0f, MathF.Sin(v.YawRad * 0.5f), 0.0f, MathF.Cos(v.YawRad * 0.5f));
                    World.SetTransform3D(v.EntityId, in tx);
                }
            }
        }
    }

    private void TickPedestrians(float dt, bool syncWorld)
    {
        for (int i = 0; i < _pedestrians.Count; ++i)
        {
            var ped = _pedestrians[i];
            if (ped.PanicTimerSec > 0.0f)
            {
                ped.PanicTimerSec = MathF.Max(0.0f, ped.PanicTimerSec - dt);
                if (ped.PanicTimerSec <= 0.0f)
                {
                    ped.State = PedestrianBehaviorState.Walking;
                }
            }

            float moveSpeed = 0.0f;
            if (ped.State == PedestrianBehaviorState.Fleeing)
            {
                double fx = ped.Position.X - ped.PanicOrigin.X;
                double fz = ped.Position.Z - ped.PanicOrigin.Z;
                double flen = Math.Sqrt(fx * fx + fz * fz);
                if (flen < 0.05) { fx = 1.0; fz = 0.0; flen = 1.0; }
                if (flen > 36.0)
                {
                    ped.State = PedestrianBehaviorState.CrouchingCover;
                    moveSpeed = 0.0f;
                }
                else
                {
                    float fleeYaw = MathF.Atan2((float)fx, (float)fz);
                    ped.YawRad = MoveAngleTowards(ped.YawRad, fleeYaw, dt * 8.0f);
                    moveSpeed = ped.SprintSpeedMps;
                }
            }
            else if (ped.State == PedestrianBehaviorState.IdlePause)
            {
                ped.StateTimerSec -= dt;
                if (ped.StateTimerSec <= 0.0f) ped.State = PedestrianBehaviorState.Walking;
            }
            else if (ped.State == PedestrianBehaviorState.Walking && ped.SidewalkLoop.Length >= 2)
            {
                int nextIdx = (ped.WaypointIndex + 1) % ped.SidewalkLoop.Length;
                Vec3d target = ped.SidewalkLoop[nextIdx];
                double dx = target.X - ped.Position.X;
                double dz = target.Z - ped.Position.Z;
                double dist = Math.Sqrt(dx * dx + dz * dz);
                if (dist < 0.65)
                {
                    ped.WaypointIndex = nextIdx;
                    if ((ped.WaypointIndex & 3) == 2)
                    {
                        ped.State = PedestrianBehaviorState.IdlePause;
                        ped.StateTimerSec = 1.6f;
                    }
                }
                else
                {
                    float desiredYaw = MathF.Atan2((float)dx, (float)dz);
                    ped.YawRad = MoveAngleTowards(ped.YawRad, desiredYaw, dt * 5.2f);
                    moveSpeed = ped.WalkSpeedMps;
                }
            }

            if (moveSpeed > 0.01f)
            {
                float dirX = MathF.Sin(ped.YawRad);
                float dirZ = MathF.Cos(ped.YawRad);
                ped.Position = new Vec3d(
                    ped.Position.X + dirX * moveSpeed * dt,
                    ped.Position.Y,
                    ped.Position.Z + dirZ * moveSpeed * dt);
                ped.StridePhase += moveSpeed * dt * 2.4f;
            }

            if (syncWorld && World.IsBound && ped.EntityId != 0)
            {
                var tx = World.GetTransform3D(ped.EntityId, out bool exists);
                if (exists)
                {
                    tx.WorldPosition = ped.Position;
                    tx.Rotation = new Quat(0.0f, MathF.Sin(ped.YawRad * 0.5f), 0.0f, MathF.Cos(ped.YawRad * 0.5f));
                    World.SetTransform3D(ped.EntityId, in tx);
                }
            }
        }
    }

    private static float MoveAngleTowards(float current, float target, float maxDelta)
    {
        float diff = target - current;
        while (diff > MathF.PI) diff -= MathF.PI * 2.0f;
        while (diff < -MathF.PI) diff += MathF.PI * 2.0f;
        return current + Math.Clamp(diff, -maxDelta, maxDelta);
    }
}
