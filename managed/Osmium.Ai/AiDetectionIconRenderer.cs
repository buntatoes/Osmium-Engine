using Osmium.Sdk;

namespace Osmium.Ai;

/// <summary>
/// Built-in Osmium AI HUD & World-Space Detection Icon Renderer.
/// Projects each NPC's head position into screen coordinates using the live Camera3D
/// and renders tactical stealth suspicion ('?') and combat alert ('!') badges with sense tags.
/// </summary>
public static class AiDetectionIconRenderer
{
    public static bool ProjectWorldToScreen(
        in Camera3D cam,
        Vec3d worldPos,
        float viewportW,
        float viewportH,
        out float screenX,
        out float screenY,
        out bool inFront)
    {
        screenX = 0.0f;
        screenY = 0.0f;
        inFront = false;

        if (viewportW <= 1.0f || viewportH <= 1.0f) return false;

        float cp = MathF.Cos(cam.PitchRad);
        Vec3 forward = new(MathF.Sin(cam.YawRad) * cp, MathF.Sin(cam.PitchRad), -MathF.Cos(cam.YawRad) * cp);
        Vec3 right = new(MathF.Cos(cam.YawRad), 0.0f, MathF.Sin(cam.YawRad));
        // up = right x forward (matches vk_renderer_3d.cpp mat4_look_at)
        Vec3 up = new(
            right.Y * forward.Z - right.Z * forward.Y,
            right.Z * forward.X - right.X * forward.Z,
            right.X * forward.Y - right.Y * forward.X);

        Vec3 rel = new(
            (float)(worldPos.X - cam.Position.X),
            (float)(worldPos.Y - cam.Position.Y),
            (float)(worldPos.Z - cam.Position.Z));

        float zCam = rel.X * forward.X + rel.Y * forward.Y + rel.Z * forward.Z;
        float xCam = rel.X * right.X + rel.Y * right.Y + rel.Z * right.Z;
        float yCam = rel.X * up.X + rel.Y * up.Y + rel.Z * up.Z;

        inFront = zCam > 0.25f;
        float fovRad = Math.Clamp(cam.FovYDeg, 15.0f, 120.0f) * (MathF.PI / 180.0f);
        float tanHalf = MathF.Tan(fovRad * 0.5f);
        float aspect = viewportW / viewportH;
        float denom = MathF.Max(0.25f, MathF.Abs(zCam));

        float ndcX = xCam / (denom * tanHalf * aspect);
        float ndcY = yCam / (denom * tanHalf);
        if (!inFront)
        {
            ndcX = -ndcX;
            ndcY = -1.1f;
        }

        screenX = (ndcX * 0.5f + 0.5f) * viewportW;
        screenY = (0.5f - ndcY * 0.5f) * viewportH;
        return inFront && screenX >= -40.0f && screenX <= viewportW + 40.0f && screenY >= -40.0f && screenY <= viewportH + 40.0f;
    }

    public static void DrawAllIcons(float viewportW, float viewportH, bool showUnawareMarkers = true, bool showTopAlertBanner = true)
    {
        if (!World.IsBound) return;
        var cam = World.GetCamera3D();
        var agents = AiPerceptionWorld.Agents;

        for (int i = 0; i < agents.Count; ++i)
        {
            var agent = agents[i];
            Vec3d iconWorld = agent.Position + new Vec3d(0.0, agent.Profile.HeadIconOffsetY + 0.35, 0.0);
            bool onScreen = ProjectWorldToScreen(in cam, iconWorld, viewportW, viewportH, out float sx, out float sy, out bool inFront);
            agent.IsOnScreen = onScreen;
            agent.ScreenX = sx;
            agent.ScreenY = sy;

            if (agent.State == AiAlertState.Unaware)
            {
                if (showUnawareMarkers && onScreen && agent.DistanceToTarget < 28.0f)
                {
                    DrawUnawareBadge(sx, sy, agent);
                }
                continue;
            }

            if (onScreen && inFront)
            {
                DrawActiveDetectionIcon(sx, sy, agent);
            }
            else
            {
                // Off-screen directional stealth warning indicator clamped to viewport border
                float clampedX = Math.Clamp(sx, 36.0f, viewportW - 36.0f);
                float clampedY = Math.Clamp(sy, 118.0f, viewportH - 42.0f);
                DrawOffscreenIndicator(clampedX, clampedY, agent);
            }
        }

        if (showTopAlertBanner)
        {
            DrawTopAwarenessStrip(viewportW);
        }
    }

    private static void DrawUnawareBadge(float sx, float sy, AiAgentState agent)
    {
        // Subtle low-profile chevron + name tag when patrolling calmly
        UiCanvas.DrawPanel(sx - 28.0f, sy - 10.0f, 56.0f, 18.0f,
            new ColorRgba8(10, 16, 28, 130), new ColorRgba8(70, 198, 228, 140), 1.0f);
        UiCanvas.DrawText(sx - 20.0f, sy - 6.0f, 0.95f, new ColorRgba8(170, 224, 245, 210), "PATROL");
    }

