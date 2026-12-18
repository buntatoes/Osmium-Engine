using System.Numerics;

namespace Osmium.AssetGen;

public static class TextureGen
{
    public enum PatternKind
    {
        FbmNoise, Brick, Cobble, Planks, MetalPlate, Marble, TileGrid, SandDunes,
        CrackedLava, Bark, Fabric, HexGrid, IceCrystal, Gravel, Foliage, RoofShingle
    }

    public readonly record struct PbrMatDef(
        string Name,
        PatternKind Pattern,
        Vector3 ColorA,
        Vector3 ColorB,
        Vector3 Accent,
        float Metallic,
        float RoughnessBase,
        float RoughnessVar,
        float BumpStrength,
        int Scale,
        int Seed);

    private static uint Hash(int x, int y, int seed)
    {
        uint h = (uint)(x * 374761393 + y * 668265263 + seed * 1442695041);
        h = (h ^ (h >> 13)) * 1274126177u;
        return h ^ (h >> 16);
    }

    private static float Hash01(int x, int y, int seed) => (Hash(x, y, seed) & 0xFFFFu) / 65535f;

    // Seamless periodic value noise on [0, period)
    private static float PeriodicNoise(float u, float v, int period, int seed)
    {
        float fx = u * period;
        float fy = v * period;
        int ix = (int)MathF.Floor(fx);
        int iy = (int)MathF.Floor(fy);
        float tx = fx - ix; tx = tx * tx * (3f - 2f * tx);
        float ty = fy - iy; ty = ty * ty * (3f - 2f * ty);

        int x0 = ((ix % period) + period) % period;
        int y0 = ((iy % period) + period) % period;
        int x1 = (x0 + 1) % period;
        int y1 = (y0 + 1) % period;

        float n00 = Hash01(x0, y0, seed);
        float n10 = Hash01(x1, y0, seed);
        float n01 = Hash01(x0, y1, seed);
        float n11 = Hash01(x1, y1, seed);
        float nx0 = n00 + (n10 - n00) * tx;
        float nx1 = n01 + (n11 - n01) * tx;
        return nx0 + (nx1 - nx0) * ty;
    }

    public static float PeriodicFbm(float u, float v, int basePeriod, int octaves, int seed)
    {
        float sum = 0f, amp = 0.5f, norm = 0f;
        int p = Math.Max(2, basePeriod);
        for (int o = 0; o < octaves; o++)
        {
            sum += PeriodicNoise(u, v, p, seed + o * 97) * amp;
            norm += amp;
            amp *= 0.5f;
            p *= 2;
        }
        return sum / MathF.Max(norm, 1e-4f);
    }

