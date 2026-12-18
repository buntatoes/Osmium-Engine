using System.Text;

namespace Osmium.Sdk;

public readonly struct Collision2D
{
    public ulong EntityId { get; init; }
    public ulong OtherEntityId { get; init; }
    public Vec2 Normal { get; init; }
    public float Penetration { get; init; }
    public bool IsTrigger { get; init; }

    public string OtherName => World.GetEntityName(OtherEntityId);
}

public readonly struct Collision3D
{
    public ulong EntityId { get; init; }
    public ulong OtherEntityId { get; init; }
    public Vec3d ContactPoint { get; init; }
    public Vec3 Normal { get; init; }
    public float Impulse { get; init; }
    public bool IsTrigger { get; init; }
    public bool IsBreak { get; init; }
    public SurfaceType3D SurfaceType { get; init; }

    public string OtherName => World.GetEntityName(OtherEntityId);
}

public static class Input
{
    private static MouseButton _prevMouseButtons;
    private static MouseButton _currMouseButtons;
    private static readonly bool[] _prevKeys = new bool[256];
    private static readonly bool[] _currKeys = new bool[256];

    public static void SampleFrame()
    {
        _prevMouseButtons = _currMouseButtons;
        _currMouseButtons = World.GetMouseButtons();
        for (int k = 0; k < 256; ++k)
        {
            _prevKeys[k] = _currKeys[k];
            _currKeys[k] = World.IsKeyDown((KeyCode)k);
        }
    }

    public static bool IsKeyDown(KeyCode key) => World.IsKeyDown(key);

    public static bool IsKeyPressed(KeyCode key)
    {
        int code = (int)key;
        if ((uint)code >= 256u) return false;
        return _currKeys[code] && !_prevKeys[code];
    }

    public static bool IsKeyReleased(KeyCode key)
    {
        int code = (int)key;
        if ((uint)code >= 256u) return false;
        return !_currKeys[code] && _prevKeys[code];
    }

    public static Vec2 MousePos => World.GetMousePos();

    public static MouseButton MouseButtons => World.GetMouseButtons();

    public static bool IsMouseDown(MouseButton button) => (World.GetMouseButtons() & button) != 0;

    public static bool IsMousePressed(MouseButton button)
        => (_currMouseButtons & button) != 0 && (_prevMouseButtons & button) == 0;

    public static bool IsMouseReleased(MouseButton button)
        => (_currMouseButtons & button) == 0 && (_prevMouseButtons & button) != 0;

    public static Vec2 MouseDelta
    {
        get
        {
            World.GetMouseDeltaWheel(out float dx, out float dy, out _);
            return new Vec2(dx, dy);
        }
    }

    public static float MouseWheel
    {
        get
        {
            World.GetMouseDeltaWheel(out _, out _, out float wheel);
            return wheel;
        }
    }

    public static (uint Width, uint Height) ViewportSize
    {
        get
        {
            World.GetViewportSize(out uint w, out uint h);
            return (w, h);
        }
    }

    public static bool ScreenToGroundPlane3D(float screenX, float screenY, float planeY, out Vec3d worldPos)
        => World.ScreenToGroundPlane3D(screenX, screenY, planeY, out worldPos);

    public static GamepadState GetGamepad(int index = 0)
    {
        if (index < 0) return default;
        return World.GetGamepad((uint)index);
    }
}

public readonly struct Entity
{
    public ulong Id { get; }

    public Entity(ulong id) => Id = id;

    public bool IsValid => Id != 0;

    public static implicit operator ulong(Entity entity) => entity.Id;
    public static implicit operator Entity(ulong id) => new(id);

    public bool PlayAnim(string state) => World.PlayAnimState(Id, state);
    public string GetAnimState() => World.GetAnimState(Id);
    public bool AddAnimState(string state, in AnimState2D animState) => World.AddAnimState(Id, state, in animState);
    public bool AttachParticleEmitter(in ParticleEmitter2D emitter) => World.AttachParticleEmitter(Id, in emitter);
    public ParticleEmitter2D GetParticleEmitter(out bool exists) => World.GetParticleEmitter(Id, out exists);
    public bool BurstParticles(int count) => World.BurstParticles(Id, count);
    public bool SetParallax(float fx, float fy) => World.SetParallax(Id, fx, fy);
    public bool SetParallax(in Parallax2D parallax) => World.SetParallax(Id, in parallax);
    public Parallax2D GetParallax(out bool exists) => World.GetParallax(Id, out exists);
    public bool AttachPointLight(in PointLight2D light) => World.AttachPointLight(Id, in light);
    public PointLight2D GetPointLight(out bool exists) => World.GetPointLight(Id, out exists);
    public bool SetPhysicsFilter(in PhysicsFilter2D filter) => World.SetPhysicsFilter(Id, in filter);
    public PhysicsFilter2D GetPhysicsFilter(out bool exists) => World.GetPhysicsFilter(Id, out exists);
    public void Destroy() => World.Destroy(Id);

    public bool SetSpriteFlip(bool flipX, bool flipY)
    {
        var spr = World.GetSprite(Id, out bool exists);
        if (!exists) return false;
        spr.FlipX = (byte)(flipX ? 1 : 0);
        spr.FlipY = (byte)(flipY ? 1 : 0);
        World.SetSprite(Id, in spr);
        return true;
    }

    public bool SetSpritePivot(float px, float py)
    {
        var spr = World.GetSprite(Id, out bool exists);
        if (!exists) return false;
        spr.Pivot = new Vec2(px, py);
        World.SetSprite(Id, in spr);
        return true;
    }

    public uint TweenPosition(float toX, float toY, float duration, EaseKind ease = EaseKind.OutQuad, bool pingPong = false, bool loop = false, float delay = 0.0f)
        => Tween.Position(Id, toX, toY, duration, ease, pingPong, loop, delay);
    public uint TweenScale(float toX, float toY, float duration, EaseKind ease = EaseKind.OutQuad, bool pingPong = false, bool loop = false, float delay = 0.0f)
        => Tween.Scale(Id, toX, toY, duration, ease, pingPong, loop, delay);
    public uint TweenRotation(float toRad, float duration, EaseKind ease = EaseKind.Linear, bool pingPong = false, bool loop = false, float delay = 0.0f)
        => Tween.Rotation(Id, toRad, duration, ease, pingPong, loop, delay);
    public uint TweenAlpha(byte toAlpha, float duration, EaseKind ease = EaseKind.InOutSine, bool pingPong = false, bool loop = false, float delay = 0.0f)
        => Tween.Alpha(Id, toAlpha / 255.0f, duration, ease, pingPong, loop, delay);
    public void StopTweens() => Tween.StopEntity(Id);

    public static bool PlayAnim(ulong entityId, string state) => World.PlayAnimState(entityId, state);
    public static string GetAnimState(ulong entityId) => World.GetAnimState(entityId);
    public static bool AddAnimState(ulong entityId, string state, in AnimState2D animState) => World.AddAnimState(entityId, state, in animState);
    public static bool AttachParticleEmitter(ulong entityId, in ParticleEmitter2D emitter) => World.AttachParticleEmitter(entityId, in emitter);
    public static bool BurstParticles(ulong entityId, int count) => World.BurstParticles(entityId, count);
    public static bool SetParallax(ulong entityId, float fx, float fy) => World.SetParallax(entityId, fx, fy);

    public ulong ParentId => World.GetParent(Id);
    public bool SetParent(ulong parentId) => World.SetParent(Id, parentId);
    public Transform3D GetTransform3D(out bool exists) => World.GetTransform3D(Id, out exists);
    public bool SetTransform3D(in Transform3D tx) => World.SetTransform3D(Id, in tx);
    public bool AttachMesh3D(in MeshRenderer3D mesh) => World.AttachMesh3D(Id, in mesh);
    public MeshRenderer3D GetMesh3D(out bool exists) => World.GetMesh3D(Id, out exists);
    public bool SetMaterial3D(in MaterialPbr mat) => World.SetMaterial3D(Id, in mat);
    public bool AttachRigidBody3D(in RigidBody3D rb) => World.AttachRigidBody3D(Id, in rb);
    public RigidBody3D GetRigidBody3D(out bool exists) => World.GetRigidBody3D(Id, out exists);
    public bool SetLinearVelocity3D(Vec3 vel) => World.SetLinearVelocity3D(Id, vel);
    public bool AddImpulse3D(Vec3 impulse) => World.AddImpulse3D(Id, impulse);
    public bool AttachCharacter3D(in Character3D ch) => World.AttachCharacter3D(Id, in ch);
    public Character3D GetCharacter3D(out bool exists) => World.GetCharacter3D(Id, out exists);
    public bool MoveCharacter3D(Vec3 desiredVel, bool jumpPressed, float jumpSpeed = 7.0f) => World.MoveCharacter3D(Id, desiredVel, jumpPressed, jumpSpeed);
    public bool AttachVehicle3D(in VehicleDesc3D desc) => World.AttachVehicle3D(Id, in desc);
    public bool SetVehicleInput3D(float throttle, float brake, float steer, float handbrake = 0.0f) => World.SetVehicleInput3D(Id, throttle, brake, steer, handbrake);
    public bool GetVehicleState3D(out VehicleState3D state) => World.GetVehicleState3D(Id, out state);
    public bool AttachRagdoll3D(in RagdollDesc3D desc) => World.AttachRagdoll3D(Id, in desc);
    public bool ApplyRagdollImpulse3D(Vec3d worldPoint, Vec3 impulse) => World.ApplyRagdollImpulse3D(Id, worldPoint, impulse);
    public bool SetRagdollMode3D(RagdollMode3D mode, float motorStiffness = 260.0f) => World.SetRagdollMode3D(Id, mode, motorStiffness);
    public bool GetRagdollState3D(out RagdollState3D state) => World.GetRagdollState3D(Id, out state);
}

public static class Physics2D
{
    public static bool Raycast(Vec2 origin, Vec2 dir, float maxDistance, out RaycastHit2D hit, uint layerMask = 0xFFFFFFFFu)
        => World.Raycast(origin, dir, maxDistance, out hit, layerMask);

    public static int OverlapBox(Vec2 center, Vec2 halfExtents, Span<ulong> results, uint layerMask = 0xFFFFFFFFu)
        => World.OverlapBox(center, halfExtents, results, layerMask);

    public static ulong[] OverlapBox(Vec2 center, Vec2 halfExtents, uint layerMask = 0xFFFFFFFFu, int maxResults = 64)
        => World.OverlapBox(center, halfExtents, layerMask, maxResults);
}

public static class UiCanvas
{
    public static bool DrawRect(OsmiumRect rect, ColorRgba8 color) => World.UiDrawRect(rect, color);

    public static bool DrawRect(float x, float y, float w, float h, ColorRgba8 color)
        => World.UiDrawRect(new OsmiumRect { X = x, Y = y, W = w, H = h }, color);

    public static bool DrawBar(OsmiumRect rect, float value01, ColorRgba8 fillColor, ColorRgba8 bgColor)
        => World.UiDrawBar(rect, value01, fillColor, bgColor);

    public static bool DrawBar(float x, float y, float w, float h, float value01, ColorRgba8 fillColor, ColorRgba8 bgColor)
        => World.UiDrawBar(new OsmiumRect { X = x, Y = y, W = w, H = h }, value01, fillColor, bgColor);