    private static void DrawActiveDetectionIcon(float sx, float sy, AiAgentState agent)
    {
        float pulse = 0.5f + 0.5f * MathF.Sin(agent.IconPulsePhase);
        string senseTag = FormatSenseTag(agent.PrimarySense);

        if (agent.State == AiAlertState.Alerted)
        {
            // Bold pulsing crimson '!' combat alert badge
            float w = 54.0f;
            float h = 56.0f;
            float bx = sx - w * 0.5f;
            float by = sy - h - 8.0f;
            byte glow = (byte)(190 + (int)(pulse * 65.0f));
            UiCanvas.DrawPanel(bx - 2.0f, by - 2.0f, w + 4.0f, h + 4.0f,
                new ColorRgba8(85, 8, 12, 220), new ColorRgba8(255, 58, 52, glow), 2.5f);

            // Stylized bold '!' icon bar + dot drawn cleanly with rectangles + text
            UiCanvas.DrawRect(sx - 4.0f, by + 8.0f, 8.0f, 22.0f, new ColorRgba8(255, 248, 245, 255));
            UiCanvas.DrawRect(sx - 4.0f, by + 34.0f, 8.0f, 7.0f, new ColorRgba8(255, 248, 245, 255));

            // Sense & state footer pill
            UiCanvas.DrawPanel(sx - 46.0f, by + h + 4.0f, 92.0f, 19.0f,
                new ColorRgba8(48, 10, 14, 225), new ColorRgba8(255, 68, 58, 235), 1.2f);
            UiCanvas.DrawText(sx - 40.0f, by + h + 8.0f, 1.0f, new ColorRgba8(255, 215, 210, 255), $"ALERT {senseTag}");
        }
        else
        {
            // Suspicious / Investigating '?' badge with live filling awareness meter
            bool investigating = agent.State == AiAlertState.Investigating;
            var accent = investigating
                ? new ColorRgba8(255, 145, 38, 255)
                : new ColorRgba8(255, 218, 68, 255);
            float w = 52.0f;
            float h = 54.0f;
            float bx = sx - w * 0.5f;
            float by = sy - h - 8.0f;

            UiCanvas.DrawPanel(bx, by, w, h,
                new ColorRgba8(18, 18, 24, 215), accent, 2.0f);

            // Vertical rising suspicion fill inside badge
            float fillH = Math.Clamp(agent.Suspicion01, 0.05f, 1.0f) * (h - 8.0f);
            UiCanvas.DrawRect(bx + 4.0f, by + (h - 4.0f) - fillH, w - 8.0f, fillH,
                new ColorRgba8(accent.R, accent.G, accent.B, 85));

            // Crisp '?' glyph centered inside badge
            UiCanvas.DrawText(sx - 7.0f, by + 11.0f, 2.8f, new ColorRgba8(255, 252, 235, 255), "?");

            // Bottom suspicion bar + sensory detection source tag
            UiCanvas.DrawBar(sx - 42.0f, by + h + 3.0f, 84.0f, 6.0f, agent.Suspicion01,
                accent, new ColorRgba8(24, 28, 40, 220));
            UiCanvas.DrawPanel(sx - 44.0f, by + h + 11.0f, 88.0f, 18.0f,
                new ColorRgba8(14, 18, 28, 210), accent, 1.0f);
            string label = investigating ? $"SEARCH {senseTag}" : $"SENSE {senseTag}";
            UiCanvas.DrawText(sx - 39.0f, by + h + 15.0f, 0.95f, new ColorRgba8(255, 236, 186, 255), label);
        }
    }

    private static void DrawOffscreenIndicator(float x, float y, AiAgentState agent)
    {
        bool alerted = agent.State == AiAlertState.Alerted;
        var border = alerted ? new ColorRgba8(255, 58, 52, 240) : new ColorRgba8(255, 196, 52, 225);
        var bg = alerted ? new ColorRgba8(72, 10, 14, 215) : new ColorRgba8(26, 22, 12, 205);
        UiCanvas.DrawPanel(x - 18.0f, y - 16.0f, 36.0f, 32.0f, bg, border, 2.0f);
        UiCanvas.DrawText(x - 5.0f, y - 9.0f, 1.9f, new ColorRgba8(255, 250, 245, 255), alerted ? "!" : "?");
    }

    private static void DrawTopAwarenessStrip(float viewportW)
    {
        var highest = AiPerceptionWorld.GetHighestAlertState(out int curious, out int alerted);
        if (highest == AiAlertState.Unaware) return;

        float cx = viewportW * 0.5f;
        bool isCombat = highest == AiAlertState.Alerted;
        var border = isCombat ? new ColorRgba8(255, 62, 54, 240) : new ColorRgba8(255, 198, 58, 230);
        var bg = isCombat ? new ColorRgba8(58, 10, 14, 215) : new ColorRgba8(36, 28, 10, 205);
        string msg = isCombat
            ? $"[!] COMBAT ALERT // {alerted} HOSTILE{(alerted == 1 ? "" : "S")} LOCKED ON"
            : $"[?] NPC SUSPICIOUS // {curious} INVESTIGATING";

        UiCanvas.DrawPanel(cx - 178.0f, 16.0f, 356.0f, 28.0f, bg, border, 1.5f);
        UiCanvas.DrawText(cx - 164.0f, 23.0f, 1.2f, new ColorRgba8(255, 244, 230, 255), msg);
    }

    public static string FormatSenseTag(AiSenseKind sense) => sense switch
    {
        AiSenseKind.Vision => "EYE",
        AiSenseKind.Hearing => "EAR",
        AiSenseKind.Proximity => "NEAR",
        AiSenseKind.Damage => "HIT",
        AiSenseKind.SquadComms => "COMMS",
        _ => "---",
    };
}
