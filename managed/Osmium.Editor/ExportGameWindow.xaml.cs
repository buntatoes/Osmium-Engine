using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Osmium.Editor;

public partial class ExportGameWindow : Window
{
    private readonly string? _repoRoot;
    private readonly string _activeSampleName;

    public string? ExportedDirectory { get; private set; }

    public ExportGameWindow(string? repoRoot, string activeSampleName, string? initialScenePath)
    {
        InitializeComponent();
        _repoRoot = repoRoot;
        _activeSampleName = activeSampleName;

        string defaultOut = repoRoot != null
            ? Path.Combine(repoRoot, "dist", "ExportedGame")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "OsmiumGames", "MyOsmiumGame");
        TxtOutDir.Text = defaultOut;
        TxtGameName.Text = activeSampleName == "open_world_sandbox" ? "MyOsmium3DGame" : "MyOsmium2DGame";

        if (!string.IsNullOrEmpty(initialScenePath) && File.Exists(initialScenePath))
        {
            TxtScenePath.Text = initialScenePath;
        }
        else if (repoRoot != null)
        {
            string defaultOsc = Path.Combine(repoRoot, "samples", activeSampleName, "scenes",
                activeSampleName == "open_world_sandbox" ? "open_world.oscene" : "arena.oscene");
            if (File.Exists(defaultOsc)) TxtScenePath.Text = defaultOsc;
        }
        else
        {
            string sibling = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..",
                activeSampleName == "open_world_sandbox" ? "open_world_sandbox" : "sandbox_2d_vulkan",
                "scenes",
                activeSampleName == "open_world_sandbox" ? "open_world.oscene" : "arena.oscene"));
            if (File.Exists(sibling)) TxtScenePath.Text = sibling;
        }

        if (activeSampleName == "open_world_sandbox")
        {
            CmbExportBackend.SelectedIndex = 1; // Vulkan
        }
    }

    private void BtnBrowseOut_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Select Export Output Directory" };
        if (dlg.ShowDialog(this) == true)
        {
            TxtOutDir.Text = dlg.FolderName;
        }
    }

    private void BtnBrowseScene_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Select Startup Scene (.oscene)",
            Filter = "Osmium Baked Scene (*.oscene)|*.oscene|All files (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) == true)
        {
            TxtScenePath.Text = dlg.FileName;
        }
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private string? FindPlayerTemplateDir()
    {
        // Installed layout: ../open_world_sandbox or ../sandbox_2d_vulkan next to editor/
        string baseDir = AppContext.BaseDirectory;
        foreach (string cand in new[]
        {
            Path.GetFullPath(Path.Combine(baseDir, "..", _activeSampleName == "open_world_sandbox" ? "open_world_sandbox" : "sandbox_2d_vulkan")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "open_world_sandbox")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "sandbox_2d_vulkan")),
        })
        {
            if (File.Exists(Path.Combine(cand, "osmium_player.exe")) && File.Exists(Path.Combine(cand, "osmium_core.dll")))
                return cand;
        }
        return null;
    }

    private static void CopyDirectoryRecursive(string srcDir, string dstDir)
    {
        Directory.CreateDirectory(dstDir);
        foreach (string file in Directory.GetFiles(srcDir))
        {
            File.Copy(file, Path.Combine(dstDir, Path.GetFileName(file)), overwrite: true);
        }
        foreach (string sub in Directory.GetDirectories(srcDir))
        {
            CopyDirectoryRecursive(sub, Path.Combine(dstDir, Path.GetFileName(sub)));
        }
    }

    private void BtnExport_Click(object sender, RoutedEventArgs e)
    {
        string gameName = new string((TxtGameName.Text ?? "OsmiumGame")
            .Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-').ToArray());
        if (string.IsNullOrWhiteSpace(gameName)) gameName = "OsmiumGame";

        string outBase = (TxtOutDir.Text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(outBase))
        {
            TxtExportStatus.Text = "Please choose a valid output folder.";
            return;
        }

        string scenePath = (TxtScenePath.Text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(scenePath) || !File.Exists(scenePath))
        {
            TxtExportStatus.Text = "Please pick an existing .oscene file to export.";
            return;
        }

        string backend = (CmbExportBackend.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "auto";
        string outDir = Path.Combine(outBase, gameName);

        try
        {
            Directory.CreateDirectory(outDir);
            string scenesDst = Path.Combine(outDir, "scenes");
            Directory.CreateDirectory(scenesDst);

            string? templateDir = FindPlayerTemplateDir();
            string? scriptsDllName = null;

            if (_repoRoot != null && File.Exists(Path.Combine(_repoRoot, "build", "bin", "Release", "osmium_player.exe")))
            {
                string buildBin = Path.Combine(_repoRoot, "build", "bin", "Release");
                File.Copy(Path.Combine(buildBin, "osmium_player.exe"), Path.Combine(outDir, $"{gameName}.exe"), overwrite: true);
                File.Copy(Path.Combine(buildBin, "osmium_core.dll"), Path.Combine(outDir, "osmium_core.dll"), overwrite: true);

                string shadersSrc = Path.Combine(_repoRoot, "build", "shaders");
                if (Directory.Exists(shadersSrc)) CopyDirectoryRecursive(shadersSrc, Path.Combine(outDir, "shaders"));

                string hostDir = Path.Combine(_repoRoot, "managed", "Osmium.RuntimeHost", "bin", "Release", "net10.0");
                foreach (string f in new[] { "Osmium.Sdk.dll", "Osmium.RuntimeHost.dll", "Osmium.RuntimeHost.runtimeconfig.json", "Osmium.RuntimeHost.deps.json" })
                {
                    string src = Path.Combine(hostDir, f);
                    if (File.Exists(src)) File.Copy(src, Path.Combine(outDir, f), overwrite: true);
                }

                string sampleScriptDir = Path.Combine(_repoRoot, "samples", _activeSampleName, "scripts", "bin", "Release", "net10.0");
                if (Directory.Exists(sampleScriptDir))
                {
                    foreach (string dll in Directory.GetFiles(sampleScriptDir, "*.dll"))
                    {
                        string bn = Path.GetFileName(dll);
                        if (bn.Equals("Osmium.Sdk.dll", StringComparison.OrdinalIgnoreCase)) continue;
                        File.Copy(dll, Path.Combine(outDir, bn), overwrite: true);
                        scriptsDllName ??= bn;
                    }
                }
            }
            else if (templateDir != null)
            {
                File.Copy(Path.Combine(templateDir, "osmium_player.exe"), Path.Combine(outDir, $"{gameName}.exe"), overwrite: true);
                File.Copy(Path.Combine(templateDir, "osmium_core.dll"), Path.Combine(outDir, "osmium_core.dll"), overwrite: true);
                string shSrc = Path.Combine(templateDir, "shaders");
                if (Directory.Exists(shSrc)) CopyDirectoryRecursive(shSrc, Path.Combine(outDir, "shaders"));

                foreach (string f in Directory.GetFiles(templateDir))
                {
                    string bn = Path.GetFileName(f);
                    if (bn.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                        bn.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase) ||
                        bn.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase))
                    {
                        File.Copy(f, Path.Combine(outDir, bn), overwrite: true);
                        if (bn.EndsWith("Scripts.dll", StringComparison.OrdinalIgnoreCase)) scriptsDllName ??= bn;
                    }
                }
            }
            else
            {
                TxtExportStatus.Text = "Could not locate osmium_player.exe runtime template. Build the engine first or run from an installed Osmium release.";
                return;
            }

            // Copy all .oscene / .oworld files from the selected scene's directory and sibling assets/
            string srcScenesDir = Path.GetDirectoryName(scenePath)!;
            foreach (string sc in Directory.GetFiles(srcScenesDir, "*.oscene"))
                File.Copy(sc, Path.Combine(scenesDst, Path.GetFileName(sc)), overwrite: true);
            foreach (string ow in Directory.GetFiles(srcScenesDir, "*.oworld"))
                File.Copy(ow, Path.Combine(scenesDst, Path.GetFileName(ow)), overwrite: true);

            string? projectParent = Directory.GetParent(srcScenesDir)?.FullName;
            if (projectParent != null)
            {
                string srcAssets = Path.Combine(projectParent, "assets");
                if (Directory.Exists(srcAssets))
                    CopyDirectoryRecursive(srcAssets, Path.Combine(outDir, "assets"));
            }

            if (ChkIncludeStarterAssets.IsChecked == true)
            {
                string? starterDir = _repoRoot != null
                    ? Path.Combine(_repoRoot, "starter_assets")
                    : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "starter_assets"));
                if (Directory.Exists(starterDir))
                {
                    CopyDirectoryRecursive(starterDir, Path.Combine(outDir, "starter_assets"));
                }
            }

            var manifest = new
            {
                scene = "scenes/" + Path.GetFileName(scenePath),
                scripts_dll = scriptsDllName ?? "",
                host_dll = "Osmium.RuntimeHost.dll",
                backend = backend,
            };
            File.WriteAllText(
                Path.Combine(outDir, "osmium.manifest.json"),
                JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }) + "\n");

            ExportedDirectory = outDir;
            TxtExportStatus.Text = $"Exported standalone game to: {outDir}";
            if (ChkOpenFolderAfter.IsChecked == true)
            {
                Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"\"{outDir}\"", UseShellExecute = true });
            }
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            TxtExportStatus.Text = $"Export error: {ex.Message}";
        }
    }
}
