using Osmium.Sdk;

namespace Sandbox3D;

public sealed class ThirdPersonPlayer : OsmiumScript
{
    private ulong _carId;
    private ulong _npcId;
    private bool _inVehicle;
    private float _toggleCooldown;
    private float _pushCooldown;

    public override void OnStart()
    {
        _carId = World.Find("SportsCar");
        _npcId = World.Find("CrashTestNpc");
        string exeDir = Path.GetDirectoryName(Environment.ProcessPath) ?? Directory.GetCurrentDirectory();
        string[] worldCandidates =
        {
            Path.Combine(exeDir, "scenes", "world.oworld"),
            Path.Combine(Directory.GetCurrentDirectory(), "scenes", "world.oworld"),
            Path.Combine(Directory.GetCurrentDirectory(), "samples", "open_world_sandbox", "scenes", "world.oworld")
        };
        foreach (string worldPath in worldCandidates)
        {
            if (File.Exists(worldPath) && SceneManager.LoadWorld(worldPath))
            {
                break;
            }
        }
        Log("ThirdPersonPlayer (3D Open World) started");
    }

    public override void OnFixedUpdate(float dt)
    {
        if (_toggleCooldown > 0.0f) _toggleCooldown -= dt;
        if (_pushCooldown > 0.0f) _pushCooldown -= dt;

        var cam = World.GetCamera3D();
        bool fDown = Input.IsKeyDown(KeyCode.F);
        if (fDown && _toggleCooldown <= 0.0f && _carId != 0)
        {
            if (_inVehicle)
            {
                _inVehicle = false;
                _toggleCooldown = 0.35f;
                Vehicle3D.SetInput(_carId, 0.0f, 1.0f, 0.0f, 1.0f);
                var carTx = World.GetTransform3D(_carId, out bool hasCar);
                if (hasCar)
                {
                    Position3D = carTx.WorldPosition + new Vec3d(-2.2, 1.2, 0.0);
                }
                cam.Mode = (uint)Camera3DMode.ThirdPersonSpring;
                World.SetCamera3D(in cam);
                Log("Exited SportsCar -> On Foot");
            }
            else
            {
                var carTx = World.GetTransform3D(_carId, out bool hasCar);
                if (hasCar && Position3D.DistanceTo(carTx.WorldPosition) <= 5.5)
                {
                    _inVehicle = true;
                    _toggleCooldown = 0.35f;
                    cam.Mode = (uint)Camera3DMode.VehicleChase;
                    World.SetCamera3D(in cam);
                    Log("Entered SportsCar -> Vehicle Chase");
                }
            }
        }

        if (_inVehicle && _carId != 0)
        {
            float throttle = Input.IsKeyDown(KeyCode.W) ? 1.0f : 0.0f;
            float brake = Input.IsKeyDown(KeyCode.S) ? 1.0f : 0.0f;
            float steer = (Input.IsKeyDown(KeyCode.A) ? 1.0f : 0.0f) - (Input.IsKeyDown(KeyCode.D) ? 1.0f : 0.0f);
            float handbrake = Input.IsKeyDown(KeyCode.Space) ? 1.0f : 0.0f;
            Vehicle3D.SetInput(_carId, throttle, brake, steer, handbrake);

            var carTx = World.GetTransform3D(_carId, out bool hasCar);
            if (hasCar)
            {
                Position3D = carTx.WorldPosition + new Vec3d(0.0, 2.6, 0.0);
                UpdateFollowCamera(ref cam, carTx.WorldPosition, distance: 8.5f, heightOffset: 2.8f, dt);
            }
            return;
        }

        // Third-person character movement relative to camera yaw
        float fwdInput = (Input.IsKeyDown(KeyCode.W) ? 1.0f : 0.0f) - (Input.IsKeyDown(KeyCode.S) ? 1.0f : 0.0f);
        float rightInput = (Input.IsKeyDown(KeyCode.D) ? 1.0f : 0.0f) - (Input.IsKeyDown(KeyCode.A) ? 1.0f : 0.0f);
        float turnInput = (Input.IsKeyDown(KeyCode.Q) ? -1.0f : 0.0f) + (Input.IsKeyDown(KeyCode.E) ? 1.0f : 0.0f);
        cam.YawRad += turnInput * 1.9f * dt;

        float sy = MathF.Sin(cam.YawRad);
        float cy = MathF.Cos(cam.YawRad);
        Vec3 camFwd = new(sy, 0.0f, -cy);
        Vec3 camRight = new(cy, 0.0f, sy);
        Vec3 moveDir = camFwd * fwdInput + camRight * rightInput;
        if (moveDir.LengthSquared > 1e-4f) moveDir = moveDir.Normalized();

        float moveSpeed = Input.IsKeyDown(KeyCode.Shift) ? 12.0f : 6.8f;
        bool jump = Input.IsKeyDown(KeyCode.Space);
        Physics3D.MoveCharacter(EntityId, moveDir * moveSpeed, jump, 7.2f);

        // Physics impulse / Euphoria ragdoll stagger trigger via [R]
        if (Input.IsKeyDown(KeyCode.R) && _pushCooldown <= 0.0f)
        {
            _pushCooldown = 0.45f;
            Vec3d origin = Position3D + new Vec3d(0.0, 1.1, 0.0);
            if (Physics3D.Raycast(origin, camFwd, 18.0f, out RaycastHit3D hit) && hit.Hit != 0)
            {
                if (hit.Entity == _npcId)
                {
                    Ragdoll3D.ApplyImpulse(_npcId, hit.Point, camFwd * 280.0f + new Vec3(0.0f, 70.0f, 0.0f));
                }
                else
                {
                    Physics3D.AddImpulse(hit.Entity, camFwd * 260.0f + new Vec3(0.0f, 55.0f, 0.0f));
                }
            }
            else if (_npcId != 0)
            {
                var npcTx = World.GetTransform3D(_npcId, out bool hasNpc);
                if (hasNpc && Position3D.DistanceTo(npcTx.WorldPosition) <= 10.0)
                {
                    Ragdoll3D.ApplyImpulse(_npcId, npcTx.WorldPosition + new Vec3d(0.0, 1.1, 0.0), camFwd * 260.0f + new Vec3(0.0f, 55.0f, 0.0f));
                }
            }
        }

        UpdateFollowCamera(ref cam, Position3D, distance: 6.2f, heightOffset: 1.9f, dt);
    }

