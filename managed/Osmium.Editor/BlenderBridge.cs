using System.Diagnostics;
using System.IO;
using System.Text;

namespace Osmium.Editor;

internal static class BlenderBridge
{
    public static string? FindBlenderExecutable()
    {
        string? env = Environment.GetEnvironmentVariable("OSMIUM_BLENDER_PATH");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
            return env;

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string cand = Path.Combine(dir.Trim(), "blender.exe");
                if (File.Exists(cand)) return cand;
            }
        }

        List<string> candidates = new();
        foreach (var special in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            string pf = Environment.GetFolderPath(special);
            if (string.IsNullOrEmpty(pf)) continue;
            string bfRoot = Path.Combine(pf, "Blender Foundation");
            if (!Directory.Exists(bfRoot)) continue;
            foreach (string sub in Directory.GetDirectories(bfRoot, "Blender*"))
            {
                string exe = Path.Combine(sub, "blender.exe");
                if (File.Exists(exe)) candidates.Add(exe);
            }
        }

        // Steam default install check
        string steamExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Steam", "steamapps", "common", "Blender", "blender.exe");
        if (File.Exists(steamExe)) candidates.Add(steamExe);

        return candidates.OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
    }

    public static string? FindBlenderScript(string? repoRoot, string scriptName)
    {
        if (repoRoot != null)
        {
            string dev = Path.Combine(repoRoot, "tools", "blender", scriptName);
            if (File.Exists(dev)) return dev;
        }
        string baseDir = AppContext.BaseDirectory;
        foreach (string rel in new[] { Path.Combine("..", "blender_addon", scriptName), Path.Combine("blender_addon", scriptName) })
        {
            string full = Path.GetFullPath(Path.Combine(baseDir, rel));
            if (File.Exists(full)) return full;
        }
        return null;
    }

    public static bool ExportBlendToGlb(string blendPath, string outGlbPath, string? repoRoot, out string message)
    {
        string? blender = FindBlenderExecutable();
        if (blender == null)
        {
            message = "Blender executable not found. Install Blender 3.6+ or set OSMIUM_BLENDER_PATH.";
            return false;
        }

        string? script = FindBlenderScript(repoRoot, "osmium_blender_export.py");
        if (script == null)
        {
            message = "Missing osmium_blender_export.py bridge script.";
            return false;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(outGlbPath)!);

        ProcessStartInfo psi = new()
        {
            FileName = blender,
            Arguments = $"--background \"{blendPath}\" --python \"{script}\" -- \"{outGlbPath}\"",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        using Process? proc = Process.Start(psi);
        if (proc == null)
        {
            message = "Failed to launch Blender process.";
            return false;
        }

        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(120_000);

        if (proc.ExitCode == 0 && File.Exists(outGlbPath))
        {
            long kb = Math.Max(1L, new FileInfo(outGlbPath).Length / 1024L);
            message = $"Blender exported '{Path.GetFileName(blendPath)}' -> '{Path.GetFileName(outGlbPath)}' ({kb} KB)";
            return true;
        }

        string errDetail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
        if (errDetail.Length > 260) errDetail = errDetail[^260..];
        message = $"Blender export failed (exit {proc.ExitCode}): {errDetail.Trim()}";
        return false;
    }

    public static bool OpenGlbInBlender(string glbPath, out string message)
    {
        string? blender = FindBlenderExecutable();
        if (blender == null)
        {
            message = "Blender not found. Install Blender 3.6+ or set OSMIUM_BLENDER_PATH.";
            return false;
        }
        string safeGlb = glbPath.Replace("\\", "/").Replace("\"", "\\\"");
        string pyExpr = $"import bpy; bpy.ops.wm.read_factory_settings(use_empty=True); bpy.ops.import_scene.gltf(filepath=r'{safeGlb}')";
        Process.Start(new ProcessStartInfo
        {
            FileName = blender,
            Arguments = $"--python-expr \"{pyExpr}\"",
            UseShellExecute = false,
        });
        message = $"Launched Blender with '{Path.GetFileName(glbPath)}'";
        return true;
    }

    public static bool InstallAddonToBlender(string? repoRoot, out string message)
    {
        string? addonSrc = FindBlenderScript(repoRoot, "osmium_engine_addon.py");
        if (addonSrc == null)
        {
            message = "Missing osmium_engine_addon.py in tools/blender or blender_addon.";
            return false;
        }

        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string blenderUserRoot = Path.Combine(appData, "Blender Foundation", "Blender");
        List<string> installed = new();

        if (Directory.Exists(blenderUserRoot))
        {
            foreach (string verDir in Directory.GetDirectories(blenderUserRoot))
            {
                string addonDir = Path.Combine(verDir, "scripts", "addons");
                Directory.CreateDirectory(addonDir);
                string dst = Path.Combine(addonDir, "osmium_engine_addon.py");
                File.Copy(addonSrc, dst, overwrite: true);
                installed.Add(Path.GetFileName(verDir));
            }
        }

        if (installed.Count > 0)
        {
            message = $"Installed Osmium Blender Add-on into Blender {string.Join(", ", installed)}. Enable 'Osmium Engine Bridge' in Blender Preferences -> Add-ons.";
            return true;
        }

        // Fallback: open containing folder so user can install from disk in Blender
        string folder = Path.GetDirectoryName(addonSrc)!;
        Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"\"{folder}\"", UseShellExecute = true });
        message = "No existing Blender user config folder detected yet. Opened addon folder — install osmium_engine_addon.py via Blender -> Preferences -> Add-ons -> Install from Disk.";
        return true;
    }
}
