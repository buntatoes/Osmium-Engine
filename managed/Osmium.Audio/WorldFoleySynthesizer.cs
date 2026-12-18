namespace Osmium.Audio;

/// <summary>
/// Main-engine 48 kHz Stereo lifelike physical acoustics & world ambience synthesizer.
/// Generates realistic weapon acoustics, footsteps, impacts, environmental wind/urban soundscapes,
/// vehicle engines, and orchestral-hybrid cues for any Osmium 3D project.
/// </summary>
public static class WorldFoleySynthesizer
{
    private const int Sr = AcousticDsp.SampleRate;

    /// <summary>Generates a full tactical 3D world audio pack (SFX + ambience + NPC voice barks).</summary>
    public static void GenerateCompleteWorldAudioPack(string audioDir, string filePrefix = "osmium")
    {
        Directory.CreateDirectory(audioDir);

        // Tactical weapons, movement & physics SFX
        GenerateGunshot(Path.Combine(audioDir, $"{filePrefix}_pulse_fire.wav"));
        GenerateRicochet(Path.Combine(audioDir, $"{filePrefix}_ricochet.wav"));
        GenerateExplosion(Path.Combine(audioDir, $"{filePrefix}_shockwave.wav"));
        GenerateFootstep(Path.Combine(audioDir, $"{filePrefix}_step_1.wav"), 0x11A3F201u, 1.00f);
        GenerateFootstep(Path.Combine(audioDir, $"{filePrefix}_step_2.wav"), 0x22B4E309u, 0.94f);
        GenerateJump(Path.Combine(audioDir, $"{filePrefix}_jump.wav"));
        GenerateArmorImpact(Path.Combine(audioDir, $"{filePrefix}_armor_hit.wav"));
        GenerateCrystalChime(Path.Combine(audioDir, $"{filePrefix}_shard_pickup.wav"));
        GenerateUiOpen(Path.Combine(audioDir, $"{filePrefix}_ui_open.wav"));
        GenerateUiClick(Path.Combine(audioDir, $"{filePrefix}_ui_click.wav"));

        // Separate World Ambience, Weather Soundscapes & Vehicle Engine
        GenerateOutdoorWindAmbience(Path.Combine(audioDir, "world_ambience_wind.wav"));
        GenerateCityAmbience(Path.Combine(audioDir, "world_ambience_city.wav"));
        GenerateRainAmbience(Path.Combine(audioDir, "world_ambience_rain.wav"));
        GenerateThunderClap(Path.Combine(audioDir, "world_weather_thunder.wav"));
        GenerateVehicleEngineLoop(Path.Combine(audioDir, "world_vehicle_engine.wav"));
        GenerateCinematicTheme(Path.Combine(audioDir, $"{filePrefix}_theme.wav"));

        // Realistic NPC Voices (Enforcer Baritone + Mercenary Tenor + Tactical Officer)
        VocalTractSynthesizer.SynthesizeLineToWav(
            Path.Combine(audioDir, "voice_enforcer_curious_1.wav"), "Huh? Whos there?", VoiceProfile.EnforcerBaritone);
        VocalTractSynthesizer.SynthesizeLineToWav(
            Path.Combine(audioDir, "voice_enforcer_curious_2.wav"), "Hold on. I heard something.", VoiceProfile.EnforcerBaritone);
        VocalTractSynthesizer.SynthesizeLineToWav(
            Path.Combine(audioDir, "voice_enforcer_search.wav"), "Checking the sector.", VoiceProfile.EnforcerBaritone);
        VocalTractSynthesizer.SynthesizeLineToWav(
            Path.Combine(audioDir, "voice_enforcer_spotted.wav"), "Contact! Target spotted!", VoiceProfile.EnforcerBaritone);
        VocalTractSynthesizer.SynthesizeLineToWav(
            Path.Combine(audioDir, "voice_enforcer_combat.wav"), "Moving in! Open fire!", VoiceProfile.EnforcerBaritone);
        VocalTractSynthesizer.SynthesizeLineToWav(
            Path.Combine(audioDir, "voice_enforcer_lost.wav"), "Lost visual. Stay sharp.", VoiceProfile.EnforcerBaritone);

        VocalTractSynthesizer.SynthesizeLineToWav(
            Path.Combine(audioDir, "voice_mercenary_curious.wav"), "Hey? Did you see that?", VoiceProfile.MercenaryTenor);
        VocalTractSynthesizer.SynthesizeLineToWav(
            Path.Combine(audioDir, "voice_mercenary_search.wav"), "Checking the perimeter.", VoiceProfile.MercenaryTenor);
        VocalTractSynthesizer.SynthesizeLineToWav(
            Path.Combine(audioDir, "voice_mercenary_spotted.wav"), "There they are! Lock on!", VoiceProfile.MercenaryTenor);
        VocalTractSynthesizer.SynthesizeLineToWav(
            Path.Combine(audioDir, "voice_mercenary_flank.wav"), "Flanking around now!", VoiceProfile.MercenaryTenor);
    }

