using System.Numerics;

namespace Osmium.AssetGen;

public static class SpriteUiGen
{
    private readonly record struct Palette(string Name, Vector3 Dark, Vector3 Mid, Vector3 Light, Vector3 Accent);

    private static readonly Palette[] Palettes =
    {
        new("iron",     C(54,60,68),   C(124,132,144), C(196,204,216), C(120,84,52)),
        new("steel",    C(62,76,92),   C(148,168,188), C(226,238,248), C(96,74,54)),
        new("gold",     C(126,86,20),  C(222,174,48),  C(255,232,126), C(164,42,48)),
        new("ruby",     C(108,18,32),  C(214,44,68),   C(255,134,148), C(234,190,74)),
        new("emerald",  C(18,86,48),   C(46,184,102),  C(138,246,176), C(216,186,86)),
        new("sapphire", C(22,54,122),  C(54,126,232),  C(148,206,255), C(224,232,246)),
        new("amethyst", C(72,26,118),  C(156,74,228),  C(220,164,255), C(236,202,94)),
        new("frost",    C(48,108,142), C(128,214,244), C(228,250,255), C(82,122,168)),
        new("flame",    C(124,32,14),  C(238,102,28),  C(255,212,78),  C(82,42,36)),
        new("void",     C(28,18,44),   C(92,44,148),   C(196,118,255), C(56,234,222)),
    };

    private static Vector3 C(int r, int g, int b) => new(r / 255f, g / 255f, b / 255f);

    private sealed class Canvas
    {
        public readonly int W, H;
        public readonly byte[] Rgba;

        public Canvas(int w, int h) { W = w; H = h; Rgba = new byte[w * h * 4]; }

        public void Set(int x, int y, Vector3 col, float a = 1f)
        {
            if ((uint)x >= (uint)W || (uint)y >= (uint)H || a <= 0f) return;
            int p = (y * W + x) * 4;
            float sa = Math.Clamp(a, 0f, 1f);
            float da = Rgba[p + 3] / 255f;
            float oa = sa + da * (1f - sa);
            if (oa <= 1e-4f) return;
            float r = (Math.Clamp(col.X, 0f, 1f) * sa + (Rgba[p + 0] / 255f) * da * (1f - sa)) / oa;
            float g = (Math.Clamp(col.Y, 0f, 1f) * sa + (Rgba[p + 1] / 255f) * da * (1f - sa)) / oa;
            float b = (Math.Clamp(col.Z, 0f, 1f) * sa + (Rgba[p + 2] / 255f) * da * (1f - sa)) / oa;
            Rgba[p + 0] = (byte)(r * 255f);
            Rgba[p + 1] = (byte)(g * 255f);
            Rgba[p + 2] = (byte)(b * 255f);
            Rgba[p + 3] = (byte)(oa * 255f);
        }

