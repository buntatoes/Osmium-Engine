using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Osmium.Sdk;

public enum GraphicsBackend : byte
{
    Auto = 0,
    Vulkan = 1,
    D3D11 = 2,
}

[Flags]
public enum GamepadButtons : uint
{
    None = 0,
    DPadUp = 0x0001u,
    DPadDown = 0x0002u,
    DPadLeft = 0x0004u,
    DPadRight = 0x0008u,
    Start = 0x0010u,
    Back = 0x0020u,
    LeftThumb = 0x0040u,
    RightThumb = 0x0080u,
    LeftShoulder = 0x0100u,
    RightShoulder = 0x0200u,
    A = 0x1000u,
    B = 0x2000u,
    X = 0x4000u,
    Y = 0x8000u,
}

public enum GamepadKind : byte
{
    None = 0,
    Xbox = 1,
    Ps5DualSense = 2,
    Ps4DualShock4 = 3,
    GenericHid = 4,
}

[Flags]
public enum MouseButton : byte
{
    None = 0,
    Left = 0x01,
    Right = 0x02,
    Middle = 0x04,
}

public enum KeyCode : int
{
    None = 0,
    Tab = 9,
    Shift = 16,
    Ctrl = 17,
    Alt = 18,
    Enter = 13,
    Escape = 27,
    Space = 32,
    Left = 37,
    Up = 38,
    Right = 39,
    Down = 40,
    D0 = 48,
    D1 = 49,
    D2 = 50,
    D3 = 51,
    D4 = 52,
    D5 = 53,
    D6 = 54,
    D7 = 55,
    D8 = 56,
    D9 = 57,
    A = 65,
    B = 66,
    C = 67,
    D = 68,
    E = 69,
    F = 70,
    G = 71,
    H = 72,
    M = 77,
    P = 80,
    Q = 81,
    R = 82,
    S = 83,
    T = 84,
    U = 85,
    V = 86,
    W = 87,
    X = 88,
    Y = 89,
    Z = 90,
    F5 = 116,
    F9 = 120,
    Tilde = 192,
    OpenBracket = 219,
    CloseBracket = 221,
}

public enum SceneMode : uint
{
    Mode2D = 0,
    Mode3D = 1,
}

public enum SurfaceType3D : byte
{
    Asphalt = 0,
    Dirt = 1,
    Grass = 2,
    Wood = 3,
    Metal = 4,
    Water = 5,
}

public enum PrimitiveMesh3D : uint
{
    Box = 0,
    Sphere = 1,
    Plane = 2,
    Capsule = 3,
    Cylinder = 4,
    Ramp = 5,
    Cone = 6,
    Pyramid = 7,
    Octahedron = 8,
}

public enum ShapeType3D : byte
{
    Box = 0,
    Sphere = 1,
    Capsule = 2,
    ConvexHull = 3,
    Mesh = 4,
    HeightField = 5,
}

public enum MotionType3D : byte
{
    Static = 0,
    Kinematic = 1,
    Dynamic = 2,
}

public enum Camera3DMode : uint
{
    Free = 0,
    Orbit = 1,
    ThirdPersonSpring = 2,
    VehicleChase = 3,
    Isometric = 4,
    TopDown = 5,
}

public enum ArmyOrder : byte
{
    March = 0,
    Hold = 1,
    Charge = 2,
    Skirmish = 3,
    FlankLeft = 4,
    FlankRight = 5,
}

public enum TerrainCellType : byte
{
    Plain = 0,
    Wall = 1,
    Mud = 2,
    HighGround = 3,
    Water = 4,
}

public enum BattleOutcome : byte
{
    None = 0,
    Team0Win = 1,
    Team1Win = 2,
    Draw = 3,
}

public enum ConstraintKind3D : uint
{
    Fixed = 0,
    Hinge = 1,
    Cone = 2,
    SixDof = 3,
}

public enum RagdollMode3D : uint
{
    Kinematic = 0,
    ActiveStagger = 1,
    FullRagdoll = 2,
    GettingUp = 3,
}

public enum GizmoMode3D : uint
{
    None = 0,
    Translate = 1,
    Rotate = 2,
    Scale = 3,
}

[StructLayout(LayoutKind.Sequential)]
public struct Vec2
{
    public float X;
    public float Y;

    public Vec2(float x, float y)
    {
        X = x;
        Y = y;
    }
}

[StructLayout(LayoutKind.Sequential)]
public struct OsmiumRect
{
    public float X;
    public float Y;
    public float W;
    public float H;
}

[StructLayout(LayoutKind.Sequential)]
public struct ColorRgba8
{
    public byte R;
    public byte G;
    public byte B;
    public byte A;

    public ColorRgba8(byte r, byte g, byte b, byte a = 255)
    {
        R = r;
        G = g;
        B = b;
        A = a;
    }
}

[StructLayout(LayoutKind.Sequential)]
public struct Transform2D
{
    public Vec2 Position;
    public Vec2 Scale;
    public float RotationRad;
    public float ZBias;
}

[StructLayout(LayoutKind.Sequential)]
public struct PointLight2D
{
    public ColorRgba8 Color;
    public float Intensity;
    public float Radius;
    public float Falloff;
    public Vec2 Offset;
    public byte Enabled;
    public byte Reserved0;
    public byte Reserved1;
    public byte Reserved2;

    public static PointLight2D Default => new()
    {
        Color = new ColorRgba8(255, 220, 160, 255),
        Intensity = 1.5f,
        Radius = 4.0f,
        Falloff = 1.5f,
        Offset = default,
        Enabled = 1,
    };
}

[StructLayout(LayoutKind.Sequential)]
public struct LightingConfig2D
{
    public ColorRgba8 AmbientColor;
    public float AmbientIntensity;
    public float BloomThreshold;
    public float BloomIntensity;
    public byte LightingEnabled;
    public byte BloomEnabled;
    public byte Reserved0;
    public byte Reserved1;

    public static LightingConfig2D Default => new()
    {
        AmbientColor = new ColorRgba8(255, 255, 255, 255),
        AmbientIntensity = 1.0f,
        BloomThreshold = 0.85f,
        BloomIntensity = 0.45f,
        LightingEnabled = 0,
        BloomEnabled = 0,
    };
}

[StructLayout(LayoutKind.Sequential)]
public struct PhysicsFilter2D
{
    public uint Layer;
    public uint Mask;
    public byte IsOneWay;
    public byte Reserved0;
    public byte Reserved1;
    public byte Reserved2;

    public static PhysicsFilter2D Default => new()
    {
        Layer = 1u,
        Mask = 0xFFFFFFFFu,
        IsOneWay = 0,
    };
}

[StructLayout(LayoutKind.Sequential)]
public struct RaycastHit2D
{
    public ulong Entity;
    public Vec2 Point;
    public Vec2 Normal;
    public float Distance;
    public float Fraction;
    public byte Hit;
    public byte IsTrigger;
    public byte Reserved0;
    public byte Reserved1;
    public byte Reserved2;
    public byte Reserved3;
    public byte Reserved4;
    public byte Reserved5;
}

[StructLayout(LayoutKind.Sequential)]
public struct Sprite2D
{
    public OsmiumRect UvRect;
    public Vec2 Size;
    public Vec2 Pivot;
    public ColorRgba8 Color;
    public uint TextureId;
    public int SortOrder;
    public byte FlipX;
    public byte FlipY;
    public byte Visible;
    public byte Reserved;
}

[StructLayout(LayoutKind.Sequential)]
public struct RigidBody2D
{
    public Vec2 Velocity;
    public Vec2 HalfExtents;
    public float Restitution;
    public float GravityScale;
    public byte IsStatic;
    public byte IsTrigger;
    public byte UseCircle;
    public byte Reserved;
}

[StructLayout(LayoutKind.Sequential)]
public struct Camera2D
{
    public Vec2 Position;
    public float Zoom;
    public float RotationRad;
    public ColorRgba8 ClearColor;

    public readonly Vec2 ScreenToWorld(float screenX, float screenY, float viewportWidth, float viewportHeight)
    {
        float w = MathF.Max(viewportWidth, 1.0f);
        float h = MathF.Max(viewportHeight, 1.0f);
        float aspect = w / h;
        float halfH = 5.0f / MathF.Max(Zoom, 0.05f);
        float halfW = halfH * aspect;

        float ndcX = (screenX / w) * 2.0f - 1.0f;
        float ndcY = (screenY / h) * 2.0f - 1.0f;

        float dx = ndcX * halfW;
        float dy = -ndcY * halfH;

        float c = MathF.Cos(RotationRad);
        float s = MathF.Sin(RotationRad);
        return new Vec2(
            Position.X + dx * c - dy * s,
            Position.Y + dx * s + dy * c);
    }