    public static void GenerateGunshot(string path)
    {
        int n = (int)(Sr * 1.45f);
        var l = new float[n];
        var r = new float[n];
        uint seed = 0x5A71D301u;
        SvfFilter crackHp = default, bodyBp = default, tailLp = default, boltBp = default;

        for (int i = 0; i < n; ++i)
        {
            float t = i / (float)Sr;
            float w = AcousticDsp.NextWhite(ref seed);
            float crack = crackHp.ProcessHigh(w, 2400.0f, 0.8f) * MathF.Exp(-t * 145.0f) * 2.1f;
            float chest = MathF.Sin(2.0f * MathF.PI * (128.0f * MathF.Exp(-t * 18.0f) + 38.0f) * t) * MathF.Exp(-t * 24.0f) * 1.35f;
            float muzzle = bodyBp.ProcessBand(w, 560.0f + 900.0f * MathF.Exp(-t * 40.0f), 1.0f) * MathF.Exp(-t * 32.0f) * 1.5f;

            float bolt = 0.0f;
            if (t > 0.032f && t < 0.14f)
            {
                float tb = t - 0.032f;
                bolt = (boltBp.ProcessBand(w, 3400.0f, 3.0f) * 0.45f + MathF.Sin(2.0f * MathF.PI * 2650.0f * tb) * 0.22f) * MathF.Exp(-tb * 48.0f);
            }

            float tail = tailLp.ProcessLow(w, 1650.0f * MathF.Exp(-t * 2.2f) + 260.0f, 0.7f) * MathF.Exp(-t * 4.2f) * 0.38f;
            float s = crack + chest + muzzle + bolt + tail;
            l[i] = s + (t > 0.022f ? tail * 0.16f : 0.0f);
            r[i] = s + (t > 0.031f ? tail * 0.18f : 0.0f);
        }
        AcousticDsp.ApplyOutdoorReverb(l, r, 0.34f, 0.68f);
        AcousticDsp.NormalizeStereo(l, r, 0.92f);
        AcousticDsp.WriteWavStereo16(path, l, r);
    }

