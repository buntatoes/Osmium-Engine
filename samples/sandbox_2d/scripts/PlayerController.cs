using Osmium.Sdk;

namespace Sandbox2D;

public sealed class PlayerController : OsmiumScript
{
    private const float MoveSpeed = 5.5f;
    private const float JumpSpeed = 8.2f;
    private const float StickDeadzone = 0.18f;

    private uint _jumpClipId;
    private uint _landClipId;
    private uint _portalClipId;
    private string _activeAnim = string.Empty;
    private bool _grounded;
    private bool _nearTorch;
    private bool _nearPortal;
    private int _collectibles;

    public override void OnStart()
    {
        Log("Sandbox2D.PlayerController started from C# (.NET 10)");
        Audio.SetBus(AudioBusId.Master, 1.0f, false);
        Audio.SetBus(AudioBusId.Sfx, 0.9f, false);
        Audio.SetBus(AudioBusId.Ui, 0.85f, false);

        string? jumpWav = FindAssetPath("assets/cc0/audio/jump.wav") ?? FindAssetPath("assets/bounce.wav");
        string? landWav = FindAssetPath("assets/cc0/audio/land.wav") ?? jumpWav;
        string? portalWav = FindAssetPath("assets/cc0/audio/portal_open.wav") ?? jumpWav;

        if (jumpWav != null) _jumpClipId = Audio.LoadWav(jumpWav);
        if (landWav != null) _landClipId = Audio.LoadWav(landWav);
        if (portalWav != null) _portalClipId = Audio.LoadWav(portalWav);

        EnsureAnimStates();
        EnsureParticleEmitter();

        Camera2D.GetFollow(out bool hasFollow);
        if (!hasFollow)
        {
            Camera2D.SetFollow(EntityId, 6.0f, new Vec2(0.0f, 0.25f));
        }

        PlayState("idle");
    }

    public override void OnFixedUpdate(float dt)
    {
        var rb = RigidBody;
        float moveAxis = 0.0f;
        if (IsKeyDown(KeyCode.A) || IsKeyDown(KeyCode.Left)) moveAxis -= 1.0f;
        if (IsKeyDown(KeyCode.D) || IsKeyDown(KeyCode.Right)) moveAxis += 1.0f;

        GamepadState pad = Input.GetGamepad(0);
        bool gamepadJump = false;
        if (pad.IsConnected)
        {
            if (MathF.Abs(pad.LeftX) > StickDeadzone)
            {
                moveAxis += pad.LeftX;
            }
            if (pad.IsButtonDown(GamepadButtons.DPadLeft)) moveAxis -= 1.0f;
            if (pad.IsButtonDown(GamepadButtons.DPadRight)) moveAxis += 1.0f;
            gamepadJump = pad.IsButtonDown(GamepadButtons.A);
        }

        moveAxis = Math.Clamp(moveAxis, -1.0f, 1.0f);
        float vx = moveAxis * MoveSpeed;
        rb.Velocity.X = vx;

        bool grounded = false;
        if (rb.Velocity.Y <= 0.25f)
        {
            var tx = Transform;
            float halfH = rb.HalfExtents.Y * MathF.Abs(tx.Scale.Y);
            float halfW = rb.HalfExtents.X * MathF.Abs(tx.Scale.X);
            float feetY = tx.Position.Y - halfH - 0.015f;
            Vec2 down = new(0.0f, -1.0f);
            const float probeDist = 0.16f;
            grounded = Physics2D.Raycast(new Vec2(tx.Position.X, feetY), down, probeDist, out _)
                    || Physics2D.Raycast(new Vec2(tx.Position.X - halfW * 0.7f, feetY), down, probeDist, out _)
                    || Physics2D.Raycast(new Vec2(tx.Position.X + halfW * 0.7f, feetY), down, probeDist, out _);
        }
        _grounded = grounded;
        bool keyboardJump = IsKeyDown(KeyCode.W) || IsKeyDown(KeyCode.Space) || IsKeyDown(KeyCode.Up);
        bool jumped = false;

        if ((keyboardJump || gamepadJump) && grounded)
        {
            rb.Velocity.Y = JumpSpeed;
            jumped = true;
            Entity.BurstParticles(12);
            Camera2D.AddShake(0.08f, 4.5f);
            Entity.TweenScale(1.12f, 0.88f, 0.14f, EaseKind.OutQuad, pingPong: true);
            if (_jumpClipId != 0)
            {
                var p = Transform.Position;
                Audio.PlaySoundAt(_jumpClipId, p.X, p.Y, 0.55f, 16.0f, false, AudioBusId.Sfx);
            }
        }
        RigidBody = rb;

        if (MathF.Abs(vx) > 0.1f)
        {
            Entity.SetSpriteFlip(vx < 0.0f, false);
        }

        if (jumped || !grounded)
        {
            PlayState("jump");
        }
        else if (MathF.Abs(vx) > 0.15f)
        {
            PlayState("run");
        }
        else
        {
            PlayState("idle");
        }
    }

