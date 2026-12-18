using System.Numerics;

namespace Osmium.AssetGen;

public static class Model3DGen
{
    private static Vector4 C(int r, int g, int b) => new(r / 255f, g / 255f, b / 255f, 1f);

    public static int GenerateAllModels(string outDir)
    {
        Directory.CreateDirectory(outDir);
        int count = 0;

        void Emit(string name, Vector4 col, float metal, float rough, Action<MeshBuilder3D> build)
        {
            var mb = new MeshBuilder3D();
            build(mb);
            GlbWriter.SaveGlb(Path.Combine(outDir, $"{name}.glb"), mb, col, metal, rough);
            count++;
        }

        // 1. Nature (24 models)
        for (int i = 0; i < 6; i++)
        {
            float h = 2.6f + i * 0.55f;
            float r = 0.85f + (i % 3) * 0.25f;
            Emit($"nature_pine_0{i + 1}", C(48 + i * 6, 118 + i * 5, 56), 0f, 0.86f, m =>
            {
                m.AddCylinder(Vector3.Zero, 0.18f, 0.11f, h * 0.35f, 8);
                m.AddCone(new(0, h * 0.28f, 0), r, h * 0.44f, 9);
                m.AddCone(new(0, h * 0.52f, 0), r * 0.78f, h * 0.38f, 9);
                m.AddCone(new(0, h * 0.74f, 0), r * 0.54f, h * 0.30f, 9);
            });
        }
        for (int i = 0; i < 5; i++)
        {
            float h = 2.4f + i * 0.4f;
            Emit($"nature_oak_0{i + 1}", C(62 + i * 18, 136 - i * 8, 52), 0f, 0.84f, m =>
            {
                m.AddCylinder(Vector3.Zero, 0.24f, 0.16f, h * 0.55f, 8);
                m.AddSphere(new(0, h * 0.72f, 0), new(1.1f, 0.9f, 1.1f), 7, 10, i + 1, 0.12f);
                m.AddSphere(new(0.6f, h * 0.62f, 0.3f), new(0.65f, 0.55f, 0.65f), 6, 8, i + 7, 0.1f);
                m.AddSphere(new(-0.55f, h * 0.66f, -0.35f), new(0.7f, 0.6f, 0.7f), 6, 8, i + 13, 0.1f);
            });
        }
        for (int i = 0; i < 5; i++)
        {
            Emit($"nature_boulder_0{i + 1}", C(118 + i * 10, 116 + i * 8, 114 + i * 8), 0f, 0.90f, m =>
            {
                m.AddSphere(new(0, 0.55f, 0), new(0.95f + i * 0.12f, 0.68f + (i % 2) * 0.22f, 0.85f + (i % 3) * 0.15f), 6, 9, i * 17 + 3, 0.22f);
            });
        }
        for (int i = 0; i < 4; i++)
        {
            Vector4[] cols = { C(76,214,252), C(178,86,246), C(72,226,128), C(244,82,102) };
            Emit($"nature_crystal_0{i + 1}", cols[i], 0.18f, 0.16f, m =>
            {
                m.AddCone(Vector3.Zero, 0.35f, 1.6f + i * 0.2f, 6);
                m.AddCone(new(0.32f, 0, 0.18f), 0.22f, 1.05f, 6);
                m.AddCone(new(-0.28f, 0, -0.15f), 0.25f, 1.18f, 6);
            });
        }
        for (int i = 0; i < 4; i++)
        {
            Emit($"nature_mushroom_0{i + 1}", C(196 - i * 24, 68 + i * 32, 54 + i * 28), 0f, 0.72f, m =>
            {
                m.AddCylinder(Vector3.Zero, 0.14f, 0.11f, 0.55f + i * 0.1f, 8);
                m.AddCone(new(0, 0.5f + i * 0.1f, 0), 0.52f + i * 0.08f, 0.34f, 10);
            });
        }

        // 2. Architecture & Dungeon (26 models)
        for (int i = 0; i < 4; i++)
        {
            Emit($"arch_wall_0{i + 1}", C(132 + i * 14, 130 + i * 12, 126 + i * 10), 0f, 0.85f, m =>
            {
                m.AddBox(new(0, 1.5f, 0), new(4.0f, 3.0f, 0.55f));
                m.AddBox(new(0, 0.18f, 0), new(4.1f, 0.36f, 0.72f));
                if (i >= 2)
                {
                    for (int b = -1; b <= 1; b++)
                        m.AddBox(new(b * 1.35f, 3.25f, 0), new(0.75f, 0.55f, 0.65f));
                }
            });
        }
        for (int i = 0; i < 4; i++)
        {
            Emit($"arch_pillar_0{i + 1}", C(168, 164, 156), 0f, 0.78f, m =>
            {
                float h = 3.2f + i * 0.6f;
                m.AddBox(new(0, 0.18f, 0), new(0.85f, 0.36f, 0.85f));
                m.AddCylinder(new(0, 0.36f, 0), 0.32f, 0.29f, h - 0.72f, 12);
                m.AddBox(new(0, h - 0.18f, 0), new(0.88f, 0.36f, 0.88f));
            });
        }
        for (int i = 0; i < 4; i++)
        {
            Emit($"arch_archway_0{i + 1}", C(148, 144, 138), 0f, 0.84f, m =>
            {
                m.AddBox(new(-1.45f, 1.6f, 0), new(0.65f, 3.2f, 0.65f));
                m.AddBox(new(1.45f, 1.6f, 0), new(0.65f, 3.2f, 0.65f));
                m.AddBox(new(0, 3.35f, 0), new(3.75f, 0.65f, 0.72f));
            });
        }
        for (int i = 0; i < 4; i++)
        {
            Emit($"arch_stairs_0{i + 1}", C(142, 136, 128), 0f, 0.86f, m =>
            {
                int steps = 5 + i;
                for (int s = 0; s < steps; s++)
                {
                    float sh = (s + 1) * (2.0f / steps);
                    float sz = -1.2f + (s + 0.5f) * (2.4f / steps);
                    m.AddBox(new(0, sh * 0.5f, sz), new(2.2f, sh, 2.4f / steps));
                }
            });
        }
        for (int i = 0; i < 4; i++)
        {
            Emit($"arch_house_0{i + 1}", C(186 - i * 12, 154 - i * 10, 124 - i * 8), 0f, 0.82f, m =>
            {
                float w = 3.8f + i * 0.5f, h = 2.6f + (i % 2) * 0.6f, d = 3.4f + i * 0.3f;
                m.AddBox(new(0, h * 0.5f, 0), new(w, h, d));
                m.AddCone(new(0, h, 0), MathF.Max(w, d) * 0.76f, 1.75f, 4);
                m.AddBox(new(0, 0.85f, d * 0.5f + 0.05f), new(0.9f, 1.7f, 0.14f));
            });
        }
        for (int i = 0; i < 3; i++)
        {
            Emit($"arch_tower_0{i + 1}", C(128, 132, 138), 0f, 0.86f, m =>
            {
                float h = 5.5f + i * 1.4f;
                m.AddCylinder(Vector3.Zero, 1.65f, 1.45f, h, 10);
                m.AddCylinder(new(0, h, 0), 1.8f, 1.8f, 0.55f, 10);
                m.AddCone(new(0, h + 0.55f, 0), 1.9f, 2.2f, 10);
            });
        }
        for (int i = 0; i < 3; i++)
        {
            Emit($"arch_bridge_0{i + 1}", C(138, 100, 62), 0f, 0.80f, m =>
            {
                m.AddBox(new(0, 0.25f, 0), new(2.6f, 0.28f, 5.2f + i * 1.2f));
                m.AddBox(new(-1.2f, 0.85f, 0), new(0.14f, 0.14f, 5.2f + i * 1.2f));
                m.AddBox(new(1.2f, 0.85f, 0), new(0.14f, 0.14f, 5.2f + i * 1.2f));
                for (int p = -2; p <= 2; p++)
                {
                    m.AddBox(new(-1.2f, 0.55f, p * 1.1f), new(0.16f, 0.9f, 0.16f));
                    m.AddBox(new(1.2f, 0.55f, p * 1.1f), new(0.16f, 0.9f, 0.16f));
                }
            });
        }

        // 3. Props & Furniture (26 models)
        for (int i = 0; i < 4; i++)
            Emit($"prop_crate_0{i + 1}", C(158 - i * 14, 114 - i * 10, 68), 0f, 0.80f, m =>
            {
                float s = 0.85f + i * 0.2f;
                m.AddBox(new(0, s * 0.5f, 0), new(s, s, s));
                m.AddBox(new(0, s * 0.5f, 0), new(s + 0.06f, 0.14f, s + 0.06f));
            });
        for (int i = 0; i < 4; i++)
            Emit($"prop_barrel_0{i + 1}", C(124 + i * 8, 82 + i * 6, 48), 0f, 0.78f, m =>
            {
                m.AddCylinder(Vector3.Zero, 0.36f, 0.42f, 0.52f, 12);
                m.AddCylinder(new(0, 0.52f, 0), 0.42f, 0.36f, 0.52f, 12);
            });
        for (int i = 0; i < 4; i++)
            Emit($"prop_chest_0{i + 1}", C(148, 96, 46), 0.2f, 0.62f, m =>
            {
                m.AddBox(new(0, 0.32f, 0), new(1.1f, 0.64f, 0.68f));
                m.AddBox(new(0, 0.72f, 0), new(1.14f, 0.22f, 0.72f));
                m.AddBox(new(0, 0.55f, 0.36f), new(0.16f, 0.22f, 0.08f));
            });
        for (int i = 0; i < 4; i++)
            Emit($"prop_table_0{i + 1}", C(136, 92, 54), 0f, 0.76f, m =>
            {
                float w = 1.6f + i * 0.35f;
                m.AddBox(new(0, 0.82f, 0), new(w, 0.12f, 0.95f));
                float lx = w * 0.42f, lz = 0.38f;
                m.AddBox(new(-lx, 0.4f, -lz), new(0.1f, 0.8f, 0.1f));
                m.AddBox(new(lx, 0.4f, -lz), new(0.1f, 0.8f, 0.1f));
                m.AddBox(new(-lx, 0.4f, lz), new(0.1f, 0.8f, 0.1f));
                m.AddBox(new(lx, 0.4f, lz), new(0.1f, 0.8f, 0.1f));
            });
        for (int i = 0; i < 4; i++)
            Emit($"prop_chair_0{i + 1}", C(128, 86, 52), 0f, 0.78f, m =>
            {
                m.AddBox(new(0, 0.48f, 0), new(0.55f, 0.08f, 0.55f));
                m.AddBox(new(0, 0.88f, -0.24f), new(0.55f, 0.76f, 0.08f));
                m.AddBox(new(-0.22f, 0.24f, -0.22f), new(0.07f, 0.48f, 0.07f));
                m.AddBox(new(0.22f, 0.24f, -0.22f), new(0.07f, 0.48f, 0.07f));
                m.AddBox(new(-0.22f, 0.24f, 0.22f), new(0.07f, 0.48f, 0.07f));
                m.AddBox(new(0.22f, 0.24f, 0.22f), new(0.07f, 0.48f, 0.07f));
            });
        Emit("prop_anvil", C(74, 80, 88), 0.88f, 0.38f, m =>
        {
            m.AddBox(new(0, 0.16f, 0), new(0.85f, 0.32f, 0.5f));
            m.AddBox(new(0, 0.45f, 0), new(0.45f, 0.28f, 0.34f));
            m.AddBox(new(0.08f, 0.72f, 0), new(1.15f, 0.28f, 0.44f));
        });
        Emit("prop_campfire", C(132, 74, 42), 0f, 0.88f, m =>
        {
            for (int l = 0; l < 4; l++) m.AddBox(new(0, 0.12f, 0), new(0.95f, 0.16f, 0.16f), l * 0.785f);
            m.AddCone(new(0, 0.16f, 0), 0.26f, 0.55f, 7);
        });
        Emit("prop_lantern_post", C(64, 70, 78), 0.75f, 0.45f, m =>
        {
            m.AddCylinder(Vector3.Zero, 0.16f, 0.09f, 3.2f, 8);
            m.AddBox(new(0.35f, 3.05f, 0), new(0.75f, 0.08f, 0.08f));
            m.AddBox(new(0.65f, 2.75f, 0), new(0.28f, 0.42f, 0.28f));
        });
        Emit("prop_well", C(136, 138, 142), 0f, 0.86f, m =>
        {
            m.AddCylinder(Vector3.Zero, 0.95f, 0.95f, 0.9f, 12);
            m.AddBox(new(-0.85f, 1.6f, 0), new(0.14f, 1.8f, 0.14f));
            m.AddBox(new(0.85f, 1.6f, 0), new(0.14f, 1.8f, 0.14f));
            m.AddCone(new(0, 2.45f, 0), 1.35f, 0.9f, 4);
        });
        Emit("prop_obelisk", C(88, 94, 108), 0.15f, 0.55f, m =>
        {
            m.AddBox(new(0, 0.25f, 0), new(1.2f, 0.5f, 1.2f));
            m.AddCylinder(new(0, 0.5f, 0), 0.52f, 0.34f, 3.2f, 4);
            m.AddCone(new(0, 3.7f, 0), 0.34f, 0.55f, 4);
        });
        Emit("prop_signpost", C(142, 102, 62), 0f, 0.82f, m =>
        {
            m.AddBox(new(0, 1.1f, 0), new(0.14f, 2.2f, 0.14f));
            m.AddBox(new(0.28f, 1.85f, 0), new(0.95f, 0.28f, 0.08f));
            m.AddBox(new(-0.22f, 1.48f, 0), new(0.85f, 0.26f, 0.08f), 0.22f);
        });

        // 4. Weapons & Loot (16 models)
        for (int i = 0; i < 4; i++)
            Emit($"weapon_sword_0{i + 1}", C(188 + i * 14, 194 + i * 10, 204), 0.92f, 0.26f, m =>
            {
                m.AddBox(new(0, 0.22f, 0), new(0.06f, 0.36f, 0.06f));
                m.AddBox(new(0, 0.42f, 0), new(0.42f, 0.08f, 0.09f));
                m.AddBox(new(0, 1.02f + i * 0.1f, 0), new(0.11f, 1.15f + i * 0.2f, 0.035f));
            });
        for (int i = 0; i < 4; i++)
            Emit($"weapon_axe_0{i + 1}", C(164, 172, 184), 0.88f, 0.32f, m =>
            {
                m.AddCylinder(Vector3.Zero, 0.04f, 0.04f, 1.25f + i * 0.12f, 8);
                m.AddBox(new(0.22f, 1.05f + i * 0.1f, 0), new(0.42f, 0.36f, 0.06f));
                if (i >= 2) m.AddBox(new(-0.22f, 1.05f + i * 0.1f, 0), new(0.42f, 0.36f, 0.06f));
            });
        for (int i = 0; i < 4; i++)
            Emit($"weapon_shield_0{i + 1}", C(72 + i * 38, 108 + i * 24, 172 - i * 22), 0.65f, 0.38f, m =>
            {
                m.AddCylinder(new(0, 0.55f, 0), 0.48f, 0.48f, 0.08f, 12);
                m.AddSphere(new(0, 0.60f, 0), new(0.16f, 0.10f, 0.16f), 6, 8);
            });
        for (int i = 0; i < 4; i++)
            Emit($"weapon_staff_0{i + 1}", C(142, 92, 214), 0.35f, 0.30f, m =>
            {
                m.AddCylinder(Vector3.Zero, 0.045f, 0.038f, 1.85f, 8);
                m.AddSphere(new(0, 2.0f, 0), new(0.18f, 0.22f, 0.18f), 7, 10);
            });

        // 5. Sci-Fi & Vehicles (22 models)
        for (int i = 0; i < 6; i++)
            Emit($"scifi_crate_0{i + 1}", C(72 + i * 20, 92 + i * 16, 118 + i * 14), 0.72f, 0.36f, m =>
            {
                m.AddBox(new(0, 0.5f, 0), new(1.2f, 1.0f, 1.0f));
                m.AddBox(new(0, 0.5f, 0), new(1.28f, 0.22f, 1.08f));
                m.AddBox(new(0, 1.04f, 0), new(0.8f, 0.1f, 0.6f));
            });
        for (int i = 0; i < 4; i++)
            Emit($"scifi_turret_0{i + 1}", C(94, 106, 122), 0.85f, 0.32f, m =>
            {
                m.AddCylinder(Vector3.Zero, 0.72f, 0.58f, 0.45f, 10);
                m.AddBox(new(0, 0.78f, 0), new(0.76f, 0.55f, 0.92f));
                m.AddCylinder(new(-0.18f, 0.82f, 0.55f), 0.08f, 0.07f, 0.95f, 8);
                m.AddCylinder(new(0.18f, 0.82f, 0.55f), 0.08f, 0.07f, 0.95f, 8);
            });
        for (int i = 0; i < 4; i++)
            Emit($"scifi_console_0{i + 1}", C(62, 78, 98), 0.65f, 0.34f, m =>
            {
                m.AddBox(new(0, 0.52f, 0), new(1.25f, 1.04f, 0.62f));
                m.AddBox(new(0, 1.15f, -0.1f), new(1.18f, 0.58f, 0.14f), 0f, -0.35f, 0f);
            });
        for (int i = 0; i < 4; i++)
            Emit($"vehicle_car_0{i + 1}", C(214 - i * 44, 68 + i * 42, 58 + i * 46), 0.55f, 0.26f, m =>
            {
                m.AddBox(new(0, 0.58f, 0), new(1.85f, 0.58f, 4.1f));
                m.AddBox(new(0, 1.08f, -0.2f), new(1.55f, 0.52f, 2.0f));
                foreach (float wx in new[] { -0.95f, 0.95f })
                    foreach (float wz in new[] { -1.35f, 1.35f })
                        m.AddSphere(new(wx, 0.36f, wz), new(0.22f, 0.36f, 0.36f), 6, 8);
            });
        for (int i = 0; i < 4; i++)
            Emit($"vehicle_starfighter_0{i + 1}", C(168 - i * 22, 184 - i * 16, 206), 0.80f, 0.28f, m =>
            {
                m.AddBox(new(0, 0.45f, 0), new(0.95f, 0.52f, 3.8f));
                m.AddBox(new(0, 0.42f, -0.35f), new(4.4f + i * 0.4f, 0.12f, 1.35f));
                m.AddBox(new(0, 0.85f, -1.45f), new(0.14f, 0.85f, 0.95f));
                m.AddSphere(new(0, 0.74f, 0.45f), new(0.38f, 0.28f, 0.78f), 6, 8);
            });

        // 6. RIGGED SKINNED ANIMATED CHARACTERS (6 .glb models with JOINTS_0, WEIGHTS_0, skins, animations!)
        (string name, Vector4 col, float metal, float rough, float scale)[] rigs =
        {
            ("rigged_knight",     C(76, 126, 212),  0.72f, 0.34f, 1.0f),
            ("rigged_adventurer", C(64, 152, 86),   0.15f, 0.68f, 0.98f),
            ("rigged_robot",      C(156, 172, 192), 0.88f, 0.28f, 1.08f),
            ("rigged_guard",      C(186, 56, 62),   0.58f, 0.40f, 1.02f),
            ("rigged_goblin",     C(98, 166, 68),   0.05f, 0.78f, 0.72f),
            ("rigged_quadruped",  C(152, 114, 76),  0.05f, 0.82f, 0.92f),
        };
        foreach (var rig in rigs)
        {
            var m = new MeshBuilder3D();
            float s = rig.scale;
            // 6-bone skeleton: 0=Root/Pelvis, 1=Torso, 2=Head, 3=LeftArm, 4=RightArm, 5=RightLeg
            m.SetBone(0);
            m.AddBox(new(0, 0.92f * s, 0), new(0.46f * s, 0.26f * s, 0.28f * s));
            m.AddBox(new(-0.14f * s, 0.45f * s, 0), new(0.16f * s, 0.76f * s, 0.18f * s));
            m.SetBone(5);
            m.AddBox(new(0.14f * s, 0.45f * s, 0), new(0.16f * s, 0.76f * s, 0.18f * s));
            m.SetBone(1);
            m.AddBox(new(0, 1.32f * s, 0), new(0.52f * s, 0.58f * s, 0.30f * s));
            m.SetBone(2);
            m.AddSphere(new(0, 1.78f * s, 0), new(0.22f * s, 0.24f * s, 0.22f * s), 7, 10);
            m.SetBone(3);
            m.AddBox(new(-0.38f * s, 1.24f * s, 0), new(0.15f * s, 0.62f * s, 0.16f * s));
            m.SetBone(4);
            m.AddBox(new(0.38f * s, 1.24f * s, 0), new(0.15f * s, 0.62f * s, 0.16f * s));

            var bones = new[]
            {
                new RigBoneDef("Pelvis",   -1, new(0, 0.92f * s, 0)),
                new RigBoneDef("Torso",     0, new(0, 0.40f * s, 0)),
                new RigBoneDef("Head",      1, new(0, 0.46f * s, 0)),
                new RigBoneDef("LeftArm",   1, new(-0.38f * s, 0.20f * s, 0)),
                new RigBoneDef("RightArm",  1, new(0.38f * s, 0.20f * s, 0)),
                new RigBoneDef("RightLeg",  0, new(0.14f * s, -0.05f * s, 0)),
            };
            var anims = new[]
            {
                new RigAnimClipDef("idle", 1.2f, 1,
                    Quaternion.Identity,
                    Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.08f),
                    Quaternion.Identity),
                new RigAnimClipDef("walk", 0.7f, 4,
                    Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.55f),
                    Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.55f),
                    Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.55f)),
            };
            GlbWriter.SaveGlb(Path.Combine(outDir, $"{rig.name}.glb"), m, rig.col, rig.metal, rig.rough, bones, anims);
            count++;
        }

        return count;
    }
}