    public static bool SetFollow(ulong targetEntityId, float smoothSpeed = 6.0f, Vec2 offset = default, float shakeIntensity = 0.0f, float shakeDecay = 3.0f)
        => World.SetCameraFollow(new CameraFollow2D
        {
            Target = targetEntityId,
            SmoothSpeed = smoothSpeed,
            ShakeIntensity = shakeIntensity,
            ShakeDecay = shakeDecay,
            Offset = offset,
        });

    public static bool SetFollow(in CameraFollow2D follow) => World.SetCameraFollow(in follow);

    public static CameraFollow2D GetFollow(out bool exists) => World.GetCameraFollow(out exists);

    public static void AddShake(float intensity, float decay = 3.0f) => World.AddCameraShake(intensity, decay);
}

[StructLayout(LayoutKind.Sequential)]
public struct CollisionEvent2D
{
    public ulong EntityA;
    public ulong EntityB;
    public Vec2 Normal;
    public float Penetration;
    public byte IsTrigger;
    public byte IsExit;
    private byte _r0, _r1;
}

public enum AudioBusId : uint
{
    Master = 0,
    Music = 1,
    Sfx = 2,
    Ui = 3,
}

public enum EaseKind : uint
{
    Linear = 0,
    InQuad = 1,
    OutQuad = 2,
    InOutQuad = 3,
    InCubic = 4,
    OutCubic = 5,
    InOutCubic = 6,
    InOutSine = 7,
    OutBack = 8,
    OutBounce = 9,
}

public enum TweenTarget : uint
{
    PositionX = 0,
    PositionY = 1,
    ScaleX = 2,
    ScaleY = 3,
    Rotation = 4,
    SpriteAlpha = 5,
    LightIntensity = 6,
    CameraZoom = 7,
    PositionXY = 8,
    ScaleXY = 9,
}

[StructLayout(LayoutKind.Sequential)]
public struct TweenDesc2D
{
    public uint Target;
    public uint Ease;
    public float FromA;
    public float FromB;
    public float ToA;
    public float ToB;
    public float Duration;
    public float Delay;
    public byte Loop;
    public byte PingPong;
    public byte UseCurrentStart;
    private byte _reserved;
}

[StructLayout(LayoutKind.Sequential)]
public struct SpriteAnim2D
{
    public uint FrameCount;
    public uint CurrentFrame;
    public uint Cols;
    public uint Rows;
    public float Fps;
    public float Timer;
    public int Playing;
    private uint _reserved;
}

[StructLayout(LayoutKind.Sequential)]
public struct Tilemap2D
{
    public uint Cols;
    public uint Rows;
    public float TileSize;
    public uint TextureId;
    public uint AtlasCols;
    public uint AtlasRows;
    public int SortOrder;
    public byte Visible;
    private byte _r0, _r1, _r2;
}

[StructLayout(LayoutKind.Sequential)]
public struct GamepadState
{
    public byte Connected;
    public GamepadKind Kind;
    private byte _r1, _r2;
    public uint Buttons;
    public float LeftX;
    public float LeftY;
    public float RightX;
    public float RightY;
    public float LeftTrigger;
    public float RightTrigger;

    public readonly bool IsConnected => Connected != 0;
    public readonly bool IsButtonDown(GamepadButtons button) => (Buttons & (uint)button) != 0;
}

[StructLayout(LayoutKind.Sequential)]
public struct CameraFollow2D
{
    public ulong Target;
    public float SmoothSpeed;
    public float ShakeIntensity;
    public float ShakeDecay;
    public Vec2 Offset;
    private uint _reserved;
}

[StructLayout(LayoutKind.Sequential)]
public struct Parallax2D
{
    public float FactorX;
    public float FactorY;
}

[StructLayout(LayoutKind.Sequential)]
public struct ParticleEmitter2D
{
    public float Rate;
    public float Lifetime;
    public float SpeedMin;
    public float SpeedMax;
    public float AngleRad;
    public float SpreadRad;
    public float SizeStart;
    public float SizeEnd;
    public float GravityY;
    public ColorRgba8 ColorStart;
    public ColorRgba8 ColorEnd;
    public uint TextureId;
    public int SortOrder;
    public uint MaxParticles;
    public byte Emitting;
    private byte _r0, _r1, _r2;
}

[StructLayout(LayoutKind.Sequential)]
public struct AnimState2D
{
    public uint StartFrame;
    public uint FrameCount;
    public uint Cols;
    public uint Rows;
    public float Fps;
    public byte Loop;
    private byte _r0, _r1, _r2;
}