    public static void GenerateRicochet(string path)
    {
        int n = (int)(Sr * 0.92f);
        var l = new float[n];
        var r = new float[n];
        uint seed = 0x7711BB99u;
        SvfFilter sparkHp = default;
        float ph1 = 0.0f, ph2 = 0.0f;

        for (int i = 0; i < n; ++i)
        {
            float t = i / (float)Sr;
            float w = AcousticDsp.NextWhite(ref seed);
            float f1 = 2950.0f * MathF.Exp(-t * 3.1f) + 640.0f;
            float f2 = f1 * 1.49f;
            ph1 += 2.0f * MathF.PI * f1 / Sr;
            ph2 += 2.0f * MathF.PI * f2 / Sr;

            float ping = (MathF.Sin(ph1) * 0.58f + MathF.Sin(ph2) * 0.30f) * MathF.Exp(-t * 4.8f);
            float impact = sparkHp.ProcessHigh(w, 3200.0f, 1.4f) * MathF.Exp(-t * 95.0f) * 1.15f;
            float pan = Math.Clamp(t * 2.4f - 0.55f, -0.85f, 0.85f);
            float s = ping + impact;
            l[i] = s * (0.65f - pan * 0.35f);
            r[i] = s * (0.65f + pan * 0.35f);
        }
        AcousticDsp.ApplyOutdoorReverb(l, r, 0.24f, 0.55f);
        AcousticDsp.NormalizeStereo(l, r, 0.88f);
        AcousticDsp.WriteWavStereo16(path, l, r);
    }

    public static void GenerateExplosion(string path)
    {
        int n = (int)(Sr * 2.55f);
        var l = new float[n];
        var r = new float[n];
        uint seed = 0x99F01235u;
        SvfFilter subLp = default, roarLp = default, debrisBp = default;

        for (int i = 0; i < n; ++i)
        {
            float t = i / (float)Sr;
            float w = AcousticDsp.NextWhite(ref seed);
            float sub = MathF.Sin(2.0f * MathF.PI * (64.0f * MathF.Exp(-t * 4.8f) + 22.0f) * t) * MathF.Exp(-t * 2.4f) * 1.75f;
            float boom = subLp.ProcessLow(w, 290.0f * MathF.Exp(-t * 1.5f) + 55.0f, 0.9f) * MathF.Exp(-t * 1.75f) * 1.85f;
            float crack = w * MathF.Exp(-t * 62.0f) * 1.4f;
            float roar = roarLp.ProcessLow(w, 1250.0f * MathF.Exp(-t * 1.8f) + 180.0f, 0.8f) * MathF.Exp(-t * 2.1f) * 0.95f;

            float debL = 0.0f, debR = 0.0f;
            if (t > 0.16f && t < 1.95f)
            {
                float gate = MathF.Max(0.0f, MathF.Sin(t * 26.0f + MathF.Sin(t * 9.0f) * 3.0f) - 0.82f) * 5.0f;
                float d = debrisBp.ProcessBand(w, 1750.0f, 1.5f) * gate * MathF.Exp(-(t - 0.16f) * 1.35f) * 0.42f;
                debL = (i % 2 == 0) ? d : d * 0.45f;
                debR = (i % 2 == 1) ? d : d * 0.45f;
            }

            float core = sub + boom + crack + roar;
            l[i] = core + debL;
            r[i] = core * 0.97f + debR;
        }
        AcousticDsp.ApplyOutdoorReverb(l, r, 0.40f, 0.72f);
        AcousticDsp.NormalizeStereo(l, r, 0.95f);
        AcousticDsp.WriteWavStereo16(path, l, r);
    }

    public static void GenerateFootstep(string path, uint seed, float pitchMul)
    {
        int n = (int)(Sr * 0.25f);
        var l = new float[n];
        var r = new float[n];
        SvfFilter thudLp = default, gritBp = default, toeBp = default;

        for (int i = 0; i < n; ++i)
        {
            float t = i / (float)Sr;
            float w = AcousticDsp.NextWhite(ref seed);
            float heel = (MathF.Sin(2.0f * MathF.PI * 86.0f * pitchMul * t) * 0.65f +
                          thudLp.ProcessLow(w, 260.0f, 0.9f) * 0.85f) * MathF.Exp(-t * 46.0f);
            float grit = gritBp.ProcessBand(w, 2350.0f * pitchMul, 1.3f) * MathF.Exp(-t * 54.0f) * 0.46f;
            float toe = 0.0f;
            if (t > 0.045f)
            {
                float tt = t - 0.045f;
                toe = toeBp.ProcessBand(w, 1050.0f * pitchMul, 1.4f) * MathF.Exp(-tt * 42.0f) * 0.50f;
            }
            float s = heel + grit + toe;
            l[i] = s * 0.98f;
            r[i] = s * 1.02f;
        }
        AcousticDsp.ApplyOutdoorReverb(l, r, 0.14f, 0.42f);
        AcousticDsp.NormalizeStereo(l, r, 0.84f);
        AcousticDsp.WriteWavStereo16(path, l, r);
    }

