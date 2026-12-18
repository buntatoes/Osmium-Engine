using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Osmium.Sdk;

namespace Osmium.Editor;

public partial class MainWindow : Window
{
    private enum EditorToolMode
    {
        Select = 0,
        TileBrush = 1,
    }

    private enum GizmoDragMode
    {
        None = 0,
        MoveXY,
        MoveX,
        MoveY,
        ScaleXY,
    }

    private VulkanViewportHost? _viewport;
    private bool _isPlaying;
    private bool _hasPlaySession;
    private bool _isDirty;
    private bool _switchingBackend;
    private ulong _selectedEntityId;
    private string? _prePlaySnapshotJson;
    private string? _gestureBaselineJson;
    private string? _pendingInspectorBaselineJson;
    private readonly List<string> _undoStack = new();
    private readonly List<string> _redoStack = new();
    private const int MaxUndoDepth = 64;
    private readonly Dictionary<string, EntityExtraMeta> _entityMetaByName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _entitySpriteAtlasByName = new(StringComparer.Ordinal);
    private readonly Stopwatch _clock = new();
    private double _lastTimeSec;
    private int _hierarchyRefreshCounter;
    private readonly List<EntityInfo> _cachedEntities = new();
    private readonly List<string> _prefabPaths = new();
    private readonly List<AssetItemEntry> _assetEntries = new();
    private string? _currentSceneJsonPath;
    private string _lastFooterBackend = string.Empty;
    private EditorToolMode _toolMode = EditorToolMode.Select;

    private System.Windows.Point _dragStartPoint;
    private bool _dragArmed;
    private ListBox? _dragSourceList;
    private bool _pendingDropSucceeded;
    private float _pendingDropScreenX;
    private float _pendingDropScreenY;

    private bool _updatingInspector;
    private bool _isPanning;
    private bool _isTilePainting;
    private int _lastPaintedCol = int.MinValue;
    private int _lastPaintedRow = int.MinValue;
    private float _panLastScreenX;
    private float _panLastScreenY;
    private GizmoDragMode _gizmoDrag = GizmoDragMode.None;
    private Vec2 _dragStartWorld;
    private Transform2D _dragStartTx;
    private float _dragBaseHalfW = 0.5f;
    private float _dragBaseHalfH = 0.5f;

    public MainWindow()
    {
        InitializeComponent();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        CreateViewportHost(GraphicsBackend.Vulkan);

        Dispatcher.BeginInvoke(() =>
        {
            InitializeEngineAssets();
            RefreshPrefabList();
            RefreshAssetsList();
            UpdateFooterStatus("Vulkan");
            _clock.Start();
            _lastTimeSec = 0.0;
            CompositionTarget.Rendering += OnFrameTick;
        });
    }

    private void CreateViewportHost(GraphicsBackend backend)
    {
        if (_viewport != null)
        {
            _viewport.ViewportMouseDown -= OnViewportMouseDown;
            _viewport.ViewportMouseMove -= OnViewportMouseMove;
            _viewport.ViewportMouseUp -= OnViewportMouseUp;
            _viewport.ViewportMouseWheel -= OnViewportMouseWheel;
            ViewportSlot.Content = null;
            _viewport.Dispose();
            _viewport = null;
        }

        _selectedEntityId = 0;
        _gizmoDrag = GizmoDragMode.None;
        _isPanning = false;
        _isTilePainting = false;
        _lastPaintedCol = int.MinValue;
        _lastPaintedRow = int.MinValue;

        _viewport = new VulkanViewportHost(backend);
        _viewport.EngineLog += (_, msg) => AppendLog(msg);
        _viewport.ViewportMouseDown += OnViewportMouseDown;
        _viewport.ViewportMouseMove += OnViewportMouseMove;
        _viewport.ViewportMouseUp += OnViewportMouseUp;
        _viewport.ViewportMouseWheel += OnViewportMouseWheel;
        ViewportSlot.Content = _viewport;
    }