    private static void UpdateFollowCamera(ref Camera3D cam, Vec3d focusPos, float distance, float heightOffset, float dt)
    {
        float pitch = cam.PitchRad;
        float yaw = cam.YawRad;
        float cp = MathF.Cos(pitch);
        Vec3 fwd = new(MathF.Sin(yaw) * cp, MathF.Sin(pitch), -MathF.Cos(yaw) * cp);
        Vec3d target = focusPos + new Vec3d(0.0, heightOffset, 0.0);
        Vec3d desiredPos = target - fwd * distance;
        float alpha = Math.Clamp(1.0f - MathF.Exp(-10.0f * dt), 0.05f, 1.0f);
        cam.Position = new Vec3d(
            cam.Position.X + (desiredPos.X - cam.Position.X) * alpha,
            cam.Position.Y + (desiredPos.Y - cam.Position.Y) * alpha,
            cam.Position.Z + (desiredPos.Z - cam.Position.Z) * alpha);
        cam.OrbitTarget = target;
        cam.OrbitDistance = distance;
        World.SetCamera3D(in cam);
    }

    public override void OnUpdate(float dt)
    {
        var stats = World.GetWorldStats3D();
        UiCanvas.DrawRect(18, 16, 400, 74, new ColorRgba8(12, 16, 24, 185));
        string modeText = _inVehicle ? "DRIVING [F: Exit | WASD/Space]" : "ON FOOT [WASD/Shift/Space | F: Car | R: Push]";
        UiCanvas.DrawText(28, 26, 1.55f, new ColorRgba8(245, 224, 165, 255), modeText);
        UiCanvas.DrawText(28, 48, 1.35f, new ColorRgba8(170, 215, 245, 255),
            $"POS ({Position3D.X:0.0}, {Position3D.Y:0.0}, {Position3D.Z:0.0}) | Cells: {stats.ActiveCells} | Bodies: {stats.PhysicsBodies3D}");

        if (_inVehicle && _carId != 0 && Vehicle3D.GetState(_carId, out var vst))
        {
            float kmh = MathF.Abs(vst.SpeedMps) * 3.6f;
            UiCanvas.DrawRect(18, 98, 240, 44, new ColorRgba8(12, 16, 24, 185));
            UiCanvas.DrawText(28, 108, 1.8f, new ColorRgba8(130, 245, 165, 255),
                $"{kmh:0} KM/H | G{vst.CurrentGear} | {(int)vst.EngineRpm} RPM");
            UiCanvas.DrawBar(28, 130, 216, 6, Math.Clamp(vst.EngineRpm / 6500.0f, 0.0f, 1.0f),
                new ColorRgba8(255, 115, 45, 255), new ColorRgba8(38, 46, 62, 255));
        }
    }
}