    public static void GenerateJump(string path)
    {
        int n = (int)(Sr * 0.34f);
        var l = new float[n];
        var r = new float[n];
        uint seed = 0x33A4C501u;
        SvfFilter clothBp = default, pushLp = default;

        for (int i = 0; i < n; ++i)
        {
            float t = i / (float)Sr;
            float w = AcousticDsp.NextWhite(ref seed);
            float push = (MathF.Sin(2.0f * MathF.PI * (96.0f + 58.0f * t) * t) * 0.55f +
                          pushLp.ProcessLow(w, 320.0f, 0.8f) * 0.65f) * MathF.Exp(-t * 28.0f);
            float cloth = clothBp.ProcessBand(w, 1450.0f + 780.0f * t, 1.1f) * MathF.Sin(Math.Clamp(t / 0.25f, 0.0f, 1.0f) * MathF.PI) * 0.44f;
            l[i] = push + cloth * 0.95f;
            r[i] = push + cloth * 1.05f;
        }
        AcousticDsp.ApplyOutdoorReverb(l, r, 0.14f, 0.40f);
        AcousticDsp.NormalizeStereo(l, r, 0.82f);
        AcousticDsp.WriteWavStereo16(path, l, r);
    }

    public static void GenerateArmorImpact(string path)
    {
        int n = (int)(Sr * 0.42f);
        var l = new float[n];
        var r = new float[n];
        uint seed = 0x4488CC11u;
        SvfFilter plateBp = default;

        for (int i = 0; i < n; ++i)
        {
            float t = i / (float)Sr;
            float w = AcousticDsp.NextWhite(ref seed);
            float thud = MathF.Sin(2.0f * MathF.PI * (142.0f * MathF.Exp(-t * 16.0f) + 54.0f) * t) * MathF.Exp(-t * 22.0f) * 1.25f;
            float plate = (plateBp.ProcessBand(w, 2100.0f, 2.2f) * 0.85f +
                           MathF.Sin(2.0f * MathF.PI * 1240.0f * t) * 0.34f * MathF.Exp(-t * 36.0f)) * MathF.Exp(-t * 26.0f);
            float s = thud + plate;
            l[i] = s;
            r[i] = s * 0.96f;
        }
        AcousticDsp.ApplyOutdoorReverb(l, r, 0.22f, 0.50f);
        AcousticDsp.NormalizeStereo(l, r, 0.90f);
        AcousticDsp.WriteWavStereo16(path, l, r);
    }

    public static void GenerateCrystalChime(string path)
    {
        int n = (int)(Sr * 1.15f);
        var l = new float[n];
        var r = new float[n];
        float[] freqs = [880.0f, 1318.5f, 1760.0f, 2637.0f, 3520.0f];

        for (int i = 0; i < n; ++i)
        {
            float t = i / (float)Sr;
            float env = (1.0f - MathF.Exp(-t * 210.0f)) * MathF.Exp(-t * 3.1f);
            float sl = 0.0f, sr = 0.0f;
            for (int k = 0; k < freqs.Length; ++k)
            {
                float amp = MathF.Pow(0.62f, k) * MathF.Exp(-t * (1.8f + k * 0.85f));
                sl += MathF.Sin(2.0f * MathF.PI * freqs[k] * t) * amp;
                sr += MathF.Sin(2.0f * MathF.PI * (freqs[k] * 1.0022f) * t + 0.4f) * amp;
            }
            l[i] = sl * env;
            r[i] = sr * env;
        }
        AcousticDsp.ApplyOutdoorReverb(l, r, 0.34f, 0.65f);
        AcousticDsp.NormalizeStereo(l, r, 0.84f);
        AcousticDsp.WriteWavStereo16(path, l, r);
    }