        public void FillCircle(float cx, float cy, float r, Vector3 col, float a = 1f, bool shaded = true)
        {
            int x0 = Math.Max(0, (int)MathF.Floor(cx - r - 1));
            int x1 = Math.Min(W - 1, (int)MathF.Ceiling(cx + r + 1));
            int y0 = Math.Max(0, (int)MathF.Floor(cy - r - 1));
            int y1 = Math.Min(H - 1, (int)MathF.Ceiling(cy + r + 1));
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    float dx = (x + 0.5f - cx) / MathF.Max(r, 0.5f);
                    float dy = (y + 0.5f - cy) / MathF.Max(r, 0.5f);
                    float d = MathF.Sqrt(dx * dx + dy * dy);
                    if (d <= 1f)
                    {
                        float aa = Math.Clamp((1f - d) * r * 1.4f, 0f, 1f);
                        float light = shaded ? Math.Clamp(1.12f - (dx * 0.28f + dy * 0.42f), 0.55f, 1.35f) : 1f;
                        Set(x, y, col * light, a * aa);
                    }
                }
            }
        }

        public void FillRoundedRect(float x0, float y0, float w, float h, float rad, Vector3 col, float a = 1f, bool bevel = true)
        {
            float rx0 = x0 + rad, ry0 = y0 + rad, rx1 = x0 + w - rad, ry1 = y0 + h - rad;
            int ix0 = Math.Max(0, (int)MathF.Floor(x0));
            int ix1 = Math.Min(W - 1, (int)MathF.Ceiling(x0 + w));
            int iy0 = Math.Max(0, (int)MathF.Floor(y0));
            int iy1 = Math.Min(H - 1, (int)MathF.Ceiling(y0 + h));
            for (int y = iy0; y <= iy1; y++)
            {
                for (int x = ix0; x <= ix1; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    float cx = Math.Clamp(px, rx0, rx1);
                    float cy = Math.Clamp(py, ry0, ry1);
                    float d = MathF.Sqrt((px - cx) * (px - cx) + (py - cy) * (py - cy)) - rad;
                    if (d <= 0.5f)
                    {
                        float aa = Math.Clamp(0.5f - d, 0f, 1f);
                        float t = (py - y0) / MathF.Max(h, 1f);
                        float shade = bevel ? (1.16f - t * 0.34f) : 1f;
                        Set(x, y, col * shade, a * aa);
                    }
                }
            }
        }

        public void DrawCapsule(float x0, float y0, float x1, float y1, float r, Vector3 col, float a = 1f)
        {
            var a2 = new Vector2(x0, y0);
            var b2 = new Vector2(x1, y1);
            var ab = b2 - a2;
            float ab2 = MathF.Max(ab.LengthSquared(), 1e-4f);
            int ix0 = Math.Max(0, (int)MathF.Floor(MathF.Min(x0, x1) - r - 1));
            int ix1 = Math.Min(W - 1, (int)MathF.Ceiling(MathF.Max(x0, x1) + r + 1));
            int iy0 = Math.Max(0, (int)MathF.Floor(MathF.Min(y0, y1) - r - 1));
            int iy1 = Math.Min(H - 1, (int)MathF.Ceiling(MathF.Max(y0, y1) + r + 1));
            for (int y = iy0; y <= iy1; y++)
            {
                for (int x = ix0; x <= ix1; x++)
                {
                    var p = new Vector2(x + 0.5f, y + 0.5f);
                    float t = Math.Clamp(Vector2.Dot(p - a2, ab) / ab2, 0f, 1f);
                    var q = a2 + ab * t;
                    float d = Vector2.Distance(p, q) - r;
                    if (d <= 0.5f)
                    {
                        float shade = 1.08f - (d + r) / MathF.Max(r * 2.5f, 1f) * 0.32f;
                        Set(x, y, col * shade, a * Math.Clamp(0.5f - d, 0f, 1f));
                    }
                }
            }
        }

        public void AddDarkOutline(Vector3 outlineCol)
        {
            byte[] copy = (byte[])Rgba.Clone();
            for (int y = 1; y < H - 1; y++)
            {
                for (int x = 1; x < W - 1; x++)
                {
                    int p = (y * W + x) * 4;
                    if (copy[p + 3] >= 60) continue;
                    bool touch = copy[((y - 1) * W + x) * 4 + 3] >= 120 ||
                                 copy[((y + 1) * W + x) * 4 + 3] >= 120 ||
                                 copy[(y * W + x - 1) * 4 + 3] >= 120 ||
                                 copy[(y * W + x + 1) * 4 + 3] >= 120;
                    if (touch)
                    {
                        Rgba[p + 0] = (byte)(outlineCol.X * 255f);
                        Rgba[p + 1] = (byte)(outlineCol.Y * 255f);
                        Rgba[p + 2] = (byte)(outlineCol.Z * 255f);
                        Rgba[p + 3] = 240;
                    }
                }
            }
        }
    }

    public static int GenerateRpgIcons(string outDir)
    {
        Directory.CreateDirectory(outDir);
        string[] iconKinds =
        {
            "sword", "greatsword", "axe", "dagger", "spear", "bow",
            "staff", "round_shield", "kite_shield", "helmet", "chestplate", "potion",
            "elixir", "gem", "ring", "scroll", "key", "rune_orb"
        };

        int total = iconKinds.Length * Palettes.Length;
        Parallel.For(0, iconKinds.Length, ki =>
        {
            string kind = iconKinds[ki];
            foreach (var pal in Palettes)
            {
                var cv = new Canvas(64, 64);
                // Subtle framed icon backdrop glow
                cv.FillRoundedRect(4, 4, 56, 56, 10, pal.Dark * 0.42f, 0.55f, false);
                cv.FillRoundedRect(6, 6, 52, 52, 8, pal.Dark * 0.65f, 0.45f, false);

                switch (kind)
                {
                    case "sword":
                        cv.DrawCapsule(16, 48, 48, 16, 4.2f, pal.Light);
                        cv.DrawCapsule(18, 46, 47, 17, 2.0f, Vector3.One * 0.95f, 0.55f);
                        cv.DrawCapsule(18, 34, 30, 46, 3.0f, pal.Accent);
                        cv.DrawCapsule(12, 52, 22, 42, 2.5f, pal.Dark);
                        cv.FillCircle(11, 53, 3.5f, pal.Accent);
                        break;
                    case "greatsword":
                        cv.DrawCapsule(14, 50, 52, 12, 6.2f, pal.Mid);
                        cv.DrawCapsule(16, 48, 51, 13, 2.8f, pal.Light);
                        cv.DrawCapsule(14, 32, 32, 50, 3.6f, pal.Accent);
                        cv.DrawCapsule(10, 54, 21, 43, 3.0f, pal.Dark);
                        break;
                    case "axe":
                        cv.DrawCapsule(16, 52, 46, 14, 2.8f, pal.Accent);
                        cv.FillCircle(42, 24, 13f, pal.Mid);
                        cv.FillCircle(35, 29, 9f, pal.Dark * 0.4f, 0.9f, false);
                        cv.DrawCapsule(48, 14, 52, 30, 3.0f, pal.Light);
                        break;
                    case "dagger":
                        cv.DrawCapsule(22, 42, 46, 18, 3.5f, pal.Light);
                        cv.DrawCapsule(20, 34, 30, 44, 2.5f, pal.Accent);
                        cv.DrawCapsule(15, 49, 24, 40, 2.4f, pal.Dark);
                        break;
                    case "spear":
                        cv.DrawCapsule(10, 54, 44, 20, 2.3f, pal.Accent);
                        cv.DrawCapsule(42, 22, 54, 10, 4.8f, pal.Light);
                        cv.FillCircle(42, 22, 3.5f, pal.Mid);
                        break;
                    case "bow":
                        cv.DrawCapsule(18, 46, 46, 18, 1.4f, Vector3.One * 0.85f);
                        cv.DrawCapsule(18, 46, 16, 26, 3.2f, pal.Accent);
                        cv.DrawCapsule(16, 26, 26, 16, 3.2f, pal.Mid);
                        cv.DrawCapsule(26, 16, 46, 18, 3.2f, pal.Accent);
                        cv.DrawCapsule(24, 40, 44, 20, 1.8f, pal.Light);
                        break;
                    case "staff":
                        cv.DrawCapsule(14, 54, 44, 20, 3.0f, pal.Accent);
                        cv.FillCircle(46, 18, 10f, pal.Mid);
                        cv.FillCircle(46, 18, 6.5f, pal.Light);
                        cv.FillCircle(44, 15, 2.5f, Vector3.One);
                        break;
                    case "round_shield":
                        cv.FillCircle(32, 32, 20f, pal.Accent);
                        cv.FillCircle(32, 32, 16.5f, pal.Mid);
                        cv.FillCircle(32, 32, 7f, pal.Light);
                        break;
                    case "kite_shield":
                        cv.FillRoundedRect(16, 12, 32, 24, 6, pal.Accent);
                        cv.FillRoundedRect(19, 15, 26, 20, 4, pal.Mid);
                        cv.DrawCapsule(18, 32, 32, 52, 5.5f, pal.Mid);
                        cv.DrawCapsule(46, 32, 32, 52, 5.5f, pal.Mid);
                        cv.DrawCapsule(32, 16, 32, 48, 2.4f, pal.Light);
                        cv.DrawCapsule(20, 26, 44, 26, 2.4f, pal.Light);
                        break;
                    case "helmet":
                        cv.FillCircle(32, 29, 17f, pal.Mid);
                        cv.FillRoundedRect(16, 28, 32, 20, 5, pal.Mid);
                        cv.FillRoundedRect(20, 34, 24, 6, 2, pal.Dark * 0.45f, 1f, false);
                        cv.DrawCapsule(32, 11, 32, 34, 3.0f, pal.Accent);
                        break;
                    case "chestplate":
                        cv.FillRoundedRect(16, 16, 32, 34, 8, pal.Mid);
                        cv.FillRoundedRect(10, 16, 12, 16, 5, pal.Light);
                        cv.FillRoundedRect(42, 16, 12, 16, 5, pal.Light);
                        cv.FillRoundedRect(26, 12, 12, 8, 3, pal.Dark * 0.4f, 1f, false);
                        cv.DrawCapsule(22, 34, 42, 34, 2.6f, pal.Accent);
                        break;
                    case "potion":
                        cv.FillRoundedRect(26, 11, 12, 8, 2, pal.Accent);
                        cv.FillRoundedRect(28, 18, 8, 10, 2, Vector3.One * 0.85f, 0.85f);
                        cv.FillCircle(32, 39, 15f, pal.Mid);
                        cv.FillCircle(32, 41, 12f, pal.Light, 0.75f);
                        cv.FillCircle(26, 34, 3.5f, Vector3.One, 0.85f);
                        break;
                    case "elixir":
                        cv.FillRoundedRect(27, 10, 10, 7, 2, pal.Accent);
                        cv.FillRoundedRect(23, 18, 18, 34, 7, pal.Mid);
                        cv.FillRoundedRect(26, 26, 12, 23, 5, pal.Light);
                        cv.DrawCapsule(26, 22, 26, 44, 1.5f, Vector3.One, 0.75f);
                        break;
                    case "gem":
                        cv.DrawCapsule(32, 10, 50, 30, 5f, pal.Mid);
                        cv.DrawCapsule(32, 10, 14, 30, 5f, pal.Light);
                        cv.DrawCapsule(14, 30, 32, 54, 5f, pal.Dark);
                        cv.DrawCapsule(50, 30, 32, 54, 5f, pal.Mid);
                        cv.FillCircle(32, 31, 13f, pal.Mid);
                        cv.FillCircle(28, 26, 6f, pal.Light);
                        cv.FillCircle(26, 23, 2.5f, Vector3.One);
                        break;
                    case "ring":
                        cv.FillCircle(32, 35, 16f, pal.Accent);
                        cv.FillCircle(32, 35, 10f, pal.Dark * 0.45f, 1f, false);
                        cv.FillCircle(32, 18, 7f, pal.Light);
                        cv.FillCircle(30, 16, 2.5f, Vector3.One);
                        break;
                    case "scroll":
                        cv.FillRoundedRect(16, 14, 32, 36, 4, C(232,216,178));
                        cv.FillRoundedRect(12, 12, 40, 8, 4, pal.Accent);
                        cv.FillRoundedRect(12, 44, 40, 8, 4, pal.Accent);
                        cv.DrawCapsule(22, 26, 42, 26, 1.5f, pal.Mid);
                        cv.DrawCapsule(22, 33, 42, 33, 1.5f, pal.Mid);
                        cv.DrawCapsule(22, 40, 36, 40, 1.5f, pal.Mid);
                        break;
                    case "key":
                        cv.FillCircle(22, 24, 11f, pal.Light);
                        cv.FillCircle(22, 24, 5f, pal.Dark * 0.4f, 1f, false);
                        cv.DrawCapsule(29, 31, 50, 52, 3.2f, pal.Mid);
                        cv.DrawCapsule(42, 44, 49, 37, 2.6f, pal.Light);
                        cv.DrawCapsule(47, 49, 53, 43, 2.6f, pal.Light);
                        break;
                    case "rune_orb":
                        cv.FillCircle(32, 32, 19f, pal.Dark);
                        cv.FillCircle(32, 32, 16f, pal.Mid);
                        cv.FillCircle(32, 32, 10f, pal.Light, 0.85f);
                        cv.DrawCapsule(24, 24, 40, 40, 2.2f, Vector3.One, 0.9f);
                        cv.DrawCapsule(40, 24, 24, 40, 2.2f, Vector3.One, 0.9f);
                        break;
                }

                cv.AddDarkOutline(C(14, 16, 22));
                PngWriter.SaveRgba(Path.Combine(outDir, $"icon_{kind}_{pal.Name}.png"), 64, 64, cv.Rgba);
            }
        });
        return total;
    }

    public static int GenerateCharactersAndProps(string outDir)
    {
        Directory.CreateDirectory(outDir);
        int count = 0;
        string[] frames = { "idle_0", "idle_1", "walk_0", "walk_1", "attack" };

        // 12 hero/monster archetypes x 5 animation frames = 60 character sprites (48x48)
        (string name, Vector3 body, Vector3 trim, Vector3 skin, int style)[] chars =
        {
            ("knight_blue",     C(56,112,208),  C(218,184,74),  C(238,198,162), 0),
            ("knight_crimson",  C(196,46,58),   C(224,202,118), C(238,198,162), 0),
            ("archer_forest",   C(54,142,68),   C(146,96,52),   C(240,202,168), 1),
            ("mage_arcane",     C(124,62,206),  C(82,226,255),  C(236,196,164), 2),
            ("rogue_shadow",    C(56,58,72),    C(188,68,94),   C(230,188,154), 1),
            ("paladin_gold",    C(226,184,64),  C(244,246,252), C(240,200,166), 0),
            ("goblin_scout",    C(92,158,64),   C(138,88,48),   C(118,184,78),  3),
            ("skeleton_guard",  C(214,210,196), C(124,42,56),   C(232,228,216), 3),
            ("slime_emerald",   C(56,204,96),   C(164,250,178), C(56,204,96),   4),
            ("slime_magma",     C(236,88,36),   C(255,212,78),  C(236,88,36),   4),
            ("robot_scout",     C(126,144,168), C(58,224,248),  C(176,194,214), 5),
            ("drone_combat",    C(74,84,102),   C(255,86,74),   C(142,156,178), 5),
        };

        foreach (var ch in chars)
        {
            for (int fi = 0; fi < frames.Length; fi++)
            {
                var cv = new Canvas(48, 48);
                float bob = fi == 1 ? -2f : (fi == 2 || fi == 3 ? -1f : 0f);
                float legShift = fi == 2 ? 3f : (fi == 3 ? -3f : 0f);
                float armReach = fi == 4 ? 7f : 0f;

                if (ch.style == 4) // Slime
                {
                    float squash = fi == 1 || fi == 2 ? 2.5f : 0f;
                    cv.FillCircle(24, 30 + bob, 13f + squash * 0.4f, ch.body);
                    cv.FillRoundedRect(11 - squash * 0.5f, 28 + bob, 26 + squash, 12, 6, ch.body);
                    cv.FillCircle(19, 27 + bob, 2.5f, C(18, 22, 28), 1f, false);
                    cv.FillCircle(29, 27 + bob, 2.5f, C(18, 22, 28), 1f, false);
                    cv.FillCircle(18, 22 + bob, 3.0f, ch.trim, 0.8f);
                }
                else
                {
                    // Legs
                    cv.DrawCapsule(19 - legShift, 34, 18 - legShift, 43, 2.8f, ch.body * 0.7f);
                    cv.DrawCapsule(29 + legShift, 34, 30 + legShift, 43, 2.8f, ch.body * 0.7f);
                    // Torso
                    cv.FillRoundedRect(15, 20 + bob, 18, 16, 4, ch.body);
                    cv.FillRoundedRect(16, 26 + bob, 16, 3, 1, ch.trim);
                    // Head
                    cv.FillCircle(24, 13 + bob, 7.5f, ch.skin);
                    if (ch.style == 0 || ch.style == 5) // Helmet / visor
                    {
                        cv.FillRoundedRect(16, 6 + bob, 16, 7, 3, ch.body);
                        cv.FillRoundedRect(19, 11 + bob, 10, 3, 1, ch.trim);
                    }
                    else if (ch.style == 2) // Wizard hat
                    {
                        cv.DrawCapsule(24, 2 + bob, 16, 10 + bob, 3.5f, ch.body);
                        cv.DrawCapsule(24, 2 + bob, 32, 10 + bob, 3.5f, ch.body);
                        cv.FillRoundedRect(13, 8 + bob, 22, 3, 1.5f, ch.trim);
                    }
                    // Eyes
                    cv.FillCircle(21, 13 + bob, 1.4f, C(20, 22, 28), 1f, false);
                    cv.FillCircle(27, 13 + bob, 1.4f, C(20, 22, 28), 1f, false);
                    // Weapon / Arm
                    cv.DrawCapsule(32, 24 + bob, 38 + armReach, 18 + bob - armReach * 0.4f, 2.2f, ch.trim);
                    if (fi == 4) cv.FillCircle(41, 15, 4f, ch.trim, 0.85f);
                }
                cv.AddDarkOutline(C(14, 16, 22));
                PngWriter.SaveRgba(Path.Combine(outDir, $"char_{ch.name}_{frames[fi]}.png"), 48, 48, cv.Rgba);
                count++;
            }
        }

        // 40 2D Props, Pickups & Scenery Sprites (48x48)
        (string name, Action<Canvas> draw)[] props = BuildProps();
        foreach (var (name, draw) in props)
        {
            var cv = new Canvas(48, 48);
            draw(cv);
            cv.AddDarkOutline(C(14, 16, 22));
            PngWriter.SaveRgba(Path.Combine(outDir, $"prop_{name}.png"), 48, 48, cv.Rgba);
            count++;
        }

        // 40 2D Particle / VFX / Projectile Sprites (32x32)
        for (int pi = 0; pi < Palettes.Length; pi++)
        {
            var pal = Palettes[pi];
            string[] fxNames = { "orb_projectile", "slash_arc", "spark_star", "magic_ring" };
            for (int fx = 0; fx < fxNames.Length; fx++)
            {
                var cv = new Canvas(32, 32);
                if (fx == 0)
                {
                    cv.FillCircle(16, 16, 12f, pal.Mid, 0.55f);
                    cv.FillCircle(16, 16, 8f, pal.Light, 0.95f);
                    cv.FillCircle(14, 14, 3.5f, Vector3.One, 0.95f);
                }
                else if (fx == 1)
                {
                    cv.DrawCapsule(6, 24, 18, 10, 3.2f, pal.Light, 0.95f);
                    cv.DrawCapsule(18, 10, 26, 6, 2.2f, Vector3.One, 0.9f);
                }
                else if (fx == 2)
                {
                    cv.DrawCapsule(16, 3, 16, 29, 2.2f, pal.Light);
                    cv.DrawCapsule(3, 16, 29, 16, 2.2f, pal.Light);
                    cv.DrawCapsule(7, 7, 25, 25, 1.5f, pal.Mid);
                    cv.DrawCapsule(25, 7, 7, 25, 1.5f, pal.Mid);
                    cv.FillCircle(16, 16, 4.5f, Vector3.One);
                }
                else
                {
                    cv.FillCircle(16, 16, 13f, pal.Light, 0.9f, false);
                    cv.FillCircle(16, 16, 9f, Vector3.Zero, 1f, false);
                    // Clear inner hole alpha
                    for (int y = 0; y < 32; y++)
                        for (int x = 0; x < 32; x++)
                        {
                            float d = Vector2.Distance(new(x + 0.5f, y + 0.5f), new(16, 16));
                            if (d < 8.5f) cv.Rgba[(y * 32 + x) * 4 + 3] = 0;
                        }
                }
                PngWriter.SaveRgba(Path.Combine(outDir, $"fx_{fxNames[fx]}_{pal.Name}.png"), 32, 32, cv.Rgba);
                count++;
            }
        }
        return count;
    }

    private static (string, Action<Canvas>)[] BuildProps()
    {
        var list = new List<(string, Action<Canvas>)>();
        // Trees (8 variants)
        Vector3[] canopyCols = { C(44,136,52), C(66,168,62), C(196,104,40), C(222,162,48), C(36,108,74), C(186,222,238), C(142,74,176), C(96,138,44) };
        for (int i = 0; i < canopyCols.Length; i++)
        {
            var cc = canopyCols[i];
            list.Add(($"tree_0{i + 1}", cv =>
            {
                cv.FillRoundedRect(20, 26, 8, 18, 2, C(112, 74, 44));
                cv.FillCircle(24, 18, 13f, cc);
                cv.FillCircle(16, 22, 9f, cc * 0.92f);
                cv.FillCircle(32, 22, 9f, cc * 0.88f);
            }));
        }
        // Rocks & Crystals (8)
        for (int i = 0; i < 4; i++)
        {
            var col = C(110 + i * 16, 112 + i * 14, 118 + i * 12);
            list.Add(($"boulder_0{i + 1}", cv =>
            {
                cv.FillCircle(24, 30, 14f, col);
                cv.FillCircle(16, 33, 9f, col * 0.88f);
                cv.FillCircle(32, 32, 10f, col * 0.92f);
            }));
        }
        Vector3[] crysCols = { C(72,216,252), C(182,88,248), C(76,228,128), C(246,72,96) };
        for (int i = 0; i < 4; i++)
        {
            var cc = crysCols[i];
            list.Add(($"crystal_0{i + 1}", cv =>
            {
                cv.DrawCapsule(24, 40, 24, 10, 5.5f, cc);
                cv.DrawCapsule(15, 40, 11, 20, 4.0f, cc * 0.85f);
                cv.DrawCapsule(33, 40, 37, 22, 4.0f, cc * 0.9f);
            }));
        }
        // Crates, Barrels, Chests, Lamps, Pickups, Vehicles (24)
        for (int i = 0; i < 4; i++)
        {
            var c0 = i < 2 ? C(158 - i * 24, 110 - i * 16, 62 - i * 10) : C(86 + i * 12, 98 + i * 12, 116 + i * 12);
            list.Add(($"crate_0{i + 1}", cv =>
            {
                cv.FillRoundedRect(10, 10, 28, 28, 3, c0);
                cv.FillRoundedRect(14, 14, 20, 20, 2, c0 * 0.82f);
                cv.DrawCapsule(13, 13, 35, 35, 2.2f, c0 * 1.15f);
            }));
        }
        for (int i = 0; i < 4; i++)
        {
            var c0 = Palettes[i + 2].Mid;
            list.Add(($"chest_0{i + 1}", cv =>
            {
                cv.FillRoundedRect(10, 18, 28, 20, 4, C(132, 82, 44));
                cv.FillRoundedRect(10, 18, 28, 5, 2, c0);
                cv.FillRoundedRect(21, 23, 6, 7, 2, c0);
            }));
        }
        for (int i = 0; i < 4; i++)
        {
            var c0 = Palettes[i + 1].Mid;
            list.Add(($"ship_0{i + 1}", cv =>
            {
                cv.DrawCapsule(24, 8, 24, 38, 6.5f, c0);
                cv.DrawCapsule(8, 34, 40, 34, 4.0f, c0 * 0.8f);
                cv.FillCircle(24, 19, 4.5f, C(110, 232, 255));
                cv.FillCircle(24, 41, 4.0f, C(255, 164, 46));
            }));
        }
        for (int i = 0; i < 4; i++)
        {
            var c0 = Palettes[i + 3].Mid;
            list.Add(($"coin_pickup_0{i + 1}", cv =>
            {
                cv.FillCircle(24, 24, 13f, c0);
                cv.FillCircle(24, 24, 9f, c0 * 1.25f);
                cv.FillRoundedRect(22, 17, 4, 14, 1.5f, Vector3.One * 0.95f);
            }));
        }
        for (int i = 0; i < 4; i++)
        {
            var c0 = Palettes[i + 5].Mid;
            list.Add(($"banner_flag_0{i + 1}", cv =>
            {
                cv.DrawCapsule(14, 6, 14, 44, 2.0f, C(148, 152, 162));
                cv.FillRoundedRect(16, 8, 22, 16, 2, c0);
                cv.FillCircle(27, 16, 4.5f, C(244, 214, 92));
            }));
        }
        for (int i = 0; i < 4; i++)
        {
            var c0 = i % 2 == 0 ? C(255, 136, 36) : C(72, 224, 255);
            list.Add(($"lantern_torch_0{i + 1}", cv =>
            {
                cv.DrawCapsule(24, 22, 24, 42, 3.0f, C(96, 72, 48));
                cv.FillCircle(24, 16, 9f, c0, 0.85f);
                cv.FillCircle(24, 16, 5f, Vector3.One * 0.98f);
            }));
        }
        return list.ToArray();
    }

    public static int GenerateUiKit(string outDir)
    {
        Directory.CreateDirectory(outDir);
        int count = 0;

        // 1. Buttons (8 themes x 3 states = 24 PNGs at 128x40)
        for (int i = 0; i < 8; i++)
        {
            var pal = Palettes[i];
            string[] states = { "normal", "hover", "pressed" };
            for (int s = 0; s < 3; s++)
            {
                var cv = new Canvas(128, 40);
                float mul = s == 0 ? 1.0f : (s == 1 ? 1.18f : 0.78f);
                cv.FillRoundedRect(2, 2, 124, 36, 8, pal.Dark * 0.75f, 1f, false);
                cv.FillRoundedRect(4, 4, 120, 32, 6, pal.Mid * mul, 1f, true);
                cv.FillRoundedRect(6, 5, 116, 5, 2, pal.Light, 0.35f, false);
                PngWriter.SaveRgba(Path.Combine(outDir, $"ui_btn_{pal.Name}_{states[s]}.png"), 128, 40, cv.Rgba);
                count++;
            }
        }

        // 2. Panels & Frames (10 themes x 2 styles = 20 PNGs at 96x96)
        foreach (var pal in Palettes)
        {
            var card = new Canvas(96, 96);
            card.FillRoundedRect(2, 2, 92, 92, 10, pal.Mid, 0.95f, true);
            card.FillRoundedRect(6, 6, 84, 84, 7, pal.Dark * 0.52f, 0.96f, false);
            PngWriter.SaveRgba(Path.Combine(outDir, $"ui_panel_{pal.Name}.png"), 96, 96, card.Rgba);
            count++;

            var slot = new Canvas(64, 64);
            slot.FillRoundedRect(2, 2, 60, 60, 8, pal.Light * 0.85f, 0.95f, true);
            slot.FillRoundedRect(5, 5, 54, 54, 6, pal.Dark * 0.38f, 0.95f, false);
            PngWriter.SaveRgba(Path.Combine(outDir, $"ui_slot_{pal.Name}.png"), 64, 64, slot.Rgba);
            count++;
        }

        // 3. Progress Bars & Fills (10 themes x 2 = 20 PNGs at 128x20)
        foreach (var pal in Palettes)
        {
            var bg = new Canvas(128, 20);
            bg.FillRoundedRect(1, 1, 126, 18, 6, pal.Dark * 0.65f, 0.95f, false);
            bg.FillRoundedRect(3, 3, 122, 14, 4, C(16, 18, 24), 0.92f, false);
            PngWriter.SaveRgba(Path.Combine(outDir, $"ui_bar_bg_{pal.Name}.png"), 128, 20, bg.Rgba);
            count++;

            var fill = new Canvas(128, 20);
            fill.FillRoundedRect(3, 3, 122, 14, 4, pal.Mid, 1f, true);
            fill.FillRoundedRect(5, 4, 118, 4, 2, pal.Light, 0.45f, false);
            PngWriter.SaveRgba(Path.Combine(outDir, $"ui_bar_fill_{pal.Name}.png"), 128, 20, fill.Rgba);
            count++;
        }

        // 4. Crosshairs, Markers & Badges (16 PNGs at 48x48)
        for (int i = 0; i < 8; i++)
        {
            var pal = Palettes[i + 2];
            var ch = new Canvas(48, 48);
            ch.DrawCapsule(24, 6, 24, 17, 1.8f, pal.Light);
            ch.DrawCapsule(24, 31, 24, 42, 1.8f, pal.Light);
            ch.DrawCapsule(6, 24, 17, 24, 1.8f, pal.Light);
            ch.DrawCapsule(31, 24, 42, 24, 1.8f, pal.Light);
            ch.FillCircle(24, 24, 2.2f, Vector3.One);
            PngWriter.SaveRgba(Path.Combine(outDir, $"ui_crosshair_{pal.Name}.png"), 48, 48, ch.Rgba);
            count++;

            var badge = new Canvas(48, 48);
            badge.FillCircle(24, 24, 19f, pal.Dark);
            badge.FillCircle(24, 24, 16f, pal.Mid);
            badge.FillCircle(24, 24, 9f, pal.Light);
            badge.FillCircle(24, 24, 4f, Vector3.One);
            PngWriter.SaveRgba(Path.Combine(outDir, $"ui_badge_{pal.Name}.png"), 48, 48, badge.Rgba);
            count++;
        }

        return count;
    }
}
