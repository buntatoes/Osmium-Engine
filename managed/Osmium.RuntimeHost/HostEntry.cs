using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using Osmium.Sdk;

namespace Osmium.RuntimeHost;

internal sealed class ScriptLoadContext : AssemblyLoadContext
{
    public ScriptLoadContext() : base(isCollectible: true) { }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (string.Equals(assemblyName.Name, "Osmium.Sdk", StringComparison.OrdinalIgnoreCase))
        {
            return typeof(OsmiumScript).Assembly;
        }
        if (string.Equals(assemblyName.Name, "Osmium.Ai", StringComparison.OrdinalIgnoreCase))
        {
            return typeof(Osmium.Ai.AiPerceptionWorld).Assembly;
        }
        if (string.Equals(assemblyName.Name, "Osmium.Audio", StringComparison.OrdinalIgnoreCase))
        {
            return typeof(Osmium.Audio.WorldAudioEngine).Assembly;
        }
        return null;
    }
}

public static unsafe class HostEntry
{
    private static ScriptLoadContext? _scriptCtx;
    private static Assembly? _scriptAsm;
    private static readonly List<(ulong EntityId, string TypeName, OsmiumScript Instance, bool Started)> _instances = new();

    [UnmanagedCallersOnly]
    public static int Init(nint engine, NativeEngineApi* api)
    {
        if (engine == 0 || api == null) return 0;
        World.Bind(engine, api);
        World.Log("Osmium.RuntimeHost (.NET 10) initialized");
        return 1;
    }

    [UnmanagedCallersOnly]
    public static int LoadScripts(byte* scriptsDllUtf8)
    {
        string? path = Marshal.PtrToStringUTF8((nint)scriptsDllUtf8);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return 0;
        }

        _instances.Clear();
        _scriptAsm = null;
        if (_scriptCtx != null)
        {
            _scriptCtx.Unload();
            _scriptCtx = null;
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        _scriptCtx = new ScriptLoadContext();
        byte[] asmBytes = File.ReadAllBytes(path);
        using var ms = new MemoryStream(asmBytes);
        string pdbPath = Path.ChangeExtension(path, ".pdb");
        if (File.Exists(pdbPath))
        {
            using var pdb = new MemoryStream(File.ReadAllBytes(pdbPath));
            _scriptAsm = _scriptCtx.LoadFromStream(ms, pdb);
        }
        else
        {
            _scriptAsm = _scriptCtx.LoadFromStream(ms);
        }

        World.Log($"Loaded C# script assembly: {Path.GetFileName(path)}");
        return 1;
    }

    [UnmanagedCallersOnly]
    public static int AttachScript(ulong entityId, byte* typeNameUtf8)
    {
        string? typeName = Marshal.PtrToStringUTF8((nint)typeNameUtf8);
        if (string.IsNullOrWhiteSpace(typeName) || _scriptAsm == null)
        {
            return 0;
        }

        Type? t = _scriptAsm.GetType(typeName, throwOnError: false, ignoreCase: false);
        if (t == null || !typeof(OsmiumScript).IsAssignableFrom(t))
        {
            World.Log($"Script type not found: {typeName}", level: 2);
            return 0;
        }

        if (Activator.CreateInstance(t) is not OsmiumScript inst)
        {
            return 0;
        }
        // Reflectively populate internal EntityId setter or property via non-public setter.
        typeof(OsmiumScript)
            .GetProperty(nameof(OsmiumScript.EntityId))!
            .SetValue(inst, entityId);

        _instances.RemoveAll(x => x.EntityId == entityId && x.TypeName == typeName);
        _instances.Add((entityId, typeName, inst, false));
        return 1;
    }

    [UnmanagedCallersOnly]
    public static void ClearScripts()
    {
        _instances.Clear();
        Osmium.Sdk.Vfx3DEngine.Reset();
        Osmium.Sdk.WorldInteractionEngine.Clear();
        Osmium.Ai.AiPerceptionWorld.Clear();
        Osmium.Ai.AiTacticalNavigator.Clear();
        Osmium.Audio.WorldAudioEngine.Reset();
    }