    public override void OnUpdate(float dt)
    {
        var tx = Transform;
        var rb = RigidBody;
        Audio.SetListener(tx.Position.X, tx.Position.Y, useCamera: false);

        string curScene = SceneManager.CurrentScene;
        string sceneTag = string.IsNullOrEmpty(curScene)
            ? "SANDBOX"
            : Path.GetFileNameWithoutExtension(curScene).ToUpperInvariant();

        UiCanvas.DrawRect(14.0f, 14.0f, 305.0f, 84.0f, new ColorRgba8(16, 20, 30, 210));
        UiCanvas.DrawRect(14.0f, 14.0f, 305.0f, 3.0f, new ColorRgba8(255, 130, 60, 240));
        UiCanvas.DrawText(24.0f, 24.0f, 2.0f, new ColorRgba8(255, 220, 150, 255), $"OSMIUM {sceneTag}");
        string stateTag = _grounded ? "GROUND" : "AIR";
        string zoneTag = _nearPortal ? "PORTAL [E]" : (_nearTorch ? "TORCH" : stateTag);
        UiCanvas.DrawText(24.0f, 44.0f, 1.4f, new ColorRgba8(210, 225, 245, 255),
            $"POS {tx.Position.X:0.0},{tx.Position.Y:0.0} {zoneTag} LOOT:{_collectibles}");
        float boost01 = _grounded ? 1.0f : Math.Clamp(1.0f - MathF.Abs(rb.Velocity.Y) / 10.0f, 0.1f, 0.85f);
        UiCanvas.DrawBar(24.0f, 66.0f, 280.0f, 14.0f, boost01,
            _grounded ? new ColorRgba8(90, 220, 140, 255) : new ColorRgba8(255, 180, 75, 255),
            new ColorRgba8(36, 44, 62, 230));
    }

    public override void OnCollisionEnter2D(Collision2D hit)
    {
        string other = string.IsNullOrEmpty(hit.OtherName) ? $"#{hit.OtherEntityId}" : hit.OtherName;
        Log($"PlayerController OnCollisionEnter2D with {other} (n=({hit.Normal.X:0.##},{hit.Normal.Y:0.##}), depth={hit.Penetration:0.###})");

        Entity.BurstParticles(18);
        Camera2D.AddShake(0.12f, 5.0f);
        if (_landClipId != 0)
        {
            var p = Transform.Position;
            Audio.PlaySoundAt(_landClipId, p.X, p.Y, 0.65f, 18.0f, false, AudioBusId.Sfx);
        }
    }