    public static bool DrawText(float x, float y, float scale, ColorRgba8 color, string text)
        => World.UiDrawText(x, y, scale, color, text);

    public static bool IsMouseOver(OsmiumRect rect)
    {
        Vec2 m = Input.MousePos;
        return m.X >= rect.X && m.X <= rect.X + rect.W &&
               m.Y >= rect.Y && m.Y <= rect.Y + rect.H;
    }

    public static bool IsMouseOver(float x, float y, float w, float h)
        => IsMouseOver(new OsmiumRect { X = x, Y = y, W = w, H = h });

    public static void DrawPanel(float x, float y, float w, float h, ColorRgba8 bgColor, ColorRgba8 borderColor, float borderPx = 2.0f)
    {
        DrawRect(x, y, w, h, borderColor);
        DrawRect(x + borderPx, y + borderPx, MathF.Max(0.0f, w - borderPx * 2.0f), MathF.Max(0.0f, h - borderPx * 2.0f), bgColor);
    }

    public static bool Button(float x, float y, float w, float h, string label, bool active = false, float textScale = 1.4f)
    {
        var rect = new OsmiumRect { X = x, Y = y, W = w, H = h };
        bool hovered = IsMouseOver(rect);
        bool pressed = hovered && Input.IsMouseDown(MouseButton.Left);
        bool clicked = hovered && Input.IsMousePressed(MouseButton.Left);

        ColorRgba8 border = active
            ? new ColorRgba8(245, 200, 75, 255)
            : (hovered ? new ColorRgba8(130, 185, 245, 255) : new ColorRgba8(62, 74, 96, 230));
        ColorRgba8 fill = pressed
            ? new ColorRgba8(48, 72, 110, 235)
            : (active ? new ColorRgba8(42, 68, 108, 225) : (hovered ? new ColorRgba8(32, 44, 66, 220) : new ColorRgba8(18, 24, 36, 210)));

        DrawPanel(x, y, w, h, fill, border, 1.5f);
        DrawText(x + 8.0f, y + MathF.Max(4.0f, (h - 14.0f * textScale * 0.5f) * 0.45f), textScale,
            new ColorRgba8(240, 244, 252, 255), label);
        return clicked;
    }
}

public static class Lighting2D
{
    public static bool SetConfig(in LightingConfig2D config) => World.SetLightingConfig(in config);
    public static LightingConfig2D GetConfig() => World.GetLightingConfig();
}

public static unsafe class Audio
{
    public static uint LoadWav(string pathUtf8) => World.LoadWav(pathUtf8);

    public static uint PlaySound(uint clipId, float volume = 1.0f, float pan = 0.0f, bool loop = false, AudioBusId bus = AudioBusId.Sfx)
        => World.PlaySound(clipId, volume, pan, loop, bus);

    public static uint PlaySoundAt(uint clipId, float worldX, float worldY, float volume = 1.0f, float maxDistance = 12.0f, bool loop = false, AudioBusId bus = AudioBusId.Sfx)
        => World.PlaySoundAt(clipId, worldX, worldY, volume, maxDistance, loop, bus);

    public static bool SetBus(AudioBusId bus, float volume, bool muted = false)
        => World.SetAudioBus(bus, volume, muted);

    public static bool GetBus(AudioBusId bus, out float volume, out bool muted)
        => World.GetAudioBus(bus, out volume, out muted);

    public static void StopBus(AudioBusId bus) => World.StopAudioBus(bus);

    public static bool UpdateVoice(uint voiceId, float volume, float pan) => World.UpdateVoice(voiceId, volume, pan);

    public static bool SetVoicePaused(uint voiceId, bool paused) => World.SetVoicePaused(voiceId, paused);

    public static void SetListener(float worldX, float worldY, bool useCamera = false)
        => World.SetAudioListener(worldX, worldY, useCamera);

    public static void Stop(uint voiceId) => World.StopSound(voiceId);

    public static void StopAll() => World.StopAllSounds();

    public static uint ActiveVoices => World.ActiveSoundVoices();
}

public static class SceneManager
{
    public static bool LoadScene(string scenePathUtf8) => World.LoadScene(scenePathUtf8);
    public static bool LoadWorld(string oworldPathUtf8) => World.LoadWorldManifest(oworldPathUtf8);
    public static SceneMode Mode => World.GetSceneMode();
    public static void SetMode(SceneMode mode) => World.SetSceneMode(mode);
    public static string CurrentScene => World.GetCurrentScene();
}

public static class Physics3D
{
    public static bool Raycast(Vec3d origin, Vec3 dir, float maxDistance, out RaycastHit3D hit, uint layerMask = 0xFFFFFFFFu)
        => World.Raycast3D(origin, dir, maxDistance, out hit, layerMask);

    public static int OverlapSphere(Vec3d center, float radius, Span<ulong> results, uint layerMask = 0xFFFFFFFFu)
        => World.OverlapSphere3D(center, radius, results, layerMask);

    public static bool SetLinearVelocity(ulong entityId, Vec3 velocity) => World.SetLinearVelocity3D(entityId, velocity);
    public static bool AddImpulse(ulong entityId, Vec3 impulse) => World.AddImpulse3D(entityId, impulse);
    public static bool MoveCharacter(ulong entityId, Vec3 desiredVelocity, bool jumpPressed, float jumpSpeed = 7.0f)
        => World.MoveCharacter3D(entityId, desiredVelocity, jumpPressed, jumpSpeed);
    public static ulong CreateConstraint(in Constraint3DDesc desc) => World.CreateConstraint3D(in desc);
    public static void BreakConstraint(ulong constraintId) => World.BreakConstraint3D(constraintId);
}

public static class Vehicle3D
{
    public static bool Attach(ulong entityId, in VehicleDesc3D desc) => World.AttachVehicle3D(entityId, in desc);
    public static bool SetInput(ulong entityId, float throttle, float brake, float steer, float handbrake = 0.0f)
        => World.SetVehicleInput3D(entityId, throttle, brake, steer, handbrake);
    public static bool GetState(ulong entityId, out VehicleState3D state) => World.GetVehicleState3D(entityId, out state);
}

public static class Ragdoll3D
{
    public static bool Attach(ulong entityId, in RagdollDesc3D desc) => World.AttachRagdoll3D(entityId, in desc);
    public static bool ApplyImpulse(ulong entityId, Vec3d worldPoint, Vec3 impulse)
        => World.ApplyRagdollImpulse3D(entityId, worldPoint, impulse);
    public static bool SetMode(ulong entityId, RagdollMode3D mode, float motorStiffness = 260.0f)
        => World.SetRagdollMode3D(entityId, mode, motorStiffness);
    public static bool GetState(ulong entityId, out RagdollState3D state) => World.GetRagdollState3D(entityId, out state);
}

public static class Debug3D
{
    public static void Line(Vec3d a, Vec3d b, ColorRgba8 color) => World.DebugDrawLine3D(a, b, color);
}

public static class Tween
{
    public static uint Create(ulong entityId, in TweenDesc2D desc) => World.CreateTween2D(entityId, in desc);
    public static void Stop(uint tweenId) => World.StopTween2D(tweenId);
    public static void StopEntity(ulong entityId) => World.StopEntityTweens(entityId);
    public static uint ActiveCount => World.ActiveTweenCount();

    public static uint Position(ulong entityId, float toX, float toY, float duration, EaseKind ease = EaseKind.OutQuad, bool pingPong = false, bool loop = false, float delay = 0.0f)
        => Create(entityId, new TweenDesc2D
        {
            Target = (uint)TweenTarget.PositionXY,
            Ease = (uint)ease,
            ToA = toX,
            ToB = toY,
            Duration = duration,
            Delay = delay,
            Loop = (byte)(loop ? 1 : 0),
            PingPong = (byte)(pingPong ? 1 : 0),
            UseCurrentStart = 1,
        });

    public static uint Scale(ulong entityId, float toX, float toY, float duration, EaseKind ease = EaseKind.OutQuad, bool pingPong = false, bool loop = false, float delay = 0.0f)
        => Create(entityId, new TweenDesc2D
        {
            Target = (uint)TweenTarget.ScaleXY,
            Ease = (uint)ease,
            ToA = toX,
            ToB = toY,
            Duration = duration,
            Delay = delay,
            Loop = (byte)(loop ? 1 : 0),
            PingPong = (byte)(pingPong ? 1 : 0),
            UseCurrentStart = 1,
        });

    public static uint Rotation(ulong entityId, float toRad, float duration, EaseKind ease = EaseKind.Linear, bool pingPong = false, bool loop = false, float delay = 0.0f)
        => Create(entityId, new TweenDesc2D
        {
            Target = (uint)TweenTarget.Rotation,
            Ease = (uint)ease,
            ToA = toRad,
            Duration = duration,
            Delay = delay,
            Loop = (byte)(loop ? 1 : 0),
            PingPong = (byte)(pingPong ? 1 : 0),
            UseCurrentStart = 1,
        });

    public static uint Alpha(ulong entityId, float toAlpha01, float duration, EaseKind ease = EaseKind.InOutSine, bool pingPong = false, bool loop = false, float delay = 0.0f)
        => Create(entityId, new TweenDesc2D
        {
            Target = (uint)TweenTarget.SpriteAlpha,
            Ease = (uint)ease,
            ToA = Math.Clamp(toAlpha01, 0.0f, 1.0f),
            Duration = duration,
            Delay = delay,
            Loop = (byte)(loop ? 1 : 0),
            PingPong = (byte)(pingPong ? 1 : 0),
            UseCurrentStart = 1,
        });
}

public static unsafe class World
{
    private static nint _engine;
    private static NativeEngineApi* _api;

    public static void Bind(nint engine, NativeEngineApi* api)
    {
        _engine = engine;
        _api = api;
    }

    public static bool IsBound => _engine != 0 && _api != null;

    public static ulong Spawn(string name)
    {
        if (!IsBound) return 0;
        byte[] utf8 = ToNullUtf8(name);
        fixed (byte* p = utf8)
        {
            return _api->SpawnEntity(_engine, p);
        }
    }

    public static ulong Find(string name)
    {
        if (!IsBound) return 0;
        byte[] utf8 = ToNullUtf8(name);
        fixed (byte* p = utf8)
        {
            return _api->FindEntityByName(_engine, p);
        }
    }

    public static Transform2D GetTransform(ulong entityId)
    {
        if (!IsBound) return default;
        Transform2D tx;
        _api->GetTransform2D(_engine, entityId, &tx);
        return tx;
    }

    public static void SetTransform(ulong entityId, in Transform2D tx)
    {
        if (!IsBound) return;
        Transform2D copy = tx;
        _api->SetTransform2D(_engine, entityId, &copy);
    }

    public static RigidBody2D GetRigidBody(ulong entityId, out bool exists)
    {
        exists = false;
        if (!IsBound) return default;
        RigidBody2D rb;
        exists = _api->GetRigidBody2D(_engine, entityId, &rb) != 0;
        return rb;
    }

    public static void SetRigidBody(ulong entityId, in RigidBody2D rb)
    {
        if (!IsBound) return;
        RigidBody2D copy = rb;
        _api->AttachRigidBody2D(_engine, entityId, &copy);
    }

    public static Sprite2D GetSprite(ulong entityId, out bool exists)
    {
        exists = false;
        if (!IsBound) return default;
        Sprite2D spr;
        exists = _api->GetSprite2D(_engine, entityId, &spr) != 0;
        return spr;
    }

