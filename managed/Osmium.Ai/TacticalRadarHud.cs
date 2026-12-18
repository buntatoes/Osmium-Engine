using Osmium.Sdk;

namespace Osmium.Ai;

/// <summary>
/// Built-in Osmium Tactical Mini-Radar HUD displaying the player heading, live NPC positions,
/// real-time NPC vision cones, explosive hazards, and active objective waypoints.
/// </summary>
public static class TacticalRadarHud
{
    public static void Draw(
        Vec3d playerPos,
        float viewportW,
        float viewportH,
        float radarRangeMeters = 32.0f,
        IReadOnlyList<Vec3d>? hazardPositions = null)
    {
        if (!World.IsBound) return;

        const float size = 152.0f;
        float x0 = viewportW - size - 16.0f;
        float y0 = viewportH - size - 16.0f;
        float cx = x0 + size * 0.5f;
        float cy = y0 + size * 0.5f;
        float radiusPx = size * 0.46f;
        float scale = radiusPx / MathF.Max(4.0f, radarRangeMeters);

        // Radar panel + crosshair grid
        UiCanvas.DrawPanel(x0, y0, size, size,
            new ColorRgba8(8, 13, 24, 208), new ColorRgba8(62, 198, 240, 210), 1.5f);
        UiCanvas.DrawRect(x0 + 6.0f, cy, size - 12.0f, 1.0f, new ColorRgba8(58, 120, 158, 95));
        UiCanvas.DrawRect(cx, y0 + 6.0f, 1.0f, size - 12.0f, new ColorRgba8(58, 120, 158, 95));
        UiCanvas.DrawText(x0 + 8.0f, y0 + 6.0f, 0.92f, new ColorRgba8(122, 224, 250, 225), "RADAR");

        var cam = World.GetCamera3D();
        Vec3 camFwd = new(MathF.Sin(cam.YawRad), 0.0f, -MathF.Cos(cam.YawRad));
        Vec3 camRight = new(MathF.Cos(cam.YawRad), 0.0f, MathF.Sin(cam.YawRad));

        // 1. Plot explosive hazards (orange blips)
        if (hazardPositions != null)
        {
            for (int i = 0; i < hazardPositions.Count; ++i)
            {
                if (TryProjectToRadar(hazardPositions[i], playerPos, camRight, camFwd, cx, cy, scale, radiusPx, out float rx, out float ry))
                {
                    UiCanvas.DrawRect(rx - 2.5f, ry - 2.5f, 5.0f, 5.0f, new ColorRgba8(255, 128, 48, 220));
                }
            }
        }

        // 2. Plot active objective waypoints (bright cyan diamonds)
        var wps = WorldInteractionEngine.Waypoints;
        for (int i = 0; i < wps.Count; ++i)
        {
            if (!wps[i].Active) continue;
            ProjectClampedToRadar(wps[i].Position, playerPos, camRight, camFwd, cx, cy, scale, radiusPx, out float rx, out float ry);
            UiCanvas.DrawRect(rx - 3.5f, ry - 3.5f, 7.0f, 7.0f, wps[i].Color);
        }

        // 3. Plot NPC agents AND their live vision cones!
        var agents = AiPerceptionWorld.Agents;
        for (int i = 0; i < agents.Count; ++i)
        {
            var agent = agents[i];
            if (!TryProjectToRadar(agent.Position, playerPos, camRight, camFwd, cx, cy, scale, radiusPx, out float ax, out float ay))
            {
                continue;
            }

            ColorRgba8 dotCol = agent.State switch
            {
                AiAlertState.Alerted => new ColorRgba8(255, 52, 48, 255),
                AiAlertState.Investigating => new ColorRgba8(255, 148, 42, 255),
                AiAlertState.Curious => new ColorRgba8(255, 222, 68, 255),
                _ => new ColorRgba8(92, 212, 245, 245),
            };
            ColorRgba8 coneCol = new(dotCol.R, dotCol.G, dotCol.B, 85);

            // Project NPC forward direction into radar space and draw 5-ray vision fan
            float fx = agent.Forward.X * camRight.X + agent.Forward.Z * camRight.Z;
            float fy = -(agent.Forward.X * camFwd.X + agent.Forward.Z * camFwd.Z);
            float baseAng = MathF.Atan2(fy, fx);
            float halfFovRad = (agent.Profile.PrimaryFovDeg * 0.5f) * (MathF.PI / 180.0f);
            float coneLenPx = MathF.Min(agent.Profile.VisionRange * scale * 0.55f, 34.0f);

            for (int r = -2; r <= 2; ++r)
            {
                float a = baseAng + (r / 2.0f) * halfFovRad;
                float dx = MathF.Cos(a);
                float dy = MathF.Sin(a);
                for (int step = 1; step <= 4; ++step)
                {
                    float px = ax + dx * (coneLenPx * (step / 4.0f));
                    float py = ay + dy * (coneLenPx * (step / 4.0f));
                    if (px > x0 + 4 && px < x0 + size - 4 && py > y0 + 4 && py < y0 + size - 4)
                    {
                        UiCanvas.DrawRect(px - 1.5f, py - 1.5f, 3.0f, 3.0f, coneCol);
                    }
                }
            }

            UiCanvas.DrawRect(ax - 3.5f, ay - 3.5f, 7.0f, 7.0f, dotCol);
        }

        // 4. Player center indicator (pointing up along camera forward)
        UiCanvas.DrawRect(cx - 3.5f, cy - 3.5f, 7.0f, 7.0f, new ColorRgba8(120, 255, 195, 255));
        UiCanvas.DrawRect(cx - 1.5f, cy - 8.5f, 3.0f, 5.0f, new ColorRgba8(120, 255, 195, 255));
    }

    private static bool TryProjectToRadar(
        Vec3d worldPos, Vec3d origin, Vec3 camRight, Vec3 camFwd,
        float cx, float cy, float scale, float maxRadPx,
        out float rx, out float ry)
    {
        float dx = (float)(worldPos.X - origin.X);
        float dz = (float)(worldPos.Z - origin.Z);
        float localX = dx * camRight.X + dz * camRight.Z;
        float localY = -(dx * camFwd.X + dz * camFwd.Z);
        float px = localX * scale;
        float py = localY * scale;
        if (px * px + py * py > maxRadPx * maxRadPx)
        {
            rx = cx;
            ry = cy;
            return false;
        }
        rx = cx + px;
        ry = cy + py;
        return true;
    }

    private static void ProjectClampedToRadar(
        Vec3d worldPos, Vec3d origin, Vec3 camRight, Vec3 camFwd,
        float cx, float cy, float scale, float maxRadPx,
        out float rx, out float ry)
    {
        float dx = (float)(worldPos.X - origin.X);
        float dz = (float)(worldPos.Z - origin.Z);
        float px = (dx * camRight.X + dz * camRight.Z) * scale;
        float py = -(dx * camFwd.X + dz * camFwd.Z) * scale;
        float len = MathF.Sqrt(px * px + py * py);
        if (len > maxRadPx && len > 0.01f)
        {
            px = px / len * maxRadPx;
            py = py / len * maxRadPx;
        }
        rx = cx + px;
        ry = cy + py;
    }
}