    public static void GenerateUiOpen(string path)
    {
        int n = (int)(Sr * 0.22f);
        var l = new float[n];
        var r = new float[n];
        for (int i = 0; i < n; ++i)
        {
            float t = i / (float)Sr;
            float env = (1.0f - MathF.Exp(-t * 140.0f)) * MathF.Exp(-t * 16.0f);
            float f = 320.0f + 190.0f * (1.0f - MathF.Exp(-t * 18.0f));
            float s = (MathF.Sin(2.0f * MathF.PI * f * t) * 0.65f + MathF.Sin(2.0f * MathF.PI * f * 1.5f * t) * 0.25f) * env;
            l[i] = s;
            r[i] = s;
        }
        AcousticDsp.NormalizeStereo(l, r, 0.70f);
        AcousticDsp.WriteWavStereo16(path, l, r);
    }

    public static void GenerateUiClick(string path)
    {
        int n = (int)(Sr * 0.075f);
        var l = new float[n];
        var r = new float[n];
        for (int i = 0; i < n; ++i)
        {
            float t = i / (float)Sr;
            float env = MathF.Exp(-t * 82.0f);
            float s = (MathF.Sin(2.0f * MathF.PI * 1120.0f * t) * 0.6f + MathF.Sin(2.0f * MathF.PI * 2240.0f * t) * 0.22f) * env;
            l[i] = s;
            r[i] = s;
        }
        AcousticDsp.NormalizeStereo(l, r, 0.66f);
        AcousticDsp.WriteWavStereo16(path, l, r);
    }

    /// <summary>Seamless 16-second 48 kHz stereo outdoor wind gusts + architectural air space.</summary>
    public static void GenerateOutdoorWindAmbience(string path)
    {
        const float duration = 16.0f;
        int n = (int)(Sr * duration);
        var l = new float[n];
        var r = new float[n];
        uint seedL = 0xAA10F301u, seedR = 0xBB20E419u;
        SvfFilter windL = default, windR = default, whistleL = default, whistleR = default;

        for (int i = 0; i < n; ++i)
        {
            float t = i / (float)Sr;
            float phase = 2.0f * MathF.PI * t / duration;
            float gustL = 0.55f + 0.30f * MathF.Sin(phase * 2.0f) + 0.15f * MathF.Sin(phase * 5.0f + 0.8f);
            float gustR = 0.55f + 0.30f * MathF.Sin(phase * 2.0f + 0.6f) + 0.15f * MathF.Sin(phase * 5.0f + 2.1f);

            float wL = AcousticDsp.NextWhite(ref seedL);
            float wR = AcousticDsp.NextWhite(ref seedR);
            float airL = windL.ProcessBand(wL, 260.0f + 240.0f * gustL, 1.1f) * gustL * 0.65f +
                         whistleL.ProcessBand(wL, 620.0f + 160.0f * gustL, 4.5f) * gustL * 0.12f;
            float airR = windR.ProcessBand(wR, 275.0f + 230.0f * gustR, 1.1f) * gustR * 0.65f +
                         whistleR.ProcessBand(wR, 645.0f + 155.0f * gustR, 4.5f) * gustR * 0.12f;

            l[i] = airL;
            r[i] = airR;
        }

        // Crossfade loop seam cleanly (0.5s overlap)
        ApplySeamlessCrossfade(l, r, (int)(Sr * 0.5f));
        AcousticDsp.NormalizeStereo(l, r, 0.55f);
        AcousticDsp.WriteWavStereo16(path, l, r);
    }