    public static void SetSprite(ulong entityId, in Sprite2D sprite)
    {
        if (!IsBound) return;
        Sprite2D copy = sprite;
        _api->AttachSprite2D(_engine, entityId, &copy);
    }

    public static SpriteAnim2D GetSpriteAnim(ulong entityId, out bool exists)
    {
        exists = false;
        if (!IsBound || _api->GetSpriteAnim == null) return default;
        SpriteAnim2D anim;
        exists = _api->GetSpriteAnim(_engine, entityId, &anim) != 0;
        return anim;
    }

    public static void SetSpriteAnim(ulong entityId, in SpriteAnim2D anim)
    {
        if (!IsBound) return;
        SpriteAnim2D copy = anim;
        if (_api->SetSpriteAnim != null && _api->SetSpriteAnim(_engine, entityId, &copy) != 0)
        {
            return;
        }
        if (_api->AttachSpriteAnim != null)
        {
            _api->AttachSpriteAnim(_engine, entityId, &copy);
        }
    }

    public static Tilemap2D GetTilemap(ulong entityId, out bool exists)
    {
        exists = false;
        if (!IsBound || _api->GetTilemap2D == null) return default;
        Tilemap2D tm;
        exists = _api->GetTilemap2D(_engine, entityId, &tm) != 0;
        return tm;
    }

    public static void SetTilemap(ulong entityId, in Tilemap2D tilemap, ReadOnlySpan<int> tiles)
    {
        if (!IsBound || _api->AttachTilemap2D == null) return;
        Tilemap2D copy = tilemap;
        fixed (int* pTiles = tiles)
        {
            _api->AttachTilemap2D(_engine, entityId, &copy, pTiles);
        }
    }

    public static Camera2D GetCamera()
    {
        if (!IsBound) return default;
        Camera2D cam;
        _api->GetCamera2D(_engine, &cam);
        return cam;
    }

    public static void SetCamera(in Camera2D cam)
    {
        if (!IsBound) return;
        Camera2D copy = cam;
        _api->SetCamera2D(_engine, &copy);
    }

    public static uint LoadAtlas(string oatlasPath)
    {
        if (!IsBound || _api->LoadAtlas == null || string.IsNullOrEmpty(oatlasPath)) return 0;
        byte[] utf8 = ToNullUtf8(oatlasPath);
        fixed (byte* p = utf8)
        {
            return _api->LoadAtlas(_engine, p);
        }
    }

    public static bool GetAtlasRegion(uint textureId, string regionName, out OsmiumRect uvRect)
    {
        uvRect = default;
        if (!IsBound || _api->GetAtlasRegion == null || string.IsNullOrEmpty(regionName)) return false;
        byte[] utf8 = ToNullUtf8(regionName);
        OsmiumRect uv;
        fixed (byte* p = utf8)
        {
            if (_api->GetAtlasRegion(_engine, textureId, p, &uv) != 0)
            {
                uvRect = uv;
                return true;
            }
        }
        return false;
    }

    public static void SetSelectedEntity(ulong entityId)
    {
        if (IsBound && _api->SetSelectedEntity != null)
        {
            _api->SetSelectedEntity(_engine, entityId);
        }
    }

    public static ulong GetSelectedEntity()
    {
        return (IsBound && _api->GetSelectedEntity != null) ? _api->GetSelectedEntity(_engine) : 0;
    }

    public static Vec2 ScreenToWorld(float screenX, float screenY)
    {
        if (!IsBound || _api->ScreenToWorld == null) return default;
        float wx = 0, wy = 0;
        _api->ScreenToWorld(_engine, screenX, screenY, &wx, &wy);
        return new Vec2(wx, wy);
    }

    public static ulong PickEntityAtScreen(float screenX, float screenY)
    {
        return (IsBound && _api->PickEntityAtScreen != null) ? _api->PickEntityAtScreen(_engine, screenX, screenY) : 0;
    }

    public static uint LoadWav(string pathUtf8)
    {
        if (!IsBound || _api->LoadWav == null || string.IsNullOrEmpty(pathUtf8)) return 0;
        byte[] utf8 = ToNullUtf8(pathUtf8);
        fixed (byte* p = utf8)
        {
            return _api->LoadWav(_engine, p);
        }
    }

    public static uint PlaySound(uint clipId, float volume = 1.0f, float pan = 0.0f, bool loop = false)
    {
        if (!IsBound || _api->PlaySound == null || clipId == 0) return 0;
        return _api->PlaySound(_engine, clipId, volume, pan, loop ? 1 : 0);
    }

    public static void StopSound(uint voiceId)
    {
        if (IsBound && _api->StopSound != null && voiceId != 0)
        {
            _api->StopSound(_engine, voiceId);
        }
    }

    public static void StopAllSounds()
    {
        if (IsBound && _api->StopAllSounds != null)
        {
            _api->StopAllSounds(_engine);
        }
    }

    public static uint ActiveSoundVoices()
    {
        return (IsBound && _api->ActiveSoundVoices != null) ? _api->ActiveSoundVoices(_engine) : 0;
    }

    public static string GetEntityName(ulong entityId)
    {
        if (!IsBound || entityId == 0) return string.Empty;
        EntityInfo[] items = new EntityInfo[256];
        fixed (EntityInfo* ptr = items)
        {
            uint count = _api->ListEntities(_engine, ptr, (uint)items.Length);
            for (int i = 0; i < (int)count; ++i)
            {
                if (items[i].Id == entityId)
                {
                    return items[i].GetName();
                }
            }
        }
        return string.Empty;
    }

    public static bool IsKeyDown(KeyCode key)
    {
        return IsBound && _api->IsKeyDown(_engine, (int)key) != 0;
    }

    public static Vec2 GetMousePos()
    {
        if (!IsBound || _api->GetMousePos == null) return default;
        float x = 0.0f, y = 0.0f;
        _api->GetMousePos(_engine, &x, &y);
        return new Vec2(x, y);
    }

    public static GamepadState GetGamepad(uint padIndex = 0)
    {
        if (!IsBound || _api->GetGamepad == null) return default;
        GamepadState state = default;
        _api->GetGamepad(_engine, padIndex, &state);
        return state;
    }

    public static bool SetCameraFollow(in CameraFollow2D follow)
    {
        if (!IsBound || _api->SetCameraFollow == null) return false;
        CameraFollow2D copy = follow;
        return _api->SetCameraFollow(_engine, &copy) != 0;
    }

    public static CameraFollow2D GetCameraFollow(out bool exists)
    {
        exists = false;
        if (!IsBound || _api->GetCameraFollow == null) return default;
        CameraFollow2D follow = default;
        exists = _api->GetCameraFollow(_engine, &follow) != 0;
        return follow;
    }

    public static void AddCameraShake(float intensity, float decay = 3.0f)
    {
        if (IsBound && _api->AddCameraShake != null)
        {
            _api->AddCameraShake(_engine, intensity, decay);
        }
    }

    public static bool SetParallax(ulong entityId, float fx, float fy)
        => SetParallax(entityId, new Parallax2D { FactorX = fx, FactorY = fy });

    public static bool SetParallax(ulong entityId, in Parallax2D parallax)
    {
        if (!IsBound || _api->SetParallax2D == null) return false;
        Parallax2D copy = parallax;
        return _api->SetParallax2D(_engine, entityId, &copy) != 0;
    }

    public static Parallax2D GetParallax(ulong entityId, out bool exists)
    {
        exists = false;
        if (!IsBound || _api->GetParallax2D == null) return new Parallax2D { FactorX = 1.0f, FactorY = 1.0f };
        Parallax2D p = default;
        exists = _api->GetParallax2D(_engine, entityId, &p) != 0;
        return exists ? p : new Parallax2D { FactorX = 1.0f, FactorY = 1.0f };
    }

    public static bool AttachParticleEmitter(ulong entityId, in ParticleEmitter2D emitter)
    {
        if (!IsBound || _api->AttachParticleEmitter == null) return false;
        ParticleEmitter2D copy = emitter;
        return _api->AttachParticleEmitter(_engine, entityId, &copy) != 0;
    }

    public static ParticleEmitter2D GetParticleEmitter(ulong entityId, out bool exists)
    {
        exists = false;
        if (!IsBound || _api->GetParticleEmitter == null) return default;
        ParticleEmitter2D emitter = default;
        exists = _api->GetParticleEmitter(_engine, entityId, &emitter) != 0;
        return emitter;
    }

    public static bool BurstParticles(ulong entityId, int count)
    {
        if (!IsBound || _api->BurstParticles == null || count <= 0) return false;
        return _api->BurstParticles(_engine, entityId, (uint)count) != 0;
    }

    public static bool AddAnimState(ulong entityId, string stateName, in AnimState2D state)
    {
        if (!IsBound || _api->AddAnimState == null || string.IsNullOrEmpty(stateName)) return false;
        byte[] utf8 = ToNullUtf8(stateName);
        AnimState2D copy = state;
        fixed (byte* p = utf8)
        {
            return _api->AddAnimState(_engine, entityId, p, &copy) != 0;
        }
    }

    public static bool PlayAnimState(ulong entityId, string stateName)
    {
        if (!IsBound || _api->PlayAnimState == null || string.IsNullOrEmpty(stateName)) return false;
        byte[] utf8 = ToNullUtf8(stateName);
        fixed (byte* p = utf8)
        {
            return _api->PlayAnimState(_engine, entityId, p) != 0;
        }
    }

    public static string GetAnimState(ulong entityId)
    {
        if (!IsBound || _api->GetAnimState == null) return string.Empty;
        byte[] buf = new byte[128];
        fixed (byte* p = buf)
        {
            if (_api->GetAnimState(_engine, entityId, p, (uint)buf.Length) == 0)
            {
                return string.Empty;
            }
            int len = Array.IndexOf(buf, (byte)0);
            return Encoding.UTF8.GetString(buf, 0, len >= 0 ? len : buf.Length);
        }
    }

    public static bool SetTile(ulong entityId, int col, int row, int tileId)
    {
        if (!IsBound || _api->SetTilemapTile == null || col < 0 || row < 0) return false;
        return _api->SetTilemapTile(_engine, entityId, (uint)col, (uint)row, tileId) != 0;
    }

    public static int GetTile(ulong entityId, int col, int row)
    {
        if (!IsBound || _api->GetTilemapTile == null || col < 0 || row < 0) return -1;
        return _api->GetTilemapTile(_engine, entityId, (uint)col, (uint)row);
    }

    public static bool SetLightingConfig(in LightingConfig2D config)
    {
        if (!IsBound || _api->SetLightingConfig == null) return false;
        LightingConfig2D copy = config;
        return _api->SetLightingConfig(_engine, &copy) != 0;
    }

    public static LightingConfig2D GetLightingConfig()
    {
        if (!IsBound || _api->GetLightingConfig == null) return LightingConfig2D.Default;
        LightingConfig2D cfg = default;
        _api->GetLightingConfig(_engine, &cfg);
        return cfg;
    }

    public static bool AttachPointLight(ulong entityId, in PointLight2D light)
    {
        if (!IsBound || _api->AttachPointLight2D == null) return false;
        PointLight2D copy = light;
        return _api->AttachPointLight2D(_engine, entityId, &copy) != 0;
    }