[StructLayout(LayoutKind.Sequential)]
public struct FrameStats
{
    public ulong FrameIndex;
    public double FrameTimeMs;
    public double SimTimeMs;
    public double RenderTimeMs;
    public uint EntityCount;
    public uint SpriteDrawCalls;
    public uint SpriteInstances;
    public uint BackendVulkan;
    public byte ValidationActive;
    public byte IsPlaying;
    public byte BackendD3D11;
    private byte _r0, _r1, _r2, _r3, _r4;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct EntityInfo
{
    public ulong Id;
    public fixed byte NameBytes[64];
    public byte HasSprite;
    public byte HasRigidBody;
    public byte HasScript;
    public byte Active;
    public byte HasAnim;
    public byte HasTilemap;
    public byte HasParticles;
    public byte HasParallax;
    public Transform2D Transform;

    public string GetName()
    {
        fixed (byte* ptr = NameBytes)
        {
            return Marshal.PtrToStringUTF8((nint)ptr) ?? string.Empty;
        }
    }
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ViewportDesc
{
    public nint ParentHwnd;
    public uint Width;
    public uint Height;
    public byte* TitleUtf8;
    public byte EnableValidation;
    public byte Headless;
    public GraphicsBackend GraphicsBackend;
    private fixed byte _reserved[5];
}

[StructLayout(LayoutKind.Sequential)]
public struct Vec3
{
    public float X;
    public float Y;
    public float Z;

    public Vec3(float x, float y, float z)
    {
        X = x;
        Y = y;
        Z = z;
    }

    public static Vec3 Zero => new(0.0f, 0.0f, 0.0f);
    public static Vec3 One => new(1.0f, 1.0f, 1.0f);
    public static Vec3 UnitY => new(0.0f, 1.0f, 0.0f);

    public float LengthSquared => X * X + Y * Y + Z * Z;
    public float Length => MathF.Sqrt(LengthSquared);

    public Vec3 Normalized()
    {
        float len = Length;
        return len > 1e-6f ? new Vec3(X / len, Y / len, Z / len) : Zero;
    }

    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3 operator -(Vec3 a) => new(-a.X, -a.Y, -a.Z);
    public static Vec3 operator *(Vec3 a, float s) => new(a.X * s, a.Y * s, a.Z * s);
    public static Vec3 operator *(float s, Vec3 a) => new(a.X * s, a.Y * s, a.Z * s);
}

[StructLayout(LayoutKind.Sequential)]
public struct Vec3d
{
    public double X;
    public double Y;
    public double Z;

    public Vec3d(double x, double y, double z)
    {
        X = x;
        Y = y;
        Z = z;
    }

    public static Vec3d Zero => new(0.0, 0.0, 0.0);

    public Vec3 ToVec3() => new((float)X, (float)Y, (float)Z);

    public double DistanceTo(Vec3d other)
    {
        double dx = X - other.X;
        double dy = Y - other.Y;
        double dz = Z - other.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    public static Vec3d operator +(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3d operator +(Vec3d a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3d operator -(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3d operator -(Vec3d a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
}

[StructLayout(LayoutKind.Sequential)]
public struct Vec4
{
    public float X;
    public float Y;
    public float Z;
    public float W;

    public Vec4(float x, float y, float z, float w)
    {
        X = x;
        Y = y;
        Z = z;
        W = w;
    }
}

[StructLayout(LayoutKind.Sequential)]
public struct Quat
{
    public float X;
    public float Y;
    public float Z;
    public float W;

    public Quat(float x, float y, float z, float w)
    {
        X = x;
        Y = y;
        Z = z;
        W = w;
    }

    public static Quat Identity => new(0.0f, 0.0f, 0.0f, 1.0f);

    public static Quat FromAxisAngle(Vec3 axis, float radians)
    {
        Vec3 n = axis.Normalized();
        float half = radians * 0.5f;
        float s = MathF.Sin(half);
        return new Quat(n.X * s, n.Y * s, n.Z * s, MathF.Cos(half));
    }

    public static Quat FromEulerDeg(float pitchDeg, float yawDeg, float rollDeg)
    {
        const float deg2Rad = MathF.PI / 180.0f;
        float px = pitchDeg * deg2Rad * 0.5f;
        float py = yawDeg * deg2Rad * 0.5f;
        float pz = rollDeg * deg2Rad * 0.5f;
        float sx = MathF.Sin(px), cx = MathF.Cos(px);
        float sy = MathF.Sin(py), cy = MathF.Cos(py);
        float sz = MathF.Sin(pz), cz = MathF.Cos(pz);
        return new Quat(
            sx * cy * cz + cx * sy * sz,
            cx * sy * cz - sx * cy * sz,
            cx * cy * sz + sx * sy * cz,
            cx * cy * cz - sx * sy * sz);
    }

    public Vec3 Rotate(Vec3 v)
    {
        float ux = X, uy = Y, uz = Z, s = W;
        float dotUv = ux * v.X + uy * v.Y + uz * v.Z;
        float dotUu = ux * ux + uy * uy + uz * uz;
        Vec3 cross = new(
            uy * v.Z - uz * v.Y,
            uz * v.X - ux * v.Z,
            ux * v.Y - uy * v.X);
        float c0 = 2.0f * dotUv;
        float c1 = s * s - dotUu;
        float c2 = 2.0f * s;
        return new Vec3(
            c0 * ux + c1 * v.X + c2 * cross.X,
            c0 * uy + c1 * v.Y + c2 * cross.Y,
            c0 * uz + c1 * v.Z + c2 * cross.Z);
    }
}

[StructLayout(LayoutKind.Sequential)]
public struct Transform3D
{
    public Vec3d WorldPosition;
    public Quat Rotation;
    public Vec3 Scale;
    public float Pad0;

    public static Transform3D Default => new()
    {
        WorldPosition = Vec3d.Zero,
        Rotation = Quat.Identity,
        Scale = Vec3.One,
        Pad0 = 0.0f,
    };
}

[StructLayout(LayoutKind.Sequential)]
public struct Camera3D
{
    public Vec3d Position;
    public Vec3d OrbitTarget;
    public float YawRad;
    public float PitchRad;
    public float FovYDeg;
    public float NearZ;
    public float FarZ;
    public float OrbitDistance;
    public float Exposure;
    public float FogStart;
    public float FogDensity;
    public float SpringArmRadius;
    public uint Mode;
    public ColorRgba8 SkyZenith;
    public ColorRgba8 SkyHorizon;
    public ColorRgba8 FogColor;

    public static Camera3D Default => new()
    {
        Position = new Vec3d(0.0, 6.0, 14.0),
        OrbitTarget = Vec3d.Zero,
        YawRad = 0.0f,
        PitchRad = -0.25f,
        FovYDeg = 60.0f,
        NearZ = 0.1f,
        FarZ = 6000.0f,
        OrbitDistance = 12.0f,
        Exposure = 1.0f,
        FogStart = 120.0f,
        FogDensity = 0.0012f,
        SpringArmRadius = 0.3f,
        Mode = (uint)Camera3DMode.Free,
        SkyZenith = new ColorRgba8(58, 128, 214, 255),
        SkyHorizon = new ColorRgba8(186, 215, 244, 255),
        FogColor = new ColorRgba8(178, 206, 232, 255),
    };
}

[StructLayout(LayoutKind.Sequential)]
public struct MaterialPbr
{
    public ColorRgba8 BaseColor;
    public ColorRgba8 EmissiveColor;
    public float Metallic;
    public float Roughness;
    public float EmissiveIntensity;
    public float AlphaCutoff;
    public float UvScaleX;
    public float UvScaleY;
    public uint AlbedoTex;
    public uint NormalTex;
    public uint MetallicRoughnessTex;
    public uint EmissiveTex;
    public byte SurfaceType;
    public byte DoubleSided;
    public byte AlphaMode;
    public byte Reserved;

    public static MaterialPbr Default => new()
    {
        BaseColor = new ColorRgba8(210, 210, 210, 255),
        EmissiveColor = new ColorRgba8(0, 0, 0, 255),
        Metallic = 0.0f,
        Roughness = 0.65f,
        EmissiveIntensity = 0.0f,
        AlphaCutoff = 0.5f,
        UvScaleX = 1.0f,
        UvScaleY = 1.0f,
        SurfaceType = (byte)SurfaceType3D.Asphalt,
    };
}

[StructLayout(LayoutKind.Sequential)]
public struct MeshRenderer3D
{
    public uint MeshId;
    public MaterialPbr Material;
    public byte CastShadows;
    public byte ReceiveShadows;
    public byte Visible;
    public byte UseSkinning;
}

[StructLayout(LayoutKind.Sequential)]
public struct DirectionalLight3D
{
    public Vec3 Direction;
    public float Intensity;
    public ColorRgba8 Color;
    public ColorRgba8 AmbientColor;
    public float AmbientIntensity;
    public float ShadowBias;
    public float ShadowDistance;
    public byte ShadowsEnabled;
    public byte CascadeCount;
    public byte Reserved0;
    public byte Reserved1;
}

[StructLayout(LayoutKind.Sequential)]
public struct PointLight3D
{
    public Vec3 Offset;
    public ColorRgba8 Color;
    public float Intensity;
    public float Radius;
    public float SpotInnerDeg;
    public float SpotOuterDeg;
    public byte IsSpot;
    public byte Enabled;
    public byte CastShadows;
    public byte Reserved;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct TerrainChunk3D
{
    public int ChunkX;
    public int ChunkZ;
    public uint GridSize;
    public float CellMeters;
    public float HeightScale;
    public float LayerUvScale;
    public uint SplatMapTex;
    public fixed uint LayerAlbedoTex[4];
    public fixed uint LayerNormalTex[4];
    public uint Flags;
}

[StructLayout(LayoutKind.Sequential)]
public struct RigidBody3D
{
    public byte Shape;
    public byte MotionType;
    public byte IsTrigger;
    public byte UseCcd;
    public byte LockRotX;
    public byte LockRotY;
    public byte LockRotZ;
    public byte SurfaceType;
    public Vec3 HalfExtents;
    public float Radius;
    public float Height;
    public float Mass;
    public float Friction;
    public float Restitution;
    public float LinearDamping;
    public float AngularDamping;
    public uint LayerMask;
}

[StructLayout(LayoutKind.Sequential)]
public struct Character3D
{
    public float Radius;
    public float Height;
    public float MaxSlopeDeg;
    public float StepUp;
    public float GravityScale;
    public Vec3 GroundNormal;
    public Vec3 Velocity;
    public byte IsGrounded;
    public byte IsCrouching;
    public byte Reserved0;
    public byte Reserved1;
}

[StructLayout(LayoutKind.Sequential)]
public struct WaterVolume3D
{
    public double SurfaceY;
    public Vec3 HalfExtents;
    public float Buoyancy;
    public float LinearDrag;
    public float AngularDrag;
    public Vec3 FlowVelocity;
    public uint Enabled;
}

[StructLayout(LayoutKind.Sequential)]
public struct Constraint3DDesc
{
    public ulong EntityA;
    public ulong EntityB;
    public Vec3 LocalAnchorA;
    public Vec3 LocalAnchorB;
    public uint Kind;
    public float BreakForce;
    public float BreakTorque;
    public uint Flags;
}

[StructLayout(LayoutKind.Sequential)]
public struct CollisionEvent3D
{
    public ulong EntityA;
    public ulong EntityB;
    public Vec3d ContactPoint;
    public Vec3 Normal;
    public float Impulse;
    public byte IsTrigger;
    public byte IsExit;
    public byte IsBreak;
    public byte SurfaceType;
    public uint Pad;
}

[StructLayout(LayoutKind.Sequential)]
public struct RaycastHit3D
{
    public ulong Entity;
    public Vec3d Point;
    public Vec3 Normal;
    public float Distance;
    public float Fraction;
    public byte Hit;
    public byte IsTrigger;
    public byte SurfaceType;
    public byte Reserved;
}

[StructLayout(LayoutKind.Sequential)]
public struct VehicleDesc3D
{
    public Vec3 ChassisHalfExtents;
    public float Mass;
    public float MaxEngineTorque;
    public float MaxRpm;
    public float MaxSteerDeg;
    public float SuspensionMin;
    public float SuspensionMax;
    public float SuspensionFreq;
    public float SuspensionDamping;
    public float WheelRadius;
    public float WheelWidth;
    public float TireGrip;
    public float Wheelbase;
    public float TrackWidth;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VehicleState3D
{
    public float SpeedMps;
    public float EngineRpm;
    public float SteerAngle;
    public fixed float WheelSpinRad[4];
    public fixed float WheelSuspLen[4];
    public int CurrentGear;
    public fixed byte WheelGrounded[4];
    public fixed byte WheelSurface[4];
}

[StructLayout(LayoutKind.Sequential)]
public struct RagdollDesc3D
{
    public float TotalMass;
    public float MotorStiffness;
    public float MotorDamping;
    public float MaxTorque;
    public float StumbleImpulseThreshold;
    public float GetUpDelaySec;
}

[StructLayout(LayoutKind.Sequential)]
public struct RagdollState3D
{
    public Vec3d CenterOfMass;
    public uint Mode;
    public float BalanceError;
}

[StructLayout(LayoutKind.Sequential)]
public struct WorldStats3D
{
    public Vec3d CameraWorldPos;
    public uint ActiveCells;
    public uint LoadedMeshes;
    public uint PhysicsBodies3D;
    public uint ActiveVehicles;
    public uint ActiveRagdolls;
    public uint BrokenConstraints;
    public uint DrawCalls3D;
    public uint Triangles3D;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct EntityInfo3D
{
    public ulong Id;
    public ulong ParentId;
    public Transform3D Transform;
    public fixed byte NameBytes[64];
    public byte Active;
    public byte HasMesh3D;
    public byte HasRigidBody3D;
    public byte HasCharacter3D;
    public byte HasVehicle3D;
    public byte HasRagdoll3D;
    public byte HasLight3D;
    public byte HasWater3D;
    public byte HasTerrain3D;
    public byte HasScript;
    public fixed byte Reserved[6];

    public string GetName()
    {
        fixed (byte* ptr = NameBytes)
        {
            return Marshal.PtrToStringUTF8((nint)ptr) ?? string.Empty;
        }
    }
}

[StructLayout(LayoutKind.Sequential)]
public struct Gizmo3DState
{
    public uint Mode;
    public uint HoveredAxis;
    public uint ActiveAxis;
    public float SnapStep;
    public byte DrawColliders;
    public byte DrawGrid;
    public byte DrawRagdolls;
    public byte LocalSpace;
}

[StructLayout(LayoutKind.Sequential)]
public struct UnitArchetype
{
    public uint MeshId;
    public Vec3 Scale;
    public ColorRgba8 Team0Color;
    public ColorRgba8 Team1Color;
    public float MaxHp;
    public float Armor;
    public float MoveSpeed;
    public float Radius;
    public float Mass;
    public float AttackDamage;
    public float AttackRange;
    public float AttackCooldown;
    public float KnockbackForce;
    public float ProjectileSpeed;
    public float ProjectileArc;
    public float SplashRadius;
    public float AggroRange;
    public uint GoldBounty;
    public uint RecruitCost;
    public byte IsRanged;
    public byte PierceCount;
    private byte _r0, _r1;
}

[StructLayout(LayoutKind.Sequential)]
public struct ArmyUnitDesc
{
    public float X;
    public float Z;
    public float FacingRad;
    public uint GroupId;
    public ushort ArchetypeId;
    public byte Team;
    public byte Order;
}

[StructLayout(LayoutKind.Sequential)]
public struct ArmyUnitSnapshot
{
    public uint UnitId;
    public uint GroupId;
    public float X;
    public float Y;
    public float Z;
    public float Vx;
    public float Vz;
    public float FacingRad;
    public float Hp;
    public float MaxHp;
    public ushort ArchetypeId;
    public byte Team;
    public byte Order;
    public byte Alive;
    public byte Selected;
    private byte _r0, _r1;
}

[StructLayout(LayoutKind.Sequential)]
public struct ArmyConfig
{
    public float FieldHalfW;
    public float FieldHalfH;
    public float DeployMinX;
    public float DeployMaxX;
    public uint MaxUnits;
    public uint MaxProjectiles;
    public float GridCellSize;
    public float SeparationStrength;
    public float PressurePushScale;
    public float TimeScale;
    public uint TerrainCols;
    public uint TerrainRows;

    public static ArmyConfig Default => new()
    {
        FieldHalfW = 100.0f,
        FieldHalfH = 64.0f,
        DeployMinX = -96.0f,
        DeployMaxX = -6.0f,
        MaxUnits = 40000,
        MaxProjectiles = 16384,
        GridCellSize = 2.0f,
        SeparationStrength = 14.0f,
        PressurePushScale = 0.65f,
        TimeScale = 1.0f,
        TerrainCols = 64,
        TerrainRows = 48,
    };
}

[StructLayout(LayoutKind.Sequential)]
public struct ArmyStats
{
    public ulong Team0GoldEarned;
    public ulong Team1GoldEarned;
    public uint Team0Alive;
    public uint Team1Alive;
    public uint Team0TotalSpawned;
    public uint Team1TotalSpawned;
    public uint Team0Kills;
    public uint Team1Kills;
    public uint ActiveProjectiles;
    public uint SelectedCount;
    public float BattleTimeSec;
    public byte BattleRunning;
    public byte BattleOutcome;
    private byte _r0, _r1;
}

[StructLayout(LayoutKind.Sequential)]
public struct BrushPaintDesc
{
    public float CenterX;
    public float CenterZ;
    public float Radius;
    public float Spacing;
    public uint GroupId;
    public uint MaxToSpawn;
    public ushort ArchetypeId;
    public byte Team;
    public byte Order;
    public byte RespectDeployZone;
    private byte _r0, _r1, _r2;
}

public enum WeatherKind3D : byte
{
    Clear = 0,
    Overcast = 1,
    Rain = 2,
    Snow = 3,
    Fog = 4,
}

public enum PalettePreset2D : uint
{
    None = 0,
    GameBoy = 1,
    WarmRetro = 2,
    CoolCrt = 3,
}

[StructLayout(LayoutKind.Sequential)]
public struct VoxelConfig
{
    public float VoxelSize;
    public int RenderDistanceChunks;
    public uint MaxChunks;
    public uint MaxRebuildsPerFrame;
    public byte EnablePhysics;
    public byte EnableAo;
    public byte CastShadows;
    private byte _reserved;
    public float AoStrength;

    public static VoxelConfig Default => new()
    {
        VoxelSize = 1.0f,
        RenderDistanceChunks = 8,
        MaxChunks = 4096,
        MaxRebuildsPerFrame = 8,
        EnablePhysics = 1,
        EnableAo = 1,
        CastShadows = 1,
        AoStrength = 0.55f,
    };
}

[StructLayout(LayoutKind.Sequential)]
public struct VoxelBlockDef
{
    public ColorRgba8 Color;
    public ColorRgba8 Emissive;
    public float Metallic;
    public float Roughness;
    public byte Solid;
    public byte Transparent;
    private byte _r0, _r1;
}

[StructLayout(LayoutKind.Sequential)]
public struct VoxelHit
{
    public int Bx;
    public int By;
    public int Bz;
    public int PlaceX;
    public int PlaceY;
    public int PlaceZ;
    public Vec3 Normal;
    public float Distance;
    public ushort BlockId;
    public byte Hit;
    private byte _reserved;
}

[StructLayout(LayoutKind.Sequential)]
public struct VoxelStats
{
    public uint LoadedChunks;
    public uint DirtyChunks;
    public uint TotalSolidVoxels;
    public uint MeshTriangles;
    public uint PhysicsChunks;
    public uint LastRebuildCount;
}

[StructLayout(LayoutKind.Sequential)]
public struct InstanceTransform3D
{
    public Vec3d Position;
    public Quat Rotation;
    public Vec3 Scale;
    public ColorRgba8 Color;
    public float Metallic;
    public float Roughness;

    public static InstanceTransform3D Create(Vec3d pos, Quat rot, Vec3 scale, ColorRgba8 color, float metallic = 0.0f, float roughness = 0.7f) => new()
    {
        Position = pos,
        Rotation = rot,
        Scale = scale,
        Color = color,
        Metallic = metallic,
        Roughness = roughness,
    };
}

[StructLayout(LayoutKind.Sequential)]
public struct InstancerGroupDesc
{
    public uint MeshId;
    public uint Lod1MeshId;
    public float Lod1Distance;
    public float MaxDrawDistance;
    public byte CastShadows;
    public byte DoubleSided;
    public byte FrustumCull;
    private byte _r0, _r1, _r2, _r3, _r4;

    public static InstancerGroupDesc Default(uint meshId) => new()
    {
        MeshId = meshId,
        Lod1MeshId = meshId,
        Lod1Distance = 0.0f,
        MaxDrawDistance = 400.0f,
        CastShadows = 1,
        DoubleSided = 0,
        FrustumCull = 1,
    };
}

[StructLayout(LayoutKind.Sequential)]
public struct InstancerStats
{
    public uint GroupCount;
    public uint TotalInstances;
    public uint VisibleInstances;
    public uint DrawBatches;
}

[StructLayout(LayoutKind.Sequential)]
public struct BoneDesc
{
    public int ParentIndex;
    public Vec3 RestPos;
    public Quat RestRot;
    public Vec3 RestScale;
    public float Length;
}

[StructLayout(LayoutKind.Sequential)]
public struct BoneKeyframe
{
    public uint BoneIndex;
    public float TimeSec;
    public Vec3 Pos;
    public Quat Rot;
    public Vec3 Scale;
}

[StructLayout(LayoutKind.Sequential)]
public struct Environment3D
{
    public float TimeOfDayHours;
    public float DayLengthSec;
    public float WeatherIntensity;
    public float WindX;
    public float WindZ;
    public float FogBaseDensity;
    public float AmbientAoStrength;
    public float ExposureOverride;
    public byte WeatherKind;
    public byte AutoCycle;
    public byte Enabled;
    private byte _r0, _r1, _r2, _r3, _r4;

    public static Environment3D Default => new()
    {
        TimeOfDayHours = 11.0f,
        DayLengthSec = 600.0f,
        WeatherIntensity = 0.0f,
        FogBaseDensity = 0.002f,
        AmbientAoStrength = 0.5f,
        ExposureOverride = 0.0f,
        WeatherKind = (byte)WeatherKind3D.Clear,
        AutoCycle = 0,
        Enabled = 1,
    };
}

[StructLayout(LayoutKind.Sequential)]
public struct PixelArtConfig2D
{
    public uint VirtualWidth;
    public uint VirtualHeight;
    public float CrtScanlineStrength;
    public float CrtCurvature;
    public float CrtVignette;
    public float PalettePosterizeLevels;
    public uint PaletteTintPreset;
    public byte Enabled;
    public byte IntegerScaling;
    public byte SnapCameraToPixel;
    public byte CrtEnabled;
    private uint _reserved;

    public static PixelArtConfig2D Default => new()
    {
        VirtualWidth = 320,
        VirtualHeight = 180,
        CrtScanlineStrength = 0.25f,
        CrtCurvature = 0.08f,
        CrtVignette = 0.22f,
        PalettePosterizeLevels = 0.0f,
        PaletteTintPreset = (uint)PalettePreset2D.None,
        Enabled = 1,
        IntegerScaling = 1,
        SnapCameraToPixel = 1,
        CrtEnabled = 0,
    };
}

[StructLayout(LayoutKind.Sequential)]
public struct JobStats
{
    public uint WorkerThreads;
    public uint JobsDispatched;
    public uint ParallelBatches;
    private uint _reserved;
}

[StructLayout(LayoutKind.Sequential)]
public struct NavConfig3D
{
    public float MinX;
    public float MinZ;
    public float MaxX;
    public float MaxZ;
    public float CellSize;
    public float AgentRadius;
    public float AgentHeight;
    public float MaxStepHeight;
    public float MaxSlopeDeg;
    public byte IncludeVoxels;
    public byte IncludePhysics;
    private byte _r0, _r1;

    public static NavConfig3D Default => new()
    {
        MinX = -64.0f,
        MinZ = -64.0f,
        MaxX = 64.0f,
        MaxZ = 64.0f,
        CellSize = 1.0f,
        AgentRadius = 0.4f,
        AgentHeight = 1.8f,
        MaxStepHeight = 1.15f,
        MaxSlopeDeg = 48.0f,
        IncludeVoxels = 1,
        IncludePhysics = 1,
    };
}

[StructLayout(LayoutKind.Sequential)]
public struct NavStats3D
{
    public uint Cols;
    public uint Rows;
    public uint WalkableCells;
    public uint BlockedCells;
    public uint ActiveFlowFields;
    public float LastBakeMs;
}

[StructLayout(LayoutKind.Sequential)]
public struct AtmosphereQuality3D
{
    public float SsaoRadius;
    public float SsaoStrength;
    public float CloudCoverage;
    public float CloudSpeed;
    public float WeatherParticleDensity;
    public float StarIntensity;
    public byte SsaoEnabled;
    public byte CloudsEnabled;
    public byte WeatherParticlesEnabled;
    public byte StarsEnabled;
    private uint _reserved;

    public static AtmosphereQuality3D Default => new()
    {
        SsaoRadius = 1.15f,
        SsaoStrength = 0.55f,
        CloudCoverage = 0.45f,
        CloudSpeed = 1.0f,
        WeatherParticleDensity = 1.0f,
        StarIntensity = 0.9f,
        SsaoEnabled = 1,
        CloudsEnabled = 1,
        WeatherParticlesEnabled = 1,
        StarsEnabled = 1,
    };
}

public enum RagdollLimbZone3D : uint
{
    Pelvis = 0,
    Chest = 1,
    Head = 2,
    LeftArm = 3,
    RightArm = 4,
    LeftLeg = 5,
    RightLeg = 6,
}

public enum HugeMapBiome3D : uint
{
    Ocean = 0,
    Plains = 1,
    ForestHills = 2,
    Alpine = 3,
    SnowPeaks = 4,
    DesertMesa = 5,
}

public enum TextureFilterMode : uint
{
    Nearest = 0,
    Bilinear = 1,
    Trilinear = 2,
    Aniso4x = 3,
    Aniso8x = 4,
    Aniso16x = 5,
}

public enum TextureAddressMode : uint
{
    Repeat = 0,
    ClampToEdge = 1,
    MirroredRepeat = 2,
}

[StructLayout(LayoutKind.Sequential)]
public struct BallisticHit3D
{
    public ulong Entity;
    public Vec3d Point;
    public Vec3 Normal;
    public float Distance;
    public float RemainingVelocity;
    public float ImpulseApplied;
    public byte SurfaceType;
    public byte Penetrated;
    public byte Ricocheted;
    public byte LimbZone;
    private uint _reserved;
}

[StructLayout(LayoutKind.Sequential)]
public struct ExplosionDesc3D
{
    public Vec3d Center;
    public float Radius;
    public float PeakImpulse;
    public float UpwardLift;
    public float BreakConstraintRadius;
    public uint LayerMask;
    public byte AffectRagdolls;
    public byte AffectVehicles;
    private byte _r0, _r1;

    public static ExplosionDesc3D Default(Vec3d center, float radius = 12.0f, float peakImpulse = 2400.0f) => new()
    {
        Center = center,
        Radius = radius,
        PeakImpulse = peakImpulse,
        UpwardLift = 0.45f,
        BreakConstraintRadius = radius * 0.85f,
        LayerMask = 0xFFFFFFFFu,
        AffectRagdolls = 1,
        AffectVehicles = 1,
    };
}

[StructLayout(LayoutKind.Sequential)]
public struct VehicleTuning3D
{
    public float DownforceCoeff;
    public float DragCoeff;
    public float LateralGripScale;
    public float DriftSlipFactor;
    public float AbsStrength;
    public float TcsStrength;
    public float AvgWheelSlip;
    public float ChassisDamage;

    public static VehicleTuning3D Default => new()
    {
        DownforceCoeff = 1.8f,
        DragCoeff = 0.34f,
        LateralGripScale = 1.0f,
        DriftSlipFactor = 0.42f,
        AbsStrength = 0.85f,
        TcsStrength = 0.75f,
    };
}

[StructLayout(LayoutKind.Sequential)]
public struct HugeMapConfig3D
{
    public float WorldSizeMeters;
    public float CellSizeMeters;
    public float SectorSizeMeters;
    public float NearRingMeters;
    public float MidRingMeters;
    public float FarHlodMeters;
    public float FarClipMeters;
    public uint MaxCellOpsPerFrame;
    public uint BiomeSeed;
    public float TerrainAmplitude;
    public byte Enabled;
    public byte EnableHlodHorizon;
    public byte EnableFloatingOrigin;
    private byte _r0, _r1, _r2, _r3, _r4;

    public static HugeMapConfig3D Default => new()
    {
        WorldSizeMeters = 100000.0f,
        CellSizeMeters = 256.0f,
        SectorSizeMeters = 1024.0f,
        NearRingMeters = 1024.0f,
        MidRingMeters = 4096.0f,
        FarHlodMeters = 22000.0f,
        FarClipMeters = 32000.0f,
        MaxCellOpsPerFrame = 4u,
        BiomeSeed = 1337u,
        TerrainAmplitude = 140.0f,
        Enabled = 1,
        EnableHlodHorizon = 1,
        EnableFloatingOrigin = 1,
    };
}

[StructLayout(LayoutKind.Sequential)]
public struct HugeMapStats3D
{
    public int CurrentSectorX;
    public int CurrentSectorZ;
    public uint OriginShiftCount;
    public uint NearCellsActive;
    public uint MidCellsActive;
    public uint FarHlodTilesActive;
    public uint PendingCellOps;
    public uint CurrentBiomeId;
    public double DistanceFromOriginKm;
    public float CurrentGroundHeight;
    private uint _reserved;
}

[StructLayout(LayoutKind.Sequential)]
public struct TextureSamplerConfig
{
    public uint FilterMode;
    public uint AddressMode;
    public float MipLodBias;
    public float MinLod;
    public float MaxLod;
    public byte GenerateMipmaps;
    private byte _r0, _r1, _r2;

    public static TextureSamplerConfig Default => new()
    {
        FilterMode = (uint)TextureFilterMode.Aniso16x,
        AddressMode = (uint)TextureAddressMode.Repeat,
        MipLodBias = 0.0f,
        MinLod = 0.0f,
        MaxLod = 16.0f,
        GenerateMipmaps = 1,
    };
}

[StructLayout(LayoutKind.Sequential)]
public struct TextureStats
{
    public uint TextureCount;
    public uint SamplerCacheCount;
    public uint TotalMipLevels;
    public uint SwapCount;
    public ulong EstimatedVramBytes;
    public float MaxHwAnisotropy;
    public uint GlobalFilterMode;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct NativeEngineApi
{
    public uint AbiVersion;
    public uint StructSize;

    public delegate* unmanaged[Cdecl]<nint, byte*, ulong> SpawnEntity;
    public delegate* unmanaged[Cdecl]<nint, ulong, void> DestroyEntity;
    public delegate* unmanaged[Cdecl]<nint, byte*, ulong> FindEntityByName;
    public delegate* unmanaged[Cdecl]<nint, EntityInfo*, uint, uint> ListEntities;

    public delegate* unmanaged[Cdecl]<nint, ulong, Transform2D*, int> GetTransform2D;
    public delegate* unmanaged[Cdecl]<nint, ulong, Transform2D*, int> SetTransform2D;

    public delegate* unmanaged[Cdecl]<nint, ulong, Sprite2D*, int> AttachSprite2D;
    public delegate* unmanaged[Cdecl]<nint, ulong, Sprite2D*, int> GetSprite2D;

    public delegate* unmanaged[Cdecl]<nint, ulong, RigidBody2D*, int> AttachRigidBody2D;
    public delegate* unmanaged[Cdecl]<nint, ulong, RigidBody2D*, int> GetRigidBody2D;

    public delegate* unmanaged[Cdecl]<nint, ulong, byte*, int> AttachScript;

    public delegate* unmanaged[Cdecl]<nint, Camera2D*, void> SetCamera2D;
    public delegate* unmanaged[Cdecl]<nint, Camera2D*, void> GetCamera2D;

    public delegate* unmanaged[Cdecl]<nint, uint, uint, byte*, uint> LoadTextureRgba8;
    public delegate* unmanaged[Cdecl]<nint, uint, ColorRgba8, ColorRgba8, uint> CreateCheckerTexture;

    public delegate* unmanaged[Cdecl]<nint, int, int> IsKeyDown;
    public delegate* unmanaged[Cdecl]<nint, float*, float*, void> GetMousePos;

    public delegate* unmanaged[Cdecl]<nint, byte*, byte*, uint, int> ExecCommand;
    public delegate* unmanaged[Cdecl]<nint, int, byte*, void> LogMessage;

    public delegate* unmanaged[Cdecl]<nint, nint, nint, void> SetCollisionCallback;
    public delegate* unmanaged[Cdecl]<nint, ulong, SpriteAnim2D*, int> AttachSpriteAnim;
    public delegate* unmanaged[Cdecl]<nint, ulong, SpriteAnim2D*, int> GetSpriteAnim;
    public delegate* unmanaged[Cdecl]<nint, ulong, SpriteAnim2D*, int> SetSpriteAnim;
    public delegate* unmanaged[Cdecl]<nint, ulong, Tilemap2D*, int*, int> AttachTilemap2D;
    public delegate* unmanaged[Cdecl]<nint, ulong, Tilemap2D*, int> GetTilemap2D;
    public delegate* unmanaged[Cdecl]<nint, ulong, uint, uint, float, uint, int*, int> SetTilemapTiles;
    public delegate* unmanaged[Cdecl]<nint, byte*, uint> LoadAtlas;
    public delegate* unmanaged[Cdecl]<nint, uint, byte*, OsmiumRect*, int> GetAtlasRegion;
    public delegate* unmanaged[Cdecl]<nint, ulong, void> SetSelectedEntity;
    public delegate* unmanaged[Cdecl]<nint, ulong> GetSelectedEntity;
    public delegate* unmanaged[Cdecl]<nint, float, float, float*, float*, void> ScreenToWorld;
    public delegate* unmanaged[Cdecl]<nint, float, float, ulong> PickEntityAtScreen;
    public delegate* unmanaged[Cdecl]<nint, byte*, uint> LoadWav;
    public delegate* unmanaged[Cdecl]<nint, uint, float, float, int, uint> PlaySound;
    public delegate* unmanaged[Cdecl]<nint, uint, void> StopSound;
    public delegate* unmanaged[Cdecl]<nint, void> StopAllSounds;
    public delegate* unmanaged[Cdecl]<nint, uint> ActiveSoundVoices;

    public delegate* unmanaged[Cdecl]<nint, uint, GamepadState*, int> GetGamepad;
    public delegate* unmanaged[Cdecl]<nint, CameraFollow2D*, int> SetCameraFollow;
    public delegate* unmanaged[Cdecl]<nint, CameraFollow2D*, int> GetCameraFollow;
    public delegate* unmanaged[Cdecl]<nint, float, float, void> AddCameraShake;
    public delegate* unmanaged[Cdecl]<nint, ulong, Parallax2D*, int> SetParallax2D;
    public delegate* unmanaged[Cdecl]<nint, ulong, Parallax2D*, int> GetParallax2D;
    public delegate* unmanaged[Cdecl]<nint, ulong, ParticleEmitter2D*, int> AttachParticleEmitter;
    public delegate* unmanaged[Cdecl]<nint, ulong, ParticleEmitter2D*, int> GetParticleEmitter;
    public delegate* unmanaged[Cdecl]<nint, ulong, uint, int> BurstParticles;
    public delegate* unmanaged[Cdecl]<nint, ulong, byte*, AnimState2D*, int> AddAnimState;
    public delegate* unmanaged[Cdecl]<nint, ulong, byte*, int> PlayAnimState;
    public delegate* unmanaged[Cdecl]<nint, ulong, byte*, uint, int> GetAnimState;
    public delegate* unmanaged[Cdecl]<nint, ulong, uint, uint, int, int> SetTilemapTile;
    public delegate* unmanaged[Cdecl]<nint, ulong, uint, uint, int> GetTilemapTile;
    public delegate* unmanaged[Cdecl]<nint, LightingConfig2D*, int> SetLightingConfig;
    public delegate* unmanaged[Cdecl]<nint, LightingConfig2D*, int> GetLightingConfig;
    public delegate* unmanaged[Cdecl]<nint, ulong, PointLight2D*, int> AttachPointLight2D;
    public delegate* unmanaged[Cdecl]<nint, ulong, PointLight2D*, int> GetPointLight2D;
    public delegate* unmanaged[Cdecl]<nint, OsmiumRect, ColorRgba8, int> UiDrawRect;
    public delegate* unmanaged[Cdecl]<nint, OsmiumRect, float, ColorRgba8, ColorRgba8, int> UiDrawBar;
    public delegate* unmanaged[Cdecl]<nint, float, float, float, ColorRgba8, byte*, int> UiDrawText;
    public delegate* unmanaged[Cdecl]<nint, ulong, PhysicsFilter2D*, int> SetPhysicsFilter;
    public delegate* unmanaged[Cdecl]<nint, ulong, PhysicsFilter2D*, int> GetPhysicsFilter;
    public delegate* unmanaged[Cdecl]<nint, Vec2, Vec2, float, uint, RaycastHit2D*, int> Raycast2D;
    public delegate* unmanaged[Cdecl]<nint, Vec2, Vec2, uint, ulong*, uint, uint> OverlapBox2D;

    // ABI v5 additions
    public delegate* unmanaged[Cdecl]<nint, uint, float, float, int, uint, uint> PlaySoundBus;
    public delegate* unmanaged[Cdecl]<nint, uint, float, float, float, float, int, uint, uint> PlaySoundAt;
    public delegate* unmanaged[Cdecl]<nint, uint, float, int, int> SetAudioBus;
    public delegate* unmanaged[Cdecl]<nint, uint, float*, int*, int> GetAudioBus;
    public delegate* unmanaged[Cdecl]<nint, uint, void> StopAudioBus;
    public delegate* unmanaged[Cdecl]<nint, uint, float, float, int> UpdateVoice;
    public delegate* unmanaged[Cdecl]<nint, uint, int, int> SetVoicePaused;
    public delegate* unmanaged[Cdecl]<nint, float, float, int, void> SetAudioListener;

    public delegate* unmanaged[Cdecl]<nint, byte*, int> LoadScene;
    public delegate* unmanaged[Cdecl]<nint, byte*, uint, uint> GetCurrentScene;

    public delegate* unmanaged[Cdecl]<nint, ulong, TweenDesc2D*, uint> CreateTween2D;
    public delegate* unmanaged[Cdecl]<nint, uint, void> StopTween2D;
    public delegate* unmanaged[Cdecl]<nint, ulong, void> StopEntityTweens;
    public delegate* unmanaged[Cdecl]<nint, uint> ActiveTweenCount;

    public delegate* unmanaged[Cdecl]<nint, byte*, uint> LoadPngTexture;

    // ABI v6 additions
    public delegate* unmanaged[Cdecl]<nint, uint, void> SetSceneMode;
    public delegate* unmanaged[Cdecl]<nint, uint> GetSceneMode;

    public delegate* unmanaged[Cdecl]<nint, ulong, ulong, int> SetParent;
    public delegate* unmanaged[Cdecl]<nint, ulong, ulong> GetParent;

    public delegate* unmanaged[Cdecl]<nint, ulong, Transform3D*, int> GetTransform3D;
    public delegate* unmanaged[Cdecl]<nint, ulong, Transform3D*, int> SetTransform3D;

    public delegate* unmanaged[Cdecl]<nint, byte*, uint> LoadMesh;
    public delegate* unmanaged[Cdecl]<nint, uint, uint> CreatePrimitiveMesh;
    public delegate* unmanaged[Cdecl]<nint, ulong, MeshRenderer3D*, int> AttachMesh3D;
    public delegate* unmanaged[Cdecl]<nint, ulong, MeshRenderer3D*, int> GetMesh3D;
    public delegate* unmanaged[Cdecl]<nint, ulong, MaterialPbr*, int> SetMaterial3D;

    public delegate* unmanaged[Cdecl]<nint, Camera3D*, void> SetCamera3D;
    public delegate* unmanaged[Cdecl]<nint, Camera3D*, void> GetCamera3D;
    public delegate* unmanaged[Cdecl]<nint, float, float, Vec3d*, Vec3*, void> ScreenToRay3D;
    public delegate* unmanaged[Cdecl]<nint, float, float, ulong> PickEntityAtScreen3D;

    public delegate* unmanaged[Cdecl]<nint, DirectionalLight3D*, int> SetSunLight3D;
    public delegate* unmanaged[Cdecl]<nint, DirectionalLight3D*, int> GetSunLight3D;
    public delegate* unmanaged[Cdecl]<nint, ulong, PointLight3D*, int> AttachPointLight3D;
    public delegate* unmanaged[Cdecl]<nint, ulong, PointLight3D*, int> GetPointLight3D;

    public delegate* unmanaged[Cdecl]<nint, ulong, TerrainChunk3D*, float*, int> AttachTerrainChunk3D;
    public delegate* unmanaged[Cdecl]<nint, ulong, TerrainChunk3D*, int> GetTerrainChunk3D;

    public delegate* unmanaged[Cdecl]<nint, ulong, RigidBody3D*, int> AttachRigidBody3D;
    public delegate* unmanaged[Cdecl]<nint, ulong, RigidBody3D*, int> GetRigidBody3D;
    public delegate* unmanaged[Cdecl]<nint, ulong, Vec3, int> SetLinearVelocity3D;
    public delegate* unmanaged[Cdecl]<nint, ulong, Vec3, int> AddImpulse3D;

    public delegate* unmanaged[Cdecl]<nint, ulong, Character3D*, int> AttachCharacter3D;
    public delegate* unmanaged[Cdecl]<nint, ulong, Character3D*, int> GetCharacter3D;
    public delegate* unmanaged[Cdecl]<nint, ulong, Vec3, int, float, int> MoveCharacter3D;

    public delegate* unmanaged[Cdecl]<nint, ulong, WaterVolume3D*, int> AttachWaterVolume3D;
    public delegate* unmanaged[Cdecl]<nint, Constraint3DDesc*, ulong> CreateConstraint3D;
    public delegate* unmanaged[Cdecl]<nint, ulong, void> BreakConstraint3D;

    public delegate* unmanaged[Cdecl]<nint, Vec3d, Vec3, float, uint, RaycastHit3D*, int> Raycast3D;
    public delegate* unmanaged[Cdecl]<nint, Vec3d, float, uint, ulong*, uint, uint> OverlapSphere3D;
    public delegate* unmanaged[Cdecl]<nint, nint, nint, void> SetCollisionCallback3D;

    public delegate* unmanaged[Cdecl]<nint, ulong, VehicleDesc3D*, int> AttachVehicle3D;
    public delegate* unmanaged[Cdecl]<nint, ulong, float, float, float, float, int> SetVehicleInput3D;
    public delegate* unmanaged[Cdecl]<nint, ulong, VehicleState3D*, int> GetVehicleState3D;

    public delegate* unmanaged[Cdecl]<nint, ulong, RagdollDesc3D*, int> AttachRagdoll3D;
    public delegate* unmanaged[Cdecl]<nint, ulong, Vec3d, Vec3, int> ApplyRagdollImpulse3D;
    public delegate* unmanaged[Cdecl]<nint, ulong, uint, float, int> SetRagdollMode3D;
    public delegate* unmanaged[Cdecl]<nint, ulong, RagdollState3D*, int> GetRagdollState3D;

    public delegate* unmanaged[Cdecl]<nint, byte*, int> LoadWorldManifest;
    public delegate* unmanaged[Cdecl]<nint, WorldStats3D*, void> GetWorldStats3D;
    public delegate* unmanaged[Cdecl]<nint, EntityInfo3D*, uint, uint> ListEntities3D;
    public delegate* unmanaged[Cdecl]<nint, Gizmo3DState*, void> SetGizmo3DState;
    public delegate* unmanaged[Cdecl]<nint, Gizmo3DState*, void> GetGizmo3DState;
    public delegate* unmanaged[Cdecl]<nint, Vec3d, Vec3d, ColorRgba8, void> DebugDrawLine3D;

    // ABI v7 additions
    public delegate* unmanaged[Cdecl]<nint, byte> GetMouseButtons;
    public delegate* unmanaged[Cdecl]<nint, float*, float*, float*, void> GetMouseDeltaWheel;
    public delegate* unmanaged[Cdecl]<nint, uint*, uint*, void> GetViewportSize;
    public delegate* unmanaged[Cdecl]<nint, float, float, float, Vec3d*, int> ScreenToGroundPlane3D;

    public delegate* unmanaged[Cdecl]<nint, ArmyConfig*, int> ArmyConfigure;
    public delegate* unmanaged[Cdecl]<nint, ushort, UnitArchetype*, int> ArmyRegisterArchetype;
    public delegate* unmanaged[Cdecl]<nint, int, void> ArmyClear;
    public delegate* unmanaged[Cdecl]<nint, ArmyUnitDesc*, uint> ArmySpawnUnit;
    public delegate* unmanaged[Cdecl]<nint, BrushPaintDesc*, uint> ArmyPaintBrush;
    public delegate* unmanaged[Cdecl]<nint, float, float, float, int, uint> ArmyEraseBrush;
    public delegate* unmanaged[Cdecl]<nint, float, float, float, float, int, int, uint> ArmySelectRect;
    public delegate* unmanaged[Cdecl]<nint, float, float, int, uint> ArmyMoveSelected;
    public delegate* unmanaged[Cdecl]<nint, byte, uint> ArmySetSelectedOrder;
    public delegate* unmanaged[Cdecl]<nint, float, float, float, int, byte, uint> ArmySetOrderInRadius;
    public delegate* unmanaged[Cdecl]<nint, int, int, ArmyUnitSnapshot*, uint, uint> ArmySnapshotUnits;
    public delegate* unmanaged[Cdecl]<nint, int, int> ArmySetBattleRunning;
    public delegate* unmanaged[Cdecl]<nint, float, int> ArmySetTimeScale;
    public delegate* unmanaged[Cdecl]<nint, ArmyStats*, void> ArmyGetStats;
    public delegate* unmanaged[Cdecl]<nint, float, float, float, byte, int> ArmyPaintTerrain;
    public delegate* unmanaged[Cdecl]<nint, float, float, byte> ArmyGetTerrainAt;
    public delegate* unmanaged[Cdecl]<nint, byte*, uint, uint*, uint*, int> ArmyGetTerrainGrid;
    public delegate* unmanaged[Cdecl]<nint, byte*, uint, uint, int> ArmySetTerrainGrid;
    public delegate* unmanaged[Cdecl]<nint, byte, float, float, float, float, int> ArmySetTeamMultipliers;

    // ABI v8 additions
    public delegate* unmanaged[Cdecl]<nint, VoxelConfig*, int> VoxelConfigure;
    public delegate* unmanaged[Cdecl]<nint, ushort, VoxelBlockDef*, int> VoxelRegisterBlock;
    public delegate* unmanaged[Cdecl]<nint, int, int, int, ushort, int> VoxelSetBlock;
    public delegate* unmanaged[Cdecl]<nint, int, int, int, ushort> VoxelGetBlock;
    public delegate* unmanaged[Cdecl]<nint, int, int, int, int, int, int, ushort, uint> VoxelFillBox;
    public delegate* unmanaged[Cdecl]<nint, int, int, int, int, uint, int, float, uint> VoxelGenerateTerrain;
    public delegate* unmanaged[Cdecl]<nint, Vec3d, Vec3, float, VoxelHit*, int> VoxelRaycast;
    public delegate* unmanaged[Cdecl]<nint, void> VoxelClear;
    public delegate* unmanaged[Cdecl]<nint, VoxelStats*, void> VoxelGetStats;

    public delegate* unmanaged[Cdecl]<nint, InstancerGroupDesc*, uint> InstancerCreateGroup;
    public delegate* unmanaged[Cdecl]<nint, uint, void> InstancerDestroyGroup;
    public delegate* unmanaged[Cdecl]<nint, uint, InstanceTransform3D*, uint, int> InstancerSetInstances;
    public delegate* unmanaged[Cdecl]<nint, uint, void> InstancerClearGroup;
    public delegate* unmanaged[Cdecl]<nint, InstancerStats*, void> InstancerGetStats;

    public delegate* unmanaged[Cdecl]<nint, ulong, BoneDesc*, uint, int> SkeletonAttach;
    public delegate* unmanaged[Cdecl]<nint, ulong, byte*, float, int, BoneKeyframe*, uint, uint> SkeletonAddClip;
    public delegate* unmanaged[Cdecl]<nint, ulong, byte*, float, float, int> SkeletonPlayClip;
    public delegate* unmanaged[Cdecl]<nint, ulong, uint, Transform3D*, int> SkeletonGetBoneWorld;
    public delegate* unmanaged[Cdecl]<nint, ulong, byte*, uint, int> SkeletonGetActiveClip;

    public delegate* unmanaged[Cdecl]<nint, Environment3D*, int> SetEnvironment3D;
    public delegate* unmanaged[Cdecl]<nint, Environment3D*, int> GetEnvironment3D;

    public delegate* unmanaged[Cdecl]<nint, PixelArtConfig2D*, int> SetPixelArtConfig2D;
    public delegate* unmanaged[Cdecl]<nint, PixelArtConfig2D*, int> GetPixelArtConfig2D;

    public delegate* unmanaged[Cdecl]<nint, JobStats*, void> GetJobStats;
    public delegate* unmanaged[Cdecl]<nint, ulong, uint, float, float, int> SetEntityLod3D;
    public delegate* unmanaged[Cdecl]<nint, uint, uint> VoxelRebuildDirty;

    // ABI v9 additions
    public delegate* unmanaged[Cdecl]<nint, ulong, uint, int> SkeletonBindMeshSkin;
    public delegate* unmanaged[Cdecl]<nint, ulong, uint> SkeletonGetBoneCount;

    public delegate* unmanaged[Cdecl]<nint, NavConfig3D*, int> Nav3DConfigure;
    public delegate* unmanaged[Cdecl]<nint, int> Nav3DBake;
    public delegate* unmanaged[Cdecl]<nint, Vec3d, Vec3d, Vec3d*, uint, uint> Nav3DFindPath;
    public delegate* unmanaged[Cdecl]<nint, float, float, int> Nav3DBuildFlowField;
    public delegate* unmanaged[Cdecl]<nint, float, float, Vec2*, int> Nav3DSampleFlow;
    public delegate* unmanaged[Cdecl]<nint, NavStats3D*, void> Nav3DGetStats;

    public delegate* unmanaged[Cdecl]<nint, AtmosphereQuality3D*, int> SetAtmosphereQuality3D;
    public delegate* unmanaged[Cdecl]<nint, AtmosphereQuality3D*, int> GetAtmosphereQuality3D;

    public delegate* unmanaged[Cdecl]<nint, byte*, int> VoxelSaveFile;
    public delegate* unmanaged[Cdecl]<nint, byte*, int> VoxelLoadFile;

    public delegate* unmanaged[Cdecl]<nint, ulong, uint> SkeletonGetClipCount;
    public delegate* unmanaged[Cdecl]<nint, ulong, uint, byte*, uint, float*, int> SkeletonGetClipName;
    public delegate* unmanaged[Cdecl]<nint, ulong, float, int> SkeletonSetTime;
    public delegate* unmanaged[Cdecl]<nint, ulong, float*, float*, int> SkeletonGetTime;

    // ABI v10 additions
    public delegate* unmanaged[Cdecl]<nint, Vec3d, Vec3, float, float, float, uint, BallisticHit3D*, uint, uint> FireBallisticRay3D;
    public delegate* unmanaged[Cdecl]<nint, ExplosionDesc3D*, uint> ApplyRadialExplosion3D;
    public delegate* unmanaged[Cdecl]<nint, ulong, VehicleTuning3D*, int> SetVehicleTuning3D;
    public delegate* unmanaged[Cdecl]<nint, ulong, VehicleTuning3D*, int> GetVehicleTuning3D;
    public delegate* unmanaged[Cdecl]<nint, ulong, uint, Vec3, int> ApplyRagdollLimbHit3D;

    public delegate* unmanaged[Cdecl]<nint, HugeMapConfig3D*, int> HugeMapConfigure3D;
    public delegate* unmanaged[Cdecl]<nint, HugeMapConfig3D*, int> HugeMapGetConfig3D;
    public delegate* unmanaged[Cdecl]<nint, HugeMapStats3D*, void> HugeMapGetStats3D;
    public delegate* unmanaged[Cdecl]<nint, double, double, uint*, float> HugeMapSampleBiomeHeight3D;
    public delegate* unmanaged[Cdecl]<nint, double, double, float, int> HugeMapTeleportKm3D;

    public delegate* unmanaged[Cdecl]<nint, TextureSamplerConfig*, int> SetGlobalTextureFilter;
    public delegate* unmanaged[Cdecl]<nint, TextureSamplerConfig*, int> GetGlobalTextureFilter;
    public delegate* unmanaged[Cdecl]<nint, uint, TextureSamplerConfig*, int> SetTextureSamplerConfig;
    public delegate* unmanaged[Cdecl]<nint, uint, uint, uint, byte*, int> SwapTextureRgba8;
    public delegate* unmanaged[Cdecl]<nint, uint, byte*, int> SwapTexturePng;
    public delegate* unmanaged[Cdecl]<nint, TextureStats*, void> GetTextureStats;

    public delegate* unmanaged[Cdecl]<nint, byte*, int> CaptureViewportPng;
    public delegate* unmanaged[Cdecl]<nint, byte*, uint, uint> ExportSceneJson;
    public delegate* unmanaged[Cdecl]<nint, byte*, byte*, uint, uint> ExecAgentJson;
}

public static unsafe partial class NativeExports
{
    private const string DllName = "osmium_core";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void LogCallbackDelegate(int level, nint msgUtf8, nint userData);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void CollisionCallbackDelegate(CollisionEvent2D* evt, nint userData);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void CollisionCallback3DDelegate(CollisionEvent3D* evt, nint userData);

    [LibraryImport(DllName)]
    public static partial nint osmium_engine_create(ViewportDesc* desc);

    [LibraryImport(DllName)]
    public static partial void osmium_engine_destroy(nint engine);

    [LibraryImport(DllName)]
    public static partial NativeEngineApi* osmium_engine_api(nint engine);

    [LibraryImport(DllName)]
    public static partial nint osmium_engine_viewport_hwnd(nint engine);

    [LibraryImport(DllName)]
    public static partial void osmium_engine_resize(nint engine, uint width, uint height);

    [LibraryImport(DllName)]
    public static partial void osmium_engine_set_playing(nint engine, int playing);

    [LibraryImport(DllName)]
    public static partial int osmium_engine_is_playing(nint engine);

    [LibraryImport(DllName)]
    public static partial int osmium_engine_should_close(nint engine);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int osmium_engine_load_scene_file(nint engine, string oscenePathUtf8);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int osmium_engine_load_managed_host(nint engine, string hostDllPathUtf8, string? scriptsDllPathUtf8);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int osmium_engine_reload_scripts(nint engine, string scriptsDllPathUtf8);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int osmium_engine_load_native_script(nint engine, [MarshalAs(UnmanagedType.LPUTF8Str)] string scriptLibPathUtf8);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int osmium_engine_reload_native_script(nint engine);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void osmium_engine_unload_native_script(nint engine);

    [LibraryImport(DllName)]
    public static partial int osmium_engine_step(nint engine, float dtSec);

    [LibraryImport(DllName)]
    public static partial void osmium_engine_get_stats(nint engine, FrameStats* outStats);

    [LibraryImport(DllName)]
    public static partial void osmium_engine_set_log_callback(nint engine, nint cbPtr, nint userData);

    [LibraryImport(DllName)]
    public static partial void osmium_engine_set_collision_callback(nint engine, nint cbPtr, nint userData);

    [LibraryImport(DllName)]
    public static partial void osmium_engine_set_collision_callback3d(nint engine, nint cbPtr, nint userData);
}