    public override void OnTriggerEnter2D(Collision2D hit)
    {
        string other = hit.OtherName;
        if (other.Contains("Coin", StringComparison.OrdinalIgnoreCase) ||
            other.Contains("Gem", StringComparison.OrdinalIgnoreCase))
        {
            _collectibles += 1;
        }
        else if (other.Contains("Torch", StringComparison.OrdinalIgnoreCase))
        {
            _nearTorch = true;
        }
        else if (other.Contains("Portal", StringComparison.OrdinalIgnoreCase))
        {
            _nearPortal = true;
            if (_portalClipId != 0)
            {
                var p = Transform.Position;
                Audio.PlaySoundAt(_portalClipId, p.X, p.Y, 0.75f, 18.0f, false, AudioBusId.Ui);
            }
        }
    }

    public override void OnTriggerExit2D(Collision2D hit)
    {
        string other = hit.OtherName;
        if (other.Contains("Torch", StringComparison.OrdinalIgnoreCase))
        {
            _nearTorch = false;
        }
        else if (other.Contains("Portal", StringComparison.OrdinalIgnoreCase))
        {
            _nearPortal = false;
        }
    }

    private void EnsureAnimStates()
    {
        string existing = Entity.GetAnimState();
        if (!string.IsNullOrEmpty(existing))
        {
            _activeAnim = existing;
            return;
        }

        if (!Entity.PlayAnim("idle"))
        {
            Entity.AddAnimState("idle", new AnimState2D { StartFrame = 0, FrameCount = 1, Cols = 1, Rows = 1, Fps = 4.0f, Loop = 1 });
            Entity.AddAnimState("run", new AnimState2D { StartFrame = 0, FrameCount = 1, Cols = 1, Rows = 1, Fps = 10.0f, Loop = 1 });
            Entity.AddAnimState("jump", new AnimState2D { StartFrame = 0, FrameCount = 1, Cols = 1, Rows = 1, Fps = 6.0f, Loop = 0 });
        }
    }

    private void EnsureParticleEmitter()
    {
        Entity.GetParticleEmitter(out bool hasEmitter);
        if (hasEmitter) return;

        Entity.AttachParticleEmitter(new ParticleEmitter2D
        {
            Rate = 0.0f,
            Lifetime = 0.45f,
            SpeedMin = 1.5f,
            SpeedMax = 4.2f,
            AngleRad = MathF.PI * 0.5f,
            SpreadRad = MathF.PI * 0.85f,
            SizeStart = 0.16f,
            SizeEnd = 0.03f,
            GravityY = -9.5f,
            ColorStart = new ColorRgba8(255, 220, 120, 255),
            ColorEnd = new ColorRgba8(255, 110, 40, 0),
            TextureId = 0,
            SortOrder = 15,
            MaxParticles = 128,
            Emitting = 0,
        });
    }

    private void PlayState(string state)
    {
        if (_activeAnim == state) return;
        if (Entity.PlayAnim(state)) _activeAnim = state;
    }

    internal static string? FindAssetPath(string relativeFromSample)
    {
        string norm = relativeFromSample.Replace('/', Path.DirectorySeparatorChar);
        string? asmDir = Path.GetDirectoryName(typeof(PlayerController).Assembly.Location);
        string[] direct =
        [
            Path.Combine(Environment.CurrentDirectory, "samples", "sandbox_2d", norm),
            Path.Combine(Environment.CurrentDirectory, norm),
            Path.Combine(AppContext.BaseDirectory, norm),
            string.IsNullOrEmpty(asmDir) ? string.Empty : Path.Combine(asmDir, norm),
        ];
        foreach (string c in direct)
        {
            if (!string.IsNullOrEmpty(c) && File.Exists(c)) return c;
        }
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "samples", "sandbox_2d", norm);
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        return null;
    }
}

public sealed class FloatingGem : OsmiumScript
{
    private float _elapsed;

    public override void OnUpdate(float dt)
    {
        _elapsed += dt;
        var tx = Transform;
        tx.RotationRad = _elapsed * 1.8f;
        Transform = tx;
    }
}

public sealed class CollectibleItem : OsmiumScript
{
    private bool _collected;
    private uint _pickupClipId;