    public static PointLight2D GetPointLight(ulong entityId, out bool exists)
    {
        exists = false;
        if (!IsBound || _api->GetPointLight2D == null) return default;
        PointLight2D light = default;
        exists = _api->GetPointLight2D(_engine, entityId, &light) != 0;
        return light;
    }

    public static bool UiDrawRect(OsmiumRect rect, ColorRgba8 color)
    {
        if (!IsBound || _api->UiDrawRect == null) return false;
        return _api->UiDrawRect(_engine, rect, color) != 0;
    }

    public static bool UiDrawBar(OsmiumRect rect, float value01, ColorRgba8 fillColor, ColorRgba8 bgColor)
    {
        if (!IsBound || _api->UiDrawBar == null) return false;
        return _api->UiDrawBar(_engine, rect, value01, bgColor, fillColor) != 0;
    }

    public static bool UiDrawText(float x, float y, float scale, ColorRgba8 color, string text)
    {
        if (!IsBound || _api->UiDrawText == null || string.IsNullOrEmpty(text)) return false;
        byte[] utf8 = ToNullUtf8(text);
        fixed (byte* p = utf8)
        {
            return _api->UiDrawText(_engine, x, y, scale, color, p) != 0;
        }
    }

    public static bool SetPhysicsFilter(ulong entityId, in PhysicsFilter2D filter)
    {
        if (!IsBound || _api->SetPhysicsFilter == null) return false;
        PhysicsFilter2D copy = filter;
        return _api->SetPhysicsFilter(_engine, entityId, &copy) != 0;
    }

    public static PhysicsFilter2D GetPhysicsFilter(ulong entityId, out bool exists)
    {
        exists = false;
        if (!IsBound || _api->GetPhysicsFilter == null) return PhysicsFilter2D.Default;
        PhysicsFilter2D filter = PhysicsFilter2D.Default;
        exists = _api->GetPhysicsFilter(_engine, entityId, &filter) != 0;
        return filter;
    }

    public static bool Raycast(Vec2 origin, Vec2 dir, float maxDistance, out RaycastHit2D hit, uint layerMask = 0xFFFFFFFFu)
    {
        hit = default;
        if (!IsBound || _api->Raycast2D == null) return false;
        RaycastHit2D localHit = default;
        if (_api->Raycast2D(_engine, origin, dir, maxDistance, layerMask, &localHit) != 0)
        {
            hit = localHit;
            return hit.Hit != 0;
        }
        return false;
    }

    public static int OverlapBox(Vec2 center, Vec2 halfExtents, Span<ulong> results, uint layerMask = 0xFFFFFFFFu)
    {
        if (!IsBound || _api->OverlapBox2D == null || results.IsEmpty) return 0;
        fixed (ulong* ptr = results)
        {
            return (int)_api->OverlapBox2D(_engine, center, halfExtents, layerMask, ptr, (uint)results.Length);
        }
    }

    public static ulong[] OverlapBox(Vec2 center, Vec2 halfExtents, uint layerMask = 0xFFFFFFFFu, int maxResults = 64)
    {
        if (!IsBound || _api->OverlapBox2D == null || maxResults <= 0) return [];
        ulong[] buf = new ulong[maxResults];
        int count = OverlapBox(center, halfExtents, buf.AsSpan(), layerMask);
        if (count <= 0) return [];
        if (count == buf.Length) return buf;
        return buf[..count];
    }

    public static string ExecCommand(string commandJson, out bool ok)
    {
        ok = false;
        if (!IsBound)
        {
            return "Command error: World is not bound to an active engine instance.";
        }
        if (_api->ExecCommand == null)
        {
            return "Command error: native ExecCommand endpoint is unavailable.";
        }
        byte[] utf8 = ToNullUtf8(commandJson);
        byte[] buf = new byte[4096];
        fixed (byte* pCode = utf8)
        fixed (byte* pOut = buf)
        {
            ok = _api->ExecCommand(_engine, pCode, pOut, (uint)buf.Length) != 0;
            int len = Array.IndexOf(buf, (byte)0);
            return Encoding.UTF8.GetString(buf, 0, len >= 0 ? len : buf.Length);
        }
    }

    public static void Destroy(ulong entityId)
    {
        if (IsBound && entityId != 0) _api->DestroyEntity(_engine, entityId);
    }

    public static uint PlaySound(uint clipId, float volume, float pan, bool loop, AudioBusId bus)
    {
        if (!IsBound || clipId == 0) return 0;
        if (_api->PlaySoundBus != null)
        {
            return _api->PlaySoundBus(_engine, clipId, volume, pan, loop ? 1 : 0, (uint)bus);
        }
        return _api->PlaySound(_engine, clipId, volume, pan, loop ? 1 : 0);
    }

    public static uint PlaySoundAt(uint clipId, float worldX, float worldY, float volume = 1.0f, float maxDistance = 12.0f, bool loop = false, AudioBusId bus = AudioBusId.Sfx)
    {
        if (!IsBound || clipId == 0 || _api->PlaySoundAt == null) return 0;
        return _api->PlaySoundAt(_engine, clipId, worldX, worldY, volume, maxDistance, loop ? 1 : 0, (uint)bus);
    }

    public static bool SetAudioBus(AudioBusId bus, float volume, bool muted)
        => IsBound && _api->SetAudioBus != null && _api->SetAudioBus(_engine, (uint)bus, volume, muted ? 1 : 0) != 0;

    public static bool GetAudioBus(AudioBusId bus, out float volume, out bool muted)
    {
        volume = 1.0f;
        muted = false;
        if (!IsBound || _api->GetAudioBus == null) return false;
        float v = 1.0f;
        int m = 0;
        bool ok = _api->GetAudioBus(_engine, (uint)bus, &v, &m) != 0;
        if (ok)
        {
            volume = v;
            muted = m != 0;
        }
        return ok;
    }

    public static void StopAudioBus(AudioBusId bus)
    {
        if (IsBound && _api->StopAudioBus != null) _api->StopAudioBus(_engine, (uint)bus);
    }

    public static bool UpdateVoice(uint voiceId, float volume, float pan)
        => IsBound && _api->UpdateVoice != null && _api->UpdateVoice(_engine, voiceId, volume, pan) != 0;

    public static bool SetVoicePaused(uint voiceId, bool paused)
        => IsBound && _api->SetVoicePaused != null && _api->SetVoicePaused(_engine, voiceId, paused ? 1 : 0) != 0;

    public static void SetAudioListener(float worldX, float worldY, bool useCamera = false)
    {
        if (IsBound && _api->SetAudioListener != null) _api->SetAudioListener(_engine, worldX, worldY, useCamera ? 1 : 0);
    }

    public static bool LoadScene(string scenePathUtf8)
    {
        if (!IsBound || _api->LoadScene == null || string.IsNullOrWhiteSpace(scenePathUtf8)) return false;
        byte[] utf8 = ToNullUtf8(scenePathUtf8);
        fixed (byte* p = utf8)
        {
            return _api->LoadScene(_engine, p) != 0;
        }
    }

    public static string GetCurrentScene()
    {
        if (!IsBound || _api->GetCurrentScene == null) return string.Empty;
        byte[] buf = new byte[512];
        fixed (byte* p = buf)
        {
            uint len = _api->GetCurrentScene(_engine, p, (uint)buf.Length);
            return len > 0 ? Encoding.UTF8.GetString(buf, 0, (int)Math.Min(len, (uint)buf.Length)) : string.Empty;
        }
    }

    public static uint CreateTween2D(ulong entityId, in TweenDesc2D desc)
    {
        if (!IsBound || _api->CreateTween2D == null) return 0;
        TweenDesc2D copy = desc;
        return _api->CreateTween2D(_engine, entityId, &copy);
    }

    public static void StopTween2D(uint tweenId)
    {
        if (IsBound && _api->StopTween2D != null) _api->StopTween2D(_engine, tweenId);
    }

    public static void StopEntityTweens(ulong entityId)
    {
        if (IsBound && _api->StopEntityTweens != null) _api->StopEntityTweens(_engine, entityId);
    }

    public static uint ActiveTweenCount()
        => (IsBound && _api->ActiveTweenCount != null) ? _api->ActiveTweenCount(_engine) : 0;

    public static uint LoadPngTexture(string pngPathUtf8)
    {
        if (!IsBound || _api->LoadPngTexture == null || string.IsNullOrWhiteSpace(pngPathUtf8)) return 0;
        byte[] utf8 = ToNullUtf8(pngPathUtf8);
        fixed (byte* p = utf8)
        {
            return _api->LoadPngTexture(_engine, p);
        }
    }

    public static void Log(string message, int level = 0)
    {
        if (!IsBound) return;
        byte[] utf8 = ToNullUtf8(message);
        fixed (byte* p = utf8)
        {
            _api->LogMessage(_engine, level, p);
        }
    }

    // ABI v6: Open-World 3D methods
    public static void SetSceneMode(SceneMode mode)
    {
        if (IsBound && _api->SetSceneMode != null) _api->SetSceneMode(_engine, (uint)mode);
    }

    public static SceneMode GetSceneMode()
        => IsBound && _api->GetSceneMode != null ? (SceneMode)_api->GetSceneMode(_engine) : SceneMode.Mode2D;

    public static bool SetParent(ulong childId, ulong parentId)
        => IsBound && _api->SetParent != null && _api->SetParent(_engine, childId, parentId) != 0;

    public static ulong GetParent(ulong childId)
        => IsBound && _api->GetParent != null ? _api->GetParent(_engine, childId) : 0;

    public static Transform3D GetTransform3D(ulong entityId, out bool exists)
    {
        exists = false;
        if (!IsBound || _api->GetTransform3D == null) return default;
        Transform3D tx;
        exists = _api->GetTransform3D(_engine, entityId, &tx) != 0;
        return tx;
    }

    public static bool SetTransform3D(ulong entityId, in Transform3D tx)
    {
        if (!IsBound || _api->SetTransform3D == null) return false;
        Transform3D copy = tx;
        return _api->SetTransform3D(_engine, entityId, &copy) != 0;
    }

    public static uint LoadMesh(string pathUtf8)
    {
        if (!IsBound || _api->LoadMesh == null || string.IsNullOrWhiteSpace(pathUtf8)) return 0;
        byte[] utf8 = ToNullUtf8(pathUtf8);
        fixed (byte* p = utf8) return _api->LoadMesh(_engine, p);
    }

    public static uint CreatePrimitiveMesh(PrimitiveMesh3D kind)
        => IsBound && _api->CreatePrimitiveMesh != null ? _api->CreatePrimitiveMesh(_engine, (uint)kind) : 0;

    public static bool AttachMesh3D(ulong entityId, in MeshRenderer3D mesh)
    {
        if (!IsBound || _api->AttachMesh3D == null) return false;
        MeshRenderer3D copy = mesh;
        return _api->AttachMesh3D(_engine, entityId, &copy) != 0;
    }

    public static MeshRenderer3D GetMesh3D(ulong entityId, out bool exists)
    {
        exists = false;
        if (!IsBound || _api->GetMesh3D == null) return default;
        MeshRenderer3D mr;
        exists = _api->GetMesh3D(_engine, entityId, &mr) != 0;
        return mr;
    }

    public static bool SetMaterial3D(ulong entityId, in MaterialPbr material)
    {
        if (!IsBound || _api->SetMaterial3D == null) return false;
        MaterialPbr copy = material;
        return _api->SetMaterial3D(_engine, entityId, &copy) != 0;
    }