    /// <summary>Seamless 16-second 48 kHz stereo distant city / monolith low atmospheric bed.</summary>
    public static void GenerateCityAmbience(string path)
    {
        const float duration = 16.0f;
        int n = (int)(Sr * duration);
        var l = new float[n];
        var r = new float[n];
        uint seed = 0xCC918273u;
        SvfFilter rumbleL = default, rumbleR = default;

        for (int i = 0; i < n; ++i)
        {
            float t = i / (float)Sr;
            float phase = 2.0f * MathF.PI * t / duration;
            float swell = 0.72f + 0.28f * MathF.Sin(phase * 1.0f + 0.3f);
            float w1 = AcousticDsp.NextWhite(ref seed);
            float w2 = AcousticDsp.NextWhite(ref seed);

            float sub = (MathF.Sin(2.0f * MathF.PI * 52.0f * t) * 0.24f +
                         MathF.Sin(2.0f * MathF.PI * 78.0f * t + 0.4f) * 0.12f) * swell;
            float cityL = rumbleL.ProcessLow(w1, 210.0f, 0.75f) * 0.55f + sub;
            float cityR = rumbleR.ProcessLow(w2, 225.0f, 0.75f) * 0.55f + sub * 0.96f;
            l[i] = cityL;
            r[i] = cityR;
        }
        ApplySeamlessCrossfade(l, r, (int)(Sr * 0.5f));
        AcousticDsp.NormalizeStereo(l, r, 0.52f);
        AcousticDsp.WriteWavStereo16(path, l, r);
    }

    /// <summary>Seamless 12-second 48 kHz stereo rainfall on asphalt + micro-droplet patter.</summary>
    public static void GenerateRainAmbience(string path)
    {
        const float duration = 12.0f;
        int n = (int)(Sr * duration);
        var l = new float[n];
        var r = new float[n];
        uint seedL = 0x51A09C21u, seedR = 0x73B12E45u;
        SvfFilter hissL = default, hissR = default, bodyL = default, bodyR = default, dropL = default, dropR = default;

        for (int i = 0; i < n; ++i)
        {
            float t = i / (float)Sr;
            float swell = 0.85f + 0.15f * MathF.Sin(2.0f * MathF.PI * t / duration * 2.0f);
            float wL = AcousticDsp.NextWhite(ref seedL);
            float wR = AcousticDsp.NextWhite(ref seedR);
            float sprayL = hissL.ProcessBand(wL, 3800.0f, 0.75f) * 0.42f + bodyL.ProcessLow(wL, 1250.0f, 0.7f) * 0.36f;
            float sprayR = hissR.ProcessBand(wR, 3950.0f, 0.75f) * 0.42f + bodyR.ProcessLow(wR, 1200.0f, 0.7f) * 0.36f;

            // Sparse high-frequency puddle droplets
            float pL = (AcousticDsp.NextWhite(ref seedL) > 0.965f) ? dropL.ProcessBand(wL, 2600.0f, 2.8f) * 0.85f : 0.0f;
            float pR = (AcousticDsp.NextWhite(ref seedR) > 0.965f) ? dropR.ProcessBand(wR, 2750.0f, 2.8f) * 0.85f : 0.0f;
            l[i] = (sprayL + pL) * swell;
            r[i] = (sprayR + pR) * swell;
        }
        ApplySeamlessCrossfade(l, r, (int)(Sr * 0.45f));
        AcousticDsp.NormalizeStereo(l, r, 0.56f);
        AcousticDsp.WriteWavStereo16(path, l, r);
    }