    public override void OnStart()
    {
        float y0 = Transform.Position.Y;
        Tween.Create(EntityId, new TweenDesc2D
        {
            Target = (uint)TweenTarget.PositionY,
            Ease = (uint)EaseKind.InOutSine,
            FromA = y0,
            ToA = y0 + 0.16f,
            Duration = 0.9f,
            Loop = 1,
            PingPong = 1,
        });

        var pl = World.GetPointLight(EntityId, out bool hasLight);
        bool isGem = hasLight && pl.Color.R < 200;
        string rel = isGem ? "assets/cc0/audio/gem.wav" : "assets/cc0/audio/coin.wav";
        string? wav = PlayerController.FindAssetPath(rel);
        if (wav != null) _pickupClipId = Audio.LoadWav(wav);
    }

    public override void OnTriggerEnter2D(Collision2D hit)
    {
        if (_collected || !hit.OtherName.Contains("Player", StringComparison.OrdinalIgnoreCase)) return;
        _collected = true;
        if (_pickupClipId != 0)
        {
            var p = Transform.Position;
            Audio.PlaySoundAt(_pickupClipId, p.X, p.Y, 0.85f, 16.0f, false, AudioBusId.Sfx);
        }
        Entity.StopTweens();
        Entity.BurstParticles(14);
        Entity.Destroy();
    }
}

public sealed class TorchZone : OsmiumScript
{
    private bool _litBright;

    public override void OnTriggerEnter2D(Collision2D hit)
    {
        if (_litBright || !hit.OtherName.Contains("Player", StringComparison.OrdinalIgnoreCase)) return;
        _litBright = true;
        Tween.Create(EntityId, new TweenDesc2D
        {
            Target = (uint)TweenTarget.LightIntensity,
            Ease = (uint)EaseKind.OutQuad,
            FromA = 2.1f,
            ToA = 3.2f,
            Duration = 0.35f,
        });
    }

    public override void OnTriggerExit2D(Collision2D hit)
    {
        if (!_litBright || !hit.OtherName.Contains("Player", StringComparison.OrdinalIgnoreCase)) return;
        _litBright = false;
        Tween.Create(EntityId, new TweenDesc2D
        {
            Target = (uint)TweenTarget.LightIntensity,
            Ease = (uint)EaseKind.OutQuad,
            FromA = 3.2f,
            ToA = 2.1f,
            Duration = 0.45f,
        });
    }
}

public sealed class ScenePortal : OsmiumScript
{
    private float _cooldown = 0.6f;

    public override void OnStart()
    {
        Entity.TweenScale(1.06f, 1.06f, 0.85f, EaseKind.InOutSine, pingPong: true, loop: true);
    }

    public override void OnUpdate(float dt)
    {
        if (_cooldown > 0.0f) _cooldown -= dt;
    }

    public override void OnTriggerEnter2D(Collision2D hit)
    {
        if (_cooldown > 0.0f || !hit.OtherName.Contains("Player", StringComparison.OrdinalIgnoreCase)) return;

        string current = SceneManager.CurrentScene;
        bool inCavern = current.Contains("cavern", StringComparison.OrdinalIgnoreCase);
        string nextRel = inCavern ? "scenes/arena.oscene" : "scenes/cavern.oscene";
        string? target = FindSceneFile(nextRel);
        if (target != null)
        {
            _cooldown = 2.0f;
            SceneManager.LoadScene(target);
        }
    }

    private static string? FindSceneFile(string relativeFromSample)
    {
        string norm = relativeFromSample.Replace('/', Path.DirectorySeparatorChar);
        string[] direct =
        [
            Path.Combine(Environment.CurrentDirectory, "samples", "sandbox_2d", norm),
            Path.Combine(Environment.CurrentDirectory, norm),
            Path.Combine(AppContext.BaseDirectory, norm),
        ];
        foreach (string c in direct)
        {
            if (File.Exists(c)) return c;
        }
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "samples", "sandbox_2d", norm);
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        return null;
    }
}