    public static void SetCamera3D(in Camera3D camera)
    {
        if (!IsBound || _api->SetCamera3D == null) return;
        Camera3D copy = camera;
        _api->SetCamera3D(_engine, &copy);
    }

    public static Camera3D GetCamera3D()
    {
        if (!IsBound || _api->GetCamera3D == null) return default;
        Camera3D cam;
        _api->GetCamera3D(_engine, &cam);
        return cam;
    }

    public static void ScreenToRay3D(float screenX, float screenY, out Vec3d origin, out Vec3 dir)
    {
        origin = default;
        dir = new Vec3(0, 0, -1);
        if (!IsBound || _api->ScreenToRay3D == null) return;
        Vec3d o;
        Vec3 d;
        _api->ScreenToRay3D(_engine, screenX, screenY, &o, &d);
        origin = o;
        dir = d;
    }

    public static ulong PickEntityAtScreen3D(float screenX, float screenY)
        => IsBound && _api->PickEntityAtScreen3D != null ? _api->PickEntityAtScreen3D(_engine, screenX, screenY) : 0;

    public static bool SetSunLight3D(in DirectionalLight3D light)
    {
        if (!IsBound || _api->SetSunLight3D == null) return false;
        DirectionalLight3D copy = light;
        return _api->SetSunLight3D(_engine, &copy) != 0;
    }

    public static DirectionalLight3D GetSunLight3D()
    {
        if (!IsBound || _api->GetSunLight3D == null) return default;
        DirectionalLight3D light;
        _api->GetSunLight3D(_engine, &light);
        return light;
    }

    public static bool AttachPointLight3D(ulong entityId, in PointLight3D light)
    {
        if (!IsBound || _api->AttachPointLight3D == null) return false;
        PointLight3D copy = light;
        return _api->AttachPointLight3D(_engine, entityId, &copy) != 0;
    }

    public static PointLight3D GetPointLight3D(ulong entityId, out bool exists)
    {
        exists = false;
        if (!IsBound || _api->GetPointLight3D == null) return default;
        PointLight3D light;
        exists = _api->GetPointLight3D(_engine, entityId, &light) != 0;
        return light;
    }

    public static bool AttachTerrainChunk3D(ulong entityId, in TerrainChunk3D desc, ReadOnlySpan<float> heights)
    {
        if (!IsBound || _api->AttachTerrainChunk3D == null) return false;
        TerrainChunk3D copy = desc;
        fixed (float* p = heights) return _api->AttachTerrainChunk3D(_engine, entityId, &copy, p) != 0;
    }

    public static TerrainChunk3D GetTerrainChunk3D(ulong entityId, out bool exists)
    {
        exists = false;
        if (!IsBound || _api->GetTerrainChunk3D == null) return default;
        TerrainChunk3D tc;
        exists = _api->GetTerrainChunk3D(_engine, entityId, &tc) != 0;
        return tc;
    }

    public static bool AttachRigidBody3D(ulong entityId, in RigidBody3D rb)
    {
        if (!IsBound || _api->AttachRigidBody3D == null) return false;
        RigidBody3D copy = rb;
        return _api->AttachRigidBody3D(_engine, entityId, &copy) != 0;
    }

    public static RigidBody3D GetRigidBody3D(ulong entityId, out bool exists)
    {
        exists = false;
        if (!IsBound || _api->GetRigidBody3D == null) return default;
        RigidBody3D rb;
        exists = _api->GetRigidBody3D(_engine, entityId, &rb) != 0;
        return rb;
    }

    public static bool SetLinearVelocity3D(ulong entityId, Vec3 velocity)
        => IsBound && _api->SetLinearVelocity3D != null && _api->SetLinearVelocity3D(_engine, entityId, velocity) != 0;

    public static bool AddImpulse3D(ulong entityId, Vec3 impulse)
        => IsBound && _api->AddImpulse3D != null && _api->AddImpulse3D(_engine, entityId, impulse) != 0;

    public static bool AttachCharacter3D(ulong entityId, in Character3D ch)
    {
        if (!IsBound || _api->AttachCharacter3D == null) return false;
        Character3D copy = ch;
        return _api->AttachCharacter3D(_engine, entityId, &copy) != 0;
    }

    public static Character3D GetCharacter3D(ulong entityId, out bool exists)
    {
        exists = false;
        if (!IsBound || _api->GetCharacter3D == null) return default;
        Character3D ch;
        exists = _api->GetCharacter3D(_engine, entityId, &ch) != 0;
        return ch;
    }

    public static bool MoveCharacter3D(ulong entityId, Vec3 desiredVelocity, bool jumpPressed, float jumpSpeed = 7.0f)
        => IsBound && _api->MoveCharacter3D != null &&
           _api->MoveCharacter3D(_engine, entityId, desiredVelocity, jumpPressed ? 1 : 0, jumpSpeed) != 0;

    public static bool AttachWaterVolume3D(ulong entityId, in WaterVolume3D water)
    {
        if (!IsBound || _api->AttachWaterVolume3D == null) return false;
        WaterVolume3D copy = water;
        return _api->AttachWaterVolume3D(_engine, entityId, &copy) != 0;
    }

    public static ulong CreateConstraint3D(in Constraint3DDesc desc)
    {
        if (!IsBound || _api->CreateConstraint3D == null) return 0;
        Constraint3DDesc copy = desc;
        return _api->CreateConstraint3D(_engine, &copy);
    }

    public static void BreakConstraint3D(ulong constraintId)
    {
        if (IsBound && _api->BreakConstraint3D != null) _api->BreakConstraint3D(_engine, constraintId);
    }

    public static bool Raycast3D(Vec3d origin, Vec3 dir, float maxDistance, out RaycastHit3D hit, uint layerMask = 0xFFFFFFFFu)
    {
        hit = default;
        if (!IsBound || _api->Raycast3D == null) return false;
        RaycastHit3D local;
        bool ok = _api->Raycast3D(_engine, origin, dir, maxDistance, layerMask, &local) != 0;
        hit = local;
        return ok;
    }

    public static int OverlapSphere3D(Vec3d center, float radius, Span<ulong> results, uint layerMask = 0xFFFFFFFFu)
    {
        if (!IsBound || _api->OverlapSphere3D == null || results.IsEmpty) return 0;
        fixed (ulong* p = results)
        {
            return (int)_api->OverlapSphere3D(_engine, center, radius, layerMask, p, (uint)results.Length);
        }
    }

    public static bool AttachVehicle3D(ulong entityId, in VehicleDesc3D desc)
    {
        if (!IsBound || _api->AttachVehicle3D == null) return false;
        VehicleDesc3D copy = desc;
        return _api->AttachVehicle3D(_engine, entityId, &copy) != 0;
    }

    public static bool SetVehicleInput3D(ulong entityId, float throttle, float brake, float steer, float handbrake = 0.0f)
        => IsBound && _api->SetVehicleInput3D != null &&
           _api->SetVehicleInput3D(_engine, entityId, throttle, brake, steer, handbrake) != 0;

    public static bool GetVehicleState3D(ulong entityId, out VehicleState3D state)
    {
        state = default;
        if (!IsBound || _api->GetVehicleState3D == null) return false;
        VehicleState3D s;
        bool ok = _api->GetVehicleState3D(_engine, entityId, &s) != 0;
        state = s;
        return ok;
    }

    public static bool AttachRagdoll3D(ulong entityId, in RagdollDesc3D desc)
    {
        if (!IsBound || _api->AttachRagdoll3D == null) return false;
        RagdollDesc3D copy = desc;
        return _api->AttachRagdoll3D(_engine, entityId, &copy) != 0;
    }

    public static bool ApplyRagdollImpulse3D(ulong entityId, Vec3d worldPoint, Vec3 impulse)
        => IsBound && _api->ApplyRagdollImpulse3D != null &&
           _api->ApplyRagdollImpulse3D(_engine, entityId, worldPoint, impulse) != 0;

    public static bool SetRagdollMode3D(ulong entityId, RagdollMode3D mode, float motorStiffness = 260.0f)
        => IsBound && _api->SetRagdollMode3D != null &&
           _api->SetRagdollMode3D(_engine, entityId, (uint)mode, motorStiffness) != 0;

    public static bool GetRagdollState3D(ulong entityId, out RagdollState3D state)
    {
        state = default;
        if (!IsBound || _api->GetRagdollState3D == null) return false;
        RagdollState3D s;
        bool ok = _api->GetRagdollState3D(_engine, entityId, &s) != 0;
        state = s;
        return ok;
    }

    public static bool LoadWorldManifest(string oworldPathUtf8)
    {
        if (!IsBound || _api->LoadWorldManifest == null || string.IsNullOrWhiteSpace(oworldPathUtf8)) return false;
        byte[] utf8 = ToNullUtf8(oworldPathUtf8);
        fixed (byte* p = utf8) return _api->LoadWorldManifest(_engine, p) != 0;
    }

    public static WorldStats3D GetWorldStats3D()
    {
        if (!IsBound || _api->GetWorldStats3D == null) return default;
        WorldStats3D s;
        _api->GetWorldStats3D(_engine, &s);
        return s;
    }

    public static uint ListEntities3D(Span<EntityInfo3D> items)
    {
        if (!IsBound || _api->ListEntities3D == null || items.IsEmpty) return 0;
        fixed (EntityInfo3D* p = items)
        {
            return _api->ListEntities3D(_engine, p, (uint)items.Length);
        }
    }

    public static void SetGizmo3DState(in Gizmo3DState state)
    {
        if (!IsBound || _api->SetGizmo3DState == null) return;
        Gizmo3DState copy = state;
        _api->SetGizmo3DState(_engine, &copy);
    }

    public static Gizmo3DState GetGizmo3DState()
    {
        if (!IsBound || _api->GetGizmo3DState == null) return default;
        Gizmo3DState s;
        _api->GetGizmo3DState(_engine, &s);
        return s;
    }

    public static void DebugDrawLine3D(Vec3d a, Vec3d b, ColorRgba8 color)
    {
        if (IsBound && _api->DebugDrawLine3D != null) _api->DebugDrawLine3D(_engine, a, b, color);
    }

    public static MouseButton GetMouseButtons()
    {
        if (!IsBound || _api->GetMouseButtons == null) return MouseButton.None;
        return (MouseButton)_api->GetMouseButtons(_engine);
    }

    public static void GetMouseDeltaWheel(out float dx, out float dy, out float wheel)
    {
        dx = 0.0f; dy = 0.0f; wheel = 0.0f;
        if (!IsBound || _api->GetMouseDeltaWheel == null) return;
        float lx = 0.0f, ly = 0.0f, lw = 0.0f;
        _api->GetMouseDeltaWheel(_engine, &lx, &ly, &lw);
        dx = lx; dy = ly; wheel = lw;
    }

    public static void GetViewportSize(out uint width, out uint height)
    {
        width = 1280; height = 720;
        if (!IsBound || _api->GetViewportSize == null) return;
        uint w = 1280, h = 720;
        _api->GetViewportSize(_engine, &w, &h);
        width = w; height = h;
    }

    public static bool ScreenToGroundPlane3D(float screenX, float screenY, float planeY, out Vec3d worldPos)
    {
        worldPos = default;
        if (!IsBound || _api->ScreenToGroundPlane3D == null) return false;
        Vec3d p;
        bool ok = _api->ScreenToGroundPlane3D(_engine, screenX, screenY, planeY, &p) != 0;
        worldPos = p;
        return ok;
    }

