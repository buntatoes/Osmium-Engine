using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using Osmium.Sdk;

namespace Osmium.Editor;

public partial class MainWindow
{
    private string _activeSampleDirName = "sandbox_2d";
    private bool _switchingSample;
    private readonly List<EntityInfo3D> _cachedEntities3D = new();

    private bool _isRightMouseHeld3D;
    private bool _isAltOrbit3D;
    private bool _isMiddlePan3D;
    private float _lastMouseX3D;
    private float _lastMouseY3D;

    private uint _gizmoMode3D = (uint)GizmoMode3D.Translate;
    private uint _hoveredAxis3D;
    private uint _activeAxis3D;
    private bool _isGizmo3DDragging;
    private double _gizmoDragStartParam;
    private Transform3D _gizmoDragStartTx3D;
    private Vec3d _gizmoDragAxisDir;
    private string? _gestureBaseline3dJson;

    private unsafe bool IsScene3D()
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return false;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        return api != null && api->GetSceneMode != null && api->GetSceneMode(_viewport.EngineHandle) == (uint)SceneMode.Mode3D;
    }

    private void SyncEditorModeUi()
    {
        bool is3d = IsScene3D();
        Title = is3d ? "Osmium Engine Editor (3D)" : "Osmium Engine Editor (2D)";
        PnlToolbar2D.Visibility = is3d ? Visibility.Collapsed : Visibility.Visible;
        PnlToolbar3D.Visibility = is3d ? Visibility.Visible : Visibility.Collapsed;
        BtnSpawnSprite.Visibility = is3d ? Visibility.Collapsed : Visibility.Visible;
        BtnSpawnEntity3D.Visibility = is3d ? Visibility.Visible : Visibility.Collapsed;
        PnlTransform2D.Visibility = is3d ? Visibility.Collapsed : Visibility.Visible;
        PnlInspector3D.Visibility = is3d ? Visibility.Visible : Visibility.Collapsed;
        PnlSceneLighting.Visibility = is3d ? Visibility.Collapsed : Visibility.Visible;
        if (is3d)
        {
            PnlSpriteInspector.Visibility = Visibility.Collapsed;
            PnlRigidBodyInspector.Visibility = Visibility.Collapsed;
            PnlParallaxInspector.Visibility = Visibility.Collapsed;
            PnlAnimStateInspector.Visibility = Visibility.Collapsed;
            PnlParticlesInspector.Visibility = Visibility.Collapsed;
            PnlPointLightInspector.Visibility = Visibility.Collapsed;
            PnlPhysicsFilterInspector.Visibility = Visibility.Collapsed;
            PushGizmo3DState();
        }
        UpdateFooterStatus(_lastFooterBackend.Length > 0 ? _lastFooterBackend : "Vulkan");
    }

    private string? FindScriptsDllForActiveSample(string baseDir)
    {
        string dllName = _activeSampleDirName == "open_world_sandbox" ? "Sandbox3D.Scripts.dll" : "Sandbox2D.Scripts.dll";
        string local = Path.Combine(baseDir, dllName);
        if (File.Exists(local)) return local;

        string? siblingInstall = _activeSampleDirName == "open_world_sandbox"
            ? Path.GetFullPath(Path.Combine(baseDir, "..", "open_world_sandbox", dllName))
            : Path.GetFullPath(Path.Combine(baseDir, "..", "sandbox_2d_vulkan", dllName));
        if (File.Exists(siblingInstall)) return siblingInstall;

        string? root = FindRepoRoot();
        if (root == null) return null;
        string rel = Path.Combine(root, "samples", _activeSampleDirName, "scripts", "bin", "Release", "net10.0", dllName);
        if (File.Exists(rel)) return rel;
        string dbg = Path.Combine(root, "samples", _activeSampleDirName, "scripts", "bin", "Debug", "net10.0", dllName);
        return File.Exists(dbg) ? dbg : null;
    }

    private string? FindSceneForActiveSample()
    {
        string preferred = _activeSampleDirName == "open_world_sandbox" ? "open_world.oscene" : "arena.oscene";
        string? root = FindRepoRoot();
        if (root != null)
        {
            string scenesDir = Path.Combine(root, "samples", _activeSampleDirName, "scenes");
            string candidate = Path.Combine(scenesDir, preferred);
            if (File.Exists(candidate)) return candidate;
            if (Directory.Exists(scenesDir))
            {
                string? first = Directory.GetFiles(scenesDir, "*.oscene").OrderBy(p => p, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                if (first != null) return first;
            }
        }

        string baseDir = AppContext.BaseDirectory;
        string[] installDirs = _activeSampleDirName == "open_world_sandbox"
            ? new[]
            {
                Path.GetFullPath(Path.Combine(baseDir, "..", "open_world_sandbox", "scenes")),
                Path.GetFullPath(Path.Combine(baseDir, "..", "samples", "open_world_sandbox", "scenes")),
            }
            : new[]
            {
                Path.GetFullPath(Path.Combine(baseDir, "..", "sandbox_2d_vulkan", "scenes")),
                Path.GetFullPath(Path.Combine(baseDir, "..", "sandbox_2d_d3d11", "scenes")),
                Path.GetFullPath(Path.Combine(baseDir, "..", "samples", "sandbox_2d", "scenes")),
            };

        foreach (string dir in installDirs)
        {
            string cand = Path.Combine(dir, preferred);
            if (File.Exists(cand)) return cand;
            if (Directory.Exists(dir))
            {
                string? first = Directory.GetFiles(dir, "*.oscene").OrderBy(p => p, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                if (first != null) return first;
            }
        }
        return null;
    }

    private unsafe void CmbSampleProject_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _switchingSample || _viewport == null || _viewport.EngineHandle == 0) return;
        string targetSample = CmbSampleProject.SelectedIndex == 1 ? "open_world_sandbox" : "sandbox_2d";
        if (string.Equals(_activeSampleDirName, targetSample, StringComparison.Ordinal)) return;

        _activeSampleDirName = targetSample;
        _switchingSample = true;
        try
        {
            _hasPlaySession = false;
            _isPlaying = false;
            _prePlaySnapshotJson = null;
            _selectedEntityId = 0;
            NativeExports.osmium_engine_set_playing(_viewport.EngineHandle, 0);

            // 3D Open World requires the Vulkan renderer; auto-switch from D3D11 cleanly.
            if (_activeSampleDirName == "open_world_sandbox" && _viewport.RequestedBackend == GraphicsBackend.D3D11)
            {
                AppendLog("3D Open World uses Vulkan; switching editor viewport backend from D3D11 to Vulkan...");
                _switchingSample = false;
                CmbBackend.SelectedIndex = 0;
                return;
            }

            string? dll = FindScriptsDllForActiveSample(AppContext.BaseDirectory);
            if (dll != null)
            {
                NativeExports.osmium_engine_reload_scripts(_viewport.EngineHandle, dll);
            }

            string? scene = FindSceneForActiveSample();
            if (scene != null)
            {
                OpenSceneFile(scene);
            }
            else if (_activeSampleDirName == "open_world_sandbox")
            {
                SeedFallbackScene3D();
            }

            RefreshPrefabList();
            RefreshAssetsList();
            SyncEditorModeUi();
            UpdateEditorButtons();
            AppendLog($"Switched editor sample project -> samples/{_activeSampleDirName}");
        }
        catch (Exception ex)
        {
            AppendLog($"Failed switching sample project to {_activeSampleDirName}: {ex.Message}");
        }
        finally
        {
            _switchingSample = false;
        }
    }

    private unsafe void SeedFallbackScene3D()
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->SetSceneMode == null) return;

        // Clear any leftover 2D entities before seeding the fallback 3D world
        if (api->ListEntities != null && api->DestroyEntity != null)
        {
            EntityInfo[] existing = new EntityInfo[256];
            uint n;
            fixed (EntityInfo* pExisting = existing)
            {
                n = api->ListEntities(_viewport.EngineHandle, pExisting, (uint)existing.Length);
            }
            for (int i = 0; i < (int)n; ++i)
            {
                api->DestroyEntity(_viewport.EngineHandle, existing[i].Id);
            }
        }
        _selectedEntityId = 0;

        api->SetSceneMode(_viewport.EngineHandle, (uint)SceneMode.Mode3D);

        Camera3D cam = Camera3D.Default;
        cam.Position = new Vec3d(0.0, 6.0, 14.0);
        cam.YawRad = 0.0f;
        cam.PitchRad = -0.25f;
        api->SetCamera3D(_viewport.EngineHandle, &cam);

        byte[] floorName = "Ground\0"u8.ToArray();
        fixed (byte* pFloor = floorName)
        {
            ulong floor = api->SpawnEntity(_viewport.EngineHandle, pFloor);
            Transform3D ftx = Transform3D.Default;
            ftx.WorldPosition = new Vec3d(0.0, -0.5, 0.0);
            ftx.Scale = new Vec3(40.0f, 1.0f, 40.0f);
            api->SetTransform3D(_viewport.EngineHandle, floor, &ftx);
            MeshRenderer3D mr = new()
            {
                MeshId = (uint)PrimitiveMesh3D.Box,
                Material = new MaterialPbr { BaseColor = new ColorRgba8(72, 92, 74, 255), Metallic = 0.0f, Roughness = 0.85f, UvScaleX = 8, UvScaleY = 8 },
                CastShadows = 0,
                ReceiveShadows = 1,
                Visible = 1,
            };
            api->AttachMesh3D(_viewport.EngineHandle, floor, &mr);
            RigidBody3D rb = new() { Shape = (byte)ShapeType3D.Box, MotionType = (byte)MotionType3D.Static, HalfExtents = new Vec3(20.0f, 0.5f, 20.0f), Friction = 0.8f };
            api->AttachRigidBody3D(_viewport.EngineHandle, floor, &rb);
        }

        SyncEditorModeUi();
        RefreshHierarchy();
        PopulateInspector();
    }

    private unsafe void OnFrameTick3D(NativeEngineApi* api, FrameStats stats, string backend, float dt)
    {
        if (_isRightMouseHeld3D && _viewport != null)
        {
            Camera3D cam;
            api->GetCamera3D(_viewport.EngineHandle, &cam);
            float moveFwd = (Keyboard.IsKeyDown(Key.W) ? 1.0f : 0.0f) - (Keyboard.IsKeyDown(Key.S) ? 1.0f : 0.0f);
            float moveRight = (Keyboard.IsKeyDown(Key.D) ? 1.0f : 0.0f) - (Keyboard.IsKeyDown(Key.A) ? 1.0f : 0.0f);
            float moveUp = (Keyboard.IsKeyDown(Key.E) ? 1.0f : 0.0f) - (Keyboard.IsKeyDown(Key.Q) ? 1.0f : 0.0f);
            if (MathF.Abs(moveFwd) > 0.01f || MathF.Abs(moveRight) > 0.01f || MathF.Abs(moveUp) > 0.01f)
            {
                GetCameraBasis3D(cam.YawRad, cam.PitchRad, out Vec3 fwd, out Vec3 right, out Vec3 up);
                float speed = (Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift)) ? 45.0f : 14.0f;
                Vec3 delta = (fwd * moveFwd + right * moveRight + up * moveUp) * (speed * dt);
                cam.Position = cam.Position + delta;
                cam.OrbitTarget = cam.Position + fwd * Math.Max(cam.OrbitDistance, 2.0f);
                api->SetCamera3D(_viewport.EngineHandle, &cam);
            }
        }

        WorldStats3D ws3 = default;
        if (api->GetWorldStats3D != null && _viewport != null)
        {
            api->GetWorldStats3D(_viewport.EngineHandle, &ws3);
        }
        TxtStats.Text = $"{backend} | 3D | {stats.FrameTimeMs:0.00} ms | Cells: {ws3.ActiveCells} | Bodies: {ws3.PhysicsBodies3D} | Veh: {ws3.ActiveVehicles} | Rag: {ws3.ActiveRagdolls} | Draws: {ws3.DrawCalls3D} | Tris: {ws3.Triangles3D}";
        if (!string.Equals(_lastFooterBackend, backend, StringComparison.Ordinal))
        {
            UpdateFooterStatus(backend);
        }

        if (++_hierarchyRefreshCounter % 15 == 0)
        {
            RefreshHierarchy();
            if (_selectedEntityId != 0 && !_isGizmo3DDragging && !IsAnyInspectorFieldFocused())
            {
                PopulateInspector();
            }
            UpdateV10TelemetryLabels(api);
            PollAgentInbox();
        }
    }

    private static void GetCameraBasis3D(float yawRad, float pitchRad, out Vec3 forward, out Vec3 right, out Vec3 up)
    {
        float cp = MathF.Cos(pitchRad);
        float sp = MathF.Sin(pitchRad);
        float sy = MathF.Sin(yawRad);
        float cy = MathF.Cos(yawRad);
        forward = new Vec3(sy * cp, sp, -cy * cp).Normalized();
        right = new Vec3(cy, 0.0f, sy).Normalized();
        up = new Vec3(
            right.Y * forward.Z - right.Z * forward.Y,
            right.Z * forward.X - right.X * forward.Z,
            right.X * forward.Y - right.Y * forward.X).Normalized();
    }

    private unsafe void PushGizmo3DState()
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->SetGizmo3DState == null) return;
        Gizmo3DState gs = new()
        {
            Mode = _gizmoMode3D,
            HoveredAxis = _hoveredAxis3D,
            ActiveAxis = _activeAxis3D,
            SnapStep = ChkSnap3D.IsChecked == true ? 0.25f : 0.0f,
            DrawColliders = (byte)(ChkDrawColliders3D.IsChecked == true ? 1 : 0),
            DrawGrid = (byte)(ChkDrawGrid3D.IsChecked == true ? 1 : 0),
            DrawRagdolls = (byte)(ChkDrawRagdolls3D.IsChecked == true ? 1 : 0),
            LocalSpace = 0,
        };
        api->SetGizmo3DState(_viewport.EngineHandle, &gs);
    }

    private void CmbGizmo3D_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        if (CmbGizmo3D.SelectedItem is ComboBoxItem item && item.Tag is string tag && uint.TryParse(tag, out uint mode))
        {
            _gizmoMode3D = mode;
            PushGizmo3DState();
        }
    }

    private void OnGizmo3DOptionsChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        PushGizmo3DState();
    }

    private unsafe void BtnFrameSelected3D_Click(object sender, RoutedEventArgs e) => FrameSelected3D();

    private ushort GetSelectedVoxelBlockId()
    {
        if (CmbVoxelBlock3D.SelectedItem is ComboBoxItem item && item.Tag is string tag && ushort.TryParse(tag, out ushort bid))
        {
            return bid;
        }
        return 1;
    }

    private unsafe void BtnGenVoxels3D_Click(object sender, RoutedEventArgs e)
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->VoxelGenerateTerrain == null) return;
        VoxelConfig cfg = VoxelConfig.Default;
        if (api->VoxelConfigure != null) api->VoxelConfigure(_viewport.EngineHandle, &cfg);
        uint chunks = api->VoxelGenerateTerrain(_viewport.EngineHandle, -1, 1, -1, 1, 1337u, 6, 4.5f);
        if (api->VoxelRebuildDirty != null) api->VoxelRebuildDirty(_viewport.EngineHandle, 64);
        ChkVoxelBrush3D.IsChecked = true;
        AppendLog($"Generated {chunks} procedural voxel chunks (Voxel Brush active: LMB=Place, Shift+LMB=Dig).");
    }

    private unsafe void BtnSaveVoxels3D_Click(object sender, RoutedEventArgs e)
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->VoxelSaveFile == null) return;
        var dlg = new SaveFileDialog { Filter = "Osmium Voxel World (*.ovox)|*.ovox", FileName = "world.ovox" };
        if (dlg.ShowDialog() != true) return;
        byte[] pathBytes = Encoding.UTF8.GetBytes(dlg.FileName + "\0");
        fixed (byte* p = pathBytes)
        {
            bool ok = api->VoxelSaveFile(_viewport.EngineHandle, p) != 0;
            AppendLog(ok ? $"Saved voxel world -> {dlg.FileName}" : "Failed to save .ovox voxel world.");
        }
    }

    private unsafe void BtnLoadVoxels3D_Click(object sender, RoutedEventArgs e)
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->VoxelLoadFile == null) return;
        var dlg = new OpenFileDialog { Filter = "Osmium Voxel World (*.ovox)|*.ovox" };
        if (dlg.ShowDialog() != true) return;
        byte[] pathBytes = Encoding.UTF8.GetBytes(dlg.FileName + "\0");
        fixed (byte* p = pathBytes)
        {
            bool ok = api->VoxelLoadFile(_viewport.EngineHandle, p) != 0;
            AppendLog(ok ? $"Loaded voxel world <- {dlg.FileName}" : "Failed to load .ovox voxel world.");
        }
    }

    private unsafe void BtnClearVoxels3D_Click(object sender, RoutedEventArgs e)
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api != null && api->VoxelClear != null)
        {
            api->VoxelClear(_viewport.EngineHandle);
            AppendLog("Cleared all voxel chunks.");
        }
    }

    private void OnEnvironment3DChanged(object sender, RoutedEventArgs e) => PushEnvironment3DFromUi();
    private void OnEnvironment3DSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => PushEnvironment3DFromUi();
    private void OnEnvironment3DComboChanged(object sender, SelectionChangedEventArgs e) => PushEnvironment3DFromUi();

    private unsafe void PushEnvironment3DFromUi()
    {
        if (!IsLoaded || _updatingInspector || _viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->SetEnvironment3D == null) return;
        float hour = (float)SldTimeOfDay3d.Value;
        TxtTimeOfDay3d.Text = $"Time {hour:0.0}h";
        byte weather = 0;
        if (CmbWeather3d.SelectedItem is ComboBoxItem wi && wi.Tag is string wtag && byte.TryParse(wtag, out byte wk))
        {
            weather = wk;
        }
        Environment3D env = Environment3D.Default;
        env.TimeOfDayHours = hour;
        env.DayLengthSec = 180.0f;
        env.WeatherKind = weather;
        env.WeatherIntensity = (float)SldWeatherInt3d.Value;
        env.AutoCycle = (byte)(ChkEnv3dAuto.IsChecked == true ? 1 : 0);
        env.Enabled = (byte)(ChkEnv3dEnabled.IsChecked == true ? 1 : 0);
        api->SetEnvironment3D(_viewport.EngineHandle, &env);
    }

    private unsafe void OnAtmosphereQuality3DChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _updatingInspector || _viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->SetAtmosphereQuality3D == null) return;
        AtmosphereQuality3D aq = AtmosphereQuality3D.Default;
        aq.SsaoEnabled = (byte)(ChkSsao3d.IsChecked == true ? 1 : 0);
        aq.CloudsEnabled = (byte)(ChkClouds3d.IsChecked == true ? 1 : 0);
        aq.WeatherParticlesEnabled = (byte)(ChkWeatherFx3d.IsChecked == true ? 1 : 0);
        aq.StarsEnabled = (byte)(ChkStars3d.IsChecked == true ? 1 : 0);
        api->SetAtmosphereQuality3D(_viewport.EngineHandle, &aq);
    }

    private void OnPixelArt2DChanged(object sender, RoutedEventArgs e) => PushPixelArt2DFromUi();
    private void OnPixelArt2DComboChanged(object sender, SelectionChangedEventArgs e) => PushPixelArt2DFromUi();

    private unsafe void PushPixelArt2DFromUi()
    {
        if (!IsLoaded || _updatingInspector || _viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->SetPixelArtConfig2D == null) return;
        uint vw = 320, vh = 180;
        if (CmbPixelRes2d.SelectedItem is ComboBoxItem ri && ri.Tag is string rtag)
        {
            if (rtag == "480x270") { vw = 480; vh = 270; }
            else if (rtag == "640x360") { vw = 640; vh = 360; }
        }
        uint pal = 0;
        if (CmbPixelPalette2d.SelectedItem is ComboBoxItem pi && pi.Tag is string ptag && uint.TryParse(ptag, out uint pp))
        {
            pal = pp;
        }
        PixelArtConfig2D cfg = PixelArtConfig2D.Default;
        cfg.VirtualWidth = vw;
        cfg.VirtualHeight = vh;
        cfg.PaletteTintPreset = pal;
        cfg.PalettePosterizeLevels = pal != 0 ? 8.0f : 0.0f;
        cfg.Enabled = (byte)(ChkPixelArt2d.IsChecked == true ? 1 : 0);
        cfg.IntegerScaling = (byte)(ChkPixelIntScale2d.IsChecked == true ? 1 : 0);
        cfg.SnapCameraToPixel = (byte)(ChkPixelSnapCam2d.IsChecked == true ? 1 : 0);
        cfg.CrtEnabled = (byte)(ChkPixelCrt2d.IsChecked == true ? 1 : 0);
        api->SetPixelArtConfig2D(_viewport.EngineHandle, &cfg);
    }

    private unsafe void FrameSelected3D()
    {
        if (_viewport == null || _viewport.EngineHandle == 0 || !IsScene3D()) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->GetCamera3D == null) return;

        Vec3d target = Vec3d.Zero;
        if (_selectedEntityId != 0 && api->GetTransform3D != null)
        {
            Transform3D tx;
            if (api->GetTransform3D(_viewport.EngineHandle, _selectedEntityId, &tx) != 0)
            {
                target = tx.WorldPosition;
            }
        }

        Camera3D cam;
        api->GetCamera3D(_viewport.EngineHandle, &cam);
        GetCameraBasis3D(cam.YawRad, cam.PitchRad, out Vec3 fwd, out _, out _);
        cam.OrbitTarget = target;
        cam.OrbitDistance = 12.0f;
        cam.Position = target - fwd * cam.OrbitDistance;
        api->SetCamera3D(_viewport.EngineHandle, &cam);
    }

    private void HandlePreviewKeyDown3D(KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0) return;
        if (IsAnyTextInputFocused()) return;
        if (_isRightMouseHeld3D) return;

        switch (e.Key)
        {
            case Key.W:
                CmbGizmo3D.SelectedIndex = 1;
                e.Handled = true;
                break;
            case Key.E:
                CmbGizmo3D.SelectedIndex = 2;
                e.Handled = true;
                break;
            case Key.R:
                CmbGizmo3D.SelectedIndex = 3;
                e.Handled = true;
                break;
            case Key.G:
                ChkSnap3D.IsChecked = !(ChkSnap3D.IsChecked == true);
                e.Handled = true;
                break;
            case Key.F:
                FrameSelected3D();
                e.Handled = true;
                break;
        }
    }

    private bool IsAnyTextInputFocused()
        => Keyboard.FocusedElement is TextBox || TxtCmdInput.IsKeyboardFocused || IsAnyInspectorFieldFocused();

    private unsafe void RefreshHierarchy3D(NativeEngineApi* api)
    {
        if (api->ListEntities3D == null) return;
        EntityInfo3D[] items = new EntityInfo3D[512];
        uint count;
        fixed (EntityInfo3D* ptr = items)
        {
            count = api->ListEntities3D(_viewport!.EngineHandle, ptr, (uint)items.Length);
        }

        _cachedEntities3D.Clear();
        int keepIndex = -1;
        List<string> labels = new();
        for (int i = 0; i < (int)count; ++i)
        {
            _cachedEntities3D.Add(items[i]);
            string name = items[i].GetName();
            string indent = items[i].ParentId != 0 ? $"  └─ [p#{items[i].ParentId}] " : string.Empty;
            string tag = items[i].HasVehicle3D != 0 ? " [Veh]"
                       : items[i].HasRagdoll3D != 0 ? " [Rag]"
                       : items[i].HasCharacter3D != 0 ? " [Char]"
                       : items[i].HasTerrain3D != 0 ? " [Terr]"
                       : items[i].HasWater3D != 0 ? " [Water]"
                       : items[i].HasLight3D != 0 ? " [Light]"
                       : items[i].HasScript != 0 ? " [C#]"
                       : items[i].HasRigidBody3D != 0 ? " [RB3D]"
                       : items[i].HasMesh3D != 0 ? " [Mesh]"
                       : string.Empty;
            labels.Add($"{indent}#{items[i].Id} {name}{tag}");
            if (items[i].Id == _selectedEntityId) keepIndex = i;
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

    private unsafe void PopulateInspector3D(NativeEngineApi* api)
    {
        _updatingInspector = true;
        try
        {
            DirectionalLight3D sun = default;
            if (api->GetSunLight3D != null) api->GetSunLight3D(_viewport!.EngineHandle, &sun);
            TxtSunDirX.Text = sun.Direction.X.ToString("0.###", CultureInfo.InvariantCulture);
            TxtSunDirY.Text = sun.Direction.Y.ToString("0.###", CultureInfo.InvariantCulture);
            TxtSunDirZ.Text = sun.Direction.Z.ToString("0.###", CultureInfo.InvariantCulture);
            TxtSunIntensity.Text = sun.Intensity.ToString("0.##", CultureInfo.InvariantCulture);
            TxtShadowDist3d.Text = sun.ShadowDistance.ToString("0.#", CultureInfo.InvariantCulture);

            Camera3D cam = default;
            if (api->GetCamera3D != null) api->GetCamera3D(_viewport!.EngineHandle, &cam);
            TxtCamExposure3d.Text = cam.Exposure.ToString("0.##", CultureInfo.InvariantCulture);
            TxtFogDensity3d.Text = cam.FogDensity.ToString("0.#####", CultureInfo.InvariantCulture);

            Transform3D tx;
            if (_selectedEntityId == 0 || api->GetTransform3D == null || api->GetTransform3D(_viewport!.EngineHandle, _selectedEntityId, &tx) == 0)
            {
                TxtInspName.Text = "(No 3D selection)";
                PnlMesh3DInspector.Visibility = Visibility.Collapsed;
                PnlPhysics3DInspector.Visibility = Visibility.Collapsed;
                return;
            }

            string name = string.Empty;
            EntityInfo3D? infoOpt = null;
            int cachedIdx = _cachedEntities3D.FindIndex(x => x.Id == _selectedEntityId);
            if (cachedIdx >= 0)
            {
                infoOpt = _cachedEntities3D[cachedIdx];
                name = infoOpt.Value.GetName();
            }

            TxtInspName.Text = $"#{_selectedEntityId} {name}";
            TxtPos3dX.Text = tx.WorldPosition.X.ToString("0.####", CultureInfo.InvariantCulture);
            TxtPos3dY.Text = tx.WorldPosition.Y.ToString("0.####", CultureInfo.InvariantCulture);
            TxtPos3dZ.Text = tx.WorldPosition.Z.ToString("0.####", CultureInfo.InvariantCulture);
            TxtScl3dX.Text = tx.Scale.X.ToString("0.###", CultureInfo.InvariantCulture);
            TxtScl3dY.Text = tx.Scale.Y.ToString("0.###", CultureInfo.InvariantCulture);
            TxtScl3dZ.Text = tx.Scale.Z.ToString("0.###", CultureInfo.InvariantCulture);
            ulong parentId = api->GetParent != null ? api->GetParent(_viewport.EngineHandle, _selectedEntityId) : 0;
            TxtParent3dId.Text = parentId.ToString(CultureInfo.InvariantCulture);

            MeshRenderer3D mr;
            if (api->GetMesh3D != null && api->GetMesh3D(_viewport.EngineHandle, _selectedEntityId, &mr) != 0)
            {
                PnlMesh3DInspector.Visibility = Visibility.Visible;
                TxtMesh3dId.Text = mr.MeshId.ToString(CultureInfo.InvariantCulture);
                ChkMeshCastShadows.IsChecked = mr.CastShadows != 0;
                ChkMeshVisible.IsChecked = mr.Visible != 0;
                SldMetallic3d.Value = mr.Material.Metallic;
                SldRoughness3d.Value = Math.Clamp(mr.Material.Roughness, 0.04f, 1.0f);
                TxtMat3dR.Text = mr.Material.BaseColor.R.ToString(CultureInfo.InvariantCulture);
                TxtMat3dG.Text = mr.Material.BaseColor.G.ToString(CultureInfo.InvariantCulture);
                TxtMat3dB.Text = mr.Material.BaseColor.B.ToString(CultureInfo.InvariantCulture);
                TxtMat3dUvX.Text = (MathF.Abs(mr.Material.UvScaleX) > 1e-4f ? mr.Material.UvScaleX : 1.0f).ToString("0.##", CultureInfo.InvariantCulture);
                TxtMat3dUvY.Text = (MathF.Abs(mr.Material.UvScaleY) > 1e-4f ? mr.Material.UvScaleY : 1.0f).ToString("0.##", CultureInfo.InvariantCulture);
                TxtMat3dEmissive.Text = mr.Material.EmissiveIntensity.ToString("0.##", CultureInfo.InvariantCulture);
                ChkMat3dDoubleSided.IsChecked = mr.Material.DoubleSided != 0;
                TxtPbrMapsInfo.Text = (mr.Material.AlbedoTex != 0 || mr.Material.NormalTex != 0 || mr.Material.MetallicRoughnessTex != 0)
                    ? $"Maps: Albedo=#{mr.Material.AlbedoTex} Norm=#{mr.Material.NormalTex} MR=#{mr.Material.MetallicRoughnessTex}"
                    : "Maps: none (drag any .png onto mesh or click Paint)";
            }
            else
            {
                PnlMesh3DInspector.Visibility = Visibility.Collapsed;
            }

            // 3D Rigged Skeleton & Animation Timeline Inspector
            uint boneCount = api->SkeletonGetBoneCount != null
                ? api->SkeletonGetBoneCount(_viewport.EngineHandle, _selectedEntityId)
                : 0u;
            if (boneCount > 0u)
            {
                PnlSkeleton3DInspector.Visibility = Visibility.Visible;
                TxtSkel3DHeader.Text = $"3D Animation Timeline ({boneCount} bones)";
                CmbSkelClip3d.Items.Clear();
                uint clipCount = api->SkeletonGetClipCount != null
                    ? api->SkeletonGetClipCount(_viewport.EngineHandle, _selectedEntityId)
                    : 0u;
                byte[] buf = new byte[128];
                string activeClip = string.Empty;
                if (api->SkeletonGetActiveClip != null)
                {
                    fixed (byte* pb = buf)
                    {
                        if (api->SkeletonGetActiveClip(_viewport.EngineHandle, _selectedEntityId, pb, (uint)buf.Length) != 0)
                        {
                            int z = Array.IndexOf(buf, (byte)0);
                            activeClip = Encoding.UTF8.GetString(buf, 0, z >= 0 ? z : buf.Length);
                        }
                    }
                }
                int activeIdx = 0;
                for (uint ci = 0; ci < clipCount; ++ci)
                {
                    float dur = 1.0f;
                    Array.Clear(buf);
                    fixed (byte* pb = buf)
                    {
                        if (api->SkeletonGetClipName != null &&
                            api->SkeletonGetClipName(_viewport.EngineHandle, _selectedEntityId, ci, pb, (uint)buf.Length, &dur) != 0)
                        {
                            int z = Array.IndexOf(buf, (byte)0);
                            string cname = Encoding.UTF8.GetString(buf, 0, z >= 0 ? z : buf.Length);
                            CmbSkelClip3d.Items.Add(cname);
                            if (cname == activeClip) activeIdx = (int)ci;
                        }
                    }
                }
                if (CmbSkelClip3d.Items.Count > 0) CmbSkelClip3d.SelectedIndex = activeIdx;
                float curT = 0f, curDur = 1f;
                if (api->SkeletonGetTime != null && api->SkeletonGetTime(_viewport.EngineHandle, _selectedEntityId, &curT, &curDur) != 0)
                {
                    SldSkelTime3d.Maximum = Math.Max(curDur, 0.05);
                    SldSkelTime3d.Value = Math.Clamp(curT, 0f, curDur);
                    TxtSkelTime3d.Text = $"{curT:0.00}/{curDur:0.00}s";
                }
            }
            else
            {
                PnlSkeleton3DInspector.Visibility = Visibility.Collapsed;
            }

            List<string> physLines = new();
            RigidBody3D rb3;
            if (api->GetRigidBody3D != null && api->GetRigidBody3D(_viewport.EngineHandle, _selectedEntityId, &rb3) != 0)
            {
                physLines.Add($"RB3D: {(ShapeType3D)rb3.Shape} / {(MotionType3D)rb3.MotionType} | Surf: {(SurfaceType3D)rb3.SurfaceType} | Mass: {rb3.Mass:0.#}kg");
            }
            Character3D ch3;
            if (api->GetCharacter3D != null && api->GetCharacter3D(_viewport.EngineHandle, _selectedEntityId, &ch3) != 0)
            {
                physLines.Add($"Char3D: h={ch3.Height:0.##}m r={ch3.Radius:0.##}m slope={ch3.MaxSlopeDeg:0.#}deg grounded={ch3.IsGrounded}");
            }
            VehicleState3D vs3;
            if (infoOpt.HasValue && infoOpt.Value.HasVehicle3D != 0 && api->GetVehicleState3D != null && api->GetVehicleState3D(_viewport.EngineHandle, _selectedEntityId, &vs3) != 0)
            {
                physLines.Add($"Vehicle3D: {vs3.SpeedMps * 3.6f:0.#} km/h | Gear {vs3.CurrentGear} | {vs3.EngineRpm:0} RPM");
            }
            RagdollState3D rs3;
            bool isRagdoll = infoOpt.HasValue && infoOpt.Value.HasRagdoll3D != 0;
            if (isRagdoll && api->GetRagdollState3D != null && api->GetRagdollState3D(_viewport.EngineHandle, _selectedEntityId, &rs3) != 0)
            {
                physLines.Add($"Ragdoll3D: {(RagdollMode3D)rs3.Mode} | BalErr={rs3.BalanceError:0.##}");
            }
            PnlRagdollActions3D.Visibility = isRagdoll ? Visibility.Visible : Visibility.Collapsed;

            if (physLines.Count > 0 || isRagdoll)
            {
                PnlPhysics3DInspector.Visibility = Visibility.Visible;
                TxtPhysics3DSummary.Text = string.Join("\n", physLines);
            }
            else
            {
                PnlPhysics3DInspector.Visibility = Visibility.Collapsed;
            }
        }
        finally
        {
            _updatingInspector = false;
        }
    }

    private unsafe void OnTransform3DFieldChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingInspector || _viewport == null || _viewport.EngineHandle == 0 || _selectedEntityId == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->GetTransform3D == null || api->SetTransform3D == null) return;

        if (!double.TryParse(TxtPos3dX.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double px) ||
            !double.TryParse(TxtPos3dY.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double py) ||
            !double.TryParse(TxtPos3dZ.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double pz) ||
            !float.TryParse(TxtScl3dX.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float sx) ||
            !float.TryParse(TxtScl3dY.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float sy) ||
            !float.TryParse(TxtScl3dZ.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float sz))
        {
            return;
        }

        Transform3D tx;
        if (api->GetTransform3D(_viewport.EngineHandle, _selectedEntityId, &tx) == 0) return;
        tx.WorldPosition = new Vec3d(px, py, pz);
        tx.Scale = new Vec3(Math.Clamp(sx, 0.01f, 500.0f), Math.Clamp(sy, 0.01f, 500.0f), Math.Clamp(sz, 0.01f, 500.0f));
        api->SetTransform3D(_viewport.EngineHandle, _selectedEntityId, &tx);
    }

    private unsafe void OnParent3DFieldChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingInspector || _viewport == null || _viewport.EngineHandle == 0 || _selectedEntityId == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->SetParent == null) return;
        if (ulong.TryParse(TxtParent3dId.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong pid))
        {
            api->SetParent(_viewport.EngineHandle, _selectedEntityId, pid);
        }
    }

    private void OnMesh3DOptionChanged(object sender, RoutedEventArgs e) => PushMeshMaterial3D();
    private void OnMaterial3DSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => PushMeshMaterial3D();
    private void OnMaterial3DTextChanged(object sender, TextChangedEventArgs e) => PushMeshMaterial3D();

    private unsafe void PushMeshMaterial3D()
    {
        if (_updatingInspector || _viewport == null || _viewport.EngineHandle == 0 || _selectedEntityId == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->GetMesh3D == null || api->AttachMesh3D == null) return;

        MeshRenderer3D mr;
        if (api->GetMesh3D(_viewport.EngineHandle, _selectedEntityId, &mr) == 0) return;
        mr.CastShadows = (byte)(ChkMeshCastShadows.IsChecked == true ? 1 : 0);
        mr.Visible = (byte)(ChkMeshVisible.IsChecked == true ? 1 : 0);
        mr.Material.Metallic = (float)SldMetallic3d.Value;
        mr.Material.Roughness = (float)SldRoughness3d.Value;
        if (byte.TryParse(TxtMat3dR.Text, out byte r) &&
            byte.TryParse(TxtMat3dG.Text, out byte g) &&
            byte.TryParse(TxtMat3dB.Text, out byte b))
        {
            mr.Material.BaseColor = new ColorRgba8(r, g, b, mr.Material.BaseColor.A == 0 ? (byte)255 : mr.Material.BaseColor.A);
        }
        if (float.TryParse(TxtMat3dUvX.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float uvx))
            mr.Material.UvScaleX = Math.Clamp(uvx, 0.05f, 64.0f);
        if (float.TryParse(TxtMat3dUvY.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float uvy))
            mr.Material.UvScaleY = Math.Clamp(uvy, 0.05f, 64.0f);
        if (float.TryParse(TxtMat3dEmissive.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float emis))
            mr.Material.EmissiveIntensity = Math.Clamp(emis, 0.0f, 16.0f);
        mr.Material.DoubleSided = (byte)(ChkMat3dDoubleSided.IsChecked == true ? 1 : 0);
        api->AttachMesh3D(_viewport.EngineHandle, _selectedEntityId, &mr);
    }

    private unsafe bool ApplyPbrTextureToEntity3D(ulong entityId, string pngPath)
    {
        if (_viewport == null || _viewport.EngineHandle == 0 || entityId == 0 || !File.Exists(pngPath)) return false;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->GetMesh3D == null || api->AttachMesh3D == null || api->LoadPngTexture == null) return false;

        MeshRenderer3D mr;
        if (api->GetMesh3D(_viewport.EngineHandle, entityId, &mr) == 0) return false;

        uint LoadTex(string p)
        {
            if (!File.Exists(p)) return 0u;
            byte[] u8 = Encoding.UTF8.GetBytes(p + "\0");
            fixed (byte* ptr = u8) return api->LoadPngTexture(_viewport.EngineHandle, ptr);
        }

        string dir = Path.GetDirectoryName(pngPath) ?? string.Empty;
        string stem = Path.GetFileNameWithoutExtension(pngPath);
        string baseStem = stem;
        foreach (string suffix in new[] { "_albedo", "_normal", "_mr" })
        {
            if (stem.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                baseStem = stem[..^suffix.Length];
                break;
            }
        }

        string albedoCand = Path.Combine(dir, baseStem + "_albedo.png");
        string normalCand = Path.Combine(dir, baseStem + "_normal.png");
        string mrCand = Path.Combine(dir, baseStem + "_mr.png");

        uint aTex = File.Exists(albedoCand) ? LoadTex(albedoCand) : LoadTex(pngPath);
        uint nTex = LoadTex(normalCand);
        uint mTex = LoadTex(mrCand);

        if (aTex != 0u) mr.Material.AlbedoTex = aTex;
        if (nTex != 0u) mr.Material.NormalTex = nTex;
        if (mTex != 0u) mr.Material.MetallicRoughnessTex = mTex;
        mr.Material.BaseColor = new ColorRgba8(255, 255, 255, 255);

        api->AttachMesh3D(_viewport.EngineHandle, entityId, &mr);
        PopulateInspector();
        AppendLog($"Painted PBR '{baseStem}' onto entity #{entityId} (albedo=#{aTex}, normal=#{nTex}, mr=#{mTex})");
        return true;
    }

    private void BtnPaintPbr3D_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedEntityId == 0)
        {
            AppendLog("Select a 3D mesh entity first.");
            return;
        }
        int idx = ListAssets.SelectedIndex;
        if (idx < 0 || idx >= _assetEntries.Count || _assetEntries[idx].Kind != "[PNG]")
        {
            AppendLog("Select any .png texture in the Assets panel (e.g. Starter Lib -> brick_red_classic_albedo.png) first.");
            return;
        }
        ApplyPbrTextureToEntity3D(_selectedEntityId, _assetEntries[idx].FullPath);
    }

    private unsafe void BtnClearPbr3D_Click(object sender, RoutedEventArgs e)
    {
        if (_viewport == null || _viewport.EngineHandle == 0 || _selectedEntityId == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->GetMesh3D == null || api->AttachMesh3D == null) return;
        MeshRenderer3D mr;
        if (api->GetMesh3D(_viewport.EngineHandle, _selectedEntityId, &mr) == 0) return;
        mr.Material.AlbedoTex = 0;
        mr.Material.NormalTex = 0;
        mr.Material.MetallicRoughnessTex = 0;
        api->AttachMesh3D(_viewport.EngineHandle, _selectedEntityId, &mr);
        PopulateInspector();
        AppendLog($"Cleared PBR texture maps on entity #{_selectedEntityId}.");
    }

    private unsafe void BtnPlaySkelClip3D_Click(object sender, RoutedEventArgs e)
    {
        if (_viewport == null || _viewport.EngineHandle == 0 || _selectedEntityId == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->SkeletonPlayClip == null) return;
        string clip = CmbSkelClip3d.SelectedItem?.ToString() ?? string.Empty;
        if (string.IsNullOrEmpty(clip)) return;
        float blend = float.TryParse(TxtSkelBlend3d.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float b) ? Math.Clamp(b, 0f, 3f) : 0.18f;
        float speed = float.TryParse(TxtSkelSpeed3d.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float sp) ? Math.Clamp(sp, -4f, 4f) : 1.0f;
        byte[] u8 = Encoding.UTF8.GetBytes(clip + "\0");
        fixed (byte* p = u8)
        {
            if (api->SkeletonPlayClip(_viewport.EngineHandle, _selectedEntityId, p, blend, speed) != 0)
            {
                AppendLog($"Playing 3D clip '{clip}' (blend={blend:0.##}s, speed={speed:0.##}x)");
            }
        }
        PopulateInspector();
    }

    private unsafe void SldSkelTime3d_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingInspector || _viewport == null || _viewport.EngineHandle == 0 || _selectedEntityId == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->SkeletonSetTime == null) return;
        float t = (float)SldSkelTime3d.Value;
        api->SkeletonSetTime(_viewport.EngineHandle, _selectedEntityId, t);
        TxtSkelTime3d.Text = $"{t:0.00}/{SldSkelTime3d.Maximum:0.00}s";
    }

    private unsafe void BtnSpawnWater3D_Click(object sender, RoutedEventArgs e)
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->SpawnEntity == null || api->AttachWaterVolume3D == null) return;

        Camera3D cam;
        api->GetCamera3D(_viewport.EngineHandle, &cam);
        GetCameraBasis3D(cam.YawRad, cam.PitchRad, out Vec3 fwd, out _, out _);
        Vec3d pos = new(cam.Position.X + fwd.X * 14.0, Math.Max(0.2, cam.Position.Y - 2.0), cam.Position.Z + fwd.Z * 14.0);

        string name = MakeUniqueEntityName3D("WaterPond");
        byte[] nUtf8 = Encoding.UTF8.GetBytes(name + "\0");
        fixed (byte* pn = nUtf8)
        {
            ulong id = api->SpawnEntity(_viewport.EngineHandle, pn);
            Transform3D tx = Transform3D.Default;
            tx.WorldPosition = pos;
            api->SetTransform3D(_viewport.EngineHandle, id, &tx);

            WaterVolume3D wv = new()
            {
                SurfaceY = pos.Y,
                HalfExtents = new Vec3(14.0f, 3.0f, 14.0f),
                Buoyancy = 2.2f,
                LinearDrag = 0.8f,
                AngularDrag = 0.9f,
                Enabled = 1,
            };
            api->AttachWaterVolume3D(_viewport.EngineHandle, id, &wv);
            RefreshHierarchy();
            SelectEntity(id, syncHierarchyList: true);
            AppendLog($"Spawned animated reflective WaterVolume3D '{name}' at ({pos.X:0.#}, {pos.Y:0.#}, {pos.Z:0.#})");
        }
    }

    private void BtnOpenInBlender_Click(object sender, RoutedEventArgs e)
    {
        int idx = ListAssets.SelectedIndex;
        if (idx < 0 || idx >= _assetEntries.Count || !_assetEntries[idx].FullPath.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
        {
            AppendLog("Select a .glb 3D model in the Assets panel first to open it in Blender.");
            return;
        }
        BlenderBridge.OpenGlbInBlender(_assetEntries[idx].FullPath, out string msg);
        AppendLog(msg);
    }

    private void BtnInstallBlenderAddon_Click(object sender, RoutedEventArgs e)
    {
        BlenderBridge.InstallAddonToBlender(FindRepoRoot(), out string msg);
        AppendLog(msg);
        MessageBox.Show(this, msg, "Osmium Engine — Blender Integration", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnExportGame_Click(object sender, RoutedEventArgs e)
    {
        string? initialScene = null;
        if (!string.IsNullOrEmpty(_currentSceneJsonPath))
        {
            string osc = _currentSceneJsonPath.Replace(".osmium.json", ".oscene", StringComparison.OrdinalIgnoreCase);
            if (File.Exists(osc)) initialScene = osc;
        }
        var dlg = new ExportGameWindow(FindRepoRoot(), _activeSampleDirName, initialScene) { Owner = this };
        if (dlg.ShowDialog() == true && !string.IsNullOrEmpty(dlg.ExportedDirectory))
        {
            AppendLog($"Exported standalone playable game -> {dlg.ExportedDirectory}");
        }
    }

    private unsafe void BtnRagdollStumble3D_Click(object sender, RoutedEventArgs e)
    {
        if (_viewport == null || _viewport.EngineHandle == 0 || _selectedEntityId == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->ApplyRagdollImpulse3D == null || api->GetTransform3D == null) return;
        Transform3D tx;
        if (api->GetTransform3D(_viewport.EngineHandle, _selectedEntityId, &tx) == 0) return;
        Vec3d hitPt = tx.WorldPosition + new Vec3d(0.0, 1.15, 0.0);
        api->ApplyRagdollImpulse3D(_viewport.EngineHandle, _selectedEntityId, hitPt, new Vec3(0.0f, 35.0f, -260.0f));
        AppendLog($"Applied active ragdoll stumble impulse to #{_selectedEntityId}");
    }

    private unsafe void BtnRagdollRecover3D_Click(object sender, RoutedEventArgs e)
    {
        if (_viewport == null || _viewport.EngineHandle == 0 || _selectedEntityId == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->SetRagdollMode3D == null) return;
        api->SetRagdollMode3D(_viewport.EngineHandle, _selectedEntityId, (uint)RagdollMode3D.Kinematic, 320.0f);
    }

    private unsafe void OnSunLight3DChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingInspector || _viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->GetSunLight3D == null || api->SetSunLight3D == null) return;

        if (!float.TryParse(TxtSunDirX.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float dx) ||
            !float.TryParse(TxtSunDirY.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float dy) ||
            !float.TryParse(TxtSunDirZ.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float dz) ||
            !float.TryParse(TxtSunIntensity.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float intensity) ||
            !float.TryParse(TxtShadowDist3d.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float shDist))
        {
            return;
        }
        DirectionalLight3D sun;
        api->GetSunLight3D(_viewport.EngineHandle, &sun);
        sun.Direction = new Vec3(dx, dy, dz).Normalized();
        sun.Intensity = Math.Clamp(intensity, 0.0f, 30.0f);
        sun.ShadowDistance = Math.Clamp(shDist, 20.0f, 800.0f);
        api->SetSunLight3D(_viewport.EngineHandle, &sun);
    }

    private unsafe void OnCamera3DAtmosChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingInspector || _viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->GetCamera3D == null || api->SetCamera3D == null) return;
        if (!float.TryParse(TxtCamExposure3d.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float exp) ||
            !float.TryParse(TxtFogDensity3d.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float fog))
        {
            return;
        }
        Camera3D cam;
        api->GetCamera3D(_viewport.EngineHandle, &cam);
        cam.Exposure = Math.Clamp(exp, 0.1f, 8.0f);
        cam.FogDensity = Math.Clamp(fog, 0.0f, 0.05f);
        api->SetCamera3D(_viewport.EngineHandle, &cam);
    }

    private unsafe void OnViewportMouseWheel3D(float sx, float sy, int delta)
    {
        if (_viewport == null || _viewport.EngineHandle == 0 || delta == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->GetCamera3D == null || api->SetCamera3D == null) return;
        Camera3D cam;
        api->GetCamera3D(_viewport.EngineHandle, &cam);
        GetCameraBasis3D(cam.YawRad, cam.PitchRad, out Vec3 fwd, out _, out _);
        float step = (delta / 120.0f) * 2.5f;
        cam.Position = cam.Position + fwd * step;
        cam.OrbitDistance = Math.Max(1.0f, cam.OrbitDistance - step);
        api->SetCamera3D(_viewport.EngineHandle, &cam);
    }

    private unsafe void OnViewportMouseDown3D(float sx, float sy, int button)
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null) return;

        _lastMouseX3D = sx;
        _lastMouseY3D = sy;
        if (button == 1)
        {
            _isRightMouseHeld3D = true;
            return;
        }
        if (button == 2)
        {
            _isMiddlePan3D = true;
            return;
        }
        if (button != 0) return;

        if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0)
        {
            Camera3D cam;
            api->GetCamera3D(_viewport.EngineHandle, &cam);
            if (_selectedEntityId != 0 && api->GetTransform3D != null)
            {
                Transform3D selTx;
                if (api->GetTransform3D(_viewport.EngineHandle, _selectedEntityId, &selTx) != 0)
                {
                    cam.OrbitTarget = selTx.WorldPosition;
                    cam.OrbitDistance = (float)Math.Clamp(cam.Position.DistanceTo(selTx.WorldPosition), 2.0, 250.0);
                    api->SetCamera3D(_viewport.EngineHandle, &cam);
                }
            }
            _isAltOrbit3D = true;
            return;
        }

        if (ChkVoxelBrush3D.IsChecked == true && api->ScreenToRay3D != null &&
            api->VoxelRaycast != null && api->VoxelSetBlock != null)
        {
            Vec3d rayOrigin;
            Vec3 rayDir;
            api->ScreenToRay3D(_viewport.EngineHandle, sx, sy, &rayOrigin, &rayDir);
            VoxelHit hit;
            if (api->VoxelRaycast(_viewport.EngineHandle, rayOrigin, rayDir, 128.0f, &hit) != 0 && hit.Hit != 0)
            {
                bool dig = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
                if (dig)
                {
                    api->VoxelSetBlock(_viewport.EngineHandle, hit.Bx, hit.By, hit.Bz, 0);
                }
                else
                {
                    ushort blockId = GetSelectedVoxelBlockId();
                    api->VoxelSetBlock(_viewport.EngineHandle, hit.PlaceX, hit.PlaceY, hit.PlaceZ, blockId);
                }
                if (api->VoxelRebuildDirty != null)
                {
                    api->VoxelRebuildDirty(_viewport.EngineHandle, 8);
                }
            }
            return;
        }

        if (_selectedEntityId != 0 && _gizmoMode3D != (uint)GizmoMode3D.None)
        {
            uint hitAxis = HitTestGizmoAxis3D(api, sx, sy, out double param, out Vec3d axisDir, out Transform3D startTx);
            if (hitAxis != 0)
            {
                FlushPendingInspectorUndo();
                _gestureBaseline3dJson = !_hasPlaySession ? CaptureSceneSnapshot3DJson() : null;
                _activeAxis3D = hitAxis;
                _isGizmo3DDragging = true;
                _gizmoDragStartParam = param;
                _gizmoDragAxisDir = axisDir;
                _gizmoDragStartTx3D = startTx;
                PushGizmo3DState();
                return;
            }
        }

        ulong picked = api->PickEntityAtScreen3D != null
            ? api->PickEntityAtScreen3D(_viewport.EngineHandle, sx, sy)
            : 0;
        SelectEntity(picked, syncHierarchyList: true);
    }

    private unsafe void OnViewportMouseMove3D(float sx, float sy)
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null) return;

        float dx = sx - _lastMouseX3D;
        float dy = sy - _lastMouseY3D;
        _lastMouseX3D = sx;
        _lastMouseY3D = sy;

        if (_isRightMouseHeld3D)
        {
            Camera3D cam;
            api->GetCamera3D(_viewport.EngineHandle, &cam);
            cam.YawRad += dx * 0.0055f;
            cam.PitchRad = Math.Clamp(cam.PitchRad - dy * 0.0055f, -1.52f, 1.52f);
            api->SetCamera3D(_viewport.EngineHandle, &cam);
            return;
        }

        if (_isAltOrbit3D)
        {
            Camera3D cam;
            api->GetCamera3D(_viewport.EngineHandle, &cam);
            cam.YawRad += dx * 0.0065f;
            cam.PitchRad = Math.Clamp(cam.PitchRad - dy * 0.0065f, -1.52f, 1.52f);
            GetCameraBasis3D(cam.YawRad, cam.PitchRad, out Vec3 fwd, out _, out _);
            cam.Position = cam.OrbitTarget - fwd * cam.OrbitDistance;
            api->SetCamera3D(_viewport.EngineHandle, &cam);
            return;
        }

        if (_isMiddlePan3D)
        {
            Camera3D cam;
            api->GetCamera3D(_viewport.EngineHandle, &cam);
            GetCameraBasis3D(cam.YawRad, cam.PitchRad, out _, out Vec3 right, out Vec3 up);
            float panScale = Math.Max(cam.OrbitDistance * 0.002f, 0.015f);
            Vec3 shift = right * (-dx * panScale) + up * (dy * panScale);
            cam.Position = cam.Position + shift;
            cam.OrbitTarget = cam.OrbitTarget + shift;
            api->SetCamera3D(_viewport.EngineHandle, &cam);
            return;
        }

        if (_isGizmo3DDragging && _selectedEntityId != 0 && api->SetTransform3D != null)
        {
            if (TryProjectScreenRayToAxis(api, sx, sy, _gizmoDragStartTx3D.WorldPosition, _gizmoDragAxisDir, out double curParam))
            {
                double delta = curParam - _gizmoDragStartParam;
                Transform3D nextTx = _gizmoDragStartTx3D;
                bool snap = ChkSnap3D.IsChecked == true;
                if (_gizmoMode3D == (uint)GizmoMode3D.Translate)
                {
                    if (snap) delta = Math.Round(delta / 0.25) * 0.25;
                    nextTx.WorldPosition = new Vec3d(
                        _gizmoDragStartTx3D.WorldPosition.X + _gizmoDragAxisDir.X * delta,
                        _gizmoDragStartTx3D.WorldPosition.Y + _gizmoDragAxisDir.Y * delta,
                        _gizmoDragStartTx3D.WorldPosition.Z + _gizmoDragAxisDir.Z * delta);
                }
                else if (_gizmoMode3D == (uint)GizmoMode3D.Rotate)
                {
                    float angle = (float)(delta * 0.45);
                    if (snap)
                    {
                        float stepRad = 15.0f * (MathF.PI / 180.0f);
                        angle = MathF.Round(angle / stepRad) * stepRad;
                    }
                    Quat qDelta = Quat.FromAxisAngle(_gizmoDragAxisDir.ToVec3(), angle);
                    nextTx.Rotation = MultiplyQuat(qDelta, _gizmoDragStartTx3D.Rotation);
                }
                else if (_gizmoMode3D == (uint)GizmoMode3D.Scale)
                {
                    float factor = Math.Clamp(1.0f + (float)(delta * 0.5), 0.05f, 50.0f);
                    nextTx.Scale = new Vec3(
                        _activeAxis3D == 1 ? Math.Clamp(_gizmoDragStartTx3D.Scale.X * factor, 0.05f, 200.0f) : _gizmoDragStartTx3D.Scale.X,
                        _activeAxis3D == 2 ? Math.Clamp(_gizmoDragStartTx3D.Scale.Y * factor, 0.05f, 200.0f) : _gizmoDragStartTx3D.Scale.Y,
                        _activeAxis3D == 3 ? Math.Clamp(_gizmoDragStartTx3D.Scale.Z * factor, 0.05f, 200.0f) : _gizmoDragStartTx3D.Scale.Z);
                }
                api->SetTransform3D(_viewport.EngineHandle, _selectedEntityId, &nextTx);
                PopulateInspector3D(api);
            }
            return;
        }

        if (_selectedEntityId != 0 && _gizmoMode3D != (uint)GizmoMode3D.None)
        {
            uint hover = HitTestGizmoAxis3D(api, sx, sy, out _, out _, out _);
            if (hover != _hoveredAxis3D)
            {
                _hoveredAxis3D = hover;
                PushGizmo3DState();
            }
        }
    }

    private void OnViewportMouseUp3D(int button)
    {
        if (button == 1) _isRightMouseHeld3D = false;
        else if (button == 2) _isMiddlePan3D = false;
        else if (button == 0)
        {
            _isAltOrbit3D = false;
            if (_isGizmo3DDragging)
            {
                _isGizmo3DDragging = false;
                _activeAxis3D = 0;
                PushGizmo3DState();
                if (!string.IsNullOrEmpty(_gestureBaseline3dJson))
                {
                    CommitSnapshotDiff(_gestureBaseline3dJson);
                    _gestureBaseline3dJson = null;
                }
            }
        }
    }

    private unsafe uint HitTestGizmoAxis3D(NativeEngineApi* api, float sx, float sy, out double outParam, out Vec3d outAxisDir, out Transform3D outTx)
    {
        outParam = 0.0;
        outAxisDir = default;
        outTx = default;
        if (_viewport == null || _selectedEntityId == 0 || api->GetTransform3D == null || api->ScreenToRay3D == null) return 0;
        Transform3D localTx = default;
        if (api->GetTransform3D(_viewport.EngineHandle, _selectedEntityId, &localTx) == 0) return 0;
        outTx = localTx;

        Vec3d rayOrigin;
        Vec3 rayDir;
        api->ScreenToRay3D(_viewport.EngineHandle, sx, sy, &rayOrigin, &rayDir);

        double distToCam = Math.Max(rayOrigin.DistanceTo(outTx.WorldPosition), 2.0);
        double axisLen = Math.Clamp(distToCam * 0.18, 0.8, 12.0);
        double tol = Math.Clamp(distToCam * 0.045, 0.2, 2.5);

        Vec3d[] axes = { new(1, 0, 0), new(0, 1, 0), new(0, 0, 1) };
        uint bestAxis = 0;
        double bestDist = tol;
        double bestParam = 0.0;

        for (int i = 0; i < 3; ++i)
        {
            if (RaySegmentClosest(rayOrigin, new Vec3d(rayDir.X, rayDir.Y, rayDir.Z), outTx.WorldPosition, axes[i], axisLen, out double dist, out double segT))
            {
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestAxis = (uint)(i + 1);
                    bestParam = segT;
                }
            }
        }
        if (bestAxis != 0)
        {
            outAxisDir = axes[bestAxis - 1];
            outParam = bestParam;
        }
        return bestAxis;
    }

    private unsafe bool TryProjectScreenRayToAxis(NativeEngineApi* api, float sx, float sy, Vec3d origin, Vec3d axisDir, out double outParam)
    {
        outParam = 0.0;
        if (_viewport == null || api->ScreenToRay3D == null) return false;
        Vec3d ro;
        Vec3 rd;
        api->ScreenToRay3D(_viewport.EngineHandle, sx, sy, &ro, &rd);
        return RayLineClosestParam(ro, new Vec3d(rd.X, rd.Y, rd.Z), origin, axisDir, out outParam);
    }

    private static bool RaySegmentClosest(Vec3d ro, Vec3d rd, Vec3d p0, Vec3d axis, double len, out double outDist, out double outSegT)
    {
        outDist = double.MaxValue;
        outSegT = 0.0;
        if (!RayLineClosestParam(ro, rd, p0, axis, out double tAxis, out double tRay)) return false;
        if (tRay < 0.0 || tAxis < -0.15 || tAxis > len * 1.15) return false;
        tAxis = Math.Clamp(tAxis, 0.0, len);
        Vec3d cRay = new(ro.X + rd.X * tRay, ro.Y + rd.Y * tRay, ro.Z + rd.Z * tRay);
        Vec3d cAxis = new(p0.X + axis.X * tAxis, p0.Y + axis.Y * tAxis, p0.Z + axis.Z * tAxis);
        outDist = cRay.DistanceTo(cAxis);
        outSegT = tAxis;
        return true;
    }

    private static bool RayLineClosestParam(Vec3d ro, Vec3d rd, Vec3d lo, Vec3d ld, out double outLineT)
        => RayLineClosestParam(ro, rd, lo, ld, out outLineT, out _);

    private static bool RayLineClosestParam(Vec3d ro, Vec3d rd, Vec3d lo, Vec3d ld, out double outLineT, out double outRayT)
    {
        outLineT = 0.0;
        outRayT = 0.0;
        Vec3d w0 = ro - lo;
        double a = rd.X * rd.X + rd.Y * rd.Y + rd.Z * rd.Z;
        double b = rd.X * ld.X + rd.Y * ld.Y + rd.Z * ld.Z;
        double c = ld.X * ld.X + ld.Y * ld.Y + ld.Z * ld.Z;
        double d = rd.X * w0.X + rd.Y * w0.Y + rd.Z * w0.Z;
        double e = ld.X * w0.X + ld.Y * w0.Y + ld.Z * w0.Z;
        double denom = a * c - b * b;
        if (Math.Abs(denom) < 1e-8) return false;
        outRayT = (b * e - c * d) / denom;
        outLineT = (a * e - b * d) / denom;
        return true;
    }

    private static Quat MultiplyQuat(Quat a, Quat b)
        => new(
            a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
            a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
            a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W,
            a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z);

    private unsafe void BtnSpawnEntity3D_Click(object sender, RoutedEventArgs e)
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->SpawnEntity == null || api->AttachMesh3D == null) return;

        FlushPendingInspectorUndo();
        string? undoBefore = !_hasPlaySession ? CaptureSceneSnapshot3DJson() : null;

        Camera3D cam;
        api->GetCamera3D(_viewport.EngineHandle, &cam);
        GetCameraBasis3D(cam.YawRad, cam.PitchRad, out Vec3 fwd, out _, out _);
        Vec3d spawnPos = cam.Position + fwd * 8.0f;

        string unique = MakeUniqueEntityName3D("Prop3D");
        byte[] utf8 = Encoding.UTF8.GetBytes(unique + "\0");
        fixed (byte* p = utf8)
        {
            ulong id = api->SpawnEntity(_viewport.EngineHandle, p);
            Transform3D tx = Transform3D.Default;
            tx.WorldPosition = spawnPos;
            api->SetTransform3D(_viewport.EngineHandle, id, &tx);

            MeshRenderer3D mr = new()
            {
                MeshId = (uint)PrimitiveMesh3D.Box,
                Material = MaterialPbr.Default,
                CastShadows = 1,
                ReceiveShadows = 1,
                Visible = 1,
            };
            api->AttachMesh3D(_viewport.EngineHandle, id, &mr);

            RigidBody3D rb = new()
            {
                Shape = (byte)ShapeType3D.Box,
                MotionType = (byte)MotionType3D.Dynamic,
                HalfExtents = new Vec3(0.5f, 0.5f, 0.5f),
                Mass = 25.0f,
                Friction = 0.65f,
                Restitution = 0.15f,
                LayerMask = 0xFFFFFFFFu,
            };
            api->AttachRigidBody3D(_viewport.EngineHandle, id, &rb);

            RefreshHierarchy();
            SelectEntity(id, syncHierarchyList: true);
            if (undoBefore != null) CommitSnapshotDiff(undoBefore);
        }
    }

    private void BtnImportMesh3D_Click(object sender, RoutedEventArgs e)
    {
        string? root = FindRepoRoot();
        OpenFileDialog dlg = new()
        {
            Title = "Import .glb, .omesh, or Blender .blend 3D Model",
            Filter = "3D Models (*.glb;*.blend;*.omesh)|*.glb;*.blend;*.omesh|Blender Scene (*.blend)|*.blend|glTF Binary (*.glb)|*.glb|All files (*.*)|*.*",
        };
        if (dlg.ShowDialog() != true) return;

        string chosen = dlg.FileName;
        if (chosen.EndsWith(".blend", StringComparison.OrdinalIgnoreCase))
        {
            string outDir = root != null
                ? Path.Combine(root, "samples", _activeSampleDirName, "assets", "meshes")
                : Path.Combine(Path.GetTempPath(), "OsmiumBlenderImports");
            string outGlb = Path.Combine(outDir, Path.GetFileNameWithoutExtension(chosen) + ".glb");
            if (!BlenderBridge.ExportBlendToGlb(chosen, outGlb, root, out string bmsg))
            {
                AppendLog(bmsg);
                MessageBox.Show(this, bmsg, "Blender .blend Import", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            AppendLog(bmsg);
            RefreshAssetsList();
            SpawnMeshAsset3D(outGlb, null);
            return;
        }

        SpawnMeshAsset3D(chosen, null);
    }

    private unsafe void SpawnMeshAsset3D(string meshPath, Vec3d? worldPos)
    {
        if (_viewport == null || _viewport.EngineHandle == 0 || !File.Exists(meshPath)) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->LoadMesh == null) return;

        // Load .glb / .omesh directly through native engine (preserves glTF 2.0 skins & animations and works standalone!)
        string loadPath = meshPath;

        byte[] pUtf8 = Encoding.UTF8.GetBytes(loadPath + "\0");
        uint meshId;
        fixed (byte* p = pUtf8) meshId = api->LoadMesh(_viewport.EngineHandle, p);
        if (meshId == 0)
        {
            AppendLog($"Failed to load 3D mesh: {loadPath}");
            return;
        }

        Vec3d spawnPos;
        if (worldPos.HasValue)
        {
            spawnPos = worldPos.Value;
        }
        else
        {
            Camera3D cam;
            api->GetCamera3D(_viewport.EngineHandle, &cam);
            GetCameraBasis3D(cam.YawRad, cam.PitchRad, out Vec3 fwd, out _, out _);
            spawnPos = cam.Position + fwd * 8.0f;
        }

        FlushPendingInspectorUndo();
        string? undoBefore = !_hasPlaySession ? CaptureSceneSnapshot3DJson() : null;

        string unique = MakeUniqueEntityName3D(Path.GetFileNameWithoutExtension(loadPath));
        byte[] nUtf8 = Encoding.UTF8.GetBytes(unique + "\0");
        fixed (byte* pn = nUtf8)
        {
            ulong id = api->SpawnEntity(_viewport.EngineHandle, pn);
            Transform3D tx = Transform3D.Default;
            tx.WorldPosition = spawnPos;
            api->SetTransform3D(_viewport.EngineHandle, id, &tx);

            MeshRenderer3D mr = new()
            {
                MeshId = meshId,
                Material = MaterialPbr.Default,
                CastShadows = 1,
                ReceiveShadows = 1,
                Visible = 1,
            };
            api->AttachMesh3D(_viewport.EngineHandle, id, &mr);

            bool boundSkin = false;
            if (api->SkeletonBindMeshSkin != null && api->SkeletonBindMeshSkin(_viewport.EngineHandle, id, meshId) != 0)
            {
                boundSkin = true;
            }

            RefreshHierarchy();
            SelectEntity(id, syncHierarchyList: true);
            if (undoBefore != null) CommitSnapshotDiff(undoBefore);
            AppendLog(boundSkin
                ? $"Spawned rigged 3D mesh '{unique}' (mesh={meshId}, GPU skin bound)"
                : $"Spawned 3D mesh '{unique}' (mesh={meshId})");
        }
    }

    private unsafe void OpenWorldManifest3D(string oworldPath)
    {
        if (_viewport == null || _viewport.EngineHandle == 0 || !File.Exists(oworldPath)) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->LoadWorldManifest == null) return;

        byte[] pUtf8 = Encoding.UTF8.GetBytes(oworldPath + "\0");
        int ok;
        fixed (byte* p = pUtf8) ok = api->LoadWorldManifest(_viewport.EngineHandle, p);
        if (ok != 0)
        {
            SyncEditorModeUi();
            RefreshHierarchy();
            PopulateInspector();
            AppendLog($"Loaded .oworld manifest: {Path.GetFileName(oworldPath)}");
        }
    }

    private unsafe void DropAssetAtScreen3D(AssetItemEntry asset, float sx, float sy)
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->ScreenToRay3D == null) return;

        Vec3d rayOrigin;
        Vec3 rayDir;
        api->ScreenToRay3D(_viewport.EngineHandle, sx, sy, &rayOrigin, &rayDir);

        Vec3d dropPos = rayOrigin + rayDir * 10.0f;
        if (api->Raycast3D != null)
        {
            RaycastHit3D hit;
            if (api->Raycast3D(_viewport.EngineHandle, rayOrigin, rayDir, 150.0f, 0xFFFFFFFFu, &hit) != 0 && hit.Hit != 0)
            {
                dropPos = hit.Point + new Vec3d(0.0, 0.75, 0.0);
            }
            else if (Math.Abs(rayDir.Y) > 0.02f)
            {
                double t = -rayOrigin.Y / rayDir.Y;
                if (t > 1.0 && t < 120.0)
                {
                    dropPos = new Vec3d(rayOrigin.X + rayDir.X * t, 0.75, rayOrigin.Z + rayDir.Z * t);
                }
            }
        }

        if (asset.Kind == "[MSH]")
        {
            SpawnMeshAsset3D(asset.FullPath, dropPos);
        }
        else if (asset.Kind == "[BLD]")
        {
            string? root = FindRepoRoot();
            string outDir = root != null
                ? Path.Combine(root, "samples", _activeSampleDirName, "assets", "meshes")
                : Path.Combine(Path.GetTempPath(), "OsmiumBlenderImports");
            string outGlb = Path.Combine(outDir, Path.GetFileNameWithoutExtension(asset.FullPath) + ".glb");
            if (BlenderBridge.ExportBlendToGlb(asset.FullPath, outGlb, root, out string bmsg))
            {
                AppendLog(bmsg);
                SpawnMeshAsset3D(outGlb, dropPos);
            }
            else
            {
                AppendLog(bmsg);
            }
        }
        else if (asset.Kind == "[PNG]")
        {
            ulong targetId = 0;
            if (api->PickEntityAtScreen3D != null)
            {
                targetId = api->PickEntityAtScreen3D(_viewport.EngineHandle, sx, sy);
            }
            if (targetId == 0) targetId = _selectedEntityId;
            if (targetId != 0)
            {
                SelectEntity(targetId, syncHierarchyList: true);
                ApplyPbrTextureToEntity3D(targetId, asset.FullPath);
            }
            else
            {
                AppendLog("Drop .png directly onto a 3D mesh (or select one first) to paint its PBR material.");
            }
        }
        else if (asset.Kind == "[WLD]")
        {
            OpenWorldManifest3D(asset.FullPath);
        }
        else if (asset.Kind == "[SCN]")
        {
            OpenSceneFile(asset.FullPath);
        }
    }

    private string MakeUniqueEntityName3D(string baseName)
    {
        HashSet<string> existing = new(StringComparer.Ordinal);
        foreach (var item in _cachedEntities3D)
        {
            if (item.Active != 0) existing.Add(item.GetName());
        }
        if (!existing.Contains(baseName)) return baseName;
        for (int n = 2; n < 10000; ++n)
        {
            string candidate = $"{baseName}_{n}";
            if (!existing.Contains(candidate)) return candidate;
        }
        return $"{baseName}_{Guid.NewGuid().ToString("N")[..6]}";
    }

    private unsafe string CaptureSceneSnapshot3DJson()
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return string.Empty;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->ListEntities3D == null) return string.Empty;

        Camera3D cam = default;
        if (api->GetCamera3D != null) api->GetCamera3D(_viewport.EngineHandle, &cam);
        DirectionalLight3D sun = default;
        if (api->GetSunLight3D != null) api->GetSunLight3D(_viewport.EngineHandle, &sun);

        EntityInfo3D[] items = new EntityInfo3D[512];
        uint count;
        fixed (EntityInfo3D* ptr = items) count = api->ListEntities3D(_viewport.EngineHandle, ptr, (uint)items.Length);

        var entities = new List<Dictionary<string, object?>>();
        for (int i = 0; i < (int)count; ++i)
        {
            var e = items[i];
            if (e.Active == 0) continue;
            var d = new Dictionary<string, object?>
            {
                ["name"] = e.GetName(),
                ["px"] = e.Transform.WorldPosition.X,
                ["py"] = e.Transform.WorldPosition.Y,
                ["pz"] = e.Transform.WorldPosition.Z,
                ["qx"] = e.Transform.Rotation.X,
                ["qy"] = e.Transform.Rotation.Y,
                ["qz"] = e.Transform.Rotation.Z,
                ["qw"] = e.Transform.Rotation.W,
                ["sx"] = e.Transform.Scale.X,
                ["sy"] = e.Transform.Scale.Y,
                ["sz"] = e.Transform.Scale.Z,
            };
            MeshRenderer3D mr;
            if (api->GetMesh3D != null && api->GetMesh3D(_viewport.EngineHandle, e.Id, &mr) != 0)
            {
                d["meshId"] = mr.MeshId;
                d["metallic"] = mr.Material.Metallic;
                d["roughness"] = mr.Material.Roughness;
                d["cr"] = mr.Material.BaseColor.R;
                d["cg"] = mr.Material.BaseColor.G;
                d["cb"] = mr.Material.BaseColor.B;
                d["castShadows"] = mr.CastShadows;
                d["visible"] = mr.Visible;
            }
            entities.Add(d);
        }

        var root = new Dictionary<string, object?>
        {
            ["Mode3D"] = true,
            ["SelectedEntityId"] = _selectedEntityId,
            ["CamX"] = cam.Position.X,
            ["CamY"] = cam.Position.Y,
            ["CamZ"] = cam.Position.Z,
            ["CamYaw"] = cam.YawRad,
            ["CamPitch"] = cam.PitchRad,
            ["CamExp"] = cam.Exposure,
            ["CamFog"] = cam.FogDensity,
            ["SunDx"] = sun.Direction.X,
            ["SunDy"] = sun.Direction.Y,
            ["SunDz"] = sun.Direction.Z,
            ["SunInt"] = sun.Intensity,
            ["Entities"] = entities,
        };
        return JsonSerializer.Serialize(root);
    }

    private unsafe bool TryRestoreSceneSnapshot3D(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("Mode3D", out var m3) || !m3.GetBoolean()) return false;
        if (_viewport == null || _viewport.EngineHandle == 0) return true;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->ListEntities3D == null) return true;

        var root = doc.RootElement;
        if (api->GetCamera3D != null && api->SetCamera3D != null)
        {
            Camera3D cam;
            api->GetCamera3D(_viewport.EngineHandle, &cam);
            cam.Position = new Vec3d(root.GetProperty("CamX").GetDouble(), root.GetProperty("CamY").GetDouble(), root.GetProperty("CamZ").GetDouble());
            cam.YawRad = root.GetProperty("CamYaw").GetSingle();
            cam.PitchRad = root.GetProperty("CamPitch").GetSingle();
            cam.Exposure = root.GetProperty("CamExp").GetSingle();
            cam.FogDensity = root.GetProperty("CamFog").GetSingle();
            api->SetCamera3D(_viewport.EngineHandle, &cam);
        }

        EntityInfo3D[] live = new EntityInfo3D[512];
        uint count;
        fixed (EntityInfo3D* ptr = live) count = api->ListEntities3D(_viewport.EngineHandle, ptr, (uint)live.Length);
        Dictionary<string, ulong> byName = new(StringComparer.Ordinal);
        for (int i = 0; i < (int)count; ++i)
        {
            if (live[i].Active != 0) byName[live[i].GetName()] = live[i].Id;
        }

        foreach (var entEl in root.GetProperty("Entities").EnumerateArray())
        {
            string ename = entEl.GetProperty("name").GetString() ?? string.Empty;
            if (!byName.TryGetValue(ename, out ulong id)) continue;
            if (api->SetTransform3D != null)
            {
                Transform3D tx = new()
                {
                    WorldPosition = new Vec3d(entEl.GetProperty("px").GetDouble(), entEl.GetProperty("py").GetDouble(), entEl.GetProperty("pz").GetDouble()),
                    Rotation = new Quat(entEl.GetProperty("qx").GetSingle(), entEl.GetProperty("qy").GetSingle(), entEl.GetProperty("qz").GetSingle(), entEl.GetProperty("qw").GetSingle()),
                    Scale = new Vec3(entEl.GetProperty("sx").GetSingle(), entEl.GetProperty("sy").GetSingle(), entEl.GetProperty("sz").GetSingle()),
                };
                api->SetTransform3D(_viewport.EngineHandle, id, &tx);
            }
            if (entEl.TryGetProperty("meshId", out _) && api->GetMesh3D != null && api->AttachMesh3D != null)
            {
                MeshRenderer3D mr;
                if (api->GetMesh3D(_viewport.EngineHandle, id, &mr) != 0)
                {
                    mr.Material.Metallic = entEl.GetProperty("metallic").GetSingle();
                    mr.Material.Roughness = entEl.GetProperty("roughness").GetSingle();
                    mr.Material.BaseColor = new ColorRgba8(
                        (byte)entEl.GetProperty("cr").GetInt32(),
                        (byte)entEl.GetProperty("cg").GetInt32(),
                        (byte)entEl.GetProperty("cb").GetInt32(),
                        255);
                    mr.CastShadows = (byte)entEl.GetProperty("castShadows").GetInt32();
                    mr.Visible = (byte)entEl.GetProperty("visible").GetInt32();
                    api->AttachMesh3D(_viewport.EngineHandle, id, &mr);
                }
            }
        }

        RefreshHierarchy();
        PopulateInspector();
        return true;
    }

    private unsafe void SaveScene3D(string root)
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->ListEntities3D == null) return;

        string targetJson = _currentSceneJsonPath ?? Path.Combine(root, "samples", _activeSampleDirName, "scenes", "open_world.osmium.json");
        if (File.Exists(targetJson))
        {
            try
            {
                EntityInfo3D[] items = new EntityInfo3D[512];
                uint count;
                fixed (EntityInfo3D* ptr = items) count = api->ListEntities3D(_viewport.EngineHandle, ptr, (uint)items.Length);

                Dictionary<string, EntityInfo3D> liveByName = new(StringComparer.Ordinal);
                for (int i = 0; i < (int)count; ++i)
                {
                    if (items[i].Active != 0) liveByName[items[i].GetName()] = items[i];
                }

                JsonNode? doc = JsonNode.Parse(File.ReadAllText(targetJson, Encoding.UTF8));
                if (doc?["entities"] is JsonArray ents)
                {
                    foreach (JsonNode? entNode in ents)
                    {
                        if (entNode is not JsonObject entObj) continue;
                        string? ename = entObj["name"]?.GetValue<string>();
                        if (string.IsNullOrEmpty(ename) || !liveByName.TryGetValue(ename, out EntityInfo3D live)) continue;
                        if (entObj["transform3d"] is not JsonObject txObj)
                        {
                            txObj = new JsonObject();
                            entObj["transform3d"] = txObj;
                        }
                        txObj["pos"] = new JsonArray(
                            Math.Round(live.Transform.WorldPosition.X, 4),
                            Math.Round(live.Transform.WorldPosition.Y, 4),
                            Math.Round(live.Transform.WorldPosition.Z, 4));
                        txObj["rot_quat"] = new JsonArray(
                            Math.Round(live.Transform.Rotation.X, 5),
                            Math.Round(live.Transform.Rotation.Y, 5),
                            Math.Round(live.Transform.Rotation.Z, 5),
                            Math.Round(live.Transform.Rotation.W, 5));
                        txObj.Remove("rot_deg");
                        txObj["scale"] = new JsonArray(
                            Math.Round(live.Transform.Scale.X, 4),
                            Math.Round(live.Transform.Scale.Y, 4),
                            Math.Round(live.Transform.Scale.Z, 4));
                    }
                    File.WriteAllText(targetJson, doc.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n", Encoding.UTF8);
                }
            }
            catch (Exception ex)
            {
                AppendLog($"Failed updating 3D scene JSON '{targetJson}': {ex.Message}");
                return;
            }
        }

        RunOsmiumCommand(root, $"bake samples/{_activeSampleDirName}");
        _isDirty = false;
        UpdateEditorButtons();
        AppendLog($"Saved & baked 3D scene -> samples/{_activeSampleDirName}");
    }

    // --- v0.0.10: Texture Filtering/Swapping, 100km Huge Map, Action Physics & Agent Bridge ---

    private unsafe void UpdateV10TelemetryLabels(NativeEngineApi* api)
    {
        if (_viewport == null || _viewport.EngineHandle == 0 || api == null) return;
        if (api->GetTextureStats != null)
        {
            TextureStats ts;
            api->GetTextureStats(_viewport.EngineHandle, &ts);
            double vramMb = ts.EstimatedVramBytes / (1024.0 * 1024.0);
            TxtTextureStats3d.Text = $"Tex: {ts.TextureCount} | Mips: {ts.TotalMipLevels} | Swaps: {ts.SwapCount} | {vramMb:0.1} MB | MaxAniso {ts.MaxHwAnisotropy:0.#}x";
        }
        if (api->HugeMapGetStats3D != null)
        {
            HugeMapStats3D hs;
            api->HugeMapGetStats3D(_viewport.EngineHandle, &hs);
            string[] biomes = { "Ocean", "Plains", "Forest", "Alpine", "Snow", "Desert" };
            string bname = hs.CurrentBiomeId < biomes.Length ? biomes[hs.CurrentBiomeId] : "Plains";
            TxtHugeMapStats3d.Text = $"Sec ({hs.CurrentSectorX},{hs.CurrentSectorZ}) | Shifts: {hs.OriginShiftCount} | HLOD: {hs.FarHlodTilesActive} | {bname} ({hs.CurrentGroundHeight:0.#}m) | {hs.DistanceFromOriginKm:0.2} km";
        }
    }

    private void OnTextureFilter3DChanged(object sender, SelectionChangedEventArgs e) => PushTextureFilter3DFromUi();

    private void OnTextureLodBias3DChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        TxtLodBias3d.Text = $"Bias {SldLodBias3d.Value:0.1}";
        PushTextureFilter3DFromUi();
    }

    private unsafe void PushTextureFilter3DFromUi()
    {
        if (!IsLoaded || _updatingInspector || _viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->SetGlobalTextureFilter == null) return;
        uint fmode = (uint)TextureFilterMode.Aniso16x;
        if (CmbTexFilter3d.SelectedItem is ComboBoxItem ci && ci.Tag is string tg && uint.TryParse(tg, out uint fm))
        {
            fmode = fm;
        }
        TextureSamplerConfig cfg = TextureSamplerConfig.Default;
        cfg.FilterMode = fmode;
        cfg.MipLodBias = (float)SldLodBias3d.Value;
        api->SetGlobalTextureFilter(_viewport.EngineHandle, &cfg);
    }

    private unsafe void BtnLiveSwapTexture3D_Click(object sender, RoutedEventArgs e)
    {
        if (_viewport == null || _viewport.EngineHandle == 0 || _selectedEntityId == 0)
        {
            AppendLog("Select a 3D mesh entity and a .png texture in Assets to hot-swap its GPU texture.");
            return;
        }
        int aidx = ListAssets.SelectedIndex;
        if (aidx < 0 || aidx >= _assetEntries.Count || !_assetEntries[aidx].FullPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            AppendLog("Select a .png texture in the Assets browser first, then click Live-Swap.");
            return;
        }
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->GetMesh3D == null || api->SwapTexturePng == null) return;

        MeshRenderer3D mr;
        if (api->GetMesh3D(_viewport.EngineHandle, _selectedEntityId, &mr) == 0) return;
        string pngPath = _assetEntries[aidx].FullPath;

        if (mr.Material.AlbedoTex <= 1u && api->LoadPngTexture != null && api->SetMaterial3D != null)
        {
            byte[] pBytes = Encoding.UTF8.GetBytes(pngPath + "\0");
            fixed (byte* p = pBytes) mr.Material.AlbedoTex = api->LoadPngTexture(_viewport.EngineHandle, p);
            api->SetMaterial3D(_viewport.EngineHandle, _selectedEntityId, &mr.Material);
            AppendLog($"Bound initial GPU texture #{mr.Material.AlbedoTex} <- {Path.GetFileName(pngPath)}");
            return;
        }

        byte[] utf8 = Encoding.UTF8.GetBytes(pngPath + "\0");
        fixed (byte* p = utf8)
        {
            bool ok = api->SwapTexturePng(_viewport.EngineHandle, mr.Material.AlbedoTex, p) != 0;
            AppendLog(ok
                ? $"Hot-swapped GPU texture #{mr.Material.AlbedoTex} in place <- {Path.GetFileName(pngPath)}"
                : $"Failed hot-swapping texture #{mr.Material.AlbedoTex}");
        }
        UpdateV10TelemetryLabels(api);
    }

    private unsafe void OnHugeMap3DToggled(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->HugeMapConfigure3D == null) return;
        HugeMapConfig3D cfg = HugeMapConfig3D.Default;
        cfg.Enabled = (byte)(ChkHugeMap3d.IsChecked == true ? 1 : 0);
        api->HugeMapConfigure3D(_viewport.EngineHandle, &cfg);
        UpdateV10TelemetryLabels(api);
        AppendLog(cfg.Enabled != 0 ? "Enabled 100 km x 100 km Huge 3D Map + Multi-Biome HLOD Horizon." : "Disabled Huge 3D Map HLOD Horizon.");
    }

    private unsafe void BtnHugeMapTeleport3D_Click(object sender, RoutedEventArgs e)
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->HugeMapTeleportKm3D == null) return;
        if (!double.TryParse(TxtTeleportKmX.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double kx)) kx = 0.0;
        if (!double.TryParse(TxtTeleportKmZ.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double kz)) kz = 0.0;
        if (ChkHugeMap3d.IsChecked != true) ChkHugeMap3d.IsChecked = true;
        api->HugeMapTeleportKm3D(_viewport.EngineHandle, kx, kz, 24.0f);
        UpdateV10TelemetryLabels(api);
        AppendLog($"Teleported 3D camera to ({kx:0.##} km, {kz:0.##} km) with double-precision floating-origin sector rebase.");
    }

    private unsafe void BtnActionBlast3D_Click(object sender, RoutedEventArgs e)
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->ApplyRadialExplosion3D == null || api->GetCamera3D == null) return;
        Camera3D cam;
        api->GetCamera3D(_viewport.EngineHandle, &cam);
        GetCameraBasis3D(cam.YawRad, cam.PitchRad, out Vec3 fwd, out _, out _);
        Vec3d blastPos = cam.Position + fwd * 8.5f;
        ExplosionDesc3D ex = ExplosionDesc3D.Default(blastPos, 14.0f, 2800.0f);
        uint count = api->ApplyRadialExplosion3D(_viewport.EngineHandle, &ex);
        AppendLog($"Detonated radial shockwave at ({blastPos.X:0.#}, {blastPos.Y:0.#}, {blastPos.Z:0.#}) -> {count} bodies/constraints affected.");
    }

    private unsafe void BtnBallisticShot3D_Click(object sender, RoutedEventArgs e)
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->FireBallisticRay3D == null || api->GetCamera3D == null) return;
        Camera3D cam;
        api->GetCamera3D(_viewport.EngineHandle, &cam);
        GetCameraBasis3D(cam.YawRad, cam.PitchRad, out Vec3 fwd, out _, out _);
        BallisticHit3D[] hits = new BallisticHit3D[6];
        uint n;
        fixed (BallisticHit3D* ph = hits)
        {
            n = api->FireBallisticRay3D(_viewport.EngineHandle, cam.Position, fwd, 760.0f, 0.018f, 350.0f, 0xFFFFFFFFu, ph, 6u);
        }
        if (n == 0)
        {
            AppendLog("Ballistic shot: no impact within 350m.");
        }
        else
        {
            var h0 = hits[0];
            string tag = h0.Ricocheted != 0 ? "RICOCHET" : (h0.Penetrated != 0 ? "PENETRATED" : "STOPPED");
            AppendLog($"Ballistic shot ({n} hits): first #{h0.Entity} at {h0.Distance:0.1}m [{tag}, impulse {h0.ImpulseApplied:0.#} N*s]");
        }
    }

    private string GetAgentBridgeDirectory()
    {
        string baseRoot = FindRepoRoot() ?? AppContext.BaseDirectory;
        string dir = Path.Combine(baseRoot, ".osmium_agent");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private unsafe void BtnCaptureViewportPng_Click(object sender, RoutedEventArgs e)
    {
        if (_viewport == null || _viewport.EngineHandle == 0) return;
        NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
        if (api == null || api->CaptureViewportPng == null) return;
        string dir = GetAgentBridgeDirectory();
        string pngPath = Path.Combine(dir, "viewport.png");
        string jsonPath = Path.Combine(dir, "scene.json");
        byte[] pBytes = Encoding.UTF8.GetBytes(pngPath + "\0");
        bool ok;
        fixed (byte* p = pBytes) ok = api->CaptureViewportPng(_viewport.EngineHandle, p) != 0;
        if (api->ExportSceneJson != null)
        {
            uint len = api->ExportSceneJson(_viewport.EngineHandle, null, 0);
            byte[] jbuf = new byte[len + 4];
            fixed (byte* pj = jbuf)
            {
                uint w = api->ExportSceneJson(_viewport.EngineHandle, pj, (uint)jbuf.Length);
                File.WriteAllText(jsonPath, Encoding.UTF8.GetString(jbuf, 0, (int)Math.Min(w, (uint)(jbuf.Length - 1))));
            }
        }
        AppendLog(ok ? $"Captured viewport PNG + spatial JSON -> {pngPath}" : "Viewport capture failed.");
    }

    public unsafe void PollAgentInbox()
    {
        if (ChkAgentLink.IsChecked != true || _viewport == null || _viewport.EngineHandle == 0) return;
        string dir = GetAgentBridgeDirectory();
        string cmdFile = Path.Combine(dir, "cmd.json");
        if (!File.Exists(cmdFile)) return;

        try
        {
            string cmdJson = File.ReadAllText(cmdFile, Encoding.UTF8);
            File.Delete(cmdFile);
            NativeEngineApi* api = NativeExports.osmium_engine_api(_viewport.EngineHandle);
            if (api == null || api->ExecAgentJson == null) return;

            byte[] cBytes = Encoding.UTF8.GetBytes(cmdJson + "\0");
            byte[] outBuf = new byte[32768];
            string execResp;
            fixed (byte* pc = cBytes)
            fixed (byte* po = outBuf)
            {
                uint n = api->ExecAgentJson(_viewport.EngineHandle, pc, po, (uint)outBuf.Length);
                execResp = Encoding.UTF8.GetString(outBuf, 0, (int)Math.Min(n, (uint)(outBuf.Length - 1)));
            }

            if (api->CaptureViewportPng != null)
            {
                byte[] vpBytes = Encoding.UTF8.GetBytes(Path.Combine(dir, "viewport.png") + "\0");
                fixed (byte* pv = vpBytes) api->CaptureViewportPng(_viewport.EngineHandle, pv);
            }
            if (api->ExportSceneJson != null)
            {
                uint len = api->ExportSceneJson(_viewport.EngineHandle, null, 0);
                byte[] jbuf = new byte[len + 4];
                fixed (byte* pj = jbuf)
                {
                    uint w = api->ExportSceneJson(_viewport.EngineHandle, pj, (uint)jbuf.Length);
                    File.WriteAllText(Path.Combine(dir, "scene.json"), Encoding.UTF8.GetString(jbuf, 0, (int)Math.Min(w, (uint)(jbuf.Length - 1))));
                }
            }
            File.WriteAllText(Path.Combine(dir, "response.json"), execResp, Encoding.UTF8);
            SyncEditorModeUi();
            RefreshHierarchy();
            PopulateInspector();
            AppendLog($"Agent Link executed batch -> {execResp}");
        }
        catch (Exception ex)
        {
            AppendLog($"Agent Link error: {ex.Message}");
        }
    }
}