    /// <summary>4.5-second 48 kHz stereo rolling distant thunder clap with low sub-rumble decay.</summary>
    public static void GenerateThunderClap(string path)
    {
        const float duration = 4.5f;
        int n = (int)(Sr * duration);
        var l = new float[n];
        var r = new float[n];
        uint seed = 0x9934AB11u;
        SvfFilter crackBp = default, rumbleLpL = default, rumbleLpR = default;

        for (int i = 0; i < n; ++i)
        {
            float t = i / (float)Sr;
            float w = AcousticDsp.NextWhite(ref seed);
            float crack = crackBp.ProcessBand(w, 680.0f, 0.9f) * MathF.Exp(-t * 4.8f) * 1.15f;
            float roll = (0.55f + 0.45f * MathF.Sin(t * 7.5f + MathF.Sin(t * 3.1f) * 2.0f)) * MathF.Exp(-t * 0.78f);
            float lowL = rumbleLpL.ProcessLow(w, 165.0f, 0.8f) * roll * 1.45f;
            float lowR = rumbleLpR.ProcessLow(AcousticDsp.NextWhite(ref seed), 155.0f, 0.8f) * roll * 1.45f;
            float sub = MathF.Sin(2.0f * MathF.PI * (44.0f - 8.0f * Math.Clamp(t / duration, 0.0f, 1.0f)) * t) * MathF.Exp(-t * 1.1f) * 0.42f;
            l[i] = crack + lowL + sub;
            r[i] = crack * 0.92f + lowR + sub;
        }
        AcousticDsp.ApplyOutdoorReverb(l, r, 0.55f, 0.78f);
        AcousticDsp.NormalizeStereo(l, r, 0.90f);
        AcousticDsp.WriteWavStereo16(path, l, r);
    }

    /// <summary>Seamless 4-second 48 kHz stereo realistic sports/interceptor V8-turbine idle rumble.</summary>
    public static void GenerateVehicleEngineLoop(string path)
    {
        const float duration = 4.0f;
        int n = (int)(Sr * duration);
        var l = new float[n];
        var r = new float[n];
        uint seed = 0xDEADBEE1u;
        SvfFilter exhaustLp = default;

        for (int i = 0; i < n; ++i)
        {
            float t = i / (float)Sr;
            float rpmMod = 1.0f + 0.035f * MathF.Sin(2.0f * MathF.PI * t / duration * 2.0f);
            float f = 46.0f * rpmMod;
            float cyl = MathF.Sin(2.0f * MathF.PI * f * t) * 0.55f +
                        MathF.Sin(2.0f * MathF.PI * f * 2.0f * t + 0.3f) * 0.38f +
                        MathF.Sin(2.0f * MathF.PI * f * 3.0f * t + 1.1f) * 0.22f +
                        MathF.Sin(2.0f * MathF.PI * f * 4.0f * t) * 0.14f;
            float pulse = 0.65f + 0.35f * MathF.Sin(2.0f * MathF.PI * 11.5f * t);
            float exh = exhaustLp.ProcessLow(AcousticDsp.NextWhite(ref seed), 320.0f, 1.1f) * 0.36f * pulse;
            float s = AcousticDsp.SoftClip(cyl * pulse + exh, 1.35f);
            l[i] = s * 0.98f;
            r[i] = s * 1.02f;
        }
        ApplySeamlessCrossfade(l, r, (int)(Sr * 0.25f));
        AcousticDsp.NormalizeStereo(l, r, 0.80f);
        AcousticDsp.WriteWavStereo16(path, l, r);
    }

