namespace Osmium.Sdk;

public struct DirectionalDamageArc
{
    public Vec3d SourceWorldPos;
    public float RemainingSec;
    public float Intensity;
}

/// <summary>
/// General-purpose Player/Actor Combat Vitals Engine: Health, Regenerating Energy Shield,
/// Sprint/Jump Stamina, Directional Damage Indicators, Screen Vignette & Checkpoint Respawn.
/// </summary>
public sealed class CombatVitalsComponent
{
    public float Health { get; private set; } = 100.0f;
    public float MaxHealth { get; set; } = 100.0f;
    public float Shield { get; private set; } = 100.0f;
    public float MaxShield { get; set; } = 100.0f;
    public float Stamina { get; private set; } = 100.0f;
    public float MaxStamina { get; set; } = 100.0f;

    public float ShieldRegenDelaySec { get; set; } = 3.5f;
    public float ShieldRegenPerSec { get; set; } = 22.0f;
    public float HealthRegenDelaySec { get; set; } = 6.0f;
    public float HealthRegenPerSec { get; set; } = 8.0f;
    public float StaminaDrainPerSec { get; set; } = 26.0f;
    public float StaminaRegenPerSec { get; set; } = 22.0f;
    public float JumpStaminaCost { get; set; } = 14.0f;

    public Vec3d CheckpointPos { get; set; } = new(0.0, 0.9, 6.5);
    public float CheckpointYawDeg { get; set; } = 180.0f;
    public float RespawnDelaySec { get; set; } = 2.4f;

    public bool IsDead { get; private set; }
    public bool IsExhausted { get; private set; }
    public float RespawnTimer { get; private set; }
    public float DamageFlashAlpha { get; private set; }
    public int Deaths { get; private set; }

    private float _timeSinceDamage = 99.0f;
    private readonly List<DirectionalDamageArc> _damageArcs = new(8);

    public IReadOnlyList<DirectionalDamageArc> ActiveDamageArcs => _damageArcs;

    public bool CanSprint => !IsDead && !IsExhausted && Stamina > 2.0f;

    public bool TryConsumeJumpStamina()
    {
        if (IsDead || Stamina < JumpStaminaCost * 0.5f) return false;
        Stamina = MathF.Max(0.0f, Stamina - JumpStaminaCost);
        if (Stamina <= 1.0f) IsExhausted = true;
        return true;
    }

    public void ApplyDamage(float amount, Vec3d attackerWorldPos)
    {
        if (IsDead || amount <= 0.0f) return;
        _timeSinceDamage = 0.0f;
        DamageFlashAlpha = Math.Clamp(DamageFlashAlpha + amount * 0.025f, 0.25f, 0.92f);

        _damageArcs.Add(new DirectionalDamageArc
        {
            SourceWorldPos = attackerWorldPos,
            RemainingSec = 1.45f,
            Intensity = Math.Clamp(amount / 25.0f, 0.4f, 1.0f),
        });
        if (_damageArcs.Count > 8) _damageArcs.RemoveAt(0);

        float rem = amount;
        if (Shield > 0.0f)
        {
            float absorbed = MathF.Min(Shield, rem);
            Shield -= absorbed;
            rem -= absorbed;
        }
        if (rem > 0.0f)
        {
            Health = MathF.Max(0.0f, Health - rem);
            if (Health <= 0.0f)
            {
                IsDead = true;
                Deaths++;
                RespawnTimer = RespawnDelaySec;
            }
        }
    }

    public float RestoreHealth(float amount)
    {
        if (IsDead || amount <= 0.0f) return 0.0f;
        float before = Health;
        Health = MathF.Min(MaxHealth, Health + amount);
        return Health - before;
    }

    public float RestoreShield(float amount)
    {
        if (IsDead || amount <= 0.0f) return 0.0f;
        float before = Shield;
        Shield = MathF.Min(MaxShield, Shield + amount);
        return Shield - before;
    }

