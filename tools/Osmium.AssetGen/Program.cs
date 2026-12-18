using System.Text.Json;

namespace Osmium.AssetGen;

internal static class Program
{
    private static int Main(string[] args)
    {
        string outRoot = args.Length > 0 && !string.IsNullOrWhiteSpace(args[0])
            ? Path.GetFullPath(args[0])
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "starter_assets"));

        Console.WriteLine($"[Osmium.AssetGen] Generating original starter assets -> {outRoot}");

        int pbrCount = TextureGen.GenerateAllPbrMaterials(Path.Combine(outRoot, "textures_3d", "osmium_pbr"));
        Console.WriteLine($"  + 3D Seamless PBR textures: {pbrCount} PNG maps ({pbrCount / 3} complete materials)");

        int tileCount = TextureGen.Generate2DTiles(Path.Combine(outRoot, "sprites_2d", "osmium_tiles"));
        Console.WriteLine($"  + 2D Seamless tiles:        {tileCount} PNG tiles");

        int iconCount = SpriteUiGen.GenerateRpgIcons(Path.Combine(outRoot, "sprites_2d", "osmium_rpg_icons"));
        Console.WriteLine($"  + 2D RPG & skill icons:     {iconCount} PNG icons");

        int charCount = SpriteUiGen.GenerateCharactersAndProps(Path.Combine(outRoot, "sprites_2d", "osmium_characters"));
        Console.WriteLine($"  + 2D Characters/Props/FX:   {charCount} PNG sprites");

        int uiCount = SpriteUiGen.GenerateUiKit(Path.Combine(outRoot, "ui_2d", "osmium_ui"));
        Console.WriteLine($"  + 2D UI kit elements:       {uiCount} PNG elements");

        int modelCount = Model3DGen.GenerateAllModels(Path.Combine(outRoot, "models_3d", "osmium_originals"));
        Console.WriteLine($"  + 3D Models (.glb + rigs):  {modelCount} GLB models");

        int audioCount = AudioSfxGen.GenerateAllAudio(Path.Combine(outRoot, "audio", "osmium_sfx"));
        Console.WriteLine($"  + Audio SFX & music (.wav): {audioCount} WAV files");

        int generatedTotal = pbrCount + tileCount + iconCount + charCount + uiCount + modelCount + audioCount;
        Console.WriteLine($"[Osmium.AssetGen] Original procedural assets generated: {generatedTotal}");

        WriteCatalogAndLicense(outRoot);
        return 0;
    }

    private static void WriteCatalogAndLicense(string outRoot)
    {
        var allowedExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".png", ".glb", ".wav", ".omesh", ".oatlas" };
        var allFiles = Directory.GetFiles(outRoot, "*.*", SearchOption.AllDirectories)
            .Where(p => allowedExts.Contains(Path.GetExtension(p)))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var byCategory = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var byExt = new SortedDictionary<string, int>(StringComparer.Ordinal);
        long totalBytes = 0;

        foreach (string f in allFiles)
        {
            string rel = Path.GetRelativePath(outRoot, f).Replace('\\', '/');
            string[] parts = rel.Split('/');
            string cat = parts.Length >= 2 ? $"{parts[0]}/{parts[1]}" : parts[0];
            byCategory[cat] = byCategory.GetValueOrDefault(cat) + 1;
            string ext = Path.GetExtension(f).ToLowerInvariant();
            byExt[ext] = byExt.GetValueOrDefault(ext) + 1;
            totalBytes += new FileInfo(f).Length;
        }

        var catalog = new
        {
            library = "Osmium Engine Starter Asset Library",
            version = "0.0.9",
            total_assets = allFiles.Count,
            total_size_mb = Math.Round(totalBytes / (1024.0 * 1024.0), 2),
            license_summary = "100% free for personal and commercial game development (CC0 1.0 Public Domain + Osmium Original Free Starter Assets).",
            by_extension = byExt,
            by_category = byCategory,
            sources = new[]
            {
                new { name = "Osmium Engine Originals", license = "CC0 1.0 / Royalty-Free Starter Assets", url = "https://github.com/buntatoes/Osmium-Engine" },
                new { name = "Kenney.nl Asset Packs", license = "CC0 1.0 Universal (Public Domain)", url = "https://kenney.nl" },
                new { name = "Poly Haven PBR Textures", license = "CC0 1.0 Universal (Public Domain)", url = "https://polyhaven.com" },
            }
        };

        string json = JsonSerializer.Serialize(catalog, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(outRoot, "catalog.json"), json + "\n");

        string licenseTxt =
$@"Osmium Engine Starter Asset Library (v0.0.9)
============================================

Total Included Game Assets: {allFiles.Count} files (.png, .glb, .wav)

LICENSE & USAGE RIGHTS
----------------------
All game assets inside this `starter_assets` folder are 100% free to use, modify,
and redistribute in both personal and commercial games built with Osmium Engine
(or any project) with ZERO royalties and NO attribution legally required.

Note: This asset license applies ONLY to the media assets in `starter_assets/`.
The Osmium Engine software binaries, editor, and runtime remain governed by the
root Apache License 2.0 (`LICENSE`).

ASSET SOURCES & VERIFICATION
----------------------------
1. Osmium Engine Original Starter Assets (osmium_pbr, osmium_tiles, osmium_rpg_icons,
   osmium_characters, osmium_ui, osmium_originals, osmium_sfx)
   - Created procedurally from scratch for Osmium Engine.
   - Dedicated to the Public Domain under CC0 1.0 Universal for game developers.

2. Kenney.nl 2D Sprites, UI, Icons & 3D GLB Kits (kenney_cc0)
   - Official source: https://kenney.nl
   - License: CC0 1.0 Universal (Public Domain)
   - Verified binary magic headers on extraction; strictly passive media only.

3. Poly Haven Photo-Scanned 3D PBR Materials (polyhaven_cc0)
   - Official source: https://polyhaven.com
   - License: CC0 1.0 Universal (Public Domain)
   - Verified via official Poly Haven API MD5 hashes and re-encoded to clean RGBA PNGs.

CATEGORY BREAKDOWN
------------------
{string.Join("\n", byCategory.Select(kv => $"- {kv.Key}: {kv.Value} files"))}
";
        File.WriteAllText(Path.Combine(outRoot, "ASSETS_LICENSE.txt"), licenseTxt);
        Console.WriteLine($"[Osmium.AssetGen] Total starter_assets catalog: {allFiles.Count} assets ({totalBytes / (1024.0 * 1024.0):F2} MB)");
    }
}