    private static (float f1, float edge, float cellId) PeriodicVoronoi(float u, float v, int cells, int seed)
    {
        float fx = u * cells;
        float fy = v * cells;
        int ix = (int)MathF.Floor(fx);
        int iy = (int)MathF.Floor(fy);
        float d1 = 99f, d2 = 99f, bestId = 0f;

        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                int cx = ix + dx;
                int cy = iy + dy;
                int wx = ((cx % cells) + cells) % cells;
                int wy = ((cy % cells) + cells) % cells;
                float px = cx + 0.15f + 0.7f * Hash01(wx, wy, seed);
                float py = cy + 0.15f + 0.7f * Hash01(wx, wy, seed + 53);
                float ddx = px - fx, ddy = py - fy;
                float d = MathF.Sqrt(ddx * ddx + ddy * ddy);
                if (d < d1)
                {
                    d2 = d1;
                    d1 = d;
                    bestId = Hash01(wx, wy, seed + 131);
                }
                else if (d < d2)
                {
                    d2 = d;
                }
            }
        }
        return (d1, d2 - d1, bestId);
    }

    private static void EvaluateMaterial(in PbrMatDef def, float u, float v, out Vector3 albedo, out float height, out float rough, out float metal)
    {
        float n = PeriodicFbm(u, v, def.Scale, 4, def.Seed);
        float fine = PeriodicFbm(u, v, def.Scale * 4, 2, def.Seed + 311);
        albedo = Vector3.Lerp(def.ColorA, def.ColorB, n);
        height = n * 0.7f + fine * 0.3f;
        rough = Math.Clamp(def.RoughnessBase + (fine - 0.5f) * def.RoughnessVar, 0.06f, 0.98f);
        metal = def.Metallic;

        switch (def.Pattern)
        {
            case PatternKind.Brick:
            {
                int rows = Math.Max(4, def.Scale * 2);
                int cols = Math.Max(2, def.Scale);
                float fy = v * rows;
                int ry = (int)MathF.Floor(fy);
                float fx = u * cols + (ry % 2 == 0 ? 0f : 0.5f);
                int rx = ((int)MathF.Floor(fx) % cols + cols) % cols;
                float bx = fx - MathF.Floor(fx);
                float by = fy - MathF.Floor(fy);
                bool mortar = bx < 0.06f || bx > 0.94f || by < 0.09f || by > 0.91f;
                float bid = Hash01(rx, ry % rows, def.Seed + 19);
                if (mortar)
                {
                    albedo = def.Accent * (0.85f + 0.3f * fine);
                    height = 0.12f + fine * 0.1f;
                    rough = 0.92f;
                }
                else
                {
                    albedo = Vector3.Lerp(def.ColorA, def.ColorB, bid * 0.65f + n * 0.35f);
                    height = 0.78f + fine * 0.22f;
                }
                break;
            }
            case PatternKind.Cobble:
            {
                var (_, edge, cid) = PeriodicVoronoi(u, v, Math.Max(4, def.Scale * 2), def.Seed);
                float groove = Math.Clamp(edge * 6.5f, 0f, 1f);
                albedo = Vector3.Lerp(def.Accent, Vector3.Lerp(def.ColorA, def.ColorB, cid * 0.7f + fine * 0.3f), groove);
                height = groove * (0.65f + 0.35f * fine);
                rough = Math.Clamp(def.RoughnessBase + (1f - groove) * 0.25f, 0.1f, 0.98f);
                break;
            }
            case PatternKind.Planks:
            {
                int boards = Math.Max(4, def.Scale * 2);
                float fy = v * boards;
                int by = (int)MathF.Floor(fy) % boards;
                float ly = fy - MathF.Floor(fy);
                float seam = (ly < 0.05f || ly > 0.95f) ? 0f : 1f;
                float endSeam = MathF.Abs(((u + (by * 0.37f)) % 1f) - 0.5f) < 0.012f ? 0f : 1f;
                float grain = MathF.Sin((v * boards * 8f + PeriodicFbm(u, v, 4, 3, def.Seed + 7) * 5f) * MathF.PI) * 0.5f + 0.5f;
                float bid = Hash01(by, 3, def.Seed + 41);
                Vector3 wood = Vector3.Lerp(def.ColorA, def.ColorB, grain * 0.65f + bid * 0.35f);
                float mask = seam * endSeam;
                albedo = Vector3.Lerp(def.Accent, wood, mask);
                height = mask * (0.7f + grain * 0.25f);
                rough = Math.Clamp(def.RoughnessBase + (1f - grain) * 0.15f, 0.15f, 0.95f);
                break;
            }
            case PatternKind.MetalPlate:
            {
                int tiles = Math.Max(2, def.Scale);
                float lx = (u * tiles) % 1f;
                float ly = (v * tiles) % 1f;
                bool seam = lx < 0.03f || lx > 0.97f || ly < 0.03f || ly > 0.97f;
                float dCorner = MathF.Min(
                    MathF.Min(Vector2.Distance(new(lx, ly), new(0.1f, 0.1f)), Vector2.Distance(new(lx, ly), new(0.9f, 0.1f))),
                    MathF.Min(Vector2.Distance(new(lx, ly), new(0.1f, 0.9f)), Vector2.Distance(new(lx, ly), new(0.9f, 0.9f))));
                bool rivet = dCorner < 0.035f;
                float brush = PeriodicNoise(u * 0.25f, v * 4f, 16, def.Seed + 77);
                albedo = Vector3.Lerp(def.ColorA, def.ColorB, brush * 0.5f + n * 0.5f);
                height = 0.65f + brush * 0.08f;
                if (seam) { albedo = def.Accent; height = 0.15f; rough = 0.85f; metal *= 0.3f; }
                else if (rivet) { albedo *= 1.18f; height = 0.98f; rough = 0.25f; }
                break;
            }
            case PatternKind.Marble:
            {
                float warp = PeriodicFbm(u, v, def.Scale, 4, def.Seed + 13);
                float vein = MathF.Pow(1f - MathF.Abs(MathF.Sin((u * 3f + v * 2f + warp * 3.8f) * MathF.PI)), 5f);
                albedo = Vector3.Lerp(Vector3.Lerp(def.ColorA, def.ColorB, n), def.Accent, vein * 0.85f);
                height = 0.8f - vein * 0.15f + fine * 0.05f;
                rough = Math.Clamp(def.RoughnessBase + vein * 0.18f, 0.08f, 0.85f);
                break;
            }
            case PatternKind.TileGrid:
            {
                int g = Math.Max(4, def.Scale * 2);
                float lx = (u * g) % 1f, ly = (v * g) % 1f;
                int ix = (int)(u * g) % g, iy = (int)(v * g) % g;
                bool grout = lx < 0.05f || lx > 0.95f || ly < 0.05f || ly > 0.95f;
                bool checker = ((ix + iy) & 1) == 0;
                albedo = grout ? def.Accent : Vector3.Lerp(checker ? def.ColorA : def.ColorB, def.ColorA, 0.25f * fine);
                height = grout ? 0.18f : (0.85f + fine * 0.1f);
                rough = grout ? 0.9f : def.RoughnessBase;
                break;
            }
            case PatternKind.SandDunes:
            {
                float ripple = MathF.Sin((u * def.Scale * 3f + n * 1.6f) * MathF.Tau) * 0.5f + 0.5f;
                albedo = Vector3.Lerp(def.ColorA, def.ColorB, ripple * 0.65f + fine * 0.35f);
                height = ripple * 0.75f + fine * 0.25f;
                break;
            }
            case PatternKind.CrackedLava:
            {
                var (_, edge, cid) = PeriodicVoronoi(u, v, Math.Max(4, def.Scale * 2), def.Seed);
                float crack = 1f - Math.Clamp(edge * 9f, 0f, 1f);
                albedo = Vector3.Lerp(Vector3.Lerp(def.ColorA, def.ColorB, cid * 0.5f + fine * 0.5f), def.Accent, crack);
                height = (1f - crack) * (0.75f + 0.25f * fine);
                rough = Math.Clamp(0.88f - crack * 0.5f, 0.2f, 0.95f);
                break;
            }
            case PatternKind.Bark:
            {
                float ridge = PeriodicFbm(u * 2.5f, v * 0.5f, Math.Max(4, def.Scale * 2), 4, def.Seed);
                float groove = MathF.Pow(ridge, 1.4f);
                albedo = Vector3.Lerp(def.Accent, Vector3.Lerp(def.ColorA, def.ColorB, groove), groove);
                height = groove;
                break;
            }
            case PatternKind.Fabric:
            {
                int w = Math.Max(16, def.Scale * 8);
                float wx = MathF.Sin(u * w * MathF.Tau) * 0.5f + 0.5f;
                float wy = MathF.Sin(v * w * MathF.Tau) * 0.5f + 0.5f;
                int ix = (int)(u * w), iy = (int)(v * w);
                float weave = ((ix + iy) & 1) == 0 ? wx : wy;
                albedo = Vector3.Lerp(def.ColorA, def.ColorB, weave * 0.55f + n * 0.45f);
                height = 0.4f + weave * 0.5f;
                break;
            }
            case PatternKind.HexGrid:
            {
                float s = Math.Max(4, def.Scale * 2);
                float gx = u * s, gy = v * s * 1.1547f;
                float row = MathF.Floor(gy);
                float ox = ((((int)row) & 1) == 1) ? 0.5f : 0f;
                float fx = ((gx + ox) % 1f) - 0.5f;
                float fy = (gy % 1f) - 0.5f;
                float dist = MathF.Max(MathF.Abs(fx), MathF.Abs(fx) * 0.5f + MathF.Abs(fy) * 0.866f);
                bool seam = dist > 0.44f;
                albedo = seam ? def.Accent : Vector3.Lerp(def.ColorA, def.ColorB, n);
                height = seam ? 0.15f : 0.85f;
                break;
            }
            case PatternKind.IceCrystal:
            {
                var (f1, edge, cid) = PeriodicVoronoi(u, v, Math.Max(5, def.Scale * 2), def.Seed);
                float facet = Math.Clamp(edge * 4f, 0f, 1f);
                albedo = Vector3.Lerp(def.Accent, Vector3.Lerp(def.ColorA, def.ColorB, cid * 0.5f + f1 * 0.5f), facet);
                height = 0.5f + facet * 0.45f;
                rough = Math.Clamp(def.RoughnessBase + (1f - facet) * 0.2f, 0.06f, 0.5f);
                break;
            }
            case PatternKind.Gravel:
            {
                var (f1, edge, cid) = PeriodicVoronoi(u, v, Math.Max(10, def.Scale * 4), def.Seed);
                float pebble = Math.Clamp(edge * 5f, 0f, 1f);
                albedo = Vector3.Lerp(def.Accent, Vector3.Lerp(def.ColorA, def.ColorB, cid), pebble);
                height = pebble * (1f - f1 * 0.45f);
                break;
            }
            case PatternKind.Foliage:
            {
                var (_, edge, cid) = PeriodicVoronoi(u, v, Math.Max(8, def.Scale * 3), def.Seed);
                float leaf = Math.Clamp(edge * 4.5f, 0f, 1f);
                albedo = Vector3.Lerp(def.Accent, Vector3.Lerp(def.ColorA, def.ColorB, cid * 0.7f + n * 0.3f), leaf);
                height = 0.3f + leaf * 0.65f;
                break;
            }
            case PatternKind.RoofShingle:
            {
                int rows = Math.Max(6, def.Scale * 2);
                int cols = Math.Max(4, def.Scale * 2);
                float fy = v * rows;
                int ry = (int)MathF.Floor(fy);
                float ly = fy - MathF.Floor(fy);
                float fx = u * cols + (ry % 2 == 0 ? 0f : 0.5f);
                float lx = fx - MathF.Floor(fx);
                float shadow = ly < 0.14f ? ly / 0.14f : 1f;
                float gap = (lx < 0.05f || lx > 0.95f) ? 0.35f : 1f;
                float bid = Hash01(((int)MathF.Floor(fx) % cols + cols) % cols, ry % rows, def.Seed);
                albedo = Vector3.Lerp(def.ColorA, def.ColorB, bid * 0.6f + fine * 0.4f) * (0.45f + 0.55f * shadow * gap);
                height = (0.3f + 0.7f * ly) * gap;
                break;
            }
        }
        albedo = Vector3.Clamp(albedo, Vector3.Zero, Vector3.One);
    }

    public static int GenerateAllPbrMaterials(string outDir)
    {
        var defs = Build80Materials();
        Directory.CreateDirectory(outDir);
        const int sz = 256;

        Parallel.ForEach(defs, def =>
        {
            byte[] albedoBytes = new byte[sz * sz * 4];
            byte[] mrBytes = new byte[sz * sz * 4];
            float[] heights = new float[sz * sz];

            for (int y = 0; y < sz; y++)
            {
                float v = (float)y / sz;
                for (int x = 0; x < sz; x++)
                {
                    float u = (float)x / sz;
                    EvaluateMaterial(def, u, v, out var col, out float h, out float rough, out float metal);
                    int idx = y * sz + x;
                    heights[idx] = h;
                    int p = idx * 4;
                    albedoBytes[p + 0] = (byte)Math.Clamp((int)(col.X * 255f), 0, 255);
                    albedoBytes[p + 1] = (byte)Math.Clamp((int)(col.Y * 255f), 0, 255);
                    albedoBytes[p + 2] = (byte)Math.Clamp((int)(col.Z * 255f), 0, 255);
                    albedoBytes[p + 3] = 255;

                    byte ao = (byte)Math.Clamp((int)((0.55f + 0.45f * h) * 255f), 0, 255);
                    mrBytes[p + 0] = ao;
                    mrBytes[p + 1] = (byte)Math.Clamp((int)(rough * 255f), 0, 255);
                    mrBytes[p + 2] = (byte)Math.Clamp((int)(metal * 255f), 0, 255);
                    mrBytes[p + 3] = 255;
                }
            }

            byte[] normalBytes = new byte[sz * sz * 4];
            for (int y = 0; y < sz; y++)
            {
                int ym = (y - 1 + sz) % sz, yp = (y + 1) % sz;
                for (int x = 0; x < sz; x++)
                {
                    int xm = (x - 1 + sz) % sz, xp = (x + 1) % sz;
                    float tl = heights[ym * sz + xm], t = heights[ym * sz + x], tr = heights[ym * sz + xp];
                    float l = heights[y * sz + xm], r = heights[y * sz + xp];
                    float bl = heights[yp * sz + xm], b = heights[yp * sz + x], br = heights[yp * sz + xp];
                    float dx = (tr + 2f * r + br) - (tl + 2f * l + bl);
                    float dy = (bl + 2f * b + br) - (tl + 2f * t + tr);
                    var n = Vector3.Normalize(new Vector3(-dx * def.BumpStrength, -dy * def.BumpStrength, 1f));
                    int p = (y * sz + x) * 4;
                    normalBytes[p + 0] = (byte)Math.Clamp((int)((n.X * 0.5f + 0.5f) * 255f), 0, 255);
                    normalBytes[p + 1] = (byte)Math.Clamp((int)((n.Y * 0.5f + 0.5f) * 255f), 0, 255);
                    normalBytes[p + 2] = (byte)Math.Clamp((int)((n.Z * 0.5f + 0.5f) * 255f), 0, 255);
                    normalBytes[p + 3] = 255;
                }
            }

            PngWriter.SaveRgba(Path.Combine(outDir, $"{def.Name}_albedo.png"), sz, sz, albedoBytes);
            PngWriter.SaveRgba(Path.Combine(outDir, $"{def.Name}_normal.png"), sz, sz, normalBytes);
            PngWriter.SaveRgba(Path.Combine(outDir, $"{def.Name}_mr.png"), sz, sz, mrBytes);
        });

        return defs.Count * 3;
    }

    public static int Generate2DTiles(string outDir)
    {
        Directory.CreateDirectory(outDir);
        var defs = Build80Materials();
        const int sz = 32;
        Parallel.For(0, defs.Count, i =>
        {
            var def = defs[i];
            byte[] rgba = new byte[sz * sz * 4];
            for (int y = 0; y < sz; y++)
            {
                float v = (float)y / sz;
                for (int x = 0; x < sz; x++)
                {
                    float u = (float)x / sz;
                    EvaluateMaterial(def, u, v, out var col, out float h, out _, out _);
                    // Subtle pixel-art shading & edge crispness
                    float shade = 0.85f + 0.25f * h;
                    col = Vector3.Clamp(col * shade, Vector3.Zero, Vector3.One);
                    int p = (y * sz + x) * 4;
                    rgba[p + 0] = (byte)(col.X * 255f);
                    rgba[p + 1] = (byte)(col.Y * 255f);
                    rgba[p + 2] = (byte)(col.Z * 255f);
                    rgba[p + 3] = 255;
                }
            }
            PngWriter.SaveRgba(Path.Combine(outDir, $"tile_{def.Name}.png"), sz, sz, rgba);
        });
        return defs.Count;
    }

    private static List<PbrMatDef> Build80Materials()
    {
        static Vector3 C(int r, int g, int b) => new(r / 255f, g / 255f, b / 255f);
        var list = new List<PbrMatDef>
        {
            // Terrain & Nature (20)
            new("grass_meadow", PatternKind.Foliage, C(58,128,48), C(96,162,64), C(34,74,28), 0f, 0.85f, 0.15f, 2.2f, 4, 101),
            new("grass_lush", PatternKind.Foliage, C(42,144,54), C(78,182,76), C(24,86,32), 0f, 0.80f, 0.15f, 2.4f, 5, 102),
            new("grass_dry_savanna", PatternKind.Foliage, C(158,142,68), C(188,166,84), C(102,88,42), 0f, 0.90f, 0.12f, 2.0f, 4, 103),
            new("grass_autumn", PatternKind.Foliage, C(172,96,38), C(208,136,48), C(98,52,22), 0f, 0.86f, 0.15f, 2.2f, 4, 104),
            new("moss_dense", PatternKind.Foliage, C(48,98,40), C(78,134,58), C(26,56,22), 0f, 0.92f, 0.12f, 2.6f, 5, 105),
            new("dirt_loam", PatternKind.FbmNoise, C(98,70,46), C(132,96,64), C(66,46,30), 0f, 0.92f, 0.10f, 2.4f, 5, 106),
            new("dirt_muddy", PatternKind.FbmNoise, C(68,48,32), C(96,68,46), C(42,30,20), 0f, 0.55f, 0.30f, 2.8f, 4, 107),
            new("dirt_cracked", PatternKind.CrackedLava, C(132,102,72), C(158,124,88), C(56,42,30), 0f, 0.94f, 0.08f, 3.2f, 3, 108),
            new("sand_desert", PatternKind.SandDunes, C(214,186,132), C(236,212,162), C(176,148,98), 0f, 0.86f, 0.10f, 1.8f, 4, 109),
            new("sand_beach", PatternKind.SandDunes, C(222,204,166), C(240,224,188), C(186,168,132), 0f, 0.82f, 0.12f, 1.5f, 5, 110),
            new("sand_red_mars", PatternKind.SandDunes, C(176,86,54), C(206,112,72), C(124,56,34), 0f, 0.88f, 0.10f, 2.0f, 4, 111),
            new("snow_fresh", PatternKind.FbmNoise, C(226,236,248), C(246,250,255), C(188,204,224), 0f, 0.65f, 0.20f, 1.2f, 4, 112),
            new("snow_packed", PatternKind.FbmNoise, C(202,216,234), C(230,238,248), C(162,182,206), 0f, 0.52f, 0.18f, 1.6f, 5, 113),
            new("ice_glacier", PatternKind.IceCrystal, C(148,206,236), C(198,236,252), C(96,158,196), 0.05f, 0.14f, 0.12f, 2.4f, 3, 114),
            new("ice_frost", PatternKind.IceCrystal, C(176,222,246), C(224,244,255), C(122,174,212), 0.02f, 0.24f, 0.15f, 2.0f, 4, 115),
            new("gravel_grey", PatternKind.Gravel, C(116,118,122), C(156,158,162), C(64,66,70), 0f, 0.90f, 0.10f, 3.0f, 4, 116),
            new("gravel_river", PatternKind.Gravel, C(108,102,92), C(152,142,126), C(58,54,48), 0f, 0.72f, 0.20f, 2.8f, 3, 117),
            new("bark_oak", PatternKind.Bark, C(88,62,42), C(124,90,62), C(44,30,20), 0f, 0.92f, 0.10f, 3.5f, 4, 118),
            new("bark_pine", PatternKind.Bark, C(102,64,44), C(138,88,60), C(52,32,22), 0f, 0.90f, 0.12f, 3.2f, 4, 119),
            new("bark_birch", PatternKind.Bark, C(212,208,198), C(238,234,226), C(62,56,50), 0f, 0.82f, 0.14f, 2.2f, 4, 120),

            // Stone, Brick & Architecture (20)
            new("brick_red_classic", PatternKind.Brick, C(148,64,48), C(178,84,64), C(172,166,154), 0f, 0.86f, 0.12f, 3.2f, 4, 201),
            new("brick_aged_brown", PatternKind.Brick, C(116,74,56), C(146,96,72), C(132,126,116), 0f, 0.90f, 0.12f, 3.4f, 4, 202),
            new("brick_dungeon_grey", PatternKind.Brick, C(86,90,98), C(118,122,130), C(42,46,52), 0f, 0.88f, 0.14f, 3.6f, 3, 203),
            new("brick_mossy_dungeon", PatternKind.Brick, C(78,94,76), C(108,122,98), C(42,64,38), 0f, 0.88f, 0.14f, 3.4f, 3, 204),
            new("brick_sandstone", PatternKind.Brick, C(192,164,116), C(218,192,142), C(148,126,88), 0f, 0.88f, 0.10f, 2.8f, 4, 205),
            new("brick_obsidian", PatternKind.Brick, C(34,30,44), C(56,48,72), C(18,14,24), 0.15f, 0.32f, 0.16f, 3.0f, 3, 206),
            new("cobble_medieval", PatternKind.Cobble, C(104,106,110), C(148,146,142), C(46,44,42), 0f, 0.84f, 0.16f, 3.6f, 3, 207),
            new("cobble_mossy", PatternKind.Cobble, C(96,108,92), C(138,142,126), C(46,72,38), 0f, 0.86f, 0.16f, 3.6f, 3, 208),
            new("cobble_wet", PatternKind.Cobble, C(76,82,92), C(114,120,132), C(32,36,42), 0.05f, 0.34f, 0.22f, 3.4f, 3, 209),
            new("stone_cliff_grey", PatternKind.FbmNoise, C(96,100,106), C(138,142,148), C(58,60,66), 0f, 0.90f, 0.12f, 3.8f, 4, 210),
            new("stone_granite", PatternKind.Gravel, C(124,122,126), C(168,164,162), C(74,72,76), 0f, 0.72f, 0.18f, 2.4f, 4, 211),
            new("stone_limestone", PatternKind.FbmNoise, C(198,190,172), C(222,214,196), C(162,154,136), 0f, 0.84f, 0.12f, 2.2f, 4, 212),
            new("stone_basalt", PatternKind.HexGrid, C(52,56,62), C(76,80,88), C(26,28,32), 0.05f, 0.78f, 0.16f, 3.6f, 3, 213),
            new("concrete_raw", PatternKind.FbmNoise, C(142,144,146), C(168,170,172), C(112,114,116), 0f, 0.86f, 0.12f, 1.8f, 5, 214),
            new("concrete_weathered", PatternKind.FbmNoise, C(118,120,116), C(152,150,144), C(82,84,78), 0f, 0.92f, 0.14f, 2.4f, 4, 215),
            new("asphalt_road", PatternKind.Gravel, C(46,48,52), C(66,68,74), C(32,34,38), 0f, 0.84f, 0.14f, 2.2f, 5, 216),
            new("marble_white_gold", PatternKind.Marble, C(236,234,230), C(248,246,242), C(186,158,104), 0.05f, 0.18f, 0.10f, 1.0f, 3, 217),
            new("marble_emerald", PatternKind.Marble, C(26,78,62), C(48,118,92), C(192,226,204), 0.05f, 0.16f, 0.10f, 1.0f, 3, 218),
            new("marble_black_silver", PatternKind.Marble, C(24,26,30), C(44,48,56), C(172,178,190), 0.08f, 0.16f, 0.10f, 1.0f, 3, 219),
            new("plaster_stucco", PatternKind.FbmNoise, C(222,212,194), C(238,230,214), C(186,174,154), 0f, 0.88f, 0.10f, 1.6f, 5, 220),

            // Wood, Roof & Interior (14)
            new("wood_oak_planks", PatternKind.Planks, C(142,98,58), C(176,126,78), C(56,36,20), 0f, 0.72f, 0.16f, 2.6f, 3, 301),
            new("wood_pine_planks", PatternKind.Planks, C(186,146,96), C(214,174,122), C(84,60,36), 0f, 0.70f, 0.16f, 2.4f, 3, 302),
            new("wood_dark_walnut", PatternKind.Planks, C(78,50,32), C(108,72,46), C(32,20,12), 0f, 0.62f, 0.18f, 2.6f, 3, 303),
            new("wood_weathered_barn", PatternKind.Planks, C(116,110,104), C(146,138,128), C(48,44,40), 0f, 0.90f, 0.12f, 3.0f, 3, 304),
            new("wood_painted_blue", PatternKind.Planks, C(68,104,136), C(94,132,166), C(34,54,74), 0f, 0.64f, 0.18f, 2.4f, 3, 305),
            new("wood_crate_panels", PatternKind.MetalPlate, C(156,114,68), C(184,138,86), C(78,52,28), 0f, 0.80f, 0.14f, 3.0f, 2, 306),
            new("roof_slate_blue", PatternKind.RoofShingle, C(72,82,98), C(98,112,130), C(38,44,54), 0f, 0.76f, 0.16f, 3.2f, 3, 307),
            new("roof_terracotta", PatternKind.RoofShingle, C(176,84,54), C(206,106,70), C(96,42,26), 0f, 0.80f, 0.14f, 3.4f, 3, 308),
            new("roof_wood_shingles", PatternKind.RoofShingle, C(112,80,54), C(144,104,72), C(56,38,24), 0f, 0.86f, 0.12f, 3.2f, 3, 309),
            new("tile_ceramic_checker", PatternKind.TileGrid, C(232,232,236), C(44,48,56), C(132,134,138), 0f, 0.22f, 0.08f, 1.8f, 3, 310),
            new("tile_terracotta_floor", PatternKind.TileGrid, C(178,102,68), C(162,88,58), C(116,104,92), 0f, 0.68f, 0.14f, 2.2f, 3, 311),
            new("tile_pool_mosaic", PatternKind.TileGrid, C(52,164,206), C(78,192,226), C(222,236,244), 0f, 0.18f, 0.08f, 2.0f, 4, 312),
            new("fabric_linen_beige", PatternKind.Fabric, C(204,192,168), C(222,212,188), C(166,154,132), 0f, 0.92f, 0.08f, 1.8f, 4, 313),
            new("fabric_royal_velvet", PatternKind.Fabric, C(118,24,42), C(156,36,58), C(72,14,26), 0f, 0.84f, 0.12f, 1.6f, 4, 314),

            // Metals, Sci-Fi & Industrial (16)
            new("metal_steel_plate", PatternKind.MetalPlate, C(158,166,176), C(192,200,210), C(68,74,82), 0.92f, 0.34f, 0.14f, 2.6f, 2, 401),
            new("metal_iron_dark", PatternKind.MetalPlate, C(76,82,90), C(104,112,122), C(36,40,46), 0.88f, 0.48f, 0.18f, 2.8f, 2, 402),
            new("metal_rusted_iron", PatternKind.FbmNoise, C(124,62,36), C(164,86,44), C(76,44,32), 0.42f, 0.82f, 0.20f, 3.0f, 4, 403),
            new("metal_gold_brushed", PatternKind.MetalPlate, C(216,176,72), C(244,208,104), C(132,102,34), 0.96f, 0.24f, 0.10f, 2.0f, 2, 404),
            new("metal_copper_aged", PatternKind.MetalPlate, C(186,112,76), C(116,162,138), C(86,52,36), 0.82f, 0.42f, 0.22f, 2.4f, 2, 405),
            new("metal_bronze_ornate", PatternKind.HexGrid, C(156,118,68), C(188,148,92), C(76,56,30), 0.90f, 0.36f, 0.14f, 2.6f, 3, 406),
            new("metal_chrome_polished", PatternKind.FbmNoise, C(212,218,226), C(236,240,246), C(166,172,182), 0.98f, 0.12f, 0.06f, 0.8f, 4, 407),
            new("scifi_hull_white", PatternKind.MetalPlate, C(210,216,224), C(232,236,242), C(96,108,124), 0.35f, 0.38f, 0.12f, 2.8f, 2, 408),
            new("scifi_hull_navy", PatternKind.MetalPlate, C(46,62,86), C(68,90,122), C(22,30,44), 0.78f, 0.36f, 0.14f, 2.8f, 2, 409),
            new("scifi_hex_armor", PatternKind.HexGrid, C(58,66,78), C(84,96,112), C(24,186,232), 0.82f, 0.32f, 0.14f, 3.0f, 3, 410),
            new("scifi_hex_carbon", PatternKind.HexGrid, C(34,38,44), C(54,58,66), C(18,20,24), 0.45f, 0.34f, 0.12f, 2.6f, 4, 411),
            new("scifi_floor_grate", PatternKind.TileGrid, C(82,88,96), C(64,70,78), C(22,24,28), 0.86f, 0.44f, 0.16f, 3.4f, 4, 412),
            new("scifi_energy_cyan", PatternKind.HexGrid, C(22,42,58), C(36,78,106), C(64,236,255), 0.55f, 0.24f, 0.14f, 2.4f, 3, 413),
            new("scifi_hazard_amber", PatternKind.Planks, C(228,174,36), C(206,154,28), C(32,34,38), 0.35f, 0.48f, 0.14f, 2.2f, 3, 414),
            new("scifi_copper_coil", PatternKind.Fabric, C(172,96,54), C(214,132,78), C(78,42,22), 0.92f, 0.30f, 0.12f, 2.8f, 4, 415),
            new("scifi_titanium_grid", PatternKind.TileGrid, C(132,140,152), C(158,166,178), C(56,64,76), 0.88f, 0.32f, 0.12f, 2.4f, 3, 416),

            // Fantasy, Elemental & Stylized (10)
            new("lava_molten", PatternKind.CrackedLava, C(38,32,34), C(62,48,46), C(255,108,24), 0f, 0.68f, 0.25f, 3.6f, 3, 501),
            new("lava_magma_gold", PatternKind.CrackedLava, C(46,34,30), C(72,52,44), C(255,196,42), 0f, 0.62f, 0.25f, 3.6f, 3, 502),
            new("crystal_amethyst", PatternKind.IceCrystal, C(132,68,202), C(186,118,248), C(76,32,126), 0.15f, 0.14f, 0.10f, 3.0f, 3, 503),
            new("crystal_emerald", PatternKind.IceCrystal, C(36,162,96), C(82,224,146), C(18,88,52), 0.15f, 0.14f, 0.10f, 3.0f, 3, 504),
            new("crystal_ruby", PatternKind.IceCrystal, C(188,36,64), C(242,84,112), C(102,16,32), 0.15f, 0.14f, 0.10f, 3.0f, 3, 505),
            new("water_ripples", PatternKind.SandDunes, C(32,118,176), C(64,162,216), C(18,82,132), 0.05f, 0.08f, 0.06f, 1.6f, 4, 506),
            new("slime_toxic", PatternKind.FbmNoise, C(78,196,46), C(148,238,68), C(42,118,24), 0.05f, 0.18f, 0.12f, 2.2f, 4, 507),
            new("void_corruption", PatternKind.CrackedLava, C(28,18,46), C(52,32,82), C(186,72,255), 0.10f, 0.42f, 0.22f, 3.4f, 3, 508),
            new("ancient_runes", PatternKind.TileGrid, C(92,98,108), C(76,82,94), C(84,218,246), 0.10f, 0.74f, 0.16f, 2.8f, 3, 509),
            new("fabric_carpet_blue", PatternKind.Fabric, C(36,68,128), C(56,96,166), C(214,178,76), 0f, 0.88f, 0.10f, 1.8f, 4, 510),
        };
        return list;
    }
}