    public static bool ArmyConfigure(in ArmyConfig cfg)
    {
        if (!IsBound || _api->ArmyConfigure == null) return false;
        ArmyConfig copy = cfg;
        return _api->ArmyConfigure(_engine, &copy) != 0;
    }

    public static bool ArmyRegisterArchetype(ushort archetypeId, in UnitArchetype arch)
    {
        if (!IsBound || _api->ArmyRegisterArchetype == null) return false;
        UnitArchetype copy = arch;
        return _api->ArmyRegisterArchetype(_engine, archetypeId, &copy) != 0;
    }

    public static void ArmyClear(bool clearTerrain = false)
    {
        if (IsBound && _api->ArmyClear != null) _api->ArmyClear(_engine, clearTerrain ? 1 : 0);
    }

    public static uint ArmySpawnUnit(in ArmyUnitDesc desc)
    {
        if (!IsBound || _api->ArmySpawnUnit == null) return 0;
        ArmyUnitDesc copy = desc;
        return _api->ArmySpawnUnit(_engine, &copy);
    }

    public static uint ArmyPaintBrush(in BrushPaintDesc brush)
    {
        if (!IsBound || _api->ArmyPaintBrush == null) return 0;
        BrushPaintDesc copy = brush;
        return _api->ArmyPaintBrush(_engine, &copy);
    }

    public static uint ArmyEraseBrush(float centerX, float centerZ, float radius, int teamFilter = -1)
    {
        if (!IsBound || _api->ArmyEraseBrush == null) return 0;
        return _api->ArmyEraseBrush(_engine, centerX, centerZ, radius, teamFilter);
    }

    public static uint ArmySelectRect(float minX, float minZ, float maxX, float maxZ, int teamFilter = -1, bool additive = false)
    {
        if (!IsBound || _api->ArmySelectRect == null) return 0;
        return _api->ArmySelectRect(_engine, minX, minZ, maxX, maxZ, teamFilter, additive ? 1 : 0);
    }

    public static uint ArmyMoveSelected(float dx, float dz, bool clampDeployZone = false)
    {
        if (!IsBound || _api->ArmyMoveSelected == null) return 0;
        return _api->ArmyMoveSelected(_engine, dx, dz, clampDeployZone ? 1 : 0);
    }

    public static uint ArmySetSelectedOrder(ArmyOrder order)
    {
        if (!IsBound || _api->ArmySetSelectedOrder == null) return 0;
        return _api->ArmySetSelectedOrder(_engine, (byte)order);
    }

    public static uint ArmySetOrderInRadius(float centerX, float centerZ, float radius, int teamFilter, ArmyOrder order)
    {
        if (!IsBound || _api->ArmySetOrderInRadius == null) return 0;
        return _api->ArmySetOrderInRadius(_engine, centerX, centerZ, radius, teamFilter, (byte)order);
    }

    public static uint ArmySnapshotUnits(int teamFilter, bool selectedOnly, Span<ArmyUnitSnapshot> buffer)
    {
        if (!IsBound || _api->ArmySnapshotUnits == null) return 0;
        if (buffer.IsEmpty)
        {
            return _api->ArmySnapshotUnits(_engine, teamFilter, selectedOnly ? 1 : 0, null, 0);
        }
        fixed (ArmyUnitSnapshot* p = buffer)
        {
            return _api->ArmySnapshotUnits(_engine, teamFilter, selectedOnly ? 1 : 0, p, (uint)buffer.Length);
        }
    }

    public static bool ArmySetBattleRunning(bool running)
        => IsBound && _api->ArmySetBattleRunning != null && _api->ArmySetBattleRunning(_engine, running ? 1 : 0) != 0;

    public static bool ArmySetTimeScale(float timeScale)
        => IsBound && _api->ArmySetTimeScale != null && _api->ArmySetTimeScale(_engine, timeScale) != 0;

    public static ArmyStats ArmyGetStats()
    {
        if (!IsBound || _api->ArmyGetStats == null) return default;
        ArmyStats s;
        _api->ArmyGetStats(_engine, &s);
        return s;
    }

    public static bool ArmyPaintTerrain(float centerX, float centerZ, float radius, TerrainCellType cellType)
        => IsBound && _api->ArmyPaintTerrain != null &&
           _api->ArmyPaintTerrain(_engine, centerX, centerZ, radius, (byte)cellType) != 0;

    public static TerrainCellType ArmyGetTerrainAt(float worldX, float worldZ)
    {
        if (!IsBound || _api->ArmyGetTerrainAt == null) return TerrainCellType.Plain;
        return (TerrainCellType)_api->ArmyGetTerrainAt(_engine, worldX, worldZ);
    }

    public static bool ArmyGetTerrainGrid(Span<byte> cells, out uint cols, out uint rows)
    {
        cols = 0; rows = 0;
        if (!IsBound || _api->ArmyGetTerrainGrid == null) return false;
        uint c = 0, r = 0;
        if (cells.IsEmpty)
        {
            _api->ArmyGetTerrainGrid(_engine, null, 0, &c, &r);
            cols = c; rows = r;
            return false;
        }
        fixed (byte* p = cells)
        {
            bool ok = _api->ArmyGetTerrainGrid(_engine, p, (uint)cells.Length, &c, &r) != 0;
            cols = c; rows = r;
            return ok;
        }
    }

    public static bool ArmySetTerrainGrid(ReadOnlySpan<byte> cells, uint cols, uint rows)
    {
        if (!IsBound || _api->ArmySetTerrainGrid == null || cells.Length < cols * rows) return false;
        fixed (byte* p = cells)
        {
            return _api->ArmySetTerrainGrid(_engine, p, cols, rows) != 0;
        }
    }

    public static bool ArmySetTeamMultipliers(byte team, float hpMult, float dmgMult, float speedMult, float goldMult)
        => IsBound && _api->ArmySetTeamMultipliers != null &&
           _api->ArmySetTeamMultipliers(_engine, team, hpMult, dmgMult, speedMult, goldMult) != 0;

    // ABI v8: Voxel Worlds, MeshInstancer3D, Skeletal Animation, Environment3D, Pixel-Perfect 2D & JobSystem
    public static bool VoxelConfigure(in VoxelConfig cfg)
    {
        if (!IsBound || _api->VoxelConfigure == null) return false;
        VoxelConfig copy = cfg;
        return _api->VoxelConfigure(_engine, &copy) != 0;
    }

    public static bool VoxelRegisterBlock(ushort blockId, in VoxelBlockDef def)
    {
        if (!IsBound || _api->VoxelRegisterBlock == null) return false;
        VoxelBlockDef copy = def;
        return _api->VoxelRegisterBlock(_engine, blockId, &copy) != 0;
    }

    public static bool VoxelSetBlock(int x, int y, int z, ushort blockId)
        => IsBound && _api->VoxelSetBlock != null && _api->VoxelSetBlock(_engine, x, y, z, blockId) != 0;

    public static ushort VoxelGetBlock(int x, int y, int z)
        => (IsBound && _api->VoxelGetBlock != null) ? _api->VoxelGetBlock(_engine, x, y, z) : (ushort)0;

    public static uint VoxelFillBox(int minX, int minY, int minZ, int maxX, int maxY, int maxZ, ushort blockId)
        => (IsBound && _api->VoxelFillBox != null) ? _api->VoxelFillBox(_engine, minX, minY, minZ, maxX, maxY, maxZ, blockId) : 0u;

    public static uint VoxelGenerateTerrain(int minCx, int maxCx, int minCz, int maxCz, uint seed = 1337u, int baseHeight = 8, float amplitude = 6.0f)
        => (IsBound && _api->VoxelGenerateTerrain != null)
            ? _api->VoxelGenerateTerrain(_engine, minCx, maxCx, minCz, maxCz, seed, baseHeight, amplitude)
            : 0u;

    public static bool VoxelRaycast(Vec3d origin, Vec3 dir, float maxDist, out VoxelHit hit)
    {
        hit = default;
        if (!IsBound || _api->VoxelRaycast == null) return false;
        VoxelHit h = default;
        bool ok = _api->VoxelRaycast(_engine, origin, dir, maxDist, &h) != 0;
        hit = h;
        return ok && h.Hit != 0;
    }

    public static void VoxelClear()
    {
        if (IsBound && _api->VoxelClear != null) _api->VoxelClear(_engine);
    }

    public static VoxelStats VoxelGetStats()
    {
        if (!IsBound || _api->VoxelGetStats == null) return default;
        VoxelStats s;
        _api->VoxelGetStats(_engine, &s);
        return s;
    }

    public static uint VoxelRebuildDirty(uint maxChunks = 0)
        => (IsBound && _api->VoxelRebuildDirty != null) ? _api->VoxelRebuildDirty(_engine, maxChunks) : 0u;

    public static uint InstancerCreateGroup(in InstancerGroupDesc desc)
    {
        if (!IsBound || _api->InstancerCreateGroup == null) return 0u;
        InstancerGroupDesc copy = desc;
        return _api->InstancerCreateGroup(_engine, &copy);
    }

    public static void InstancerDestroyGroup(uint groupId)
    {
        if (IsBound && _api->InstancerDestroyGroup != null) _api->InstancerDestroyGroup(_engine, groupId);
    }

    public static bool InstancerSetInstances(uint groupId, ReadOnlySpan<InstanceTransform3D> instances)
    {
        if (!IsBound || _api->InstancerSetInstances == null) return false;
        if (instances.IsEmpty)
        {
            return _api->InstancerSetInstances(_engine, groupId, null, 0) != 0;
        }
        fixed (InstanceTransform3D* p = instances)
        {
            return _api->InstancerSetInstances(_engine, groupId, p, (uint)instances.Length) != 0;
        }
    }

    public static void InstancerClearGroup(uint groupId)
    {
        if (IsBound && _api->InstancerClearGroup != null) _api->InstancerClearGroup(_engine, groupId);
    }

    public static InstancerStats InstancerGetStats()
    {
        if (!IsBound || _api->InstancerGetStats == null) return default;
        InstancerStats s;
        _api->InstancerGetStats(_engine, &s);
        return s;
    }

    public static bool SkeletonAttach(ulong entityId, ReadOnlySpan<BoneDesc> bones)
    {
        if (!IsBound || _api->SkeletonAttach == null || bones.IsEmpty) return false;
        fixed (BoneDesc* p = bones)
        {
            return _api->SkeletonAttach(_engine, entityId, p, (uint)bones.Length) != 0;
        }
    }

    public static uint SkeletonAddClip(ulong entityId, string clipName, float durationSec, bool loop, ReadOnlySpan<BoneKeyframe> keys)
    {
        if (!IsBound || _api->SkeletonAddClip == null || string.IsNullOrEmpty(clipName)) return 0u;
        byte[] utf8 = ToNullUtf8(clipName);
        fixed (byte* pName = utf8)
        fixed (BoneKeyframe* pKeys = keys)
        {
            return _api->SkeletonAddClip(_engine, entityId, pName, durationSec, loop ? 1 : 0, pKeys, (uint)keys.Length);
        }
    }

    public static bool SkeletonPlayClip(ulong entityId, string clipName, float blendTimeSec = 0.2f, float speed = 1.0f)
    {
        if (!IsBound || _api->SkeletonPlayClip == null || string.IsNullOrEmpty(clipName)) return false;
        byte[] utf8 = ToNullUtf8(clipName);
        fixed (byte* pName = utf8)
        {
            return _api->SkeletonPlayClip(_engine, entityId, pName, blendTimeSec, speed) != 0;
        }
    }