    [UnmanagedCallersOnly]
    public static void Tick(float dtSec, int fixedStep)
    {
        if (fixedStep == 0)
        {
            Input.SampleFrame();
        }
        int count = _instances.Count;
        for (int i = 0; i < count && i < _instances.Count; ++i)
        {
            var entry = _instances[i];
            if (!entry.Started)
            {
                entry.Instance.OnStart();
                entry.Started = true;
                _instances[i] = entry;
            }
            if (fixedStep != 0)
            {
                entry.Instance.OnFixedUpdate(dtSec);
            }
            else
            {
                entry.Instance.OnUpdate(dtSec);
            }
        }
    }

    [UnmanagedCallersOnly]
    public static void DispatchCollision(CollisionEvent2D* evt)
    {
        if (evt == null) return;
        ulong a = evt->EntityA;
        ulong b = evt->EntityB;
        bool isTrigger = evt->IsTrigger != 0;
        bool isExit = evt->IsExit != 0;

        int count = _instances.Count;
        for (int i = 0; i < count && i < _instances.Count; ++i)
        {
            var entry = _instances[i];
            if (entry.EntityId != a && entry.EntityId != b) continue;

            if (!entry.Started)
            {
                entry.Instance.OnStart();
                entry.Started = true;
                _instances[i] = entry;
            }

            bool isA = entry.EntityId == a;
            Collision2D hit = new()
            {
                EntityId = entry.EntityId,
                OtherEntityId = isA ? b : a,
                Normal = isA ? evt->Normal : new Vec2(-evt->Normal.X, -evt->Normal.Y),
                Penetration = evt->Penetration,
                IsTrigger = isTrigger,
            };
            if (isTrigger)
            {
                if (isExit) entry.Instance.OnTriggerExit2D(hit);
                else        entry.Instance.OnTriggerEnter2D(hit);
            }
            else
            {
                if (isExit) entry.Instance.OnCollisionExit2D(hit);
                else        entry.Instance.OnCollisionEnter2D(hit);
            }
        }
    }

    [UnmanagedCallersOnly]
    public static void DispatchCollision3D(CollisionEvent3D* evt)
    {
        if (evt == null) return;
        ulong a = evt->EntityA;
        ulong b = evt->EntityB;
        bool isTrigger = evt->IsTrigger != 0;
        bool isExit = evt->IsExit != 0;
        bool isBreak = evt->IsBreak != 0;

        int count = _instances.Count;
        for (int i = 0; i < count && i < _instances.Count; ++i)
        {
            var entry = _instances[i];
            if (entry.EntityId != a && entry.EntityId != b) continue;

            if (!entry.Started)
            {
                entry.Instance.OnStart();
                entry.Started = true;
                _instances[i] = entry;
            }

            bool isA = entry.EntityId == a;
            Collision3D hit = new()
            {
                EntityId = entry.EntityId,
                OtherEntityId = isA ? b : a,
                ContactPoint = evt->ContactPoint,
                Normal = isA ? evt->Normal : -evt->Normal,
                Impulse = evt->Impulse,
                IsTrigger = isTrigger,
                IsBreak = isBreak,
                SurfaceType = (SurfaceType3D)evt->SurfaceType,
            };
            if (isBreak)
            {
                entry.Instance.OnConstraintBreak3D(hit);
            }
            else if (isTrigger)
            {
                if (isExit) entry.Instance.OnTriggerExit3D(hit);
                else        entry.Instance.OnTriggerEnter3D(hit);
            }
            else
            {
                if (isExit) entry.Instance.OnCollisionExit3D(hit);
                else        entry.Instance.OnCollisionEnter3D(hit);
            }
        }
    }

    [UnmanagedCallersOnly]
    public static void Shutdown()
    {
        _instances.Clear();
        Osmium.Sdk.Vfx3DEngine.Reset();
        Osmium.Sdk.WorldInteractionEngine.Clear();
        Osmium.Ai.AiPerceptionWorld.Clear();
        Osmium.Ai.AiTacticalNavigator.Clear();
        Osmium.Audio.WorldAudioEngine.Reset();
        _scriptAsm = null;
        if (_scriptCtx != null)
        {
            _scriptCtx.Unload();
            _scriptCtx = null;
        }
    }
}