    /// <summary>
    /// Advances regeneration, stamina, damage flash decay, and respawn countdown.
    /// Returns true on the exact tick when the actor respawns at CheckpointPos.
    /// </summary>
    public bool Tick(float dt, bool isSprinting)
    {
        if (dt <= 0.0f) return false;

        DamageFlashAlpha = MathF.Max(0.0f, DamageFlashAlpha - dt * 1.85f);
        for (int i = _damageArcs.Count - 1; i >= 0; --i)
        {
            var a = _damageArcs[i];
            a.RemainingSec -= dt;
            if (a.RemainingSec <= 0.0f) _damageArcs.RemoveAt(i);
            else _damageArcs[i] = a;
        }

        if (IsDead)
        {
            RespawnTimer -= dt;
            if (RespawnTimer <= 0.0f)
            {
                RespawnNow();
                return true;
            }
            return false;
        }

        _timeSinceDamage += dt;
        if (_timeSinceDamage >= ShieldRegenDelaySec && Shield < MaxShield)
        {
            Shield = MathF.Min(MaxShield, Shield + ShieldRegenPerSec * dt);
        }
        if (_timeSinceDamage >= HealthRegenDelaySec && Health < MaxHealth)
        {
            Health = MathF.Min(MaxHealth, Health + HealthRegenPerSec * dt);
        }

        if (isSprinting && CanSprint)
        {
            Stamina = MathF.Max(0.0f, Stamina - StaminaDrainPerSec * dt);
            if (Stamina <= 0.5f) IsExhausted = true;
        }
        else
        {
            Stamina = MathF.Min(MaxStamina, Stamina + StaminaRegenPerSec * dt);
            if (IsExhausted && Stamina >= MaxStamina * 0.28f) IsExhausted = false;
        }
        return false;
    }

    public void RespawnNow()
    {
        IsDead = false;
        IsExhausted = false;
        Health = MaxHealth;
        Shield = MaxShield;
        Stamina = MaxStamina;
        DamageFlashAlpha = 0.0f;
        _timeSinceDamage = 99.0f;
        _damageArcs.Clear();
    }
}