public static class AudioSfxGen
{
    private const int Sr = 22050;

    public static int GenerateAllAudio(string outDir)
    {
        Directory.CreateDirectory(outDir);
        int count = 0;

        void Emit(string name, float durationSec, Func<int, float, Random, float> sampleFn, int seed, bool reverb = false)
        {
            int n = Math.Max(256, (int)(Sr * durationSec));
            float[] buf = new float[n];
            var rng = new Random(seed);
            for (int i = 0; i < n; i++)
                buf[i] = sampleFn(i, (float)i / Sr, rng);

            if (reverb)
            {
                int d1 = (int)(Sr * 0.031f), d2 = (int)(Sr * 0.057f);
                for (int i = d2; i < n; i++)
                    buf[i] = buf[i] * 0.78f + buf[i - d1] * 0.28f + buf[i - d2] * 0.16f;
            }
            // Soft click-free fade-out on last 4ms
            int fade = Math.Min(n / 4, 96);
            for (int i = 0; i < fade; i++) buf[n - 1 - i] *= (float)i / fade;

            WavWriter.SaveMono16(Path.Combine(outDir, $"{name}.wav"), Sr, buf);
            count++;
        }

        // 1. Footsteps (7 surfaces x 4 variations = 28)
        (string surf, float f0, float noiseMix, float decay)[] surfaces =
        {
            ("grass",  140f, 0.85f, 18f), ("stone",  320f, 0.55f, 28f),
            ("wood",   190f, 0.40f, 22f), ("metal",  640f, 0.35f, 16f),
            ("gravel", 280f, 0.92f, 20f), ("snow",   120f, 0.95f, 14f),
            ("water",  420f, 0.88f, 10f),
        };
        int sIdx = 1000;
        foreach (var (surf, f0, nm, dec) in surfaces)
        {
            for (int v = 1; v <= 4; v++)
            {
                float pitch = f0 * (0.88f + v * 0.06f);
                float lp = 0f;
                Emit($"footstep_{surf}_0{v}", 0.24f, (_, t, rng) =>
                {
                    float env = MathF.Exp(-t * dec) * MathF.Min(t * 240f, 1f);
                    float wn = (float)(rng.NextDouble() * 2.0 - 1.0);
                    lp += (wn - lp) * (surf == "snow" ? 0.18f : 0.42f);
                    float thud = MathF.Sin(MathF.Tau * pitch * t * MathF.Exp(-t * 4f));
                    return (thud * (1f - nm) + lp * nm) * env * 0.72f;
                }, sIdx++);
            }
        }

        // 2. Melee & Combat Impacts (36)
        for (int v = 1; v <= 6; v++)
        {
            float baseF = 180f + v * 35f;
            float lp = 0f;
            Emit($"melee_swing_0{v}", 0.28f, (_, t, rng) =>
            {
                float env = MathF.Sin(MathF.PI * Math.Clamp(t / 0.28f, 0f, 1f)) * MathF.Exp(-t * 3.5f);
                float wn = (float)(rng.NextDouble() * 2.0 - 1.0);
                float cut = 0.08f + 0.38f * env;
                lp += (wn - lp) * cut;
                return (lp * 0.8f + MathF.Sin(MathF.Tau * (baseF + 260f * env) * t) * 0.22f) * env * 0.8f;
            }, sIdx++);

            Emit($"melee_clash_0{v}", 0.42f, (_, t, rng) =>
            {
                float env = MathF.Exp(-t * 9.5f);
                float f = 620f + v * 95f;
                float ring = MathF.Sin(MathF.Tau * f * t) + 0.6f * MathF.Sin(MathF.Tau * f * 1.414f * t) + 0.4f * MathF.Sin(MathF.Tau * f * 2.73f * t);
                float hit = ((float)rng.NextDouble() * 2f - 1f) * MathF.Exp(-t * 55f);
                return (ring * 0.28f + hit * 0.5f) * env * 0.78f;
            }, sIdx++, reverb: true);

            Emit($"impact_hit_0{v}", 0.25f, (_, t, rng) =>
            {
                float env = MathF.Exp(-t * 16f);
                float drop = MathF.Sin(MathF.Tau * (110f + v * 15f) * t * MathF.Exp(-t * 8f));
                float crack = ((float)rng.NextDouble() * 2f - 1f) * MathF.Exp(-t * 38f);
                return (drop * 0.7f + crack * 0.45f) * env * 0.82f;
            }, sIdx++);

            Emit($"arrow_whoosh_0{v}", 0.24f, (_, t, rng) =>
            {
                float env = MathF.Sin(MathF.PI * Math.Clamp(t / 0.24f, 0f, 1f));
                float wn = (float)(rng.NextDouble() * 2.0 - 1.0);
                return (wn * 0.45f + MathF.Sin(MathF.Tau * (900f - 450f * t) * t) * 0.3f) * env * 0.65f;
            }, sIdx++);

            Emit($"shield_block_0{v}", 0.30f, (_, t, rng) =>
            {
                float env = MathF.Exp(-t * 14f);
                float f = 220f + v * 28f;
                return (MathF.Sin(MathF.Tau * f * t) * 0.55f + MathF.Sin(MathF.Tau * f * 2.3f * t) * 0.3f +
                        ((float)rng.NextDouble() * 2f - 1f) * MathF.Exp(-t * 45f) * 0.4f) * env * 0.78f;
            }, sIdx++);

            Emit($"wood_break_0{v}", 0.34f, (_, t, rng) =>
            {
                float env = MathF.Exp(-t * 11f) * (1f + 0.5f * MathF.Sin(t * 95f));
                float wn = (float)(rng.NextDouble() * 2.0 - 1.0);
                return (wn * 0.6f + MathF.Sin(MathF.Tau * (140f + v * 20f) * t) * 0.35f) * env * 0.7f;
            }, sIdx++);
        }

        // 3. Sci-Fi & Explosions (32)
        for (int v = 1; v <= 8; v++)
        {
            Emit($"scifi_laser_0{v}", 0.26f, (_, t, _) =>
            {
                float env = MathF.Exp(-t * 11f);
                float freq = (1200f + v * 140f) * MathF.Exp(-t * 9f) + 140f;
                return MathF.Tanh(MathF.Sin(MathF.Tau * freq * t) * 2.2f) * env * 0.65f;
            }, sIdx++);

            Emit($"scifi_plasma_0{v}", 0.35f, (_, t, rng) =>
            {
                float env = MathF.Exp(-t * 7.5f);
                float fm = MathF.Sin(MathF.Tau * (38f + v * 7f) * t) * 180f;
                float s = MathF.Sin(MathF.Tau * (260f + v * 35f + fm) * t);
                return (s * 0.7f + ((float)rng.NextDouble() * 2f - 1f) * 0.25f) * env * 0.7f;
            }, sIdx++);

            float lpE = 0f;
            Emit($"explosion_0{v}", 0.78f, (_, t, rng) =>
            {
                float env = MathF.Exp(-t * (3.2f + v * 0.25f));
                float wn = (float)(rng.NextDouble() * 2.0 - 1.0);
                lpE += (wn - lpE) * (0.04f + 0.22f * MathF.Exp(-t * 5f));
                float sub = MathF.Sin(MathF.Tau * (55f + v * 4f) * t * MathF.Exp(-t * 2f));
                return MathF.Tanh((lpE * 2.8f + sub * 0.85f) * env) * 0.85f;
            }, sIdx++);

            Emit($"scifi_powerup_0{v}", 0.45f, (_, t, _) =>
            {
                float p = t / 0.45f;
                float env = MathF.Sin(MathF.PI * Math.Clamp(p, 0f, 1f));
                float f = (220f + v * 25f) * MathF.Pow(2f, p * 1.5f);
                return (MathF.Sin(MathF.Tau * f * t) * 0.6f + MathF.Sin(MathF.Tau * f * 1.5f * t) * 0.3f) * env * 0.65f;
            }, sIdx++, reverb: true);
        }

        // 4. Magic & Spells (32)
        for (int v = 1; v <= 8; v++)
        {
            float lpF = 0f;
            Emit($"magic_fireball_0{v}", 0.55f, (_, t, rng) =>
            {
                float env = MathF.Sin(MathF.PI * Math.Clamp(t / 0.55f, 0f, 1f)) * MathF.Exp(-t * 1.8f);
                float wn = (float)(rng.NextDouble() * 2.0 - 1.0);
                lpF += (wn - lpF) * 0.14f;
                return (lpF * 1.6f + MathF.Sin(MathF.Tau * (110f + v * 14f) * t) * 0.35f) * env * 0.78f;
            }, sIdx++);

            Emit($"magic_ice_shatter_0{v}", 0.42f, (_, t, rng) =>
            {
                float env = MathF.Exp(-t * 9f);
                float f = 1400f + v * 160f;
                float chime = MathF.Sin(MathF.Tau * f * t) + 0.5f * MathF.Sin(MathF.Tau * f * 1.618f * t);
                return (chime * 0.45f + ((float)rng.NextDouble() * 2f - 1f) * MathF.Exp(-t * 28f) * 0.4f) * env * 0.68f;
            }, sIdx++, reverb: true);

            Emit($"magic_heal_0{v}", 0.65f, (_, t, _) =>
            {
                float env = MathF.Min(t * 12f, 1f) * MathF.Exp(-t * 3.8f);
                float f = 330f + v * 30f;
                float s = MathF.Sin(MathF.Tau * f * t) + 0.6f * MathF.Sin(MathF.Tau * f * 1.25f * t) + 0.45f * MathF.Sin(MathF.Tau * f * 1.5f * t);
                return s * 0.28f * env;
            }, sIdx++, reverb: true);

            Emit($"magic_lightning_0{v}", 0.38f, (_, t, rng) =>
            {
                float env = MathF.Exp(-t * 9f) * (0.65f + 0.35f * MathF.Sin(t * 180f));
                float wn = (float)(rng.NextDouble() * 2.0 - 1.0);
                return MathF.Tanh((wn * 1.1f + MathF.Sin(MathF.Tau * (95f + v * 18f) * t) * 0.6f) * env) * 0.72f;
            }, sIdx++);
        }

        // 5. UI & Gameplay Events (48)
        for (int v = 1; v <= 8; v++)
        {
            Emit($"ui_click_0{v}", 0.08f, (_, t, _) =>
            {
                float env = MathF.Exp(-t * 65f);
                return MathF.Sin(MathF.Tau * (620f + v * 110f) * t) * env * 0.65f;
            }, sIdx++);

            Emit($"ui_confirm_0{v}", 0.22f, (_, t, _) =>
            {
                float f = t < 0.09f ? (440f + v * 35f) : (660f + v * 52f);
                float env = MathF.Exp(-((t < 0.09f ? t : t - 0.09f) * 18f));
                return (MathF.Sin(MathF.Tau * f * t) * 0.7f + MathF.Sin(MathF.Tau * f * 2f * t) * 0.2f) * env * 0.62f;
            }, sIdx++);

            Emit($"ui_cancel_0{v}", 0.20f, (_, t, _) =>
            {
                float f = t < 0.09f ? (420f + v * 20f) : (280f + v * 15f);
                float env = MathF.Exp(-t * 14f);
                return MathF.Sin(MathF.Tau * f * t) * env * 0.6f;
            }, sIdx++);

            Emit($"pickup_coin_0{v}", 0.28f, (_, t, _) =>
            {
                float f = t < 0.08f ? (988f + v * 45f) : (1318f + v * 60f);
                float env = MathF.Exp(-((t < 0.08f ? t : t - 0.08f) * 14f));
                return (MathF.Sin(MathF.Tau * f * t) + 0.35f * MathF.Sin(MathF.Tau * f * 2f * t)) * 0.45f * env;
            }, sIdx++, reverb: true);

            Emit($"gameplay_levelup_0{v}", 0.68f, (_, t, _) =>
            {
                float[] notes = { 523.25f, 659.25f, 783.99f, 1046.5f };
                int ni = Math.Clamp((int)(t / 0.14f), 0, 3);
                float f = notes[ni] * (0.92f + v * 0.03f);
                float lt = t - ni * 0.14f;
                float env = MathF.Exp(-lt * 6.5f);
                return (MathF.Sin(MathF.Tau * f * t) * 0.6f + MathF.Sin(MathF.Tau * f * 2f * t) * 0.22f) * env * 0.62f;
            }, sIdx++, reverb: true);

            Emit($"gameplay_door_chest_0{v}", 0.36f, (_, t, rng) =>
            {
                float env = MathF.Exp(-t * 7f);
                float creak = MathF.Sin(MathF.Tau * (140f + 90f * MathF.Sin(t * 22f + v)) * t);
                float latch = ((float)rng.NextDouble() * 2f - 1f) * MathF.Exp(-t * 45f);
                return (creak * 0.55f + latch * 0.4f) * env * 0.68f;
            }, sIdx++);
        }

        // 6. Creatures & Foley (24)
        for (int v = 1; v <= 6; v++)
        {
            Emit($"creature_growl_0{v}", 0.52f, (_, t, rng) =>
            {
                float env = MathF.Sin(MathF.PI * Math.Clamp(t / 0.52f, 0f, 1f));
                float f = 78f + v * 11f - t * 22f;
                float mod = MathF.Sin(MathF.Tau * 24f * t) * 14f;
                float s = MathF.Tanh(MathF.Sin(MathF.Tau * (f + mod) * t) * 2.5f);
                return (s * 0.65f + ((float)rng.NextDouble() * 2f - 1f) * 0.25f) * env * 0.7f;
            }, sIdx++);

            Emit($"player_jump_0{v}", 0.22f, (_, t, _) =>
            {
                float p = t / 0.22f;
                float env = MathF.Exp(-t * 10f);
                float f = (180f + v * 25f) + 340f * p;
                return MathF.Sin(MathF.Tau * f * t) * env * 0.62f;
            }, sIdx++);

            Emit($"player_dash_0{v}", 0.24f, (_, t, rng) =>
            {
                float env = MathF.Exp(-t * 12f);
                return (((float)rng.NextDouble() * 2f - 1f) * 0.55f + MathF.Sin(MathF.Tau * (320f - 180f * t) * t) * 0.35f) * env * 0.68f;
            }, sIdx++);

            Emit($"slime_squish_0{v}", 0.22f, (_, t, _) =>
            {
                float env = MathF.Exp(-t * 13f);
                float f = 220f + v * 30f + MathF.Sin(t * 75f) * 140f;
                return MathF.Sin(MathF.Tau * f * t) * env * 0.62f;
            }, sIdx++);
        }

        // 7. Ambience Loops & Music Stingers (40)
        for (int v = 1; v <= 8; v++)
        {
            float lpR = 0f;
            Emit($"ambience_rain_wind_0{v}", 1.5f, (_, t, rng) =>
            {
                float wn = (float)(rng.NextDouble() * 2.0 - 1.0);
                float cut = 0.04f + 0.08f * (0.5f + 0.5f * MathF.Sin(MathF.Tau * t / 1.5f + v));
                lpR += (wn - lpR) * cut;
                return lpR * 0.72f;
            }, sIdx++);

            Emit($"ambience_dungeon_drone_0{v}", 1.6f, (_, t, _) =>
            {
                float f = 55f + v * 6f;
                float s = MathF.Sin(MathF.Tau * f * t) * 0.5f +
                          MathF.Sin(MathF.Tau * f * 1.498f * t) * 0.3f +
                          MathF.Sin(MathF.Tau * (f * 2f + 0.5f) * t) * 0.2f;
                return s * 0.52f;
            }, sIdx++);

            Emit($"ambience_campfire_0{v}", 1.4f, (_, t, rng) =>
            {
                float wn = (float)(rng.NextDouble() * 2.0 - 1.0);
                float crackle = rng.NextDouble() < 0.015 ? wn * 0.85f : wn * 0.14f;
                return crackle + MathF.Sin(MathF.Tau * (62f + v * 5f) * t) * 0.12f;
            }, sIdx++);

            Emit($"music_chiptune_loop_0{v}", 1.6f, (_, t, _) =>
            {
                float[] scale = { 261.63f, 293.66f, 329.63f, 392.00f, 440.00f, 523.25f, 587.33f, 659.25f };
                int step = (int)(t * 5f) % 8;
                float f = scale[(step * 3 + v) % scale.Length];
                float bass = scale[(step / 2 + v) % 4] * 0.5f;
                float lead = MathF.Sign(MathF.Sin(MathF.Tau * f * t)) * 0.25f;
                float sub = MathF.Sin(MathF.Tau * bass * t) * 0.32f;
                return (lead + sub) * MathF.Exp(-((t * 5f) % 1f) * 2.4f) * 0.72f;
            }, sIdx++);

            Emit($"music_fanfare_stinger_0{v}", 0.95f, (_, t, _) =>
            {
                float[] arp = { 392.0f, 493.88f, 587.33f, 783.99f };
                int ni = Math.Clamp((int)(t / 0.18f), 0, 3);
                float f = arp[ni] * (0.85f + v * 0.04f);
                float lt = t - ni * 0.18f;
                float env = MathF.Exp(-lt * 3.8f);
                return (MathF.Sin(MathF.Tau * f * t) * 0.55f + MathF.Sin(MathF.Tau * f * 1.5f * t) * 0.25f) * env * 0.65f;
            }, sIdx++, reverb: true);
        }

        return count;
    }
}