    public static void GenerateCinematicTheme(string path)
    {
        const float duration = 24.0f;
        int n = (int)(Sr * duration);
        var l = new float[n];
        var r = new float[n];
        float[] bassNotes = [73.42f, 58.27f, 65.41f, 55.00f];
        float[][] chords =
        [
            [293.66f, 349.23f, 440.00f, 523.25f],
            [233.08f, 293.66f, 349.23f, 440.00f],
            [261.63f, 329.63f, 392.00f, 523.25f],
            [220.00f, 261.63f, 329.63f, 392.00f],
        ];
        uint seed = 0xC10E5A77u;
        SvfFilter padL = default, padR = default, taikoLp = default;

        for (int i = 0; i < n; ++i)
        {
            float t = i / (float)Sr;
            int bar = (int)(t / 6.0f) % 4;
            float barT = t % 6.0f;
            float swell = MathF.Sin(Math.Clamp(barT / 6.0f, 0.0f, 1.0f) * MathF.PI);
            float vib = 1.0f + 0.0032f * MathF.Sin(2.0f * MathF.PI * 4.8f * t);

            float bf = bassNotes[bar];
            float celloL = 0.0f, celloR = 0.0f;
            for (int h = 1; h <= 4; ++h)
            {
                float ha = 1.0f / (h * 1.15f);
                celloL += MathF.Sin(2.0f * MathF.PI * bf * h * vib * t) * ha;
                celloR += MathF.Sin(2.0f * MathF.PI * bf * h * 1.003f * vib * t + 0.6f) * ha;
            }
            float bEnv = 0.20f + 0.14f * swell;
            celloL *= bEnv;
            celloR *= bEnv;

            float[] ch = chords[bar];
            float strL = 0.0f, strR = 0.0f;
            for (int k = 0; k < ch.Length; ++k)
            {
                float f = ch[k];
                float vL = MathF.Sin(2.0f * MathF.PI * f * vib * t) + 0.35f * MathF.Sin(2.0f * MathF.PI * f * 2.0f * t);
                float vR = MathF.Sin(2.0f * MathF.PI * f * 1.0028f * vib * t + k * 0.7f) + 0.35f * MathF.Sin(2.0f * MathF.PI * f * 2.003f * t);
                float pan = (k / 3.0f) * 2.0f - 1.0f;
                strL += vL * (0.55f - pan * 0.25f);
                strR += vR * (0.55f + pan * 0.25f);
            }
            float padCut = 900.0f + 780.0f * swell;
            strL = padL.ProcessLow(strL, padCut, 0.75f) * (0.09f + 0.06f * swell);
            strR = padR.ProcessLow(strR, padCut, 0.75f) * (0.09f + 0.06f * swell);

            int step = (int)(t * 2.0f);
            float stepT = (t * 2.0f) % 1.0f;
            float pf = ch[step % ch.Length] * ((step % 4 == 3) ? 2.0f : 1.0f);
            float pEnv = (1.0f - MathF.Exp(-stepT * 110.0f)) * MathF.Exp(-stepT * 4.5f) * 0.14f;
            float piano = (MathF.Sin(2.0f * MathF.PI * pf * t) + 0.22f * MathF.Sin(2.0f * MathF.PI * pf * 2.0f * t)) * pEnv;

            float beatT = t % 1.5f;
            float w = AcousticDsp.NextWhite(ref seed);
            float taiko = (MathF.Sin(2.0f * MathF.PI * (64.0f * MathF.Exp(-beatT * 12.0f) + 42.0f) * beatT) +
                           taikoLp.ProcessLow(w, 160.0f, 0.8f) * 0.4f) * MathF.Exp(-beatT * 7.5f) * 0.20f;

            float fade = Math.Clamp(t * 2.0f, 0.0f, 1.0f) * Math.Clamp((duration - t) * 2.0f, 0.0f, 1.0f);
            l[i] = (celloL + strL + piano * 0.85f + taiko) * fade;
            r[i] = (celloR + strR + piano * 1.15f + taiko) * fade;
        }
        AcousticDsp.ApplyOutdoorReverb(l, r, 0.34f, 0.68f);
        AcousticDsp.NormalizeStereo(l, r, 0.80f);
        AcousticDsp.WriteWavStereo16(path, l, r);
    }

    private static void ApplySeamlessCrossfade(float[] l, float[] r, int fadeSamples)
    {
        int n = l.Length;
        int f = Math.Min(fadeSamples, n / 4);
        for (int i = 0; i < f; ++i)
        {
            float a = i / (float)f;
            int tail = n - f + i;
            l[i] = l[i] * a + l[tail] * (1.0f - a);
            r[i] = r[i] * a + r[tail] * (1.0f - a);
        }
    }
}