/// <summary>
/// Built-in Osmium Tactical Vitals, Directional Hit-Arc & Damage Vignette HUD Renderer.
/// </summary>
public static class CombatVitalsHud
{
    public static void Draw(CombatVitalsComponent vitals, Vec3d playerPos, float viewportW, float viewportH, int magAmmo = -1, int reserveAmmo = -1)
    {
        if (!World.IsBound) return;

        // 1. Red impact / low-health screen edge vignette
        float lowHp = vitals.Health < 35.0f ? (1.0f - vitals.Health / 35.0f) * 0.55f : 0.0f;
        float vig = Math.Clamp(MathF.Max(vitals.DamageFlashAlpha, lowHp), 0.0f, 0.85f);
        if (vig > 0.02f)
        {
            byte a = (byte)(vig * 135.0f);
            float thick = 26.0f + vig * 24.0f;
            var edgeCol = new ColorRgba8(215, 22, 26, a);
            UiCanvas.DrawRect(0, 0, viewportW, thick, edgeCol);
            UiCanvas.DrawRect(0, viewportH - thick, viewportW, thick, edgeCol);
            UiCanvas.DrawRect(0, thick, thick, viewportH - thick * 2.0f, edgeCol);
            UiCanvas.DrawRect(viewportW - thick, thick, thick, viewportH - thick * 2.0f, edgeCol);
        }

        // 2. Directional incoming damage markers around screen center pointing toward attacker
        var cam = World.GetCamera3D();
        float cx = viewportW * 0.5f;
        float cy = viewportH * 0.5f;
        Vec3 camFwd = new(MathF.Sin(cam.YawRad), 0.0f, -MathF.Cos(cam.YawRad));
        Vec3 camRight = new(MathF.Cos(cam.YawRad), 0.0f, MathF.Sin(cam.YawRad));

        var arcs = vitals.ActiveDamageArcs;
        for (int i = 0; i < arcs.Count; ++i)
        {
            var arc = arcs[i];
            Vec3d d = arc.SourceWorldPos - playerPos;
            double len = Math.Sqrt(d.X * d.X + d.Z * d.Z);
            if (len < 0.05) continue;
            float nx = (float)(d.X / len);
            float nz = (float)(d.Z / len);
            float fwdDot = nx * camFwd.X + nz * camFwd.Z;
            float rightDot = nx * camRight.X + nz * camRight.Z;
            float ang = MathF.Atan2(rightDot, fwdDot); // 0 = top/front, +PI/2 = right

            float rad = 68.0f;
            float px = cx + MathF.Sin(ang) * rad;
            float py = cy - MathF.Cos(ang) * rad;
            byte alpha = (byte)(Math.Clamp(arc.RemainingSec / 1.45f, 0.0f, 1.0f) * 240.0f);
            UiCanvas.DrawRect(px - 10.0f, py - 4.0f, 20.0f, 8.0f, new ColorRgba8(255, 52, 42, alpha));
        }

        // 3. Bottom-left Tactical Health / Shield / Stamina + Ammo Panel
        float px0 = 16.0f;
        float py0 = viewportH - 110.0f;
        UiCanvas.DrawPanel(px0, py0, 272.0f, 94.0f,
            new ColorRgba8(10, 14, 24, 200), new ColorRgba8(64, 198, 242, 205), 1.5f);

        // Shield bar (cyan)
        UiCanvas.DrawText(px0 + 12.0f, py0 + 10.0f, 1.05f, new ColorRgba8(108, 236, 255, 255), $"SHD {(int)vitals.Shield:000}");
        UiCanvas.DrawBar(px0 + 82.0f, py0 + 12.0f, 176.0f, 10.0f, vitals.Shield / MathF.Max(1.0f, vitals.MaxShield),
            new ColorRgba8(64, 224, 255, 255), new ColorRgba8(24, 34, 52, 255));

        // Health bar (emerald -> crimson when low)
        var hpCol = vitals.Health < 35.0f ? new ColorRgba8(255, 68, 58, 255) : new ColorRgba8(86, 236, 152, 255);
        UiCanvas.DrawText(px0 + 12.0f, py0 + 32.0f, 1.05f, hpCol, $"HP  {(int)vitals.Health:000}");
        UiCanvas.DrawBar(px0 + 82.0f, py0 + 34.0f, 176.0f, 10.0f, vitals.Health / MathF.Max(1.0f, vitals.MaxHealth),
            hpCol, new ColorRgba8(24, 34, 52, 255));

        // Stamina bar (amber)
        var stmCol = vitals.IsExhausted ? new ColorRgba8(255, 118, 56, 255) : new ColorRgba8(248, 206, 78, 255);
        UiCanvas.DrawText(px0 + 12.0f, py0 + 54.0f, 1.05f, stmCol, $"STM {(int)vitals.Stamina:000}");
        UiCanvas.DrawBar(px0 + 82.0f, py0 + 56.0f, 176.0f, 8.0f, vitals.Stamina / MathF.Max(1.0f, vitals.MaxStamina),
            stmCol, new ColorRgba8(24, 34, 52, 255));

        if (magAmmo >= 0)
        {
            UiCanvas.DrawText(px0 + 12.0f, py0 + 73.0f, 1.15f, new ColorRgba8(226, 236, 250, 255),
                $"AMMO: {magAmmo:00} / {reserveAmmo:000}   [R] Reload");
        }

        // 4. Respawn overlay when downed
        if (vitals.IsDead)
        {
            UiCanvas.DrawPanel(cx - 210.0f, cy - 44.0f, 420.0f, 88.0f,
                new ColorRgba8(48, 8, 12, 230), new ColorRgba8(255, 68, 58, 255), 2.0f);
            UiCanvas.DrawText(cx - 148.0f, cy - 22.0f, 1.75f, new ColorRgba8(255, 224, 218, 255), "CRITICAL DAMAGE");
            UiCanvas.DrawText(cx - 165.0f, cy + 12.0f, 1.25f, new ColorRgba8(245, 210, 205, 255),
                $"Respawning at checkpoint in {MathF.Max(0.0f, vitals.RespawnTimer):0.0}s...");
        }
    }
}