    private unsafe void CmbBackend_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _switchingBackend) return;
        GraphicsBackend target = CmbBackend.SelectedIndex == 1 ? GraphicsBackend.D3D11 : GraphicsBackend.Vulkan;
        if (target == GraphicsBackend.D3D11 && (_activeSampleDirName == "open_world_sandbox" || IsScene3D()))
        {
            AppendLog("Direct3D 11 backend is 2D-only; keeping Vulkan active for 3D Open World.");
            _switchingBackend = true;
            CmbBackend.SelectedIndex = 0;
            _switchingBackend = false;
            return;
        }
        if (_viewport != null && _viewport.RequestedBackend == target) return;

        bool preserve2d = _activeSampleDirName != "open_world_sandbox" && !IsScene3D();
        bool hasSavedCam = false;
        Camera2D savedCam = default;
        string? preservedSnapshot = null;
        if (preserve2d && _viewport != null && _viewport.EngineHandle != 0)
        {
            if (!_hasPlaySession)
            {
                FlushPendingInspectorUndo();
                preservedSnapshot = CaptureSceneSnapshotJson();
            }
            NativeEngineApi* oldApi = NativeExports.osmium_engine_api(_viewport.EngineHandle);
            if (oldApi != null)
            {
                Camera2D tmpCam = default;
                oldApi->GetCamera2D(_viewport.EngineHandle, &tmpCam);
                savedCam = tmpCam;
                hasSavedCam = savedCam.Zoom > 0.01f;
            }
        }

        _hasPlaySession = false;
        _isPlaying = false;
        _prePlaySnapshotJson = null;
        _switchingBackend = true;
        try
        {
            CreateViewportHost(target);
            Dispatcher.BeginInvoke(() =>
            {
                InitializeEngineAssets();
                if (_viewport != null && _viewport.EngineHandle != 0)
                {
                    if (!string.IsNullOrEmpty(preservedSnapshot))
                    {
                        RestoreSceneSnapshot(preservedSnapshot, reloadScripts: false);
                    }
                    NativeExports.osmium_engine_set_playing(_viewport.EngineHandle, _isPlaying ? 1 : 0);
                    if (hasSavedCam)
                    {
                        NativeEngineApi* newApi = NativeExports.osmium_engine_api(_viewport.EngineHandle);
                        if (newApi != null)
                        {
                            Camera2D camCopy = savedCam;
                            newApi->SetCamera2D(_viewport.EngineHandle, &camCopy);
                        }
                    }
                    PopulateSceneLightingInspector();
                    PopulateInspector();
                    UpdateEditorButtons();
                    UpdateFooterStatus(target == GraphicsBackend.D3D11 ? "D3D11" : "Vulkan");
                    AppendLog($"Switched editor viewport backend to {target}");
                }
                _switchingBackend = false;
            });
        }
        catch (Exception ex)
        {
            _switchingBackend = false;
            AppendLog($"Backend switch failed: {ex.Message}");
        }
    }

    private void CmbToolMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        _toolMode = CmbToolMode.SelectedIndex == 1 ? EditorToolMode.TileBrush : EditorToolMode.Select;
        _gizmoDrag = GizmoDragMode.None;
        _isTilePainting = false;
        _lastPaintedCol = int.MinValue;
        _lastPaintedRow = int.MinValue;
        if (!string.IsNullOrEmpty(_lastFooterBackend))
        {
            UpdateFooterStatus(_lastFooterBackend);
        }
    }

    private void UpdateFooterStatus(string backendLabel)
    {
        _lastFooterBackend = backendLabel;
        if (IsScene3D())
        {
            TxtFooter.Text = $"Backend: {backendLabel} | 3D | LMB: Pick/Gizmo | RMB+WASD/QE: Fly | Alt+LMB: Orbit | MMB: Pan | Wheel: Zoom | W/E/R/G/F";
            return;
        }
        string toolHint = _toolMode == EditorToolMode.TileBrush
            ? "Tile Brush (LMB Paint/Drag)"
            : "Select/Gizmo (LMB Pick/Drag)";
        TxtFooter.Text = $"Backend: {backendLabel} | Tool: {toolHint} | RMB/MMB Drag: Pan | Wheel: Zoom";
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        CompositionTarget.Rendering -= OnFrameTick;
    }

    private unsafe void InitializeEngineAssets()
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;

        string baseDir = AppContext.BaseDirectory;
        string hostDll = Path.Combine(baseDir, "Osmium.RuntimeHost.dll");
        string? scriptsDll = FindScriptsDllForActiveSample(baseDir) ?? FindSandboxScriptsDll(baseDir);

        if (File.Exists(hostDll))
        {
            NativeExports.osmium_engine_load_managed_host(_viewport.EngineHandle, hostDll, scriptsDll);
        }
        else
        {
            AppendLog("Note: Osmium.RuntimeHost.dll not beside editor binary yet.");
        }

        string? scenePath = FindSceneForActiveSample() ?? FindDefaultScene();
        if (scenePath != null)
        {
            _currentSceneJsonPath = scenePath.EndsWith(".oscene", StringComparison.OrdinalIgnoreCase)
                ? scenePath[..^".oscene".Length] + ".osmium.json"
                : scenePath;
            NativeExports.osmium_engine_load_scene_file(_viewport.EngineHandle, scenePath);
            LoadSceneScriptMetadata(scenePath);
        }
        else if (_activeSampleDirName == "open_world_sandbox")
        {
            SeedFallbackScene3D();
        }
        else
        {
            SeedFallbackScene();
        }

        NativeExports.osmium_engine_set_playing(_viewport.EngineHandle, _isPlaying ? 1 : 0);
        SyncEditorModeUi();
        RefreshHierarchy();
        ResetUndoRedoState();
        PopulateSceneLightingInspector();
        RefreshAudioMixerInspector();
        PopulateInspector();
        UpdateEditorButtons();
    }

    private unsafe void SeedFallbackScene()
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null) return;

        byte[] pName = "Player\0"u8.ToArray();
        byte[] gName = "Ground\0"u8.ToArray();
        fixed (byte* pPtr = pName)
        fixed (byte* gPtr = gName)
        {
            ulong floor = api->SpawnEntity(_viewport.EngineHandle, gPtr);
            Transform2D ftx = new() { Position = new Vec2(0, -3.2f), Scale = new Vec2(1, 1) };
            api->SetTransform2D(_viewport.EngineHandle, floor, &ftx);
            Sprite2D fspr = new()
            {
                UvRect = new OsmiumRect { W = 1, H = 1 },
                Size = new Vec2(12.0f, 0.8f),
                Pivot = new Vec2(0.5f, 0.5f),
                Color = new ColorRgba8(58, 72, 99, 255),
                Visible = 1
            };
            api->AttachSprite2D(_viewport.EngineHandle, floor, &fspr);
            RigidBody2D frb = new() { HalfExtents = new Vec2(6.0f, 0.4f), Restitution = 0.2f, IsStatic = 1 };
            api->AttachRigidBody2D(_viewport.EngineHandle, floor, &frb);

            ulong player = api->SpawnEntity(_viewport.EngineHandle, pPtr);
            Transform2D ptx = new() { Position = new Vec2(0, 1.5f), Scale = new Vec2(1, 1) };
            api->SetTransform2D(_viewport.EngineHandle, player, &ptx);
            uint tex = api->CreateCheckerTexture(_viewport.EngineHandle, 64, new ColorRgba8(255, 107, 36), new ColorRgba8(245, 208, 120));
            Sprite2D pspr = new()
            {
                UvRect = new OsmiumRect { W = 1, H = 1 },
                Size = new Vec2(1.0f, 1.0f),
                Pivot = new Vec2(0.5f, 0.5f),
                Color = new ColorRgba8(255, 255, 255, 255),
                TextureId = tex,
                SortOrder = 10,
                Visible = 1
            };
            api->AttachSprite2D(_viewport.EngineHandle, player, &pspr);
            RigidBody2D prb = new() { HalfExtents = new Vec2(0.5f, 0.5f), Restitution = 0.35f, GravityScale = 1.0f };
            api->AttachRigidBody2D(_viewport.EngineHandle, player, &prb);
        }
    }

    private static string? FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "native", "h_engine")) &&
                Directory.Exists(Path.Combine(dir.FullName, "samples")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        return null;
    }

    private static string FindOsmiumCliExecutable(string? repoRoot)
    {
        if (!string.IsNullOrEmpty(repoRoot))
        {
            foreach (string rel in new[]
            {
                Path.Combine("build", "bin", "Release", "osmium.exe"),
                Path.Combine("build", "bin", "osmium.exe"),
                Path.Combine("build", "bin", "osmium"),
            })
            {
                string cand = Path.Combine(repoRoot, rel);
                if (File.Exists(cand)) return cand;
            }
        }
        string besideExe = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "osmium.exe" : "osmium");
        if (File.Exists(besideExe)) return besideExe;
        return OperatingSystem.IsWindows() ? "osmium.exe" : "osmium";
    }

    private static string? FindSandboxScriptsDll(string baseDir)
    {
        string local = Path.Combine(baseDir, "Sandbox2D.Scripts.dll");
        if (File.Exists(local)) return local;
        string? root = FindRepoRoot();
        if (root == null) return null;
        string rel = Path.Combine(root, "samples", "sandbox_2d", "scripts", "bin", "Release", "net10.0", "Sandbox2D.Scripts.dll");
        if (File.Exists(rel)) return rel;
        string dbg = Path.Combine(root, "samples", "sandbox_2d", "scripts", "bin", "Debug", "net10.0", "Sandbox2D.Scripts.dll");
        return File.Exists(dbg) ? dbg : null;
    }

    private static string? FindDefaultScene()
    {
        string? root = FindRepoRoot();
        if (root == null) return null;
        string oscene = Path.Combine(root, "samples", "sandbox_2d", "scenes", "arena.oscene");
        return File.Exists(oscene) ? oscene : null;
    }

    private unsafe void OnFrameTick(object? sender, EventArgs e)
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;

        double now = _clock.Elapsed.TotalSeconds;
        float dt = (float)Math.Clamp(now - _lastTimeSec, 0.001, 0.05);
        _lastTimeSec = now;

        NativeExports.osmium_engine_step(_viewport.EngineHandle, dt);

        FrameStats stats;
        NativeExports.osmium_engine_get_stats(_viewport.EngineHandle, &stats);
        string backend = stats.BackendD3D11 != 0 ? "D3D11"
                       : stats.BackendVulkan != 0 ? "Vulkan"
                       : "Headless";
        NativeEngineApi* tickApi = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (tickApi != null && tickApi->GetSceneMode != null && tickApi->GetSceneMode(_viewport.EngineHandle) == (uint)SceneMode.Mode3D)
        {
            OnFrameTick3D(tickApi, stats, backend, dt);
            return;
        }
        TxtStats.Text = $"{backend} | {stats.FrameTimeMs:0.00} ms | Entities: {stats.EntityCount} | Draws: {stats.SpriteDrawCalls} ({stats.SpriteInstances} sprites)";
        if (!string.Equals(_lastFooterBackend, backend, StringComparison.Ordinal))
        {
            UpdateFooterStatus(backend);
        }

        if (++_hierarchyRefreshCounter % 15 == 0)
        {
            RefreshHierarchy();
            if (_selectedEntityId != 0 && _gizmoDrag == GizmoDragMode.None && !IsAnyInspectorFieldFocused())
            {
                PopulateInspector();
            }
        }
    }

    private static unsafe Vec2 ScreenToWorldNative(NativeEngineApi* api, nint engine, float sx, float sy)
    {
        if (api != null && api->ScreenToWorld != null)
        {
            float wx = 0.0f, wy = 0.0f;
            api->ScreenToWorld(engine, sx, sy, &wx, &wy);
            return new Vec2(wx, wy);
        }
        return default;
    }

    private unsafe void OnViewportMouseWheel(float sx, float sy, int delta)
    {
        if (IsScene3D()) { OnViewportMouseWheel3D(sx, sy, delta); return; }
        if (_viewport == null || _viewport.EngineHandle == 0 || delta == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null) return;

        Vec2 before = ScreenToWorldNative(api, _viewport.EngineHandle, sx, sy);

        Camera2D cam;
        api->GetCamera2D(_viewport.EngineHandle, &cam);
        float steps = delta / 120.0f;
        cam.Zoom = Math.Clamp(cam.Zoom * MathF.Pow(1.12f, steps), 0.1f, 20.0f);
        api->SetCamera2D(_viewport.EngineHandle, &cam);

        Vec2 after = ScreenToWorldNative(api, _viewport.EngineHandle, sx, sy);
        cam.Position.X += before.X - after.X;
        cam.Position.Y += before.Y - after.Y;
        api->SetCamera2D(_viewport.EngineHandle, &cam);
    }

    private unsafe void OnViewportMouseDown(float sx, float sy, int button)
    {
        if (IsScene3D()) { OnViewportMouseDown3D(sx, sy, button); return; }
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null) return;

        if (button == 1 || button == 2)
        {
            _isPanning = true;
            _panLastScreenX = sx;
            _panLastScreenY = sy;
            return;
        }

        if (button != 0) return;
        FlushPendingInspectorUndo();

        if (_toolMode == EditorToolMode.TileBrush)
        {
            _gestureBaselineJson = !_hasPlaySession ? CaptureSceneSnapshotJson() : null;
            _isTilePainting = true;
            _lastPaintedCol = int.MinValue;
            _lastPaintedRow = int.MinValue;
            TryPaintTileAtScreen(api, sx, sy);
            return;
        }

        Camera2D cam;
        api->GetCamera2D(_viewport.EngineHandle, &cam);
        Vec2 worldPos = ScreenToWorldNative(api, _viewport.EngineHandle, sx, sy);

        // First test gizmo handles of the currently selected entity.
        if (_selectedEntityId != 0)
        {
            Transform2D tx;
            if (api->GetTransform2D(_viewport.EngineHandle, _selectedEntityId, &tx) != 0)
            {
                Sprite2D spr;
                bool hasSpr = api->GetSprite2D(_viewport.EngineHandle, _selectedEntityId, &spr) != 0;
                float baseHalfW = hasSpr ? MathF.Max(MathF.Abs(spr.Size.X) * 0.5f, 0.125f) : 0.5f;
                float baseHalfH = hasSpr ? MathF.Max(MathF.Abs(spr.Size.Y) * 0.5f, 0.125f) : 0.5f;
                float bw = MathF.Max(baseHalfW * 2.0f * MathF.Abs(tx.Scale.X), 0.25f);
                float bh = MathF.Max(baseHalfH * 2.0f * MathF.Abs(tx.Scale.Y), 0.25f);
                float pivotX = hasSpr ? spr.Pivot.X : 0.5f;
                float pivotY = hasSpr ? spr.Pivot.Y : 0.5f;

                float vpH = (float)Math.Max(_viewport.ActualHeight, 1.0);
                float pxWorld = (10.0f / MathF.Max(cam.Zoom, 0.05f)) / vpH;
                float axisLen = Math.Clamp(pxWorld * 58.0f, 0.35f, 4.0f);
                float pickRadius = MathF.Max(pxWorld * 18.0f, 0.22f);

                float c = MathF.Cos(tx.RotationRad);
                float s = MathF.Sin(tx.RotationRad);
                float localOffX = (0.5f - pivotX) * bw;
                float localOffY = (0.5f - pivotY) * bh;
                float boxCx = tx.Position.X + (localOffX * c - localOffY * s);
                float boxCy = tx.Position.Y + (localOffX * s + localOffY * c);
                float hx = bw * 0.5f;
                float hy = bh * 0.5f;
                float scaleHandleX = boxCx + (hx * c - hy * s);
                float scaleHandleY = boxCy + (hx * s + hy * c);

                bool hitScale =
                    MathF.Abs(worldPos.X - scaleHandleX) <= pickRadius &&
                    MathF.Abs(worldPos.Y - scaleHandleY) <= pickRadius;

                bool hitAxisX =
                    worldPos.X >= tx.Position.X + pickRadius * 0.5f &&
                    worldPos.X <= tx.Position.X + axisLen + pickRadius &&
                    MathF.Abs(worldPos.Y - tx.Position.Y) <= pickRadius;

                bool hitAxisY =
                    worldPos.Y >= tx.Position.Y + pickRadius * 0.5f &&
                    worldPos.Y <= tx.Position.Y + axisLen + pickRadius &&
                    MathF.Abs(worldPos.X - tx.Position.X) <= pickRadius;

                bool hitCenter =
                    MathF.Abs(worldPos.X - tx.Position.X) <= pickRadius &&
                    MathF.Abs(worldPos.Y - tx.Position.Y) <= pickRadius;

                if (hitScale || hitAxisX || hitAxisY || hitCenter)
                {
                    _gestureBaselineJson = !_hasPlaySession ? CaptureSceneSnapshotJson() : null;
                    _dragStartWorld = worldPos;
                    _dragStartTx = tx;
                    _dragBaseHalfW = baseHalfW;
                    _dragBaseHalfH = baseHalfH;
                    _gizmoDrag = hitScale ? GizmoDragMode.ScaleXY
                               : hitAxisX ? GizmoDragMode.MoveX
                               : hitAxisY ? GizmoDragMode.MoveY
                                          : GizmoDragMode.MoveXY;
                    return;
                }
            }
        }

        ulong picked = api->PickEntityAtScreen != null
            ? api->PickEntityAtScreen(_viewport.EngineHandle, sx, sy)
            : 0;

        SelectEntity(picked, syncHierarchyList: true);

        if (picked != 0)
        {
            Transform2D tx;
            if (api->GetTransform2D(_viewport.EngineHandle, picked, &tx) != 0)
            {
                _gestureBaselineJson = !_hasPlaySession ? CaptureSceneSnapshotJson() : null;
                Sprite2D spr;
                bool hasSpr = api->GetSprite2D(_viewport.EngineHandle, picked, &spr) != 0;
                _dragBaseHalfW = hasSpr ? MathF.Max(MathF.Abs(spr.Size.X) * 0.5f, 0.1f) : 0.5f;
                _dragBaseHalfH = hasSpr ? MathF.Max(MathF.Abs(spr.Size.Y) * 0.5f, 0.1f) : 0.5f;
                _dragStartWorld = worldPos;
                _dragStartTx = tx;
                _gizmoDrag = GizmoDragMode.MoveXY;
            }
        }
    }

    private unsafe void OnViewportMouseMove(float sx, float sy, int buttons)
    {
        if (IsScene3D()) { OnViewportMouseMove3D(sx, sy); return; }
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null) return;

        if (_isPanning)
        {
            Vec2 prevWorld = ScreenToWorldNative(api, _viewport.EngineHandle, _panLastScreenX, _panLastScreenY);
            Vec2 curWorld = ScreenToWorldNative(api, _viewport.EngineHandle, sx, sy);

            Camera2D cam;
            api->GetCamera2D(_viewport.EngineHandle, &cam);
            cam.Position.X += prevWorld.X - curWorld.X;
            cam.Position.Y += prevWorld.Y - curWorld.Y;
            api->SetCamera2D(_viewport.EngineHandle, &cam);

            _panLastScreenX = sx;
            _panLastScreenY = sy;
            return;
        }

        if (_isTilePainting)
        {
            TryPaintTileAtScreen(api, sx, sy);
            return;
        }

        if (_gizmoDrag != GizmoDragMode.None && _selectedEntityId != 0)
        {
            Vec2 worldPos = ScreenToWorldNative(api, _viewport.EngineHandle, sx, sy);
            Transform2D tx = _dragStartTx;
            float dx = worldPos.X - _dragStartWorld.X;
            float dy = worldPos.Y - _dragStartWorld.Y;

            switch (_gizmoDrag)
            {
                case GizmoDragMode.MoveXY:
                    tx.Position.X += dx;
                    tx.Position.Y += dy;
                    break;
                case GizmoDragMode.MoveX:
                    tx.Position.X += dx;
                    break;
                case GizmoDragMode.MoveY:
                    tx.Position.Y += dy;
                    break;
                case GizmoDragMode.ScaleXY:
                    tx.Scale.X = Math.Clamp(_dragStartTx.Scale.X + dx / MathF.Max(_dragBaseHalfW, 0.25f), 0.05f, 50.0f);
                    tx.Scale.Y = Math.Clamp(_dragStartTx.Scale.Y + dy / MathF.Max(_dragBaseHalfH, 0.25f), 0.05f, 50.0f);
                    break;
            }

            api->SetTransform2D(_viewport.EngineHandle, _selectedEntityId, &tx);
            PopulateInspector();
        }
    }

    private void OnViewportMouseUp(float sx, float sy, int button)
    {
        if (IsScene3D()) { OnViewportMouseUp3D(button); return; }
        if (button == 1 || button == 2)
        {
            _isPanning = false;
        }
        else if (button == 0)
        {
            _gizmoDrag = GizmoDragMode.None;
            _isTilePainting = false;
            _lastPaintedCol = int.MinValue;
            _lastPaintedRow = int.MinValue;
            CommitGestureUndo();
        }
    }

    private int GetSelectedBrushTileId()
    {
        if (CmbBrushTile.SelectedItem is ComboBoxItem item &&
            item.Tag is string tag &&
            int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out int tileId))
        {
            return tileId;
        }
        return 1;
    }

    private unsafe void TryPaintTileAtScreen(NativeEngineApi* api, float sx, float sy)
    {
        if (_viewport == null || _viewport.EngineHandle == 0 || api->SetTilemapTile == null || api->GetTilemap2D == null)
        {
            return;
        }

        ulong targetId = 0;
        Tilemap2D tm = default;
        if (_selectedEntityId != 0 && api->GetTilemap2D(_viewport.EngineHandle, _selectedEntityId, &tm) != 0)
        {
            targetId = _selectedEntityId;
        }
        else
        {
            foreach (var ent in _cachedEntities)
            {
                if (ent.Active != 0 && ent.HasTilemap != 0 &&
                    api->GetTilemap2D(_viewport.EngineHandle, ent.Id, &tm) != 0)
                {
                    targetId = ent.Id;
                    break;
                }
            }
        }

        if (targetId == 0 || tm.Cols == 0 || tm.Rows == 0 || tm.TileSize <= 0.0f) return;

        Transform2D tx;
        if (api->GetTransform2D(_viewport.EngineHandle, targetId, &tx) == 0) return;

        Camera2D cam;
        api->GetCamera2D(_viewport.EngineHandle, &cam);

        Parallax2D px = new() { FactorX = 1.0f, FactorY = 1.0f };
        if (api->GetParallax2D != null)
        {
            Parallax2D queried;
            if (api->GetParallax2D(_viewport.EngineHandle, targetId, &queried) != 0)
            {
                px = queried;
            }
        }

        Vec2 worldPos = ScreenToWorldNative(api, _viewport.EngineHandle, sx, sy);
        float pOffX = cam.Position.X * (1.0f - px.FactorX);
        float pOffY = cam.Position.Y * (1.0f - px.FactorY);

        float dx = worldPos.X - (tx.Position.X + pOffX);
        float dy = worldPos.Y - (tx.Position.Y + pOffY);

        float c = MathF.Cos(-tx.RotationRad);
        float s = MathF.Sin(-tx.RotationRad);
        float rx = dx * c - dy * s;
        float ry = dx * s + dy * c;

        float scaleX = MathF.Abs(tx.Scale.X) > 1e-5f ? tx.Scale.X : 1.0f;
        float scaleY = MathF.Abs(tx.Scale.Y) > 1e-5f ? tx.Scale.Y : 1.0f;
        float ux = rx / scaleX;
        float uy = ry / scaleY;

        float totalW = tm.Cols * tm.TileSize;
        float totalH = tm.Rows * tm.TileSize;
        int col = (int)MathF.Floor((ux + totalW * 0.5f) / tm.TileSize);
        int row = (int)MathF.Floor((totalH * 0.5f - uy) / tm.TileSize);

        if (col < 0 || col >= (int)tm.Cols || row < 0 || row >= (int)tm.Rows) return;
        if (col == _lastPaintedCol && row == _lastPaintedRow) return;

        int tileId = GetSelectedBrushTileId();
        if (api->SetTilemapTile(_viewport.EngineHandle, targetId, (uint)col, (uint)row, tileId) != 0)
        {
            _lastPaintedCol = col;
            _lastPaintedRow = row;
        }
    }

    private unsafe void RefreshHierarchy()
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null) return;
        if (IsScene3D()) { RefreshHierarchy3D(api); return; }

        EntityInfo[] items = new EntityInfo[256];
        uint count;
        fixed (EntityInfo* ptr = items)
        {
            count = api->ListEntities(_viewport.EngineHandle, ptr, (uint)items.Length);
        }

        _cachedEntities.Clear();
        int keepIndex = -1;
        List<string> labels = new();
        for (int i = 0; i < (int)count; ++i)
        {
            _cachedEntities.Add(items[i]);
            string name = items[i].GetName();
            string tag = items[i].HasScript != 0 ? " [C#]"
                       : items[i].HasTilemap != 0 ? " [Tile]"
                       : items[i].HasRigidBody != 0 ? " [2D]"
                       : string.Empty;
            labels.Add($"#{items[i].Id} {name}{tag}");
            if (items[i].Id == _selectedEntityId)
            {
                keepIndex = i;
            }
        }

        _updatingInspector = true;
        try
        {
            ListHierarchy.ItemsSource = labels;
            ListHierarchy.SelectedIndex = keepIndex;
        }
        finally
        {
            _updatingInspector = false;
        }
    }

    private void ListHierarchy_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingInspector) return;
        int idx = ListHierarchy.SelectedIndex;
        if (IsScene3D())
        {
            if (idx >= 0 && idx < _cachedEntities3D.Count) SelectEntity(_cachedEntities3D[idx].Id, syncHierarchyList: false);
            return;
        }
        if (idx < 0 || idx >= _cachedEntities.Count) return;

        SelectEntity(_cachedEntities[idx].Id, syncHierarchyList: false);
    }

    private unsafe void SelectEntity(ulong entityId, bool syncHierarchyList)
    {
        if (entityId != _selectedEntityId)
        {
            FlushPendingInspectorUndo();
        }
        _selectedEntityId = entityId;
        if (_viewport != null && _viewport.EngineHandle != 0)
        {
            NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
            if (api != null && api->SetSelectedEntity != null)
            {
                api->SetSelectedEntity(_viewport.EngineHandle, entityId);
            }
        }

        if (syncHierarchyList)
        {
            _updatingInspector = true;
            try
            {
                int idx = IsScene3D()
                    ? _cachedEntities3D.FindIndex(x => x.Id == entityId)
                    : _cachedEntities.FindIndex(x => x.Id == entityId);
                ListHierarchy.SelectedIndex = idx;
            }
            finally
            {
                _updatingInspector = false;
            }
        }

        PopulateInspector();
    }

    private bool IsAnyInspectorFieldFocused()
    {
        return TxtPosX.IsKeyboardFocused || TxtPosY.IsKeyboardFocused ||
               TxtScaleX.IsKeyboardFocused || TxtScaleY.IsKeyboardFocused ||
               TxtRotDeg.IsKeyboardFocused ||
               TxtSprW.IsKeyboardFocused || TxtSprH.IsKeyboardFocused ||
               TxtSprR.IsKeyboardFocused || TxtSprG.IsKeyboardFocused ||
               TxtSprB.IsKeyboardFocused || TxtSprA.IsKeyboardFocused ||
               TxtSprSort.IsKeyboardFocused || TxtSprFrame.IsKeyboardFocused ||
               TxtRbHalfW.IsKeyboardFocused || TxtRbHalfH.IsKeyboardFocused ||
               TxtRbRestitution.IsKeyboardFocused || TxtRbGravity.IsKeyboardFocused ||
               TxtParallaxX.IsKeyboardFocused || TxtParallaxY.IsKeyboardFocused ||
               CmbAnimStateTarget.IsKeyboardFocusWithin ||
               TxtPartRate.IsKeyboardFocused || TxtPartLifetime.IsKeyboardFocused ||
               TxtBurstCount.IsKeyboardFocused ||
               TxtLightIntensity.IsKeyboardFocused || TxtLightRadius.IsKeyboardFocused ||
               TxtLightFalloff.IsKeyboardFocused || TxtLightR.IsKeyboardFocused ||
               TxtLightG.IsKeyboardFocused || TxtLightB.IsKeyboardFocused ||
               TxtFilterLayer.IsKeyboardFocused || TxtFilterMask.IsKeyboardFocused ||
               TxtAmbientR.IsKeyboardFocused || TxtAmbientG.IsKeyboardFocused ||
               TxtAmbientB.IsKeyboardFocused || TxtAmbientIntensity.IsKeyboardFocused ||
               TxtBloomThreshold.IsKeyboardFocused || TxtBloomIntensity.IsKeyboardFocused ||
               TxtPos3dX.IsKeyboardFocused || TxtPos3dY.IsKeyboardFocused || TxtPos3dZ.IsKeyboardFocused ||
               TxtScl3dX.IsKeyboardFocused || TxtScl3dY.IsKeyboardFocused || TxtScl3dZ.IsKeyboardFocused ||
               TxtParent3dId.IsKeyboardFocused || TxtMat3dR.IsKeyboardFocused || TxtMat3dG.IsKeyboardFocused ||
               TxtMat3dB.IsKeyboardFocused || TxtSunDirX.IsKeyboardFocused || TxtSunDirY.IsKeyboardFocused ||
               TxtSunDirZ.IsKeyboardFocused || TxtSunIntensity.IsKeyboardFocused || TxtShadowDist3d.IsKeyboardFocused ||
               TxtCamExposure3d.IsKeyboardFocused || TxtFogDensity3d.IsKeyboardFocused;
    }

    private unsafe void PopulateInspector()
    {
        SyncEditorModeUi();
        if (IsScene3D())
        {
            NativeEngineApi* api3 = _viewport != null && _viewport.EngineHandle != 0
                ? NativeExports.osmium_engine_api(_viewport.EngineHandle)
                : null;
            if (api3 != null) PopulateInspector3D(api3);
            return;
        }
        if (_viewport == null || _viewport.EngineHandle == 0 || _selectedEntityId == 0)
        {
            TxtInspName.Text = "(No selection)";
            PnlSpriteInspector.Visibility = Visibility.Collapsed;
            PnlRigidBodyInspector.Visibility = Visibility.Collapsed;
            PnlParallaxInspector.Visibility = Visibility.Collapsed;
            PnlAnimStateInspector.Visibility = Visibility.Collapsed;
            PnlParticlesInspector.Visibility = Visibility.Collapsed;
            PnlPointLightInspector.Visibility = Visibility.Collapsed;
            PnlPhysicsFilterInspector.Visibility = Visibility.Collapsed;
            return;
        }

        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null) return;

        Transform2D tx;
        if (api->GetTransform2D(_viewport.EngineHandle, _selectedEntityId, &tx) == 0)
        {
            TxtInspName.Text = "(No selection)";
            PnlSpriteInspector.Visibility = Visibility.Collapsed;
            PnlRigidBodyInspector.Visibility = Visibility.Collapsed;
            PnlParallaxInspector.Visibility = Visibility.Collapsed;
            PnlAnimStateInspector.Visibility = Visibility.Collapsed;
            PnlParticlesInspector.Visibility = Visibility.Collapsed;
            PnlPointLightInspector.Visibility = Visibility.Collapsed;
            PnlPhysicsFilterInspector.Visibility = Visibility.Collapsed;
            return;
        }

        string name = string.Empty;
        bool hasAnimInfo = false;
        bool hasParticlesInfo = false;
        int cachedIdx = _cachedEntities.FindIndex(x => x.Id == _selectedEntityId);
        if (cachedIdx >= 0)
        {
            name = _cachedEntities[cachedIdx].GetName();
            hasAnimInfo = _cachedEntities[cachedIdx].HasAnim != 0;
            hasParticlesInfo = _cachedEntities[cachedIdx].HasParticles != 0;
        }

        _updatingInspector = true;
        try
        {
            TxtInspName.Text = $"#{_selectedEntityId} {name}";
            TxtPosX.Text = tx.Position.X.ToString("0.###", CultureInfo.InvariantCulture);
            TxtPosY.Text = tx.Position.Y.ToString("0.###", CultureInfo.InvariantCulture);
            TxtScaleX.Text = tx.Scale.X.ToString("0.###", CultureInfo.InvariantCulture);
            TxtScaleY.Text = tx.Scale.Y.ToString("0.###", CultureInfo.InvariantCulture);
            float rotDeg = tx.RotationRad * (180.0f / MathF.PI);
            TxtRotDeg.Text = rotDeg.ToString("0.##", CultureInfo.InvariantCulture);

            Sprite2D spr;
            if (api->GetSprite2D(_viewport.EngineHandle, _selectedEntityId, &spr) != 0)
            {
                PnlSpriteInspector.Visibility = Visibility.Visible;
                TxtSprW.Text = spr.Size.X.ToString("0.###", CultureInfo.InvariantCulture);
                TxtSprH.Text = spr.Size.Y.ToString("0.###", CultureInfo.InvariantCulture);
                TxtSprR.Text = spr.Color.R.ToString(CultureInfo.InvariantCulture);
                TxtSprG.Text = spr.Color.G.ToString(CultureInfo.InvariantCulture);
                TxtSprB.Text = spr.Color.B.ToString(CultureInfo.InvariantCulture);
                TxtSprA.Text = spr.Color.A.ToString(CultureInfo.InvariantCulture);
                TxtSprSort.Text = spr.SortOrder.ToString(CultureInfo.InvariantCulture);
                ChkSprFlipX.IsChecked = spr.FlipX != 0;
                ChkSprFlipY.IsChecked = spr.FlipY != 0;

                uint frame = 0;
                SpriteAnim2D anim;
                if (api->GetSpriteAnim != null && api->GetSpriteAnim(_viewport.EngineHandle, _selectedEntityId, &anim) != 0)
                {
                    frame = anim.CurrentFrame;
                    hasAnimInfo = true;
                }
                TxtSprFrame.Text = frame.ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                PnlSpriteInspector.Visibility = Visibility.Collapsed;
            }

            RigidBody2D rb;
            if (api->GetRigidBody2D(_viewport.EngineHandle, _selectedEntityId, &rb) != 0)
            {
                PnlRigidBodyInspector.Visibility = Visibility.Visible;
                TxtRbHalfW.Text = rb.HalfExtents.X.ToString("0.###", CultureInfo.InvariantCulture);
                TxtRbHalfH.Text = rb.HalfExtents.Y.ToString("0.###", CultureInfo.InvariantCulture);
                TxtRbRestitution.Text = rb.Restitution.ToString("0.###", CultureInfo.InvariantCulture);
                TxtRbGravity.Text = rb.GravityScale.ToString("0.###", CultureInfo.InvariantCulture);
                ChkRbStatic.IsChecked = rb.IsStatic != 0;
                ChkRbTrigger.IsChecked = rb.IsTrigger != 0;
            }
            else
            {
                PnlRigidBodyInspector.Visibility = Visibility.Collapsed;
            }

            PnlParallaxInspector.Visibility = Visibility.Visible;
            Parallax2D parallax = new() { FactorX = 1.0f, FactorY = 1.0f };
            if (api->GetParallax2D != null)
            {
                Parallax2D queried;
                if (api->GetParallax2D(_viewport.EngineHandle, _selectedEntityId, &queried) != 0)
                {
                    parallax = queried;
                }
            }
            TxtParallaxX.Text = parallax.FactorX.ToString("0.###", CultureInfo.InvariantCulture);
            TxtParallaxY.Text = parallax.FactorY.ToString("0.###", CultureInfo.InvariantCulture);

            string activeState = ReadAnimStateName(api, _viewport.EngineHandle, _selectedEntityId);
            if (hasAnimInfo || !string.IsNullOrEmpty(activeState))
            {
                PnlAnimStateInspector.Visibility = Visibility.Visible;
                TxtAnimStateCurrent.Text = string.IsNullOrEmpty(activeState) ? "(default)" : activeState;
            }
            else
            {
                PnlAnimStateInspector.Visibility = Visibility.Collapsed;
            }

            ParticleEmitter2D emitter;
            if (api->GetParticleEmitter != null &&
                api->GetParticleEmitter(_viewport.EngineHandle, _selectedEntityId, &emitter) != 0)
            {
                PnlParticlesInspector.Visibility = Visibility.Visible;
                TxtPartRate.Text = emitter.Rate.ToString("0.###", CultureInfo.InvariantCulture);
                TxtPartLifetime.Text = emitter.Lifetime.ToString("0.###", CultureInfo.InvariantCulture);
                ChkPartEmitting.IsChecked = emitter.Emitting != 0;
            }
            else if (hasParticlesInfo)
            {
                PnlParticlesInspector.Visibility = Visibility.Visible;
            }
            else
            {
                PnlParticlesInspector.Visibility = Visibility.Collapsed;
            }

            PnlPointLightInspector.Visibility = Visibility.Visible;
            PointLight2D light = PointLight2D.Default;
            bool hasLight = api->GetPointLight2D != null &&
                            api->GetPointLight2D(_viewport.EngineHandle, _selectedEntityId, &light) != 0;
            ChkPointLightEnabled.IsChecked = hasLight && light.Enabled != 0;
            TxtLightIntensity.Text = light.Intensity.ToString("0.###", CultureInfo.InvariantCulture);
            TxtLightRadius.Text = light.Radius.ToString("0.###", CultureInfo.InvariantCulture);
            TxtLightFalloff.Text = light.Falloff.ToString("0.###", CultureInfo.InvariantCulture);
            TxtLightR.Text = light.Color.R.ToString(CultureInfo.InvariantCulture);
            TxtLightG.Text = light.Color.G.ToString(CultureInfo.InvariantCulture);
            TxtLightB.Text = light.Color.B.ToString(CultureInfo.InvariantCulture);

            if (PnlRigidBodyInspector.Visibility == Visibility.Visible)
            {
                PnlPhysicsFilterInspector.Visibility = Visibility.Visible;
                PhysicsFilter2D filter = PhysicsFilter2D.Default;
                if (api->GetPhysicsFilter != null)
                {
                    PhysicsFilter2D queriedFilter;
                    if (api->GetPhysicsFilter(_viewport.EngineHandle, _selectedEntityId, &queriedFilter) != 0)
                    {
                        filter = queriedFilter;
                    }
                }
                TxtFilterLayer.Text = filter.Layer.ToString(CultureInfo.InvariantCulture);
                TxtFilterMask.Text = $"0x{filter.Mask:X8}";
                ChkFilterOneWay.IsChecked = filter.IsOneWay != 0;
            }
            else
            {
                PnlPhysicsFilterInspector.Visibility = Visibility.Collapsed;
            }
        }
        finally
        {
            _updatingInspector = false;
        }
    }

    private unsafe void PopulateSceneLightingInspector()
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->GetLightingConfig == null) return;

        LightingConfig2D cfg = LightingConfig2D.Default;
        api->GetLightingConfig(_viewport.EngineHandle, &cfg);

        bool wasUpdating = _updatingInspector;
        _updatingInspector = true;
        try
        {
            ChkLightingEnabled.IsChecked = cfg.LightingEnabled != 0;
            ChkBloomEnabled.IsChecked = cfg.BloomEnabled != 0;
            TxtAmbientR.Text = cfg.AmbientColor.R.ToString(CultureInfo.InvariantCulture);
            TxtAmbientG.Text = cfg.AmbientColor.G.ToString(CultureInfo.InvariantCulture);
            TxtAmbientB.Text = cfg.AmbientColor.B.ToString(CultureInfo.InvariantCulture);
            TxtAmbientIntensity.Text = cfg.AmbientIntensity.ToString("0.###", CultureInfo.InvariantCulture);
            TxtBloomThreshold.Text = cfg.BloomThreshold.ToString("0.###", CultureInfo.InvariantCulture);
            TxtBloomIntensity.Text = cfg.BloomIntensity.ToString("0.###", CultureInfo.InvariantCulture);
        }
        finally
        {
            _updatingInspector = wasUpdating;
        }
    }

    private static unsafe string ReadAnimStateName(NativeEngineApi* api, nint engine, ulong entityId)
    {
        if (api == null || api->GetAnimState == null || entityId == 0) return string.Empty;
        byte[] buf = new byte[128];
        fixed (byte* ptr = buf)
        {
            if (api->GetAnimState(engine, entityId, ptr, (uint)buf.Length) == 0)
            {
                return string.Empty;
            }
        }
        int zero = Array.IndexOf(buf, (byte)0);
        return Encoding.UTF8.GetString(buf, 0, zero >= 0 ? zero : buf.Length);
    }

    private unsafe void OnTransformFieldChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingInspector || _viewport == null || _viewport.EngineHandle == 0 || _selectedEntityId == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null) return;

        Transform2D tx;
        if (api->GetTransform2D(_viewport.EngineHandle, _selectedEntityId, &tx) == 0) return;

        if (TryParseFloat(TxtPosX.Text, out float px)) tx.Position.X = px;
        if (TryParseFloat(TxtPosY.Text, out float py)) tx.Position.Y = py;
        if (TryParseFloat(TxtScaleX.Text, out float sx)) tx.Scale.X = sx;
        if (TryParseFloat(TxtScaleY.Text, out float sy)) tx.Scale.Y = sy;
        if (TryParseFloat(TxtRotDeg.Text, out float deg)) tx.RotationRad = deg * (MathF.PI / 180.0f);

        api->SetTransform2D(_viewport.EngineHandle, _selectedEntityId, &tx);
    }

    private unsafe void OnSpriteFieldChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingInspector || _viewport == null || _viewport.EngineHandle == 0 || _selectedEntityId == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null) return;

        Sprite2D spr;
        if (api->GetSprite2D(_viewport.EngineHandle, _selectedEntityId, &spr) == 0) return;

        if (TryParseFloat(TxtSprW.Text, out float w)) spr.Size.X = MathF.Max(w, 0.01f);
        if (TryParseFloat(TxtSprH.Text, out float h)) spr.Size.Y = MathF.Max(h, 0.01f);
        if (byte.TryParse(TxtSprR.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte r)) spr.Color.R = r;
        if (byte.TryParse(TxtSprG.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte g)) spr.Color.G = g;
        if (byte.TryParse(TxtSprB.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte b)) spr.Color.B = b;
        if (byte.TryParse(TxtSprA.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte a)) spr.Color.A = a;
        if (int.TryParse(TxtSprSort.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int sort)) spr.SortOrder = sort;

        if (uint.TryParse(TxtSprFrame.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint frame) &&
            api->GetSpriteAnim != null)
        {
            SpriteAnim2D anim;
            if (api->GetSpriteAnim(_viewport.EngineHandle, _selectedEntityId, &anim) != 0)
            {
                uint count = Math.Max(anim.FrameCount, 1u);
                anim.CurrentFrame = frame % count;
                if (api->SetSpriteAnim != null)
                {
                    api->SetSpriteAnim(_viewport.EngineHandle, _selectedEntityId, &anim);
                }
                if (anim.Cols > 0 && anim.Rows > 0)
                {
                    float uw = 1.0f / anim.Cols;
                    float vh = 1.0f / anim.Rows;
                    spr.UvRect = new OsmiumRect
                    {
                        X = (anim.CurrentFrame % anim.Cols) * uw,
                        Y = (anim.CurrentFrame / anim.Cols) * vh,
                        W = uw,
                        H = vh,
                    };
                }
            }
        }

        api->AttachSprite2D(_viewport.EngineHandle, _selectedEntityId, &spr);
    }

    private unsafe void OnSpriteFlipChanged(object sender, RoutedEventArgs e)
    {
        if (_updatingInspector || _viewport == null || _viewport.EngineHandle == 0 || _selectedEntityId == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null) return;
        Sprite2D spr;
        if (api->GetSprite2D(_viewport.EngineHandle, _selectedEntityId, &spr) == 0) return;

        FlushPendingInspectorUndo();
        string? before = !_hasPlaySession ? CaptureSceneSnapshotJson() : null;
        spr.FlipX = (byte)(ChkSprFlipX.IsChecked == true ? 1 : 0);
        spr.FlipY = (byte)(ChkSprFlipY.IsChecked == true ? 1 : 0);
        api->AttachSprite2D(_viewport.EngineHandle, _selectedEntityId, &spr);
        if (before != null) CommitSnapshotDiff(before);
    }

    private void OnRigidBodyFieldChanged(object sender, TextChangedEventArgs e) => PushRigidBodyFromInspector();

    private void OnRigidBodyStaticChanged(object sender, RoutedEventArgs e)
    {
        if (_updatingInspector) return;
        FlushPendingInspectorUndo();
        string? before = !_hasPlaySession ? CaptureSceneSnapshotJson() : null;
        PushRigidBodyFromInspector();
        if (before != null) CommitSnapshotDiff(before);
    }

    private unsafe void PushRigidBodyFromInspector()
    {
        if (_updatingInspector || _viewport == null || _viewport.EngineHandle == 0 || _selectedEntityId == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null) return;

        RigidBody2D rb;
        if (api->GetRigidBody2D(_viewport.EngineHandle, _selectedEntityId, &rb) == 0) return;

        if (TryParseFloat(TxtRbHalfW.Text, out float hw)) rb.HalfExtents.X = MathF.Max(hw, 0.01f);
        if (TryParseFloat(TxtRbHalfH.Text, out float hh)) rb.HalfExtents.Y = MathF.Max(hh, 0.01f);
        if (TryParseFloat(TxtRbRestitution.Text, out float rest)) rb.Restitution = Math.Clamp(rest, 0.0f, 1.5f);
        if (TryParseFloat(TxtRbGravity.Text, out float grav)) rb.GravityScale = grav;
        rb.IsStatic = (byte)(ChkRbStatic.IsChecked == true ? 1 : 0);
        rb.IsTrigger = (byte)(ChkRbTrigger.IsChecked == true ? 1 : 0);

        api->AttachRigidBody2D(_viewport.EngineHandle, _selectedEntityId, &rb);
    }

    private unsafe void OnParallaxFieldChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingInspector || _viewport == null || _viewport.EngineHandle == 0 || _selectedEntityId == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->SetParallax2D == null) return;

        Parallax2D px = new() { FactorX = 1.0f, FactorY = 1.0f };
        if (api->GetParallax2D != null)
        {
            Parallax2D existing;
            if (api->GetParallax2D(_viewport.EngineHandle, _selectedEntityId, &existing) != 0)
            {
                px = existing;
            }
        }

        if (TryParseFloat(TxtParallaxX.Text, out float fx)) px.FactorX = fx;
        if (TryParseFloat(TxtParallaxY.Text, out float fy)) px.FactorY = fy;
        api->SetParallax2D(_viewport.EngineHandle, _selectedEntityId, &px);
    }

    private unsafe void BtnPlayAnimState_Click(object sender, RoutedEventArgs e)
    {
        if (_viewport == null || _viewport.EngineHandle == 0 || _selectedEntityId == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->PlayAnimState == null) return;

        string stateName = CmbAnimStateTarget.Text.Trim();
        if (string.IsNullOrEmpty(stateName)) return;

        byte[] utf8 = Encoding.UTF8.GetBytes(stateName + "\0");
        int ok;
        fixed (byte* p = utf8)
        {
            ok = api->PlayAnimState(_viewport.EngineHandle, _selectedEntityId, p);
        }

        if (ok != 0)
        {
            PopulateInspector();
        }
        else
        {
            AppendLog($"Anim state '{stateName}' not found on entity #{_selectedEntityId}.");
        }
    }

    private void OnParticleFieldChanged(object sender, TextChangedEventArgs e) => PushParticlesFromInspector();

    private void OnParticleEmittingChanged(object sender, RoutedEventArgs e)
    {
        if (_updatingInspector) return;
        FlushPendingInspectorUndo();
        string? before = !_hasPlaySession ? CaptureSceneSnapshotJson() : null;
        PushParticlesFromInspector();
        if (before != null) CommitSnapshotDiff(before);
    }

    private unsafe void PushParticlesFromInspector()
    {
        if (_updatingInspector || _viewport == null || _viewport.EngineHandle == 0 || _selectedEntityId == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->GetParticleEmitter == null || api->AttachParticleEmitter == null) return;

        ParticleEmitter2D emitter;
        if (api->GetParticleEmitter(_viewport.EngineHandle, _selectedEntityId, &emitter) == 0) return;

        if (TryParseFloat(TxtPartRate.Text, out float rate)) emitter.Rate = MathF.Max(rate, 0.0f);
        if (TryParseFloat(TxtPartLifetime.Text, out float life)) emitter.Lifetime = MathF.Max(life, 0.01f);
        emitter.Emitting = (byte)(ChkPartEmitting.IsChecked == true ? 1 : 0);

        api->AttachParticleEmitter(_viewport.EngineHandle, _selectedEntityId, &emitter);
    }

    private unsafe void BtnBurstParticles_Click(object sender, RoutedEventArgs e)
    {
        if (_viewport == null || _viewport.EngineHandle == 0 || _selectedEntityId == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->BurstParticles == null) return;

        uint count = 16;
        if (uint.TryParse(TxtBurstCount.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint parsed) && parsed > 0)
        {
            count = Math.Clamp(parsed, 1u, 512u);
        }

        if (api->BurstParticles(_viewport.EngineHandle, _selectedEntityId, count) == 0)
        {
            AppendLog($"Entity #{_selectedEntityId} has no particle emitter attached.");
        }
    }

    private static bool TryParseFloat(string text, out float value)
    {
        return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
               float.IsFinite(value);
    }

    private static bool TryParseUintFlexible(string text, out uint value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string trimmed = text.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return uint.TryParse(trimmed[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        }
        return uint.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private void OnInspectorGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_updatingInspector || _hasPlaySession) return;
        if (e.NewFocus is TextBox && _pendingInspectorBaselineJson == null)
        {
            _pendingInspectorBaselineJson = CaptureSceneSnapshotJson();
        }
    }

    private void OnInspectorLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (e.OldFocus is TextBox)
        {
            FlushPendingInspectorUndo();
        }
    }

    private void OnPointLightFieldChanged(object sender, TextChangedEventArgs e) => PushPointLightFromInspector();

    private void OnPointLightCheckedChanged(object sender, RoutedEventArgs e)
    {
        if (_updatingInspector) return;
        FlushPendingInspectorUndo();
        string? before = !_hasPlaySession ? CaptureSceneSnapshotJson() : null;
        PushPointLightFromInspector();
        if (before != null) CommitSnapshotDiff(before);
    }

    private unsafe void PushPointLightFromInspector()
    {
        if (_updatingInspector || _viewport == null || _viewport.EngineHandle == 0 || _selectedEntityId == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->AttachPointLight2D == null) return;

        PointLight2D light = PointLight2D.Default;
        if (api->GetPointLight2D != null)
        {
            PointLight2D existing;
            if (api->GetPointLight2D(_viewport.EngineHandle, _selectedEntityId, &existing) != 0)
            {
                light = existing;
            }
        }

        light.Enabled = (byte)(ChkPointLightEnabled.IsChecked == true ? 1 : 0);
        if (TryParseFloat(TxtLightIntensity.Text, out float intensity)) light.Intensity = Math.Clamp(intensity, 0.0f, 32.0f);
        if (TryParseFloat(TxtLightRadius.Text, out float radius)) light.Radius = Math.Clamp(radius, 0.05f, 100.0f);
        if (TryParseFloat(TxtLightFalloff.Text, out float falloff)) light.Falloff = Math.Clamp(falloff, 0.1f, 16.0f);
        if (byte.TryParse(TxtLightR.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte lr)) light.Color.R = lr;
        if (byte.TryParse(TxtLightG.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte lg)) light.Color.G = lg;
        if (byte.TryParse(TxtLightB.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte lb)) light.Color.B = lb;
        light.Color.A = 255;

        api->AttachPointLight2D(_viewport.EngineHandle, _selectedEntityId, &light);
    }

    private void OnPhysicsFilterFieldChanged(object sender, TextChangedEventArgs e) => PushPhysicsFilterFromInspector();

    private void OnPhysicsFilterCheckedChanged(object sender, RoutedEventArgs e)
    {
        if (_updatingInspector) return;
        FlushPendingInspectorUndo();
        string? before = !_hasPlaySession ? CaptureSceneSnapshotJson() : null;
        PushPhysicsFilterFromInspector();
        if (before != null) CommitSnapshotDiff(before);
    }

    private unsafe void PushPhysicsFilterFromInspector()
    {
        if (_updatingInspector || _viewport == null || _viewport.EngineHandle == 0 || _selectedEntityId == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->SetPhysicsFilter == null) return;

        PhysicsFilter2D filter = PhysicsFilter2D.Default;
        if (api->GetPhysicsFilter != null)
        {
            PhysicsFilter2D existing;
            if (api->GetPhysicsFilter(_viewport.EngineHandle, _selectedEntityId, &existing) != 0)
            {
                filter = existing;
            }
        }

        if (TryParseUintFlexible(TxtFilterLayer.Text, out uint layer)) filter.Layer = layer;
        if (TryParseUintFlexible(TxtFilterMask.Text, out uint mask)) filter.Mask = mask;
        filter.IsOneWay = (byte)(ChkFilterOneWay.IsChecked == true ? 1 : 0);

        api->SetPhysicsFilter(_viewport.EngineHandle, _selectedEntityId, &filter);
    }

    private void OnLightingFieldChanged(object sender, TextChangedEventArgs e) => PushLightingFromInspector();

    private void OnLightingCheckedChanged(object sender, RoutedEventArgs e)
    {
        if (_updatingInspector) return;
        FlushPendingInspectorUndo();
        string? before = !_hasPlaySession ? CaptureSceneSnapshotJson() : null;
        PushLightingFromInspector();
        if (before != null) CommitSnapshotDiff(before);
    }

    private unsafe void PushLightingFromInspector()
    {
        if (_updatingInspector || _viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->SetLightingConfig == null) return;

        LightingConfig2D cfg = LightingConfig2D.Default;
        if (api->GetLightingConfig != null)
        {
            api->GetLightingConfig(_viewport.EngineHandle, &cfg);
        }

        cfg.LightingEnabled = (byte)(ChkLightingEnabled.IsChecked == true ? 1 : 0);
        cfg.BloomEnabled = (byte)(ChkBloomEnabled.IsChecked == true ? 1 : 0);
        if (byte.TryParse(TxtAmbientR.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte ar)) cfg.AmbientColor.R = ar;
        if (byte.TryParse(TxtAmbientG.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte ag)) cfg.AmbientColor.G = ag;
        if (byte.TryParse(TxtAmbientB.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte ab)) cfg.AmbientColor.B = ab;
        cfg.AmbientColor.A = 255;
        if (TryParseFloat(TxtAmbientIntensity.Text, out float ai)) cfg.AmbientIntensity = Math.Clamp(ai, 0.0f, 4.0f);
        if (TryParseFloat(TxtBloomThreshold.Text, out float bt)) cfg.BloomThreshold = Math.Clamp(bt, 0.05f, 8.0f);
        if (TryParseFloat(TxtBloomIntensity.Text, out float bi)) cfg.BloomIntensity = Math.Clamp(bi, 0.0f, 8.0f);

        api->SetLightingConfig(_viewport.EngineHandle, &cfg);
    }

    private unsafe void RefreshAudioMixerInspector()
    {
        if (!IsLoaded || _viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null) return;

        _updatingInspector = true;
        try
        {
            if (api->GetAudioBus != null)
            {
                float vol = 1.0f;
                int muted = 0;
                if (api->GetAudioBus(_viewport.EngineHandle, (uint)AudioBusId.Master, &vol, &muted) != 0)
                {
                    SldBusMaster.Value = vol;
                    ChkMuteMaster.IsChecked = muted != 0;
                }
                if (api->GetAudioBus(_viewport.EngineHandle, (uint)AudioBusId.Music, &vol, &muted) != 0)
                {
                    SldBusMusic.Value = vol;
                    ChkMuteMusic.IsChecked = muted != 0;
                }
                if (api->GetAudioBus(_viewport.EngineHandle, (uint)AudioBusId.Sfx, &vol, &muted) != 0)
                {
                    SldBusSfx.Value = vol;
                    ChkMuteSfx.IsChecked = muted != 0;
                }
                if (api->GetAudioBus(_viewport.EngineHandle, (uint)AudioBusId.Ui, &vol, &muted) != 0)
                {
                    SldBusUi.Value = vol;
                    ChkMuteUi.IsChecked = muted != 0;
                }
            }
        }
        finally
        {
            _updatingInspector = false;
        }
    }

    private unsafe void OnAudioBusChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _updatingInspector || _viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->SetAudioBus == null) return;

        api->SetAudioBus(_viewport.EngineHandle, (uint)AudioBusId.Master, (float)SldBusMaster.Value, ChkMuteMaster.IsChecked == true ? 1 : 0);
        api->SetAudioBus(_viewport.EngineHandle, (uint)AudioBusId.Music, (float)SldBusMusic.Value, ChkMuteMusic.IsChecked == true ? 1 : 0);
        api->SetAudioBus(_viewport.EngineHandle, (uint)AudioBusId.Sfx, (float)SldBusSfx.Value, ChkMuteSfx.IsChecked == true ? 1 : 0);
        api->SetAudioBus(_viewport.EngineHandle, (uint)AudioBusId.Ui, (float)SldBusUi.Value, ChkMuteUi.IsChecked == true ? 1 : 0);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (TxtCmdInput.IsKeyboardFocused) return;
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0)
        {
            if (IsScene3D()) HandlePreviewKeyDown3D(e);
            return;
        }

        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (e.Key == Key.Z && !shift)
        {
            PerformUndo();
            e.Handled = true;
        }
        else if (e.Key == Key.Y || (e.Key == Key.Z && shift))
        {
            PerformRedo();
            e.Handled = true;
        }
        else if (e.Key == Key.S)
        {
            BtnSaveScene_Click(sender, e);
            e.Handled = true;
        }
    }

    private void BtnUndo_Click(object sender, RoutedEventArgs e) => PerformUndo();

    private void BtnRedo_Click(object sender, RoutedEventArgs e) => PerformRedo();

    private void BtnPlayPause_Click(object sender, RoutedEventArgs e)
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        if (!_hasPlaySession)
        {
            FlushPendingInspectorUndo();
            _prePlaySnapshotJson = CaptureSceneSnapshotJson();
            _hasPlaySession = true;
            _isPlaying = true;
        }
        else
        {
            _isPlaying = !_isPlaying;
        }
        NativeExports.osmium_engine_set_playing(_viewport.EngineHandle, _isPlaying ? 1 : 0);
        UpdateEditorButtons();
    }

    private unsafe void BtnStopPlay_Click(object sender, RoutedEventArgs e)
    {
        if (_viewport == null || _viewport.EngineHandle == 0 || !_hasPlaySession) return;
        _isPlaying = false;
        _hasPlaySession = false;
        NativeExports.osmium_engine_set_playing(_viewport.EngineHandle, 0);

        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api != null && api->StopAllSounds != null)
        {
            api->StopAllSounds(_viewport.EngineHandle);
        }

        if (!string.IsNullOrEmpty(_prePlaySnapshotJson))
        {
            RestoreSceneSnapshot(_prePlaySnapshotJson, reloadScripts: true);
        }
        _prePlaySnapshotJson = null;
        UpdateEditorButtons();
        AppendLog("Play stopped; restored pre-Play scene snapshot.");
    }

    private void BtnStep_Click(object sender, RoutedEventArgs e)
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        if (!_hasPlaySession)
        {
            FlushPendingInspectorUndo();
            _prePlaySnapshotJson = CaptureSceneSnapshotJson();
            _hasPlaySession = true;
        }
        NativeExports.osmium_engine_set_playing(_viewport.EngineHandle, 1);
        NativeExports.osmium_engine_step(_viewport.EngineHandle, 1.0f / 60.0f);
        NativeExports.osmium_engine_set_playing(_viewport.EngineHandle, _isPlaying ? 1 : 0);
        RefreshHierarchy();
        PopulateInspector();
        PopulateSceneLightingInspector();
        UpdateEditorButtons();
    }

    private void BtnReloadScripts_Click(object sender, RoutedEventArgs e)
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        string? dll = FindScriptsDllForActiveSample(AppContext.BaseDirectory) ?? FindSandboxScriptsDll(AppContext.BaseDirectory);
        if (dll == null)
        {
            AppendLog("No sample Scripts DLL found to reload.");
            return;
        }
        NativeExports.osmium_engine_reload_scripts(_viewport.EngineHandle, dll);
    }

    private void BtnBakeLoad_Click(object sender, RoutedEventArgs e)
    {
        string? root = FindRepoRoot();
        if (root == null) return;
        RunOsmiumCommand(root, $"bake samples/{_activeSampleDirName}");
        string? scene = null;
        if (!string.IsNullOrEmpty(_currentSceneJsonPath))
        {
            string candidate = _currentSceneJsonPath.EndsWith(".osmium.json", StringComparison.OrdinalIgnoreCase)
                ? _currentSceneJsonPath[..^".osmium.json".Length] + ".oscene"
                : _currentSceneJsonPath;
            if (File.Exists(candidate)) scene = candidate;
        }
        scene ??= FindSceneForActiveSample() ?? FindDefaultScene();
        if (scene != null)
        {
            OpenSceneFile(scene);
        }
    }

    private unsafe void BtnSaveScene_Click(object sender, RoutedEventArgs e)
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        FlushPendingInspectorUndo();
        string? root = FindRepoRoot();
        if (root == null)
        {
            AppendLog("Could not locate repository root for save-scene.");
            return;
        }
        if (IsScene3D()) { SaveScene3D(root); return; }
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null) return;

        Camera2D cam;
        api->GetCamera2D(_viewport.EngineHandle, &cam);

        EntityInfo[] items = new EntityInfo[256];
        uint count;
        fixed (EntityInfo* ptr = items)
        {
            count = api->ListEntities(_viewport.EngineHandle, ptr, (uint)items.Length);
        }

        List<Dictionary<string, object?>> entityList = new();
        for (int i = 0; i < (int)count; ++i)
        {
            var info = items[i];
            if (info.Active == 0) continue;

            var entObj = new Dictionary<string, object?>
            {
                ["name"] = info.GetName(),
                ["transform"] = new Dictionary<string, object?>
                {
                    ["x"] = info.Transform.Position.X,
                    ["y"] = info.Transform.Position.Y,
                    ["sx"] = info.Transform.Scale.X,
                    ["sy"] = info.Transform.Scale.Y,
                    ["rot"] = info.Transform.RotationRad,
                    ["z_bias"] = info.Transform.ZBias,
                }
            };

            Sprite2D spr;
            if (info.HasSprite != 0 && api->GetSprite2D(_viewport.EngineHandle, info.Id, &spr) != 0)
            {
                var sprDict = new Dictionary<string, object?>
                {
                    ["width"] = spr.Size.X,
                    ["height"] = spr.Size.Y,
                    ["color"] = new[] { (int)spr.Color.R, (int)spr.Color.G, (int)spr.Color.B, (int)spr.Color.A },
                    ["sort_order"] = spr.SortOrder,
                    ["flip_x"] = spr.FlipX != 0,
                    ["flip_y"] = spr.FlipY != 0,
                };
                if (_entitySpriteAtlasByName.TryGetValue(info.GetName(), out string? knownAtlas) &&
                    !string.IsNullOrEmpty(knownAtlas))
                {
                    sprDict["atlas"] = knownAtlas;
                }

                SpriteAnim2D anim;
                if (info.HasAnim != 0 && api->GetSpriteAnim != null &&
                    api->GetSpriteAnim(_viewport.EngineHandle, info.Id, &anim) != 0)
                {
                    sprDict["frame"] = anim.CurrentFrame;
                    entObj["sprite_anim"] = new Dictionary<string, object?>
                    {
                        ["frame"] = anim.CurrentFrame,
                        ["frame_count"] = anim.FrameCount,
                        ["cols"] = anim.Cols,
                        ["rows"] = anim.Rows,
                        ["fps"] = anim.Fps,
                        ["playing"] = anim.Playing != 0,
                    };
                }

                entObj["sprite"] = sprDict;
            }

            RigidBody2D rb;
            if (info.HasRigidBody != 0 && api->GetRigidBody2D(_viewport.EngineHandle, info.Id, &rb) != 0)
            {
                entObj["rigidbody"] = new Dictionary<string, object?>
                {
                    ["half_w"] = rb.HalfExtents.X,
                    ["half_h"] = rb.HalfExtents.Y,
                    ["restitution"] = rb.Restitution,
                    ["gravity_scale"] = rb.GravityScale,
                    ["static"] = rb.IsStatic != 0,
                    ["trigger"] = rb.IsTrigger != 0,
                    ["circle"] = rb.UseCircle != 0,
                };
            }

            if (info.HasParallax != 0 && api->GetParallax2D != null)
            {
                Parallax2D px;
                if (api->GetParallax2D(_viewport.EngineHandle, info.Id, &px) != 0)
                {
                    entObj["parallax"] = new Dictionary<string, object?>
                    {
                        ["x"] = px.FactorX,
                        ["y"] = px.FactorY,
                    };
                }
            }

            if (info.HasParticles != 0 && api->GetParticleEmitter != null)
            {
                ParticleEmitter2D pe;
                if (api->GetParticleEmitter(_viewport.EngineHandle, info.Id, &pe) != 0)
                {
                    entObj["particles"] = new Dictionary<string, object?>
                    {
                        ["rate"] = pe.Rate,
                        ["lifetime"] = pe.Lifetime,
                        ["speed_min"] = pe.SpeedMin,
                        ["speed_max"] = pe.SpeedMax,
                        ["angle_rad"] = pe.AngleRad,
                        ["spread_rad"] = pe.SpreadRad,
                        ["size_start"] = pe.SizeStart,
                        ["size_end"] = pe.SizeEnd,
                        ["gravity_y"] = pe.GravityY,
                        ["color_start"] = new[] { (int)pe.ColorStart.R, (int)pe.ColorStart.G, (int)pe.ColorStart.B, (int)pe.ColorStart.A },
                        ["color_end"] = new[] { (int)pe.ColorEnd.R, (int)pe.ColorEnd.G, (int)pe.ColorEnd.B, (int)pe.ColorEnd.A },
                        ["sort_order"] = pe.SortOrder,
                        ["max_particles"] = pe.MaxParticles,
                        ["emitting"] = pe.Emitting != 0,
                    };
                }
            }

            if (info.HasTilemap != 0 && api->GetTilemap2D != null && api->GetTilemapTile != null)
            {
                Tilemap2D tm;
                if (api->GetTilemap2D(_viewport.EngineHandle, info.Id, &tm) != 0 && tm.Cols > 0 && tm.Rows > 0)
                {
                    var tiles = new List<int>((int)(tm.Cols * tm.Rows));
                    for (uint r = 0; r < tm.Rows; ++r)
                    {
                        for (uint c = 0; c < tm.Cols; ++c)
                        {
                            int tid = api->GetTilemapTile(_viewport.EngineHandle, info.Id, c, r);
                            tiles.Add(tid >= 0 ? tid : 0);
                        }
                    }
                    entObj["tilemap"] = new Dictionary<string, object?>
                    {
                        ["tile_size"] = tm.TileSize,
                        ["cols"] = tm.Cols,
                        ["rows"] = tm.Rows,
                        ["atlas_cols"] = tm.AtlasCols,
                        ["atlas_rows"] = tm.AtlasRows,
                        ["sort_order"] = tm.SortOrder,
                        ["visible"] = tm.Visible != 0,
                        ["tiles"] = tiles,
                    };
                }
            }

            string animState = ReadAnimStateName(api, _viewport.EngineHandle, info.Id);
            if (!string.IsNullOrEmpty(animState))
            {
                entObj["default_anim_state"] = animState;
            }

            if (info.HasRigidBody != 0 && api->GetPhysicsFilter != null)
            {
                PhysicsFilter2D pf;
                if (api->GetPhysicsFilter(_viewport.EngineHandle, info.Id, &pf) != 0 &&
                    (pf.Layer != 1u || pf.Mask != 0xFFFFFFFFu || pf.IsOneWay != 0))
                {
                    entObj["physics_filter"] = new Dictionary<string, object?>
                    {
                        ["layer"] = pf.Layer,
                        ["mask"] = pf.Mask,
                        ["one_way"] = pf.IsOneWay != 0,
                    };
                }
            }

            if (api->GetPointLight2D != null)
            {
                PointLight2D pl;
                if (api->GetPointLight2D(_viewport.EngineHandle, info.Id, &pl) != 0)
                {
                    entObj["point_light"] = new Dictionary<string, object?>
                    {
                        ["color"] = new[] { (int)pl.Color.R, (int)pl.Color.G, (int)pl.Color.B, (int)pl.Color.A },
                        ["intensity"] = pl.Intensity,
                        ["radius"] = pl.Radius,
                        ["falloff"] = pl.Falloff,
                        ["offset_x"] = pl.Offset.X,
                        ["offset_y"] = pl.Offset.Y,
                        ["enabled"] = pl.Enabled != 0,
                    };
                }
            }

            entityList.Add(entObj);
        }

        Dictionary<string, object?>? cameraFollowObj = null;
        if (api->GetCameraFollow != null)
        {
            CameraFollow2D cf;
            if (api->GetCameraFollow(_viewport.EngineHandle, &cf) != 0 && cf.Target != 0)
            {
                string targetName = string.Empty;
                for (int i = 0; i < (int)count; ++i)
                {
                    if (items[i].Id == cf.Target)
                    {
                        targetName = items[i].GetName();
                        break;
                    }
                }
                if (!string.IsNullOrEmpty(targetName))
                {
                    cameraFollowObj = new Dictionary<string, object?>
                    {
                        ["target"] = targetName,
                        ["smooth"] = cf.SmoothSpeed,
                        ["shake_intensity"] = cf.ShakeIntensity,
                        ["shake_decay"] = cf.ShakeDecay,
                        ["offset_x"] = cf.Offset.X,
                        ["offset_y"] = cf.Offset.Y,
                    };
                }
            }
        }

        LightingConfig2D lightCfg = LightingConfig2D.Default;
        if (api->GetLightingConfig != null)
        {
            api->GetLightingConfig(_viewport.EngineHandle, &lightCfg);
        }

        string sceneRel = Path.Combine("samples", "sandbox_2d", "scenes", "arena.osmium.json");
        if (!string.IsNullOrEmpty(_currentSceneJsonPath))
        {
            sceneRel = Path.GetRelativePath(root, _currentSceneJsonPath);
        }
        string sceneStem = Path.GetFileName(_currentSceneJsonPath ?? sceneRel);
        if (sceneStem.EndsWith(".osmium.json", StringComparison.OrdinalIgnoreCase))
        {
            sceneStem = sceneStem[..^".osmium.json".Length];
        }
        string sceneDisplayName = string.Equals(sceneStem, "arena", StringComparison.OrdinalIgnoreCase)
            ? "Arena2D"
            : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(sceneStem);

        var payload = new Dictionary<string, object?>
        {
            ["name"] = sceneDisplayName,
            ["clear_color"] = new[] { (int)cam.ClearColor.R, (int)cam.ClearColor.G, (int)cam.ClearColor.B, (int)cam.ClearColor.A },
            ["camera"] = new Dictionary<string, object?>
            {
                ["x"] = cam.Position.X,
                ["y"] = cam.Position.Y,
                ["zoom"] = cam.Zoom,
                ["rotation"] = cam.RotationRad,
            },
            ["lighting"] = new Dictionary<string, object?>
            {
                ["enabled"] = lightCfg.LightingEnabled != 0,
                ["ambient"] = new[] { (int)lightCfg.AmbientColor.R, (int)lightCfg.AmbientColor.G, (int)lightCfg.AmbientColor.B, (int)lightCfg.AmbientColor.A },
                ["ambient_intensity"] = lightCfg.AmbientIntensity,
                ["bloom"] = lightCfg.BloomEnabled != 0,
                ["bloom_threshold"] = lightCfg.BloomThreshold,
                ["bloom_intensity"] = lightCfg.BloomIntensity,
            },
            ["entities"] = entityList,
        };
        if (cameraFollowObj != null)
        {
            payload["camera_follow"] = cameraFollowObj;
        }

        string json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
        string tempJson = Path.Combine(Path.GetTempPath(), $"osmium_scene_{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tempJson, json, Encoding.UTF8);
            int exit = RunOsmiumCommandCapture(root, $"save-scene \"{sceneRel}\" \"{tempJson}\"", out string stdout, out string stderr);
            if (!string.IsNullOrWhiteSpace(stdout)) AppendLog(stdout.Trim());
            if (!string.IsNullOrWhiteSpace(stderr)) AppendLog(stderr.Trim());
            if (exit == 0)
            {
                _isDirty = false;
                UpdateEditorButtons();
                AppendLog($"Saved {sceneRel.Replace('\\', '/')} and updated .oscene");
            }
            else
            {
                AppendLog($"Save scene failed (exit {exit}). Scene changes were NOT written to {sceneRel.Replace('\\', '/')}.");
            }
        }
        finally
        {
            try
            {
                if (File.Exists(tempJson)) File.Delete(tempJson);
            }
            catch
            {
                // Ignore temp file cleanup failure.
            }
        }
    }

    private void RunOsmiumCommand(string workingDir, string args)
    {
        int exit = RunOsmiumCommandCapture(workingDir, args, out string stdout, out string stderr);
        if (!string.IsNullOrWhiteSpace(stdout)) AppendLog(stdout.Trim());
        if (!string.IsNullOrWhiteSpace(stderr)) AppendLog(stderr.Trim());
        if (exit != 0 && string.IsNullOrWhiteSpace(stderr))
        {
            AppendLog($"Command 'osmium {args}' exited with code {exit}.");
        }
    }

    private static int RunOsmiumCommandCapture(string workingDir, string args, out string stdout, out string stderr)
    {
        stdout = string.Empty;
        stderr = string.Empty;
        string cliExe = FindOsmiumCliExecutable(workingDir);
        try
        {
            var psi = new ProcessStartInfo(cliExe, args)
            {
                WorkingDirectory = workingDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi);
            if (proc == null)
            {
                stderr = $"Failed to launch '{cliExe}'. Build it via 'hlc build -O2 -I tools/osmium_cli tools/osmium_cli/main.hln -o build/bin/osmium'.";
                return -1;
            }
            stdout = proc.StandardOutput.ReadToEnd();
            stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit();
            return proc.ExitCode;
        }
        catch (Exception ex)
        {
            stderr = $"Unable to run '{cliExe}': {ex.Message}";
            return -1;
        }
    }

    private void RefreshPrefabList()
    {
        _prefabPaths.Clear();
        List<string> labels = new();
        string? root = FindRepoRoot();
        if (root != null)
        {
            string prefabDir = Path.Combine(root, "samples", _activeSampleDirName, "prefabs");
            if (Directory.Exists(prefabDir))
            {
                foreach (string file in Directory.GetFiles(prefabDir, "*.prefab.json").OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                {
                    _prefabPaths.Add(file);
                    labels.Add(Path.GetFileName(file));
                }
            }
        }
        ListPrefabs.ItemsSource = labels;
        TxtPrefabMeta.Text = labels.Count > 0 ? "Select a prefab to inspect" : "No *.prefab.json found";
    }

    private void BtnRefreshPrefabs_Click(object sender, RoutedEventArgs e) => RefreshPrefabList();

    private static string? FindStarterAssetsDir(string? repoRoot)
    {
        if (repoRoot != null)
        {
            string devPath = Path.Combine(repoRoot, "starter_assets");
            if (Directory.Exists(devPath)) return devPath;
        }
        string baseDir = AppContext.BaseDirectory;
        string sibling = Path.GetFullPath(Path.Combine(baseDir, "..", "starter_assets"));
        if (Directory.Exists(sibling)) return sibling;
        string local = Path.Combine(baseDir, "starter_assets");
        if (Directory.Exists(local)) return local;
        return null;
    }

    private void RefreshAssetsList()
    {
        if (!IsLoaded) return;
        _assetEntries.Clear();
        string? root = FindRepoRoot();
        string filter = (CmbAssetFilter.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "All";
        string search = (TxtAssetSearch?.Text ?? string.Empty).Trim();

        var candidates = new List<(string rel, string full, string kind)>();

        void ScanAssetFolder(string baseDir, string relRoot, string prefix, bool includeNonMedia)
        {
            if (!Directory.Exists(baseDir)) return;
            foreach (string file in Directory.GetFiles(baseDir, "*.*", SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                string ext = Path.GetExtension(file).ToLowerInvariant();
                string rel = prefix + Path.GetRelativePath(relRoot, file).Replace('\\', '/');
                if (search.Length > 0 && !rel.Contains(search, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (ext == ".png" && (filter == "All" || filter == "Starter Lib" || filter == "Textures"))
                {
                    candidates.Add((rel, file, "[PNG]"));
                }
                else if ((ext == ".omesh" || ext == ".glb") && (filter == "All" || filter == "Starter Lib" || filter == "Meshes"))
                {
                    candidates.Add((rel, file, "[MSH]"));
                }
                else if (ext == ".blend" && (filter == "All" || filter == "Meshes"))
                {
                    candidates.Add((rel, file, "[BLD]"));
                }
                else if (ext == ".wav" && (filter == "All" || filter == "Starter Lib" || filter == "Audio"))
                {
                    candidates.Add((rel, file, "[WAV]"));
                }
                else if (includeNonMedia && ext == ".oatlas" && (filter == "All" || filter == "Atlases"))
                {
                    candidates.Add((rel, file, "[ATL]"));
                }
            }
        }

        if (root != null && filter != "Starter Lib")
        {
            string sampleDir = Path.Combine(root, "samples", _activeSampleDirName);
            string assetsDir = Path.Combine(sampleDir, "assets");
            string scenesDir = Path.Combine(sampleDir, "scenes");

            ScanAssetFolder(assetsDir, sampleDir, string.Empty, includeNonMedia: true);

            if (Directory.Exists(scenesDir))
            {
                if (filter == "All" || filter == "Scenes")
                {
                    foreach (string file in Directory.GetFiles(scenesDir, "*.oscene")
                        .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                    {
                        string rel = Path.GetRelativePath(sampleDir, file).Replace('\\', '/');
                        if (search.Length == 0 || rel.Contains(search, StringComparison.OrdinalIgnoreCase))
                            candidates.Add((rel, file, "[SCN]"));
                    }
                }
                if (filter == "All" || filter == "Worlds")
                {
                    foreach (string file in Directory.GetFiles(scenesDir, "*.oworld")
                        .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                    {
                        string rel = Path.GetRelativePath(sampleDir, file).Replace('\\', '/');
                        if (search.Length == 0 || rel.Contains(search, StringComparison.OrdinalIgnoreCase))
                            candidates.Add((rel, file, "[WLD]"));
                    }
                }
            }
        }

        string? starterDir = FindStarterAssetsDir(root);
        if (starterDir != null && (filter == "All" || filter == "Starter Lib" || filter == "Textures" || filter == "Meshes" || filter == "Audio"))
        {
            ScanAssetFolder(starterDir, starterDir, "starter/", includeNonMedia: false);
        }

        foreach (var c in candidates)
        {
            _assetEntries.Add(new AssetItemEntry(c.rel, c.full, c.kind));
        }

        ListAssets.ItemsSource = _assetEntries.Select(a => a.ToString()).ToList();
        TxtAssetMeta.Text = _assetEntries.Count > 0
            ? $"{_assetEntries.Count} assets indexed (drag onto viewport)"
            : $"No matching assets (filter={filter})";
    }

    private void TxtAssetSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        RefreshAssetsList();
    }

    private void CmbAssetFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        RefreshAssetsList();
    }

    private void BtnRefreshAssets_Click(object sender, RoutedEventArgs e) => RefreshAssetsList();

    private void ListAssets_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        int idx = ListAssets.SelectedIndex;
        if (idx < 0 || idx >= _assetEntries.Count)
        {
            TxtAssetMeta.Text = "Drag .png to viewport or select asset";
            return;
        }
        var item = _assetEntries[idx];
        long kb = File.Exists(item.FullPath) ? Math.Max(1L, new FileInfo(item.FullPath).Length / 1024L) : 0L;
        string actionHint = item.Kind switch
        {
            "[PNG]" => "Spawn / Drag Sprite or Slice",
            "[MSH]" => "Spawn / Drag 3D Mesh (.omesh/.glb)",
            "[WAV]" => "Click Use/DblClick to Preview",
            "[SCN]" => "Click Use/DblClick to Load Scene",
            "[WLD]" => "Click Use/DblClick to Stream World",
            "[ATL]" => "Atlas Sheet (Spawn or Drag)",
            _ => "Asset",
        };
        TxtAssetMeta.Text = $"{item.RelativePath} ({kb} KB) | {actionHint}";
    }

    private void ListAssets_MouseDoubleClick(object sender, MouseButtonEventArgs e) => UseSelectedAsset();

    private void BtnAssetUse_Click(object sender, RoutedEventArgs e) => UseSelectedAsset();

    private void UseSelectedAsset()
    {
        int idx = ListAssets.SelectedIndex;
        if (idx < 0 || idx >= _assetEntries.Count)
        {
            AppendLog("Select an asset in the Assets tab first.");
            return;
        }
        ActivateAsset(_assetEntries[idx], worldPos: null);
    }

    private unsafe void ActivateAsset(AssetItemEntry asset, Vec2? worldPos)
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;

        switch (asset.Kind)
        {
            case "[PNG]":
                if (IsScene3D() && _selectedEntityId != 0)
                    ApplyPbrTextureToEntity3D(_selectedEntityId, asset.FullPath);
                else
                    SpawnLooseAssetSprite(asset, worldPos);
                break;
            case "[ATL]":
                SpawnLooseAssetSprite(asset, worldPos);
                break;
            case "[MSH]":
                SpawnMeshAsset3D(asset.FullPath, null);
                break;
            case "[BLD]":
            {
                string? root = FindRepoRoot();
                string outDir = root != null
                    ? Path.Combine(root, "samples", _activeSampleDirName, "assets", "meshes")
                    : Path.Combine(Path.GetTempPath(), "OsmiumBlenderImports");
                string outGlb = Path.Combine(outDir, Path.GetFileNameWithoutExtension(asset.FullPath) + ".glb");
                if (BlenderBridge.ExportBlendToGlb(asset.FullPath, outGlb, root, out string bmsg))
                {
                    AppendLog(bmsg);
                    SpawnMeshAsset3D(outGlb, null);
                }
                else
                {
                    AppendLog(bmsg);
                }
                break;
            }
            case "[WAV]":
                PreviewWavAsset(asset.FullPath);
                break;
            case "[SCN]":
                OpenSceneFile(asset.FullPath);
                break;
            case "[WLD]":
                OpenWorldManifest3D(asset.FullPath);
                break;
        }
    }

    private unsafe void SpawnLooseAssetSprite(AssetItemEntry asset, Vec2? worldPos)
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null) return;

        string? root = FindRepoRoot();
        string sampleDir = root != null
            ? Path.Combine(root, "samples", "sandbox_2d")
            : Path.GetDirectoryName(asset.FullPath) ?? string.Empty;

        uint texId = LoadSampleAtlas(api, _viewport.EngineHandle, sampleDir, asset.RelativePath);
        if (texId == 0)
        {
            AppendLog($"Failed to load texture: {asset.RelativePath}");
            return;
        }

        Camera2D cam;
        api->GetCamera2D(_viewport.EngineHandle, &cam);
        Vec2 spawnPos = worldPos ?? cam.Position;

        string stem = Path.GetFileNameWithoutExtension(asset.FullPath);
        if (string.IsNullOrWhiteSpace(stem)) stem = "SpriteAsset";
        string uniqueName = MakeUniqueEntityName(stem);

        FlushPendingInspectorUndo();
        string? undoBefore = !_hasPlaySession ? CaptureSceneSnapshotJson() : null;

        byte[] nameUtf8 = Encoding.UTF8.GetBytes(uniqueName + "\0");
        ulong entityId;
        fixed (byte* pName = nameUtf8)
        {
            entityId = api->SpawnEntity(_viewport.EngineHandle, pName);
        }
        if (entityId == 0) return;

        Transform2D tx = new()
        {
            Position = spawnPos,
            Scale = new Vec2(1.0f, 1.0f),
        };
        api->SetTransform2D(_viewport.EngineHandle, entityId, &tx);

        Sprite2D spr = new()
        {
            UvRect = new OsmiumRect { X = 0.0f, Y = 0.0f, W = 1.0f, H = 1.0f },
            Size = new Vec2(1.0f, 1.0f),
            Pivot = new Vec2(0.5f, 0.5f),
            Color = new ColorRgba8(255, 255, 255, 255),
            TextureId = texId,
            SortOrder = 10,
            Visible = 1,
        };
        api->AttachSprite2D(_viewport.EngineHandle, entityId, &spr);
        _entitySpriteAtlasByName[uniqueName] = asset.RelativePath;

        RefreshHierarchy();
        SelectEntity(entityId, syncHierarchyList: true);
        if (undoBefore != null) CommitSnapshotDiff(undoBefore);
        AppendLog($"Spawned {asset.Kind} '{uniqueName}' ({asset.RelativePath}) at ({spawnPos.X:0.00}, {spawnPos.Y:0.00})");
    }

    private unsafe void PreviewWavAsset(string fullPath)
    {
        if (_viewport == null || _viewport.EngineHandle == 0 || !File.Exists(fullPath)) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->LoadWav == null) return;

        byte[] utf8 = Encoding.UTF8.GetBytes(fullPath + "\0");
        uint clipId;
        fixed (byte* p = utf8)
        {
            clipId = api->LoadWav(_viewport.EngineHandle, p);
        }
        if (clipId == 0)
        {
            AppendLog($"Failed to load WAV: {fullPath}");
            return;
        }

        uint voice = api->PlaySoundBus != null
            ? api->PlaySoundBus(_viewport.EngineHandle, clipId, 1.0f, 0.0f, 0, (uint)AudioBusId.Ui)
            : (api->PlaySound != null ? api->PlaySound(_viewport.EngineHandle, clipId, 1.0f, 0.0f, 0) : 0);
        AppendLog($"Preview WAV '{Path.GetFileName(fullPath)}' (clip={clipId}, voice={voice})");
    }

    private void OpenSceneFile(string oscenePath)
    {
        if (_viewport == null || _viewport.EngineHandle == 0 || !File.Exists(oscenePath)) return;
        _hasPlaySession = false;
        _isPlaying = false;
        _prePlaySnapshotJson = null;
        _entitySpriteAtlasByName.Clear();
        _currentSceneJsonPath = oscenePath.EndsWith(".oscene", StringComparison.OrdinalIgnoreCase)
            ? oscenePath[..^".oscene".Length] + ".osmium.json"
            : oscenePath;

        NativeExports.osmium_engine_set_playing(_viewport.EngineHandle, 0);
        NativeExports.osmium_engine_load_scene_file(_viewport.EngineHandle, oscenePath);
        LoadSceneScriptMetadata(oscenePath);
        ResetUndoRedoState();
        RefreshHierarchy();
        PopulateInspector();
        PopulateSceneLightingInspector();
        RefreshAudioMixerInspector();
        UpdateEditorButtons();
        AppendLog($"Loaded scene {Path.GetFileName(oscenePath)}");
    }

    private void BtnImportAsset_Click(object sender, RoutedEventArgs e)
    {
        string? root = FindRepoRoot();
        if (root == null) return;

        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import Asset into Osmium Engine",
            Filter = "Supported Assets (*.png;*.wav;*.oatlas)|*.png;*.wav;*.oatlas|PNG Images (*.png)|*.png|WAV Audio (*.wav)|*.wav|Atlases (*.oatlas)|*.oatlas",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog(this) != true) return;

        string ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
        string sliceArgs = string.Empty;
        if (ext == ".png" &&
            int.TryParse(TxtSliceCols.Text, out int sc) && sc > 1 &&
            int.TryParse(TxtSliceRows.Text, out int sr) && sr >= 1)
        {
            sliceArgs = $" --slice-cols {sc} --slice-rows {sr}";
        }

        int exit = RunOsmiumCommandCapture(
            root,
            $"import-asset \"{dlg.FileName}\" samples/{_activeSampleDirName}{sliceArgs}",
            out string stdout,
            out string stderr);
        if (exit != 0)
        {
            AppendLog($"import-asset failed: {stderr.Trim()}");
            return;
        }
        AppendLog($"Imported asset:\n{stdout.Trim()}");
        RefreshAssetsList();
    }

    private void BtnSliceSheet_Click(object sender, RoutedEventArgs e)
    {
        string? root = FindRepoRoot();
        if (root == null) return;
        int idx = ListAssets.SelectedIndex;
        if (idx < 0 || idx >= _assetEntries.Count || _assetEntries[idx].Kind != "[PNG]")
        {
            AppendLog("Select a [PNG] sprite sheet in Assets to slice into an .oatlas.");
            return;
        }
        if (!int.TryParse(TxtSliceCols.Text, out int cols) || cols <= 0 ||
            !int.TryParse(TxtSliceRows.Text, out int rows) || rows <= 0)
        {
            AppendLog("Enter positive Grid Cols x Rows before slicing.");
            return;
        }

        var item = _assetEntries[idx];
        int exit = RunOsmiumCommandCapture(
            root,
            $"slice-sheet \"{item.FullPath}\" --cols {cols} --rows {rows}",
            out string stdout,
            out string stderr);
        if (exit != 0)
        {
            AppendLog($"slice-sheet failed: {stderr.Trim()}");
            return;
        }
        AppendLog($"Sliced {item.RelativePath} ({cols}x{rows}):\n{stdout.Trim()}");
        RefreshAssetsList();
    }

    private void ListDragSource_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(null);
        _dragArmed = sender is ListBox lb && lb.SelectedIndex >= 0;
        _dragSourceList = sender as ListBox;
    }

    private unsafe void ListDragSource_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragArmed || e.LeftButton != MouseButtonState.Pressed || _dragSourceList == null)
        {
            return;
        }

        System.Windows.Point current = e.GetPosition(null);
        System.Windows.Vector diff = current - _dragStartPoint;
        if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        ListBox source = _dragSourceList;
        _dragArmed = false;

        int selIdx = source.SelectedIndex;
        if (selIdx < 0) return;

        bool isPrefab = ReferenceEquals(source, ListPrefabs);
        if (isPrefab && selIdx >= _prefabPaths.Count) return;
        if (!isPrefab && selIdx >= _assetEntries.Count) return;

        _pendingDropSucceeded = false;
        source.QueryContinueDrag += OnDragQueryContinue;
        source.GiveFeedback += OnDragGiveFeedback;
        try
        {
            string payloadText = isPrefab ? _prefabPaths[selIdx] : _assetEntries[selIdx].RelativePath;
            DataObject data = new(DataFormats.UnicodeText, payloadText);
            DragDrop.DoDragDrop(source, data, DragDropEffects.Copy);
        }
        finally
        {
            source.QueryContinueDrag -= OnDragQueryContinue;
            source.GiveFeedback -= OnDragGiveFeedback;
            Mouse.SetCursor(null);
        }

        if (_pendingDropSucceeded && _viewport != null && _viewport.EngineHandle != 0)
        {
            NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
            if (api != null)
            {
                if (!isPrefab && IsScene3D())
                {
                    DropAssetAtScreen3D(_assetEntries[selIdx], _pendingDropScreenX, _pendingDropScreenY);
                    return;
                }
                Vec2 dropWorld = ScreenToWorldNative(api, _viewport.EngineHandle, _pendingDropScreenX, _pendingDropScreenY);
                if (isPrefab)
                {
                    SpawnPrefabAt(_prefabPaths[selIdx], dropWorld);
                }
                else
                {
                    ActivateAsset(_assetEntries[selIdx], dropWorld);
                }
            }
        }
    }

    private void OnDragQueryContinue(object sender, QueryContinueDragEventArgs e)
    {
        if (e.EscapePressed)
        {
            _pendingDropSucceeded = false;
            e.Action = DragAction.Cancel;
            e.Handled = true;
            return;
        }

        if ((e.KeyStates & DragDropKeyStates.LeftMouseButton) == 0)
        {
            if (_viewport != null && _viewport.TryGetCursorViewportClient(out float cx, out float cy))
            {
                _pendingDropSucceeded = true;
                _pendingDropScreenX = cx;
                _pendingDropScreenY = cy;
            }
            e.Action = DragAction.Cancel;
            e.Handled = true;
        }
    }

    private void OnDragGiveFeedback(object sender, GiveFeedbackEventArgs e)
    {
        if (_viewport != null && _viewport.TryGetCursorViewportClient(out _, out _))
        {
            Mouse.SetCursor(Cursors.Cross);
            e.UseDefaultCursors = false;
            e.Handled = true;
        }
    }

    private void ListPrefabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        int idx = ListPrefabs.SelectedIndex;
        if (idx < 0 || idx >= _prefabPaths.Count)
        {
            TxtPrefabMeta.Text = "Select a prefab to inspect";
            return;
        }
        string? root = FindRepoRoot();
        if (root == null) return;

        int exit = RunOsmiumCommandCapture(root, $"prefab-json \"{_prefabPaths[idx]}\"", out string stdout, out string stderr);
        if (exit != 0 || string.IsNullOrWhiteSpace(stdout))
        {
            if (File.Exists(_prefabPaths[idx]))
            {
                stdout = File.ReadAllText(_prefabPaths[idx], Encoding.UTF8);
            }
            else
            {
                TxtPrefabMeta.Text = string.IsNullOrWhiteSpace(stderr) ? "Failed to read prefab metadata" : stderr.Trim();
                return;
            }
        }

        try
        {
            using var doc = JsonDocument.Parse(stdout);
            var rootObj = doc.RootElement;
            string pname = rootObj.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "Prefab") : "Prefab";
            List<string> tags = new();
            if (rootObj.TryGetProperty("sprite", out var sEl) && sEl.ValueKind == JsonValueKind.Object) tags.Add("Sprite");
            if (rootObj.TryGetProperty("rigidbody", out var rEl) && rEl.ValueKind == JsonValueKind.Object) tags.Add("2D");
            if (rootObj.TryGetProperty("particles", out var pEl) && pEl.ValueKind == JsonValueKind.Object) tags.Add("Particles");
            if (rootObj.TryGetProperty("script", out var scEl) && scEl.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(scEl.GetString()))
            {
                tags.Add(scEl.GetString()!);
            }
            TxtPrefabMeta.Text = tags.Count > 0 ? $"{pname} | {string.Join(" · ", tags)}" : pname;
        }
        catch
        {
            TxtPrefabMeta.Text = Path.GetFileName(_prefabPaths[idx]);
        }
    }

    private void ListPrefabs_MouseDoubleClick(object sender, MouseButtonEventArgs e) => SpawnSelectedPrefab();

    private void BtnSpawnPrefab_Click(object sender, RoutedEventArgs e) => SpawnSelectedPrefab();

    private void SpawnSelectedPrefab(Vec2? worldPos = null)
    {
        int idx = ListPrefabs.SelectedIndex;
        if (idx < 0 || idx >= _prefabPaths.Count)
        {
            AppendLog("Select a prefab from the Prefabs browser first.");
            return;
        }
        SpawnPrefabAt(_prefabPaths[idx], worldPos);
    }

    private unsafe void SpawnPrefabAt(string prefabPath, Vec2? worldPos = null)
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        string? root = FindRepoRoot();
        if (root == null) return;

        int exit = RunOsmiumCommandCapture(root, $"prefab-json \"{prefabPath}\"", out string stdout, out string stderr);
        if (exit != 0 || string.IsNullOrWhiteSpace(stdout))
        {
            if (File.Exists(prefabPath))
            {
                stdout = File.ReadAllText(prefabPath, Encoding.UTF8);
            }
            else
            {
                AppendLog($"prefab-json failed: {stderr.Trim()}");
                return;
            }
        }

        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null) return;

        try
        {
            using var doc = JsonDocument.Parse(stdout);
            JsonElement json = doc.RootElement;
            FlushPendingInspectorUndo();
            string? undoBefore = !_hasPlaySession ? CaptureSceneSnapshotJson() : null;
            string baseName = json.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String
                ? (nameEl.GetString() ?? "PrefabEntity")
                : "PrefabEntity";

            string uniqueName = MakeUniqueEntityName(baseName);
            byte[] nameUtf8 = Encoding.UTF8.GetBytes(uniqueName + "\0");
            ulong entityId;
            fixed (byte* pName = nameUtf8)
            {
                entityId = api->SpawnEntity(_viewport.EngineHandle, pName);
            }
            if (entityId == 0)
            {
                AppendLog($"Failed to spawn entity for prefab {baseName}.");
                return;
            }

            Transform2D tx = new() { Scale = new Vec2(1.0f, 1.0f) };
            if (json.TryGetProperty("transform", out var txEl) && txEl.ValueKind == JsonValueKind.Object)
            {
                tx = new Transform2D
                {
                    Position = new Vec2(GetJsonFloat(txEl, "x", 0.0f), GetJsonFloat(txEl, "y", 0.0f)),
                    Scale = new Vec2(GetJsonFloat(txEl, "sx", 1.0f), GetJsonFloat(txEl, "sy", 1.0f)),
                    RotationRad = GetJsonFloat(txEl, "rot", 0.0f),
                    ZBias = GetJsonFloat(txEl, "z_bias", 0.0f),
                };
            }
            if (worldPos.HasValue)
            {
                tx.Position = worldPos.Value;
            }
            api->SetTransform2D(_viewport.EngineHandle, entityId, &tx);

            string sampleDir = Path.Combine(root, "samples", "sandbox_2d");

            if (json.TryGetProperty("sprite", out var sprEl) && sprEl.ValueKind == JsonValueKind.Object)
            {
                uint texId = 0;
                if (sprEl.TryGetProperty("atlas", out var atlasEl) && atlasEl.ValueKind == JsonValueKind.String)
                {
                    string? atlasStr = atlasEl.GetString();
                    texId = LoadSampleAtlas(api, _viewport.EngineHandle, sampleDir, atlasStr);
                    if (!string.IsNullOrWhiteSpace(atlasStr))
                    {
                        _entitySpriteAtlasByName[uniqueName] = atlasStr!;
                    }
                }

                OsmiumRect uv = new() { X = 0.0f, Y = 0.0f, W = 1.0f, H = 1.0f };
                if (sprEl.TryGetProperty("uv", out var uvEl) && uvEl.ValueKind == JsonValueKind.Array && uvEl.GetArrayLength() >= 4)
                {
                    uv = new OsmiumRect
                    {
                        X = uvEl[0].GetSingle(),
                        Y = uvEl[1].GetSingle(),
                        W = uvEl[2].GetSingle(),
                        H = uvEl[3].GetSingle(),
                    };
                }
                if (texId != 0 && sprEl.TryGetProperty("region", out var regEl) && regEl.ValueKind == JsonValueKind.String &&
                    api->GetAtlasRegion != null)
                {
                    string? region = regEl.GetString();
                    if (!string.IsNullOrEmpty(region))
                    {
                        byte[] regUtf8 = Encoding.UTF8.GetBytes(region + "\0");
                        OsmiumRect regUv = default;
                        fixed (byte* pReg = regUtf8)
                        {
                            if (api->GetAtlasRegion(_viewport.EngineHandle, texId, pReg, &regUv) != 0)
                            {
                                uv = regUv;
                            }
                        }
                    }
                }

                Vec2 pivot = new(0.5f, 0.5f);
                if (sprEl.TryGetProperty("pivot", out var pivEl) && pivEl.ValueKind == JsonValueKind.Array && pivEl.GetArrayLength() >= 2)
                {
                    pivot = new Vec2(pivEl[0].GetSingle(), pivEl[1].GetSingle());
                }

                Sprite2D spr = new()
                {
                    UvRect = uv,
                    Size = new Vec2(GetJsonFloat(sprEl, "width", 1.0f), GetJsonFloat(sprEl, "height", 1.0f)),
                    Pivot = pivot,
                    Color = GetJsonColor(sprEl, "color", new ColorRgba8(255, 255, 255, 255)),
                    TextureId = texId,
                    SortOrder = GetJsonInt(sprEl, "sort_order", 0),
                    FlipX = (byte)(GetJsonBool(sprEl, "flip_x", false) ? 1 : 0),
                    FlipY = (byte)(GetJsonBool(sprEl, "flip_y", false) ? 1 : 0),
                    Visible = (byte)(GetJsonBool(sprEl, "visible", true) ? 1 : 0),
                };
                api->AttachSprite2D(_viewport.EngineHandle, entityId, &spr);
            }

            if (json.TryGetProperty("sprite_anim", out var animEl) && animEl.ValueKind == JsonValueKind.Object &&
                api->AttachSpriteAnim != null)
            {
                SpriteAnim2D anim = new()
                {
                    CurrentFrame = (uint)Math.Max(0, GetJsonInt(animEl, "frame", 0)),
                    FrameCount = (uint)Math.Max(1, GetJsonInt(animEl, "frame_count", 1)),
                    Cols = (uint)Math.Max(1, GetJsonInt(animEl, "cols", 1)),
                    Rows = (uint)Math.Max(1, GetJsonInt(animEl, "rows", 1)),
                    Fps = GetJsonFloat(animEl, "fps", 6.0f),
                    Playing = GetJsonBool(animEl, "playing", true) ? 1 : 0,
                };
                api->AttachSpriteAnim(_viewport.EngineHandle, entityId, &anim);
            }

            if (json.TryGetProperty("anim_states", out var statesEl) && statesEl.ValueKind == JsonValueKind.Array &&
                api->AddAnimState != null)
            {
                foreach (var stEl in statesEl.EnumerateArray())
                {
                    if (stEl.ValueKind != JsonValueKind.Object) continue;
                    string? stName = stEl.TryGetProperty("name", out var snEl) ? snEl.GetString() : null;
                    if (string.IsNullOrEmpty(stName)) continue;

                    AnimState2D st = new()
                    {
                        StartFrame = (uint)Math.Max(0, GetJsonInt(stEl, "start_frame", 0)),
                        FrameCount = (uint)Math.Max(1, GetJsonInt(stEl, "frame_count", 1)),
                        Cols = (uint)Math.Max(1, GetJsonInt(stEl, "cols", 1)),
                        Rows = (uint)Math.Max(1, GetJsonInt(stEl, "rows", 1)),
                        Fps = GetJsonFloat(stEl, "fps", 8.0f),
                        Loop = (byte)(GetJsonBool(stEl, "loop", true) ? 1 : 0),
                    };
                    byte[] stUtf8 = Encoding.UTF8.GetBytes(stName + "\0");
                    fixed (byte* pSt = stUtf8)
                    {
                        api->AddAnimState(_viewport.EngineHandle, entityId, pSt, &st);
                    }
                }

                if (json.TryGetProperty("default_anim_state", out var defEl) && defEl.ValueKind == JsonValueKind.String &&
                    api->PlayAnimState != null)
                {
                    string? defState = defEl.GetString();
                    if (!string.IsNullOrEmpty(defState))
                    {
                        byte[] defUtf8 = Encoding.UTF8.GetBytes(defState + "\0");
                        fixed (byte* pDef = defUtf8)
                        {
                            api->PlayAnimState(_viewport.EngineHandle, entityId, pDef);
                        }
                    }
                }
            }

            if (json.TryGetProperty("rigidbody", out var rbEl) && rbEl.ValueKind == JsonValueKind.Object)
            {
                RigidBody2D rb = new()
                {
                    HalfExtents = new Vec2(GetJsonFloat(rbEl, "half_w", 0.5f), GetJsonFloat(rbEl, "half_h", 0.5f)),
                    Restitution = GetJsonFloat(rbEl, "restitution", 0.2f),
                    GravityScale = GetJsonFloat(rbEl, "gravity_scale", 1.0f),
                    IsStatic = (byte)(GetJsonBool(rbEl, "static", false) ? 1 : 0),
                    IsTrigger = (byte)(GetJsonBool(rbEl, "trigger", false) ? 1 : 0),
                    UseCircle = (byte)(GetJsonBool(rbEl, "circle", false) ? 1 : 0),
                };
                api->AttachRigidBody2D(_viewport.EngineHandle, entityId, &rb);
            }

            if (json.TryGetProperty("parallax", out var pxEl) && pxEl.ValueKind == JsonValueKind.Object &&
                api->SetParallax2D != null)
            {
                Parallax2D px = new()
                {
                    FactorX = GetJsonFloat(pxEl, "x", 1.0f),
                    FactorY = GetJsonFloat(pxEl, "y", 1.0f),
                };
                api->SetParallax2D(_viewport.EngineHandle, entityId, &px);
            }

            if (json.TryGetProperty("particles", out var ptEl) && ptEl.ValueKind == JsonValueKind.Object &&
                api->AttachParticleEmitter != null)
            {
                uint partTexId = 0;
                if (ptEl.TryGetProperty("atlas", out var ptAtlasEl) && ptAtlasEl.ValueKind == JsonValueKind.String)
                {
                    partTexId = LoadSampleAtlas(api, _viewport.EngineHandle, sampleDir, ptAtlasEl.GetString());
                }

                ParticleEmitter2D pe = new()
                {
                    Rate = GetJsonFloat(ptEl, "rate", 0.0f),
                    Lifetime = GetJsonFloat(ptEl, "lifetime", 0.6f),
                    SpeedMin = GetJsonFloat(ptEl, "speed_min", 1.0f),
                    SpeedMax = GetJsonFloat(ptEl, "speed_max", 3.0f),
                    AngleRad = GetJsonFloat(ptEl, "angle_rad", MathF.PI * 0.5f),
                    SpreadRad = GetJsonFloat(ptEl, "spread_rad", MathF.PI),
                    SizeStart = GetJsonFloat(ptEl, "size_start", 0.14f),
                    SizeEnd = GetJsonFloat(ptEl, "size_end", 0.02f),
                    GravityY = GetJsonFloat(ptEl, "gravity_y", -4.0f),
                    ColorStart = GetJsonColor(ptEl, "color_start", new ColorRgba8(255, 220, 120, 255)),
                    ColorEnd = GetJsonColor(ptEl, "color_end", new ColorRgba8(255, 90, 30, 0)),
                    TextureId = partTexId,
                    SortOrder = GetJsonInt(ptEl, "sort_order", 20),
                    MaxParticles = (uint)Math.Max(1, GetJsonInt(ptEl, "max_particles", 128)),
                    Emitting = (byte)(GetJsonBool(ptEl, "emitting", false) ? 1 : 0),
                };
                api->AttachParticleEmitter(_viewport.EngineHandle, entityId, &pe);
            }

            if (json.TryGetProperty("physics_filter", out var pfEl) && pfEl.ValueKind == JsonValueKind.Object &&
                api->SetPhysicsFilter != null)
            {
                PhysicsFilter2D pf = new()
                {
                    Layer = (uint)Math.Max(0, GetJsonInt(pfEl, "layer", 1)),
                    Mask = unchecked((uint)GetJsonInt(pfEl, "mask", -1)),
                    IsOneWay = (byte)(GetJsonBool(pfEl, "one_way", false) ? 1 : 0),
                };
                api->SetPhysicsFilter(_viewport.EngineHandle, entityId, &pf);
            }

            if (json.TryGetProperty("point_light", out var plEl) && plEl.ValueKind == JsonValueKind.Object &&
                api->AttachPointLight2D != null)
            {
                PointLight2D pl = new()
                {
                    Color = GetJsonColor(plEl, "color", new ColorRgba8(255, 220, 175, 255)),
                    Intensity = GetJsonFloat(plEl, "intensity", 1.5f),
                    Radius = GetJsonFloat(plEl, "radius", 5.5f),
                    Falloff = GetJsonFloat(plEl, "falloff", 1.5f),
                    Offset = new Vec2(GetJsonFloat(plEl, "offset_x", 0.0f), GetJsonFloat(plEl, "offset_y", 0.0f)),
                    Enabled = (byte)(GetJsonBool(plEl, "enabled", true) ? 1 : 0),
                };
                api->AttachPointLight2D(_viewport.EngineHandle, entityId, &pl);
            }

            string? scriptType = null;
            if (json.TryGetProperty("script", out var scEl) && scEl.ValueKind == JsonValueKind.String)
            {
                scriptType = scEl.GetString();
                if (!string.IsNullOrEmpty(scriptType))
                {
                    byte[] scUtf8 = Encoding.UTF8.GetBytes(scriptType + "\0");
                    fixed (byte* pSc = scUtf8)
                    {
                        api->AttachScript(_viewport.EngineHandle, entityId, pSc);
                    }
                }
            }

            var animMeta = new List<AnimStateMeta>();
            if (json.TryGetProperty("anim_states", out var metaStatesEl) && metaStatesEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var stEl in metaStatesEl.EnumerateArray())
                {
                    if (stEl.ValueKind != JsonValueKind.Object) continue;
                    string? stName = stEl.TryGetProperty("name", out var snEl) ? snEl.GetString() : null;
                    if (string.IsNullOrEmpty(stName)) continue;
                    animMeta.Add(new AnimStateMeta(stName, new AnimState2D
                    {
                        StartFrame = (uint)Math.Max(0, GetJsonInt(stEl, "start_frame", 0)),
                        FrameCount = (uint)Math.Max(1, GetJsonInt(stEl, "frame_count", 1)),
                        Cols = (uint)Math.Max(1, GetJsonInt(stEl, "cols", 1)),
                        Rows = (uint)Math.Max(1, GetJsonInt(stEl, "rows", 1)),
                        Fps = GetJsonFloat(stEl, "fps", 8.0f),
                        Loop = (byte)(GetJsonBool(stEl, "loop", true) ? 1 : 0),
                    }));
                }
            }
            string? defAnimMeta = json.TryGetProperty("default_anim_state", out var defMetaEl) && defMetaEl.ValueKind == JsonValueKind.String
                ? defMetaEl.GetString()
                : null;
            if (!string.IsNullOrEmpty(scriptType) || animMeta.Count > 0 || !string.IsNullOrEmpty(defAnimMeta))
            {
                _entityMetaByName[uniqueName] = new EntityExtraMeta(scriptType, defAnimMeta, animMeta);
            }

            RefreshHierarchy();
            SelectEntity(entityId, syncHierarchyList: true);
            if (undoBefore != null) CommitSnapshotDiff(undoBefore);
            AppendLog($"Spawned prefab '{uniqueName}' (#{entityId})");
        }
        catch (Exception ex)
        {
            AppendLog($"Failed to instantiate prefab: {ex.Message}");
        }
    }

    private string MakeUniqueEntityName(string baseName)
    {
        HashSet<string> existing = new(StringComparer.Ordinal);
        foreach (var item in _cachedEntities)
        {
            if (item.Active != 0)
            {
                existing.Add(item.GetName());
            }
        }
        if (!existing.Contains(baseName)) return baseName;
        for (int n = 2; n < 10000; ++n)
        {
            string candidate = $"{baseName}_{n}";
            if (!existing.Contains(candidate)) return candidate;
        }
        return $"{baseName}_{Guid.NewGuid().ToString("N")[..6]}";
    }

    private static unsafe uint LoadSampleAtlas(NativeEngineApi* api, nint engine, string sampleDir, string? relOrAbs)
    {
        if (api == null || string.IsNullOrWhiteSpace(relOrAbs)) return 0;
        string fullPath = Path.IsPathRooted(relOrAbs) ? relOrAbs : Path.GetFullPath(Path.Combine(sampleDir, relOrAbs));
        if (!File.Exists(fullPath)) return 0;
        byte[] pathUtf8 = Encoding.UTF8.GetBytes(fullPath + "\0");
        fixed (byte* p = pathUtf8)
        {
            if (fullPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && api->LoadPngTexture != null)
            {
                return api->LoadPngTexture(engine, p);
            }
            if (api->LoadAtlas != null)
            {
                return api->LoadAtlas(engine, p);
            }
            return 0;
        }
    }

    private static float GetJsonFloat(JsonElement obj, string prop, float fallback)
        => obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.Number ? el.GetSingle() : fallback;

    private static int GetJsonInt(JsonElement obj, string prop, int fallback)
        => obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.Number ? el.GetInt32() : fallback;

    private static bool GetJsonBool(JsonElement obj, string prop, bool fallback)
    {
        if (!obj.TryGetProperty(prop, out var el)) return fallback;
        return el.ValueKind == JsonValueKind.True || (el.ValueKind != JsonValueKind.False && fallback);
    }

    private static ColorRgba8 GetJsonColor(JsonElement obj, string prop, ColorRgba8 fallback)
    {
        if (!obj.TryGetProperty(prop, out var el) || el.ValueKind != JsonValueKind.Array || el.GetArrayLength() < 3)
        {
            return fallback;
        }
        byte r = (byte)Math.Clamp(el[0].GetInt32(), 0, 255);
        byte g = (byte)Math.Clamp(el[1].GetInt32(), 0, 255);
        byte b = (byte)Math.Clamp(el[2].GetInt32(), 0, 255);
        byte a = el.GetArrayLength() >= 4 ? (byte)Math.Clamp(el[3].GetInt32(), 0, 255) : (byte)255;
        return new ColorRgba8(r, g, b, a);
    }

    private unsafe void BtnSpawnSprite_Click(object sender, RoutedEventArgs e)
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null) return;

        FlushPendingInspectorUndo();
        string? undoBefore = !_hasPlaySession ? CaptureSceneSnapshotJson() : null;
        string unique = MakeUniqueEntityName("EditorSprite");
        byte[] utf8 = Encoding.UTF8.GetBytes(unique + "\0");
        fixed (byte* p = utf8)
        {
            ulong id = api->SpawnEntity(_viewport.EngineHandle, p);
            Sprite2D spr = new()
            {
                UvRect = new OsmiumRect { W = 1, H = 1 },
                Size = new Vec2(1.0f, 1.0f),
                Pivot = new Vec2(0.5f, 0.5f),
                Color = new ColorRgba8(96, 185, 255, 255),
                Visible = 1
            };
            api->AttachSprite2D(_viewport.EngineHandle, id, &spr);
            RefreshHierarchy();
            SelectEntity(id, syncHierarchyList: true);
            if (undoBefore != null) CommitSnapshotDiff(undoBefore);
        }
    }

    private unsafe void BtnDeleteEntity_Click(object sender, RoutedEventArgs e)
    {
        if (_viewport == null || _viewport.EngineHandle == 0 || _selectedEntityId == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null) return;
        FlushPendingInspectorUndo();
        string? undoBefore = !_hasPlaySession ? CaptureSceneSnapshotJson() : null;
        api->DestroyEntity(_viewport.EngineHandle, _selectedEntityId);
        SelectEntity(0, syncHierarchyList: true);
        RefreshHierarchy();
        if (undoBefore != null) CommitSnapshotDiff(undoBefore);
    }

    private void BtnRunCommand_Click(object sender, RoutedEventArgs e) => ExecuteJsonCommand();

    private void TxtCmdInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ExecuteJsonCommand();
            e.Handled = true;
        }
    }

    private unsafe void ExecuteJsonCommand()
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->ExecCommand == null) return;

        string code = TxtCmdInput.Text;
        if (string.IsNullOrWhiteSpace(code)) return;

        FlushPendingInspectorUndo();
        string? undoBefore = !_hasPlaySession ? CaptureSceneSnapshotJson() : null;
        byte[] codeUtf8 = Encoding.UTF8.GetBytes(code + "\0");
        byte[] outBuf = new byte[4096];
        int ok;
        fixed (byte* pCode = codeUtf8)
        fixed (byte* pOut = outBuf)
        {
            ok = api->ExecCommand(_viewport.EngineHandle, pCode, pOut, (uint)outBuf.Length);
        }
        int zero = Array.IndexOf(outBuf, (byte)0);
        string reply = Encoding.UTF8.GetString(outBuf, 0, zero >= 0 ? zero : outBuf.Length);
        TxtCmdOutput.AppendText($"> {code}\n{(ok != 0 ? "=> " : "ERR: ")}{reply}\n");
        TxtCmdOutput.ScrollToEnd();
        RefreshHierarchy();
        PopulateSceneLightingInspector();
        PopulateInspector();
        if (undoBefore != null) CommitSnapshotDiff(undoBefore);
    }

    private void ResetUndoRedoState()
    {
        _undoStack.Clear();
        _redoStack.Clear();
        _pendingInspectorBaselineJson = null;
        _gestureBaselineJson = null;
        _isDirty = false;
        UpdateEditorButtons();
    }

    private void PushUndoSnapshot(string beforeJson)
    {
        if (_hasPlaySession || string.IsNullOrEmpty(beforeJson)) return;
        if (_undoStack.Count > 0 && string.Equals(_undoStack[^1], beforeJson, StringComparison.Ordinal)) return;
        _undoStack.Add(beforeJson);
        if (_undoStack.Count > MaxUndoDepth)
        {
            _undoStack.RemoveAt(0);
        }
        _redoStack.Clear();
        _isDirty = true;
        UpdateEditorButtons();
    }

    private void CommitSnapshotDiff(string beforeJson)
    {
        if (_hasPlaySession) return;
        string afterJson = CaptureSceneSnapshotJson();
        if (!string.Equals(beforeJson, afterJson, StringComparison.Ordinal))
        {
            PushUndoSnapshot(beforeJson);
        }
    }

    private void CommitGestureUndo()
    {
        if (_gestureBaselineJson == null) return;
        string before = _gestureBaselineJson;
        _gestureBaselineJson = null;
        CommitSnapshotDiff(before);
    }

    private void FlushPendingInspectorUndo()
    {
        if (_pendingInspectorBaselineJson == null) return;
        string before = _pendingInspectorBaselineJson;
        _pendingInspectorBaselineJson = null;
        CommitSnapshotDiff(before);
    }

    private void PerformUndo()
    {
        if (_hasPlaySession || _viewport == null || _viewport.EngineHandle == 0) return;
        FlushPendingInspectorUndo();
        if (_undoStack.Count == 0) return;

        string currentJson = CaptureSceneSnapshotJson();
        string targetJson = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        _redoStack.Add(currentJson);

        RestoreSceneSnapshot(targetJson, reloadScripts: false);
        _isDirty = true;
        UpdateEditorButtons();
    }

    private void PerformRedo()
    {
        if (_hasPlaySession || _viewport == null || _viewport.EngineHandle == 0) return;
        FlushPendingInspectorUndo();
        if (_redoStack.Count == 0) return;

        string currentJson = CaptureSceneSnapshotJson();
        string targetJson = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);
        _undoStack.Add(currentJson);
        if (_undoStack.Count > MaxUndoDepth)
        {
            _undoStack.RemoveAt(0);
        }

        RestoreSceneSnapshot(targetJson, reloadScripts: false);
        _isDirty = true;
        UpdateEditorButtons();
    }

    private void UpdateEditorButtons()
    {
        BtnPlayPause.Content = !_hasPlaySession ? "Play" : (_isPlaying ? "Pause" : "Resume");
        BtnStopPlay.IsEnabled = _hasPlaySession;
        BtnUndo.IsEnabled = !_hasPlaySession && _undoStack.Count > 0;
        BtnRedo.IsEnabled = !_hasPlaySession && _redoStack.Count > 0;

        string sessionTag = _hasPlaySession ? (_isPlaying ? " [PLAYING]" : " [PAUSED]") : string.Empty;
        string dirtyTag = _isDirty ? "*" : string.Empty;
        string modeTag = IsScene3D() ? "3D" : "2D";
        Title = $"Osmium Engine Editor ({modeTag}){dirtyTag}{sessionTag}";
    }

    private void LoadSceneScriptMetadata(string? scenePathOverride = null)
    {
        string? root = FindRepoRoot();
        string? scenePath = scenePathOverride ?? FindDefaultScene();
        if (root == null || scenePath == null) return;

        string jsonPath = scenePath.EndsWith(".oscene", StringComparison.OrdinalIgnoreCase)
            ? scenePath[..^".oscene".Length] + ".osmium.json"
            : scenePath;
        if (!File.Exists(jsonPath)) return;

        int exit = RunOsmiumCommandCapture(root, $"scene-meta \"{jsonPath}\"", out string stdout, out _);
        if (exit != 0 || string.IsNullOrWhiteSpace(stdout)) return;

        try
        {
            using var doc = JsonDocument.Parse(stdout);
            if (!doc.RootElement.TryGetProperty("entities", out var entsEl) || entsEl.ValueKind != JsonValueKind.Array)
            {
                return;
            }
            _entityMetaByName.Clear();
            foreach (var entEl in entsEl.EnumerateArray())
            {
                string? ename = entEl.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
                if (string.IsNullOrEmpty(ename)) continue;

                string? script = entEl.TryGetProperty("script", out var sEl) && sEl.ValueKind == JsonValueKind.String
                    ? sEl.GetString()
                    : null;
                string? defAnim = entEl.TryGetProperty("default_anim_state", out var dEl) && dEl.ValueKind == JsonValueKind.String
                    ? dEl.GetString()
                    : null;

                var states = new List<AnimStateMeta>();
                if (entEl.TryGetProperty("anim_states", out var stArr) && stArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var stEl in stArr.EnumerateArray())
                    {
                        if (stEl.ValueKind != JsonValueKind.Object) continue;
                        string? stName = stEl.TryGetProperty("name", out var snEl) ? snEl.GetString() : null;
                        if (string.IsNullOrEmpty(stName)) continue;
                        states.Add(new AnimStateMeta(stName, new AnimState2D
                        {
                            StartFrame = (uint)Math.Max(0, GetJsonInt(stEl, "start_frame", 0)),
                            FrameCount = (uint)Math.Max(1, GetJsonInt(stEl, "frame_count", 1)),
                            Cols = (uint)Math.Max(1, GetJsonInt(stEl, "cols", 1)),
                            Rows = (uint)Math.Max(1, GetJsonInt(stEl, "rows", 1)),
                            Fps = GetJsonFloat(stEl, "fps", 8.0f),
                            Loop = (byte)(GetJsonBool(stEl, "loop", true) ? 1 : 0),
                        }));
                    }
                }

                if (!string.IsNullOrEmpty(script) || states.Count > 0 || !string.IsNullOrEmpty(defAnim))
                {
                    _entityMetaByName[ename] = new EntityExtraMeta(script, defAnim, states);
                }
            }
        }
        catch
        {
            // Ignore malformed scene metadata cleanly.
        }
    }

    private unsafe string CaptureSceneSnapshotJson()
    {
        if (IsScene3D()) return CaptureSceneSnapshot3DJson();
        if (_viewport == null || _viewport.EngineHandle == 0) return string.Empty;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null) return string.Empty;

        Camera2D cam;
        api->GetCamera2D(_viewport.EngineHandle, &cam);

        LightingConfig2D lightCfg = LightingConfig2D.Default;
        if (api->GetLightingConfig != null)
        {
            api->GetLightingConfig(_viewport.EngineHandle, &lightCfg);
        }

        EntityInfo[] items = new EntityInfo[256];
        uint count;
        fixed (EntityInfo* ptr = items)
        {
            count = api->ListEntities(_viewport.EngineHandle, ptr, (uint)items.Length);
        }

        CameraFollowSnapshotDto? cfDto = null;
        if (api->GetCameraFollow != null)
        {
            CameraFollow2D cf;
            if (api->GetCameraFollow(_viewport.EngineHandle, &cf) != 0 && cf.Target != 0)
            {
                string targetName = string.Empty;
                for (int i = 0; i < (int)count; ++i)
                {
                    if (items[i].Id == cf.Target)
                    {
                        targetName = items[i].GetName();
                        break;
                    }
                }
                cfDto = new CameraFollowSnapshotDto
                {
                    TargetId = cf.Target,
                    TargetName = targetName,
                    SmoothSpeed = cf.SmoothSpeed,
                    ShakeIntensity = cf.ShakeIntensity,
                    ShakeDecay = cf.ShakeDecay,
                    OffsetX = cf.Offset.X,
                    OffsetY = cf.Offset.Y,
                };
            }
        }

        var entities = new List<EntitySnapshotDto>((int)count);
        for (int i = 0; i < (int)count; ++i)
        {
            var info = items[i];
            if (info.Active == 0) continue;

            string ename = info.GetName();
            var dto = new EntitySnapshotDto
            {
                Id = info.Id,
                Name = ename,
                X = info.Transform.Position.X,
                Y = info.Transform.Position.Y,
                Sx = info.Transform.Scale.X,
                Sy = info.Transform.Scale.Y,
                RotationRad = info.Transform.RotationRad,
                ZBias = info.Transform.ZBias,
            };

            Sprite2D spr;
            if (info.HasSprite != 0 && api->GetSprite2D(_viewport.EngineHandle, info.Id, &spr) != 0)
            {
                dto.Sprite = new SpriteSnapshotDto
                {
                    UvX = spr.UvRect.X,
                    UvY = spr.UvRect.Y,
                    UvW = spr.UvRect.W,
                    UvH = spr.UvRect.H,
                    SizeW = spr.Size.X,
                    SizeH = spr.Size.Y,
                    PivotX = spr.Pivot.X,
                    PivotY = spr.Pivot.Y,
                    R = spr.Color.R,
                    G = spr.Color.G,
                    B = spr.Color.B,
                    A = spr.Color.A,
                    TextureId = spr.TextureId,
                    SortOrder = spr.SortOrder,
                    FlipX = spr.FlipX,
                    FlipY = spr.FlipY,
                    Visible = spr.Visible,
                };
            }

            SpriteAnim2D anim;
            if (info.HasAnim != 0 && api->GetSpriteAnim != null &&
                api->GetSpriteAnim(_viewport.EngineHandle, info.Id, &anim) != 0)
            {
                dto.SpriteAnim = new SpriteAnimSnapshotDto
                {
                    FrameCount = anim.FrameCount,
                    CurrentFrame = anim.CurrentFrame,
                    Cols = anim.Cols,
                    Rows = anim.Rows,
                    Fps = anim.Fps,
                    Timer = anim.Timer,
                    Playing = anim.Playing,
                };
            }

            RigidBody2D rb;
            if (info.HasRigidBody != 0 && api->GetRigidBody2D(_viewport.EngineHandle, info.Id, &rb) != 0)
            {
                dto.RigidBody = new RigidBodySnapshotDto
                {
                    Vx = rb.Velocity.X,
                    Vy = rb.Velocity.Y,
                    HalfW = rb.HalfExtents.X,
                    HalfH = rb.HalfExtents.Y,
                    Restitution = rb.Restitution,
                    GravityScale = rb.GravityScale,
                    IsStatic = rb.IsStatic,
                    IsTrigger = rb.IsTrigger,
                    UseCircle = rb.UseCircle,
                };
            }

            if (info.HasParallax != 0 && api->GetParallax2D != null)
            {
                Parallax2D px;
                if (api->GetParallax2D(_viewport.EngineHandle, info.Id, &px) != 0)
                {
                    dto.Parallax = new ParallaxSnapshotDto { FactorX = px.FactorX, FactorY = px.FactorY };
                }
            }

            if (info.HasParticles != 0 && api->GetParticleEmitter != null)
            {
                ParticleEmitter2D pe;
                if (api->GetParticleEmitter(_viewport.EngineHandle, info.Id, &pe) != 0)
                {
                    dto.Particles = new ParticleSnapshotDto
                    {
                        Rate = pe.Rate,
                        Lifetime = pe.Lifetime,
                        SpeedMin = pe.SpeedMin,
                        SpeedMax = pe.SpeedMax,
                        AngleRad = pe.AngleRad,
                        SpreadRad = pe.SpreadRad,
                        SizeStart = pe.SizeStart,
                        SizeEnd = pe.SizeEnd,
                        GravityY = pe.GravityY,
                        StartR = pe.ColorStart.R,
                        StartG = pe.ColorStart.G,
                        StartB = pe.ColorStart.B,
                        StartA = pe.ColorStart.A,
                        EndR = pe.ColorEnd.R,
                        EndG = pe.ColorEnd.G,
                        EndB = pe.ColorEnd.B,
                        EndA = pe.ColorEnd.A,
                        TextureId = pe.TextureId,
                        SortOrder = pe.SortOrder,
                        MaxParticles = pe.MaxParticles,
                        Emitting = pe.Emitting,
                    };
                }
            }

            if (info.HasTilemap != 0 && api->GetTilemap2D != null && api->GetTilemapTile != null)
            {
                Tilemap2D tm;
                if (api->GetTilemap2D(_viewport.EngineHandle, info.Id, &tm) != 0 && tm.Cols > 0 && tm.Rows > 0)
                {
                    int total = (int)(tm.Cols * tm.Rows);
                    var tiles = new int[total];
                    for (uint r = 0; r < tm.Rows; ++r)
                    {
                        for (uint c = 0; c < tm.Cols; ++c)
                        {
                            int tid = api->GetTilemapTile(_viewport.EngineHandle, info.Id, c, r);
                            tiles[(int)(r * tm.Cols + c)] = tid >= 0 ? tid : 0;
                        }
                    }
                    dto.Tilemap = new TilemapSnapshotDto
                    {
                        Cols = tm.Cols,
                        Rows = tm.Rows,
                        TileSize = tm.TileSize,
                        TextureId = tm.TextureId,
                        AtlasCols = tm.AtlasCols,
                        AtlasRows = tm.AtlasRows,
                        SortOrder = tm.SortOrder,
                        Visible = tm.Visible,
                        Tiles = tiles,
                    };
                }
            }

            if (api->GetPointLight2D != null)
            {
                PointLight2D pl;
                if (api->GetPointLight2D(_viewport.EngineHandle, info.Id, &pl) != 0)
                {
                    dto.PointLight = new PointLightSnapshotDto
                    {
                        R = pl.Color.R,
                        G = pl.Color.G,
                        B = pl.Color.B,
                        A = pl.Color.A,
                        Intensity = pl.Intensity,
                        Radius = pl.Radius,
                        Falloff = pl.Falloff,
                        OffsetX = pl.Offset.X,
                        OffsetY = pl.Offset.Y,
                        Enabled = pl.Enabled,
                    };
                }
            }

            if (info.HasRigidBody != 0 && api->GetPhysicsFilter != null)
            {
                PhysicsFilter2D pf;
                if (api->GetPhysicsFilter(_viewport.EngineHandle, info.Id, &pf) != 0)
                {
                    dto.PhysicsFilter = new PhysicsFilterSnapshotDto
                    {
                        Layer = pf.Layer,
                        Mask = pf.Mask,
                        IsOneWay = pf.IsOneWay,
                    };
                }
            }

            string animState = ReadAnimStateName(api, _viewport.EngineHandle, info.Id);
            if (!string.IsNullOrEmpty(animState))
            {
                dto.ActiveAnimState = animState;
            }
            if (_entityMetaByName.TryGetValue(ename, out var extra))
            {
                dto.ScriptName = extra.ScriptName;
                dto.DefaultAnimState = extra.DefaultAnimState;
            }

            entities.Add(dto);
        }

        var snap = new SceneSnapshotDto
        {
            SelectedEntityId = _selectedEntityId,
            Camera = new CameraSnapshotDto
            {
                X = cam.Position.X,
                Y = cam.Position.Y,
                Zoom = cam.Zoom,
                RotationRad = cam.RotationRad,
                ClearR = cam.ClearColor.R,
                ClearG = cam.ClearColor.G,
                ClearB = cam.ClearColor.B,
                ClearA = cam.ClearColor.A,
            },
            CameraFollow = cfDto,
            Lighting = new LightingSnapshotDto
            {
                AmbientR = lightCfg.AmbientColor.R,
                AmbientG = lightCfg.AmbientColor.G,
                AmbientB = lightCfg.AmbientColor.B,
                AmbientA = lightCfg.AmbientColor.A,
                AmbientIntensity = lightCfg.AmbientIntensity,
                BloomThreshold = lightCfg.BloomThreshold,
                BloomIntensity = lightCfg.BloomIntensity,
                LightingEnabled = lightCfg.LightingEnabled,
                BloomEnabled = lightCfg.BloomEnabled,
            },
            Entities = entities,
        };

        return JsonSerializer.Serialize(snap);
    }

    private unsafe void RestoreSceneSnapshot(string json, bool reloadScripts)
    {
        if (_viewport == null || _viewport.EngineHandle == 0 || string.IsNullOrEmpty(json)) return;
        if (TryRestoreSceneSnapshot3D(json)) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null) return;

        SceneSnapshotDto? snap;
        try
        {
            snap = JsonSerializer.Deserialize<SceneSnapshotDto>(json);
        }
        catch
        {
            return;
        }
        if (snap == null) return;

        EntityInfo[] liveItems = new EntityInfo[256];
        uint liveCount;
        fixed (EntityInfo* ptr = liveItems)
        {
            liveCount = api->ListEntities(_viewport.EngineHandle, ptr, (uint)liveItems.Length);
        }

        var liveById = new Dictionary<ulong, string>((int)liveCount);
        for (int i = 0; i < (int)liveCount; ++i)
        {
            if (liveItems[i].Active != 0)
            {
                liveById[liveItems[i].Id] = liveItems[i].GetName();
            }
        }

        var snapById = new Dictionary<ulong, EntitySnapshotDto>(snap.Entities.Count);
        foreach (var ent in snap.Entities)
        {
            snapById[ent.Id] = ent;
        }

        foreach (var kv in liveById)
        {
            if (!snapById.TryGetValue(kv.Key, out var targetEnt) ||
                !string.Equals(kv.Value, targetEnt.Name, StringComparison.Ordinal))
            {
                api->DestroyEntity(_viewport.EngineHandle, kv.Key);
            }
        }

        var idMap = new Dictionary<ulong, ulong>(snap.Entities.Count);
        var nameToId = new Dictionary<string, ulong>(snap.Entities.Count, StringComparer.Ordinal);

        foreach (var ent in snap.Entities)
        {
            ulong entityId;
            bool spawnedNew = false;
            if (liveById.TryGetValue(ent.Id, out var existingName) &&
                string.Equals(existingName, ent.Name, StringComparison.Ordinal))
            {
                entityId = ent.Id;
            }
            else
            {
                byte[] utf8 = Encoding.UTF8.GetBytes(ent.Name + "\0");
                fixed (byte* pName = utf8)
                {
                    entityId = api->SpawnEntity(_viewport.EngineHandle, pName);
                }
                if (entityId == 0) continue;
                spawnedNew = true;
            }

            idMap[ent.Id] = entityId;
            nameToId[ent.Name] = entityId;

            Transform2D tx = new()
            {
                Position = new Vec2(ent.X, ent.Y),
                Scale = new Vec2(ent.Sx, ent.Sy),
                RotationRad = ent.RotationRad,
                ZBias = ent.ZBias,
            };
            api->SetTransform2D(_viewport.EngineHandle, entityId, &tx);

            if (ent.Sprite != null)
            {
                Sprite2D spr = new()
                {
                    UvRect = new OsmiumRect { X = ent.Sprite.UvX, Y = ent.Sprite.UvY, W = ent.Sprite.UvW, H = ent.Sprite.UvH },
                    Size = new Vec2(ent.Sprite.SizeW, ent.Sprite.SizeH),
                    Pivot = new Vec2(ent.Sprite.PivotX, ent.Sprite.PivotY),
                    Color = new ColorRgba8(ent.Sprite.R, ent.Sprite.G, ent.Sprite.B, ent.Sprite.A),
                    TextureId = ent.Sprite.TextureId,
                    SortOrder = ent.Sprite.SortOrder,
                    FlipX = ent.Sprite.FlipX,
                    FlipY = ent.Sprite.FlipY,
                    Visible = ent.Sprite.Visible,
                };
                api->AttachSprite2D(_viewport.EngineHandle, entityId, &spr);
            }

            if (ent.SpriteAnim != null && api->AttachSpriteAnim != null)
            {
                SpriteAnim2D anim = new()
                {
                    FrameCount = ent.SpriteAnim.FrameCount,
                    CurrentFrame = ent.SpriteAnim.CurrentFrame,
                    Cols = ent.SpriteAnim.Cols,
                    Rows = ent.SpriteAnim.Rows,
                    Fps = ent.SpriteAnim.Fps,
                    Timer = ent.SpriteAnim.Timer,
                    Playing = ent.SpriteAnim.Playing,
                };
                if (spawnedNew || api->SetSpriteAnim == null)
                {
                    api->AttachSpriteAnim(_viewport.EngineHandle, entityId, &anim);
                }
                else
                {
                    api->SetSpriteAnim(_viewport.EngineHandle, entityId, &anim);
                }
            }

            if (ent.RigidBody != null)
            {
                RigidBody2D rb = new()
                {
                    Velocity = new Vec2(ent.RigidBody.Vx, ent.RigidBody.Vy),
                    HalfExtents = new Vec2(ent.RigidBody.HalfW, ent.RigidBody.HalfH),
                    Restitution = ent.RigidBody.Restitution,
                    GravityScale = ent.RigidBody.GravityScale,
                    IsStatic = ent.RigidBody.IsStatic,
                    IsTrigger = ent.RigidBody.IsTrigger,
                    UseCircle = ent.RigidBody.UseCircle,
                };
                api->AttachRigidBody2D(_viewport.EngineHandle, entityId, &rb);
            }

            if (ent.Parallax != null && api->SetParallax2D != null)
            {
                Parallax2D px = new() { FactorX = ent.Parallax.FactorX, FactorY = ent.Parallax.FactorY };
                api->SetParallax2D(_viewport.EngineHandle, entityId, &px);
            }

            if (ent.Particles != null && api->AttachParticleEmitter != null)
            {
                ParticleEmitter2D pe = new()
                {
                    Rate = ent.Particles.Rate,
                    Lifetime = ent.Particles.Lifetime,
                    SpeedMin = ent.Particles.SpeedMin,
                    SpeedMax = ent.Particles.SpeedMax,
                    AngleRad = ent.Particles.AngleRad,
                    SpreadRad = ent.Particles.SpreadRad,
                    SizeStart = ent.Particles.SizeStart,
                    SizeEnd = ent.Particles.SizeEnd,
                    GravityY = ent.Particles.GravityY,
                    ColorStart = new ColorRgba8(ent.Particles.StartR, ent.Particles.StartG, ent.Particles.StartB, ent.Particles.StartA),
                    ColorEnd = new ColorRgba8(ent.Particles.EndR, ent.Particles.EndG, ent.Particles.EndB, ent.Particles.EndA),
                    TextureId = ent.Particles.TextureId,
                    SortOrder = ent.Particles.SortOrder,
                    MaxParticles = ent.Particles.MaxParticles,
                    Emitting = ent.Particles.Emitting,
                };
                api->AttachParticleEmitter(_viewport.EngineHandle, entityId, &pe);
            }

            if (ent.Tilemap != null && api->AttachTilemap2D != null && ent.Tilemap.Tiles.Length > 0)
            {
                Tilemap2D tm = new()
                {
                    Cols = ent.Tilemap.Cols,
                    Rows = ent.Tilemap.Rows,
                    TileSize = ent.Tilemap.TileSize,
                    TextureId = ent.Tilemap.TextureId,
                    AtlasCols = ent.Tilemap.AtlasCols,
                    AtlasRows = ent.Tilemap.AtlasRows,
                    SortOrder = ent.Tilemap.SortOrder,
                    Visible = ent.Tilemap.Visible,
                };
                fixed (int* pTiles = ent.Tilemap.Tiles)
                {
                    api->AttachTilemap2D(_viewport.EngineHandle, entityId, &tm, pTiles);
                }
            }

            if (api->AttachPointLight2D != null)
            {
                if (ent.PointLight != null)
                {
                    PointLight2D pl = new()
                    {
                        Color = new ColorRgba8(ent.PointLight.R, ent.PointLight.G, ent.PointLight.B, ent.PointLight.A),
                        Intensity = ent.PointLight.Intensity,
                        Radius = ent.PointLight.Radius,
                        Falloff = ent.PointLight.Falloff,
                        Offset = new Vec2(ent.PointLight.OffsetX, ent.PointLight.OffsetY),
                        Enabled = ent.PointLight.Enabled,
                    };
                    api->AttachPointLight2D(_viewport.EngineHandle, entityId, &pl);
                }
                else if (api->GetPointLight2D != null)
                {
                    PointLight2D existingLight;
                    if (api->GetPointLight2D(_viewport.EngineHandle, entityId, &existingLight) != 0 && existingLight.Enabled != 0)
                    {
                        existingLight.Enabled = 0;
                        api->AttachPointLight2D(_viewport.EngineHandle, entityId, &existingLight);
                    }
                }
            }

            if (ent.PhysicsFilter != null && api->SetPhysicsFilter != null)
            {
                PhysicsFilter2D pf = new()
                {
                    Layer = ent.PhysicsFilter.Layer,
                    Mask = ent.PhysicsFilter.Mask,
                    IsOneWay = ent.PhysicsFilter.IsOneWay,
                };
                api->SetPhysicsFilter(_viewport.EngineHandle, entityId, &pf);
            }

            if (spawnedNew && _entityMetaByName.TryGetValue(ent.Name, out var meta))
            {
                if (api->AddAnimState != null)
                {
                    foreach (var stMeta in meta.AnimStates)
                    {
                        AnimState2D stCopy = stMeta.State;
                        byte[] stUtf8 = Encoding.UTF8.GetBytes(stMeta.Name + "\0");
                        fixed (byte* pSt = stUtf8)
                        {
                            api->AddAnimState(_viewport.EngineHandle, entityId, pSt, &stCopy);
                        }
                    }
                }

                string? stateToPlay = !string.IsNullOrEmpty(ent.ActiveAnimState) ? ent.ActiveAnimState : meta.DefaultAnimState;
                if (!string.IsNullOrEmpty(stateToPlay) && api->PlayAnimState != null)
                {
                    byte[] psUtf8 = Encoding.UTF8.GetBytes(stateToPlay + "\0");
                    fixed (byte* pPs = psUtf8)
                    {
                        api->PlayAnimState(_viewport.EngineHandle, entityId, pPs);
                    }
                }

                if (!string.IsNullOrEmpty(meta.ScriptName))
                {
                    byte[] scUtf8 = Encoding.UTF8.GetBytes(meta.ScriptName + "\0");
                    fixed (byte* pSc = scUtf8)
                    {
                        api->AttachScript(_viewport.EngineHandle, entityId, pSc);
                    }
                }
            }
            else if (!string.IsNullOrEmpty(ent.ActiveAnimState) && api->PlayAnimState != null)
            {
                byte[] psUtf8 = Encoding.UTF8.GetBytes(ent.ActiveAnimState + "\0");
                fixed (byte* pPs = psUtf8)
                {
                    api->PlayAnimState(_viewport.EngineHandle, entityId, pPs);
                }
            }
        }

        Camera2D cam = new()
        {
            Position = new Vec2(snap.Camera.X, snap.Camera.Y),
            Zoom = snap.Camera.Zoom,
            RotationRad = snap.Camera.RotationRad,
            ClearColor = new ColorRgba8(snap.Camera.ClearR, snap.Camera.ClearG, snap.Camera.ClearB, snap.Camera.ClearA),
        };
        api->SetCamera2D(_viewport.EngineHandle, &cam);

        if (api->SetLightingConfig != null)
        {
            LightingConfig2D lcfg = new()
            {
                AmbientColor = new ColorRgba8(snap.Lighting.AmbientR, snap.Lighting.AmbientG, snap.Lighting.AmbientB, snap.Lighting.AmbientA),
                AmbientIntensity = snap.Lighting.AmbientIntensity,
                BloomThreshold = snap.Lighting.BloomThreshold,
                BloomIntensity = snap.Lighting.BloomIntensity,
                LightingEnabled = snap.Lighting.LightingEnabled,
                BloomEnabled = snap.Lighting.BloomEnabled,
            };
            api->SetLightingConfig(_viewport.EngineHandle, &lcfg);
        }

        if (snap.CameraFollow != null && api->SetCameraFollow != null)
        {
            ulong target = 0;
            if (!idMap.TryGetValue(snap.CameraFollow.TargetId, out target) &&
                !string.IsNullOrEmpty(snap.CameraFollow.TargetName))
            {
                nameToId.TryGetValue(snap.CameraFollow.TargetName, out target);
            }
            if (target != 0)
            {
                CameraFollow2D cf = new()
                {
                    Target = target,
                    SmoothSpeed = snap.CameraFollow.SmoothSpeed,
                    ShakeIntensity = snap.CameraFollow.ShakeIntensity,
                    ShakeDecay = snap.CameraFollow.ShakeDecay,
                    Offset = new Vec2(snap.CameraFollow.OffsetX, snap.CameraFollow.OffsetY),
                };
                api->SetCameraFollow(_viewport.EngineHandle, &cf);
            }
        }

        if (reloadScripts)
        {
            string? dll = FindSandboxScriptsDll(AppContext.BaseDirectory);
            if (dll != null)
            {
                NativeExports.osmium_engine_reload_scripts(_viewport.EngineHandle, dll);
            }
        }

        ulong restoredSel = 0;
        if (snap.SelectedEntityId != 0)
        {
            idMap.TryGetValue(snap.SelectedEntityId, out restoredSel);
        }

        RefreshHierarchy();
        SelectEntity(restoredSel, syncHierarchyList: true);
        PopulateSceneLightingInspector();
    }

    private sealed record AssetItemEntry(string RelativePath, string FullPath, string Kind)
    {
        public override string ToString() => $"{Kind} {RelativePath}";
    }

    private sealed record AnimStateMeta(string Name, AnimState2D State);
    private sealed record EntityExtraMeta(string? ScriptName, string? DefaultAnimState, List<AnimStateMeta> AnimStates);

    private sealed class SceneSnapshotDto
    {
        public ulong SelectedEntityId { get; set; }
        public CameraSnapshotDto Camera { get; set; } = new();
        public CameraFollowSnapshotDto? CameraFollow { get; set; }
        public LightingSnapshotDto Lighting { get; set; } = new();
        public List<EntitySnapshotDto> Entities { get; set; } = new();
    }

    private sealed class CameraSnapshotDto
    {
        public float X { get; set; }
        public float Y { get; set; }
        public float Zoom { get; set; } = 1.0f;
        public float RotationRad { get; set; }
        public byte ClearR { get; set; }
        public byte ClearG { get; set; }
        public byte ClearB { get; set; }
        public byte ClearA { get; set; } = 255;
    }

    private sealed class CameraFollowSnapshotDto
    {
        public ulong TargetId { get; set; }
        public string TargetName { get; set; } = string.Empty;
        public float SmoothSpeed { get; set; }
        public float ShakeIntensity { get; set; }
        public float ShakeDecay { get; set; }
        public float OffsetX { get; set; }
        public float OffsetY { get; set; }
    }

    private sealed class LightingSnapshotDto
    {
        public byte AmbientR { get; set; } = 255;
        public byte AmbientG { get; set; } = 255;
        public byte AmbientB { get; set; } = 255;
        public byte AmbientA { get; set; } = 255;
        public float AmbientIntensity { get; set; } = 1.0f;
        public float BloomThreshold { get; set; } = 0.85f;
        public float BloomIntensity { get; set; } = 0.45f;
        public byte LightingEnabled { get; set; }
        public byte BloomEnabled { get; set; }
    }

    private sealed class EntitySnapshotDto
    {
        public ulong Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public float X { get; set; }
        public float Y { get; set; }
        public float Sx { get; set; } = 1.0f;
        public float Sy { get; set; } = 1.0f;
        public float RotationRad { get; set; }
        public float ZBias { get; set; }
        public SpriteSnapshotDto? Sprite { get; set; }
        public SpriteAnimSnapshotDto? SpriteAnim { get; set; }
        public RigidBodySnapshotDto? RigidBody { get; set; }
        public ParallaxSnapshotDto? Parallax { get; set; }
        public ParticleSnapshotDto? Particles { get; set; }
        public TilemapSnapshotDto? Tilemap { get; set; }
        public PointLightSnapshotDto? PointLight { get; set; }
        public PhysicsFilterSnapshotDto? PhysicsFilter { get; set; }
        public string? ActiveAnimState { get; set; }
        public string? ScriptName { get; set; }
        public string? DefaultAnimState { get; set; }
    }

    private sealed class SpriteSnapshotDto
    {
        public float UvX { get; set; }
        public float UvY { get; set; }
        public float UvW { get; set; } = 1.0f;
        public float UvH { get; set; } = 1.0f;
        public float SizeW { get; set; } = 1.0f;
        public float SizeH { get; set; } = 1.0f;
        public float PivotX { get; set; } = 0.5f;
        public float PivotY { get; set; } = 0.5f;
        public byte R { get; set; } = 255;
        public byte G { get; set; } = 255;
        public byte B { get; set; } = 255;
        public byte A { get; set; } = 255;
        public uint TextureId { get; set; }
        public int SortOrder { get; set; }
        public byte FlipX { get; set; }
        public byte FlipY { get; set; }
        public byte Visible { get; set; } = 1;
    }

    private sealed class SpriteAnimSnapshotDto
    {
        public uint FrameCount { get; set; }
        public uint CurrentFrame { get; set; }
        public uint Cols { get; set; }
        public uint Rows { get; set; }
        public float Fps { get; set; }
        public float Timer { get; set; }
        public int Playing { get; set; }
    }

    private sealed class RigidBodySnapshotDto
    {
        public float Vx { get; set; }
        public float Vy { get; set; }
        public float HalfW { get; set; }
        public float HalfH { get; set; }
        public float Restitution { get; set; }
        public float GravityScale { get; set; }
        public byte IsStatic { get; set; }
        public byte IsTrigger { get; set; }
        public byte UseCircle { get; set; }
    }

    private sealed class ParallaxSnapshotDto
    {
        public float FactorX { get; set; }
        public float FactorY { get; set; }
    }

    private sealed class ParticleSnapshotDto
    {
        public float Rate { get; set; }
        public float Lifetime { get; set; }
        public float SpeedMin { get; set; }
        public float SpeedMax { get; set; }
        public float AngleRad { get; set; }
        public float SpreadRad { get; set; }
        public float SizeStart { get; set; }
        public float SizeEnd { get; set; }
        public float GravityY { get; set; }
        public byte StartR { get; set; }
        public byte StartG { get; set; }
        public byte StartB { get; set; }
        public byte StartA { get; set; }
        public byte EndR { get; set; }
        public byte EndG { get; set; }
        public byte EndB { get; set; }
        public byte EndA { get; set; }
        public uint TextureId { get; set; }
        public int SortOrder { get; set; }
        public uint MaxParticles { get; set; }
        public byte Emitting { get; set; }
    }

    private sealed class TilemapSnapshotDto
    {
        public uint Cols { get; set; }
        public uint Rows { get; set; }
        public float TileSize { get; set; }
        public uint TextureId { get; set; }
        public uint AtlasCols { get; set; }
        public uint AtlasRows { get; set; }
        public int SortOrder { get; set; }
        public byte Visible { get; set; }
        public int[] Tiles { get; set; } = [];
    }

    private sealed class PointLightSnapshotDto
    {
        public byte R { get; set; }
        public byte G { get; set; }
        public byte B { get; set; }
        public byte A { get; set; }
        public float Intensity { get; set; }
        public float Radius { get; set; }
        public float Falloff { get; set; }
        public float OffsetX { get; set; }
        public float OffsetY { get; set; }
        public byte Enabled { get; set; }
    }

    private sealed class PhysicsFilterSnapshotDto
    {
        public uint Layer { get; set; }
        public uint Mask { get; set; }
        public byte IsOneWay { get; set; }
    }

    private void AppendLog(string msg)
    {
        if (string.IsNullOrWhiteSpace(msg)) return;
        Dispatcher.BeginInvoke(() =>
        {
            TxtLog.AppendText($"{msg}\n");
            TxtLog.ScrollToEnd();
        });
    }
}