    public static bool SkeletonGetBoneWorld(ulong entityId, uint boneIndex, out Transform3D tx)
    {
        tx = default;
        if (!IsBound || _api->SkeletonGetBoneWorld == null) return false;
        Transform3D t;
        bool ok = _api->SkeletonGetBoneWorld(_engine, entityId, boneIndex, &t) != 0;
        tx = t;
        return ok;
    }

    public static string SkeletonGetActiveClip(ulong entityId)
    {
        if (!IsBound || _api->SkeletonGetActiveClip == null) return string.Empty;
        byte[] buf = new byte[128];
        fixed (byte* p = buf)
        {
            if (_api->SkeletonGetActiveClip(_engine, entityId, p, (uint)buf.Length) == 0) return string.Empty;
            int len = Array.IndexOf(buf, (byte)0);
            return Encoding.UTF8.GetString(buf, 0, len >= 0 ? len : buf.Length);
        }
    }

    public static bool SetEnvironment3D(in Environment3D env)
    {
        if (!IsBound || _api->SetEnvironment3D == null) return false;
        Environment3D copy = env;
        return _api->SetEnvironment3D(_engine, &copy) != 0;
    }

    public static Environment3D GetEnvironment3D()
    {
        if (!IsBound || _api->GetEnvironment3D == null) return Environment3D.Default;
        Environment3D env;
        _api->GetEnvironment3D(_engine, &env);
        return env;
    }

    public static bool SetPixelArtConfig2D(in PixelArtConfig2D cfg)
    {
        if (!IsBound || _api->SetPixelArtConfig2D == null) return false;
        PixelArtConfig2D copy = cfg;
        return _api->SetPixelArtConfig2D(_engine, &copy) != 0;
    }

    public static PixelArtConfig2D GetPixelArtConfig2D()
    {
        if (!IsBound || _api->GetPixelArtConfig2D == null) return PixelArtConfig2D.Default;
        PixelArtConfig2D cfg;
        _api->GetPixelArtConfig2D(_engine, &cfg);
        return cfg;
    }

    public static JobStats GetJobStats()
    {
        if (!IsBound || _api->GetJobStats == null) return default;
        JobStats s;
        _api->GetJobStats(_engine, &s);
        return s;
    }

    public static bool SetEntityLod3D(ulong entityId, uint lod1MeshId, float lod1Distance, float maxDrawDistance)
        => IsBound && _api->SetEntityLod3D != null &&
           _api->SetEntityLod3D(_engine, entityId, lod1MeshId, lod1Distance, maxDrawDistance) != 0;

    // ABI v9: GPU Skinning Bind, Nav3D A*/Flow Fields, 3D Atmosphere Quality, .ovox Persistence
    public static bool SkeletonBindMeshSkin(ulong entityId, uint meshId)
        => IsBound && _api->SkeletonBindMeshSkin != null && _api->SkeletonBindMeshSkin(_engine, entityId, meshId) != 0;

    public static uint SkeletonGetBoneCount(ulong entityId)
        => (IsBound && _api->SkeletonGetBoneCount != null) ? _api->SkeletonGetBoneCount(_engine, entityId) : 0u;

    public static bool Nav3DConfigure(in NavConfig3D cfg)
    {
        if (!IsBound || _api->Nav3DConfigure == null) return false;
        NavConfig3D copy = cfg;
        return _api->Nav3DConfigure(_engine, &copy) != 0;
    }

    public static bool Nav3DBake()
        => IsBound && _api->Nav3DBake != null && _api->Nav3DBake(_engine) != 0;

    public static uint Nav3DFindPath(Vec3d start, Vec3d goal, Span<Vec3d> outPoints)
    {
        if (!IsBound || _api->Nav3DFindPath == null || outPoints.IsEmpty) return 0u;
        fixed (Vec3d* p = outPoints)
        {
            return _api->Nav3DFindPath(_engine, start, goal, p, (uint)outPoints.Length);
        }
    }

    public static bool Nav3DBuildFlowField(float goalX, float goalZ)
        => IsBound && _api->Nav3DBuildFlowField != null && _api->Nav3DBuildFlowField(_engine, goalX, goalZ) != 0;

    public static bool Nav3DSampleFlow(float worldX, float worldZ, out Vec2 dir)
    {
        dir = default;
        if (!IsBound || _api->Nav3DSampleFlow == null) return false;
        Vec2 d;
        bool ok = _api->Nav3DSampleFlow(_engine, worldX, worldZ, &d) != 0;
        dir = d;
        return ok;
    }

    public static NavStats3D Nav3DGetStats()
    {
        if (!IsBound || _api->Nav3DGetStats == null) return default;
        NavStats3D s;
        _api->Nav3DGetStats(_engine, &s);
        return s;
    }

    public static bool SetAtmosphereQuality3D(in AtmosphereQuality3D cfg)
    {
        if (!IsBound || _api->SetAtmosphereQuality3D == null) return false;
        AtmosphereQuality3D copy = cfg;
        return _api->SetAtmosphereQuality3D(_engine, &copy) != 0;
    }

    public static AtmosphereQuality3D GetAtmosphereQuality3D()
    {
        if (!IsBound || _api->GetAtmosphereQuality3D == null) return AtmosphereQuality3D.Default;
        AtmosphereQuality3D cfg;
        _api->GetAtmosphereQuality3D(_engine, &cfg);
        return cfg;
    }

    public static bool VoxelSaveFile(string pathUtf8)
    {
        if (!IsBound || _api->VoxelSaveFile == null || string.IsNullOrWhiteSpace(pathUtf8)) return false;
        byte[] utf8 = ToNullUtf8(pathUtf8);
        fixed (byte* p = utf8) return _api->VoxelSaveFile(_engine, p) != 0;
    }

    public static bool VoxelLoadFile(string pathUtf8)
    {
        if (!IsBound || _api->VoxelLoadFile == null || string.IsNullOrWhiteSpace(pathUtf8)) return false;
        byte[] utf8 = ToNullUtf8(pathUtf8);
        fixed (byte* p = utf8) return _api->VoxelLoadFile(_engine, p) != 0;
    }

    // ABI v10: Action Physics, Huge 3D Map, Dynamic Texture Filtering/Swapping & Agent Bridge
    public static int FireBallisticRay3D(Vec3d origin, Vec3 dir, float initialVelocity, float massKg, float maxDistance, Span<BallisticHit3D> outHits, uint layerMask = 0xFFFFFFFFu)
    {
        if (!IsBound || _api->FireBallisticRay3D == null) return 0;
        if (outHits.IsEmpty)
        {
            return (int)_api->FireBallisticRay3D(_engine, origin, dir, initialVelocity, massKg, maxDistance, layerMask, null, 0);
        }
        fixed (BallisticHit3D* p = outHits)
        {
            return (int)_api->FireBallisticRay3D(_engine, origin, dir, initialVelocity, massKg, maxDistance, layerMask, p, (uint)outHits.Length);
        }
    }

    public static uint ApplyRadialExplosion3D(in ExplosionDesc3D desc)
    {
        if (!IsBound || _api->ApplyRadialExplosion3D == null) return 0;
        ExplosionDesc3D copy = desc;
        return _api->ApplyRadialExplosion3D(_engine, &copy);
    }

    public static bool SetVehicleTuning3D(ulong entityId, in VehicleTuning3D tuning)
    {
        if (!IsBound || _api->SetVehicleTuning3D == null) return false;
        VehicleTuning3D copy = tuning;
        return _api->SetVehicleTuning3D(_engine, entityId, &copy) != 0;
    }

    public static bool GetVehicleTuning3D(ulong entityId, out VehicleTuning3D tuning)
    {
        tuning = default;
        if (!IsBound || _api->GetVehicleTuning3D == null) return false;
        VehicleTuning3D t;
        bool ok = _api->GetVehicleTuning3D(_engine, entityId, &t) != 0;
        tuning = t;
        return ok;
    }

    public static bool ApplyRagdollLimbHit3D(ulong entityId, RagdollLimbZone3D zone, Vec3 impulse)
        => IsBound && _api->ApplyRagdollLimbHit3D != null &&
           _api->ApplyRagdollLimbHit3D(_engine, entityId, (uint)zone, impulse) != 0;

    public static bool HugeMapConfigure3D(in HugeMapConfig3D cfg)
    {
        if (!IsBound || _api->HugeMapConfigure3D == null) return false;
        HugeMapConfig3D copy = cfg;
        return _api->HugeMapConfigure3D(_engine, &copy) != 0;
    }

    public static HugeMapConfig3D HugeMapGetConfig3D()
    {
        if (!IsBound || _api->HugeMapGetConfig3D == null) return HugeMapConfig3D.Default;
        HugeMapConfig3D c;
        _api->HugeMapGetConfig3D(_engine, &c);
        return c;
    }

    public static HugeMapStats3D HugeMapGetStats3D()
    {
        if (!IsBound || _api->HugeMapGetStats3D == null) return default;
        HugeMapStats3D s;
        _api->HugeMapGetStats3D(_engine, &s);
        return s;
    }

    public static float HugeMapSampleBiomeHeight3D(double worldX, double worldZ, out HugeMapBiome3D biome)
    {
        biome = HugeMapBiome3D.Plains;
        if (!IsBound || _api->HugeMapSampleBiomeHeight3D == null) return 0.0f;
        uint b = 1;
        float h = _api->HugeMapSampleBiomeHeight3D(_engine, worldX, worldZ, &b);
        biome = (HugeMapBiome3D)b;
        return h;
    }

    public static bool HugeMapTeleportKm3D(double kmX, double kmZ, float heightOffset = 20.0f)
        => IsBound && _api->HugeMapTeleportKm3D != null &&
           _api->HugeMapTeleportKm3D(_engine, kmX, kmZ, heightOffset) != 0;

    public static bool SetGlobalTextureFilter(in TextureSamplerConfig cfg)
    {
        if (!IsBound || _api->SetGlobalTextureFilter == null) return false;
        TextureSamplerConfig copy = cfg;
        return _api->SetGlobalTextureFilter(_engine, &copy) != 0;
    }

    public static TextureSamplerConfig GetGlobalTextureFilter()
    {
        if (!IsBound || _api->GetGlobalTextureFilter == null) return TextureSamplerConfig.Default;
        TextureSamplerConfig c;
        _api->GetGlobalTextureFilter(_engine, &c);
        return c;
    }

    public static bool SetTextureSamplerConfig(uint textureId, in TextureSamplerConfig cfg)
    {
        if (!IsBound || _api->SetTextureSamplerConfig == null) return false;
        TextureSamplerConfig copy = cfg;
        return _api->SetTextureSamplerConfig(_engine, textureId, &copy) != 0;
    }

    public static bool SwapTextureRgba8(uint textureId, uint width, uint height, ReadOnlySpan<byte> pixelsRgba8)
    {
        if (!IsBound || _api->SwapTextureRgba8 == null || pixelsRgba8.Length < width * height * 4) return false;
        fixed (byte* p = pixelsRgba8) return _api->SwapTextureRgba8(_engine, textureId, width, height, p) != 0;
    }

    public static bool SwapTexturePng(uint textureId, string pngPathUtf8)
    {
        if (!IsBound || _api->SwapTexturePng == null || string.IsNullOrWhiteSpace(pngPathUtf8)) return false;
        byte[] utf8 = ToNullUtf8(pngPathUtf8);
        fixed (byte* p = utf8) return _api->SwapTexturePng(_engine, textureId, p) != 0;
    }

    public static TextureStats GetTextureStats()
    {
        if (!IsBound || _api->GetTextureStats == null) return default;
        TextureStats s;
        _api->GetTextureStats(_engine, &s);
        return s;
    }

    public static bool CaptureViewportPng(string pngPathUtf8)
    {
        if (!IsBound || _api->CaptureViewportPng == null || string.IsNullOrWhiteSpace(pngPathUtf8)) return false;
        byte[] utf8 = ToNullUtf8(pngPathUtf8);
        fixed (byte* p = utf8) return _api->CaptureViewportPng(_engine, p) != 0;
    }

    public static string ExportSceneJson()
    {
        if (!IsBound || _api->ExportSceneJson == null) return "{}";
        uint len = _api->ExportSceneJson(_engine, null, 0);
        byte[] buf = new byte[len + 4];
        fixed (byte* p = buf)
        {
            uint written = _api->ExportSceneJson(_engine, p, (uint)buf.Length);
            return Encoding.UTF8.GetString(buf, 0, (int)Math.Min(written, (uint)(buf.Length - 1)));
        }
    }

    public static string ExecAgentJson(string cmdJson)
    {
        if (!IsBound || _api->ExecAgentJson == null || string.IsNullOrWhiteSpace(cmdJson)) return "{\"ok\":false}";
        byte[] cmdUtf8 = ToNullUtf8(cmdJson);
        byte[] outBuf = new byte[32768];
        fixed (byte* pc = cmdUtf8)
        fixed (byte* po = outBuf)
        {
            uint len = _api->ExecAgentJson(_engine, pc, po, (uint)outBuf.Length);
            int n = (int)Math.Min(len, (uint)(outBuf.Length - 1));
            return Encoding.UTF8.GetString(outBuf, 0, n);
        }
    }

    [System.Runtime.InteropServices.DllImport("osmium_core", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
    private static extern void osmium_engine_set_cursor_locked(nint engine, int locked);

    [System.Runtime.InteropServices.DllImport("osmium_core", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
    private static extern int osmium_engine_load_native_script(nint engine, byte* scriptLibPathUtf8);

    [System.Runtime.InteropServices.DllImport("osmium_core", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
    private static extern int osmium_engine_reload_native_script(nint engine);

    [System.Runtime.InteropServices.DllImport("osmium_core", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
    private static extern void osmium_engine_unload_native_script(nint engine);

    [System.Runtime.InteropServices.DllImport("osmium_core", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
    private static extern int osmium_skeleton_set_bone_override(
        nint engine, ulong entity, uint boneIndex,
        float posX, float posY, float posZ,
        float pitchRad, float yawRad, float rollRad);

    [System.Runtime.InteropServices.DllImport("osmium_core", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
    private static extern void osmium_skeleton_clear_bone_overrides(nint engine, ulong entity);

    [System.Runtime.InteropServices.DllImport("osmium_core", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
    private static extern uint osmium_decal_spawn_3d(
        nint engine,
        double posX, double posY, double posZ,
        float normX, float normY, float normZ,
        float halfX, float halfY, float halfZ,
        byte r, byte g, byte b, byte a,
        uint kind, float lifetimeSec);

    [System.Runtime.InteropServices.DllImport("osmium_core", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
    private static extern void osmium_decal_clear_3d(nint engine);

    [System.Runtime.InteropServices.DllImport("osmium_core", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
    private static extern uint osmium_decal_count_3d(nint engine);

    [System.Runtime.InteropServices.DllImport("osmium_core", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
    private static extern int osmium_instancer_set_lod2(
        nint engine, uint groupId, uint lod2MeshId, float lod2Distance, float hysteresisMeters);

    [System.Runtime.InteropServices.DllImport("osmium_core", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
    private static extern int osmium_world_stream_async_stats(
        nint engine, out uint pendingJobs, out uint readyQueue, out uint cachedChunks, out uint totalCompleted);

    public static bool SkeletonSetBoneOverride(ulong entityId, uint boneIndex, Vec3 posOffset, float pitchRad, float yawRad, float rollRad)
    {
        if (!IsBound || entityId == 0) return false;
        try
        {
            return osmium_skeleton_set_bone_override(_engine, entityId, boneIndex,
                posOffset.X, posOffset.Y, posOffset.Z, pitchRad, yawRad, rollRad) != 0;
        }
        catch { return false; }
    }

    public static void SkeletonClearBoneOverrides(ulong entityId)
    {
        if (!IsBound || entityId == 0) return;
        try { osmium_skeleton_clear_bone_overrides(_engine, entityId); } catch { }
    }

    /// <summary>
    /// Spawns a GPU-projected 3D decal (bullet crater, explosion scorch, splatter, tire skid) aligned to the given surface normal.
    /// </summary>
    public static uint SpawnDecal3D(
        Vec3d worldPosition,
        Vec3 surfaceNormal,
        Vec3 halfExtents,
        ColorRgba8 tint,
        DecalKind3D kind = DecalKind3D.BulletHole,
        float lifetimeSec = 0.0f)
    {
        if (!IsBound) return 0u;
        try
        {
            return osmium_decal_spawn_3d(_engine,
                worldPosition.X, worldPosition.Y, worldPosition.Z,
                surfaceNormal.X, surfaceNormal.Y, surfaceNormal.Z,
                halfExtents.X, halfExtents.Y, halfExtents.Z,
                tint.R, tint.G, tint.B, tint.A,
                (uint)kind, lifetimeSec);
        }
        catch { return 0u; }
    }

    public static void ClearDecals3D()
    {
        if (!IsBound) return;
        try { osmium_decal_clear_3d(_engine); } catch { }
    }

    public static uint ActiveDecalCount3D()
    {
        if (!IsBound) return 0u;
        try { return osmium_decal_count_3d(_engine); } catch { return 0u; }
    }

    public static bool SetInstancerLod2(uint groupId, uint lod2MeshId, float lod2Distance, float hysteresisMeters = 3.0f)
    {
        if (!IsBound || groupId == 0) return false;
        try { return osmium_instancer_set_lod2(_engine, groupId, lod2MeshId, lod2Distance, hysteresisMeters) != 0; }
        catch { return false; }
    }

    public static AsyncStreamStats3D GetAsyncStreamStats3D()
    {
        if (!IsBound) return default;
        try
        {
            if (osmium_world_stream_async_stats(_engine, out uint p, out uint r, out uint c, out uint t) != 0)
                return new AsyncStreamStats3D(p, r, c, t);
        }
        catch { }
        return default;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int PostMessageW(nint hWnd, uint msg, nint wParam, nint lParam);

    public static void SetCursorLocked(bool locked)
    {
        if (IsBound)
        {
            try { osmium_engine_set_cursor_locked(_engine, locked ? 1 : 0); } catch { }
        }
    }

    public static bool LoadNativeScript(string scriptLibPathUtf8)
    {
        if (!IsBound || string.IsNullOrWhiteSpace(scriptLibPathUtf8)) return false;
        try
        {
            byte[] utf8 = ToNullUtf8(scriptLibPathUtf8);
            fixed (byte* p = utf8)
            {
                return osmium_engine_load_native_script(_engine, p) != 0;
            }
        }
        catch { return false; }
    }

    public static bool ReloadNativeScript()
    {
        if (!IsBound) return false;
        try { return osmium_engine_reload_native_script(_engine) != 0; }
        catch { return false; }
    }

    public static void UnloadNativeScript()
    {
        if (!IsBound) return;
        try { osmium_engine_unload_native_script(_engine); } catch { }
    }

    public static void RequestExit()
    {
        try
        {
            var hwnd = System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
            if (hwnd != nint.Zero)
            {
                PostMessageW(hwnd, 0x0010u /* WM_CLOSE */, nint.Zero, nint.Zero);
                return;
            }
        }
        catch { }
        Environment.Exit(0);
    }

    private static byte[] ToNullUtf8(string s)
    {
        int count = Encoding.UTF8.GetByteCount(s);
        byte[] bytes = new byte[count + 1];
        Encoding.UTF8.GetBytes(s, bytes);
        bytes[count] = 0;
        return bytes;
    }
}

public enum DecalKind3D : uint
{
    BulletHole = 0,
    ScorchMark = 1,
    Splatter = 2,
    TireSkid = 3,
    Generic = 4,
}

public readonly record struct AsyncStreamStats3D(
    uint PendingJobs,
    uint ReadyQueue,
    uint CachedChunks,
    uint TotalCompleted);

public abstract class OsmiumScript
{
    public ulong EntityId { get; internal set; }

    public Entity Entity => new(EntityId);

    public Transform2D Transform
    {
        get => World.GetTransform(EntityId);
        set => World.SetTransform(EntityId, in value);
    }

    public Vec2 Position
    {
        get => Transform.Position;
        set
        {
            var tx = Transform;
            tx.Position = value;
            Transform = tx;
        }
    }

    public RigidBody2D RigidBody
    {
        get => World.GetRigidBody(EntityId, out _);
        set => World.SetRigidBody(EntityId, in value);
    }

    public Sprite2D Sprite
    {
        get => World.GetSprite(EntityId, out _);
        set => World.SetSprite(EntityId, in value);
    }

    public SpriteAnim2D SpriteAnim
    {
        get => World.GetSpriteAnim(EntityId, out _);
        set => World.SetSpriteAnim(EntityId, in value);
    }

    public Transform3D Transform3D
    {
        get => World.GetTransform3D(EntityId, out _);
        set => World.SetTransform3D(EntityId, in value);
    }

    public Vec3d Position3D
    {
        get => Transform3D.WorldPosition;
        set
        {
            var tx = Transform3D;
            tx.WorldPosition = value;
            Transform3D = tx;
        }
    }

    public RigidBody3D RigidBody3D
    {
        get => World.GetRigidBody3D(EntityId, out _);
        set => World.AttachRigidBody3D(EntityId, in value);
    }

    public Character3D Character3D
    {
        get => World.GetCharacter3D(EntityId, out _);
        set => World.AttachCharacter3D(EntityId, in value);
    }

    public MeshRenderer3D Mesh3D
    {
        get => World.GetMesh3D(EntityId, out _);
        set => World.AttachMesh3D(EntityId, in value);
    }

    public bool IsKeyDown(KeyCode key) => World.IsKeyDown(key);
    public void Log(string msg) => World.Log(msg);

    public virtual void OnStart() { }
    public virtual void OnFixedUpdate(float dt) { }
    public virtual void OnUpdate(float dt) { }
    public virtual void OnCollisionEnter2D(Collision2D hit) { }
    public virtual void OnCollisionExit2D(Collision2D hit) { }
    public virtual void OnTriggerEnter2D(Collision2D hit) { }
    public virtual void OnTriggerExit2D(Collision2D hit) { }
    public virtual void OnCollisionEnter3D(Collision3D hit) { }
    public virtual void OnCollisionExit3D(Collision3D hit) { }
    public virtual void OnTriggerEnter3D(Collision3D hit) { }
    public virtual void OnTriggerExit3D(Collision3D hit) { }
    public virtual void OnConstraintBreak3D(Collision3D hit) { }
}
