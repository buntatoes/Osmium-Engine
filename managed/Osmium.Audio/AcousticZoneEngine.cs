using Osmium.Sdk;

namespace Osmium.Audio;

public enum AcousticZonePreset
{
    OpenStreet = 0,
    NarrowAlley = 1,
    InteriorRoom = 2,
    ConcreteTunnel = 3,
    Underpass = 4,
}

public sealed class AcousticZoneVolume
{
    public string Name { get; }
    public Vec3d Center { get; }
    public Vec3 HalfExtents { get; }
    public AcousticZonePreset Preset { get; }
    public float BlendMarginMeters { get; }
    public int Priority { get; }

    public AcousticZoneVolume(
        string name,
        Vec3d center,
        Vec3 halfExtents,
        AcousticZonePreset preset,
        float blendMarginMeters = 2.5f,
        int priority = 1)
    {
        Name = name;
        Center = center;
        HalfExtents = halfExtents;
        Preset = preset;
        BlendMarginMeters = MathF.Max(0.25f, blendMarginMeters);
        Priority = priority;
    }

    public float EvaluateWeight(Vec3d listenerPos)
    {
        double dx = Math.Max(0.0, Math.Abs(listenerPos.X - Center.X) - HalfExtents.X);
        double dy = Math.Max(0.0, Math.Abs(listenerPos.Y - Center.Y) - HalfExtents.Y);
        double dz = Math.Max(0.0, Math.Abs(listenerPos.Z - Center.Z) - HalfExtents.Z);
        double dist = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        if (dist <= 0.0) return 1.0f;
        if (dist >= BlendMarginMeters) return 0.0f;
        float t = 1.0f - (float)(dist / BlendMarginMeters);
        return t * t * (3.0f - 2.0f * t);
    }
}

public readonly record struct AcousticListenerSnapshot(
    AcousticZonePreset DominantPreset,
    float ReverbWetness,
    float IndoorMuffling,
    float OutdoorExposure,
    float RainBedGain,
    float WindBedGain);

/// <summary>
/// General-purpose Osmium.Audio 3D Spatial Acoustic Zone & Dynamic Weather Soundscape Engine.
/// Smoothly blends outdoor/alley/interior/tunnel acoustic properties and modulates weather ambience
/// (rain patter, indoor rain muffling, wind gusts, and distant thunder claps) in real time.
/// </summary>
public static class AcousticZoneEngine
{
    private static readonly List<AcousticZoneVolume> _zones = new();
    private static readonly Random _rng = new(4242);

    private static uint _rainVoiceId;
    private static uint _thunderClipId;
    private static float _thunderCooldownSec = 6.0f;
    private static AcousticListenerSnapshot _snapshot = new(AcousticZonePreset.OpenStreet, 0.22f, 0.0f, 1.0f, 0.0f, 0.24f);

    public static AcousticListenerSnapshot CurrentSnapshot => _snapshot;
    public static int ZoneCount => _zones.Count;

    public static void Reset()
    {
        StopWeatherBeds();
        _zones.Clear();
        _thunderClipId = 0u;
        _thunderCooldownSec = 6.0f;
        _snapshot = new(AcousticZonePreset.OpenStreet, 0.22f, 0.0f, 1.0f, 0.0f, 0.24f);
    }

    public static void AddZone(AcousticZoneVolume zone) => _zones.Add(zone);

    public static void ConfigureWeatherAudio(uint rainLoopClipId, uint thunderClipId)
    {
        StopWeatherBeds();
        _thunderClipId = thunderClipId;
        if (rainLoopClipId != 0 && World.IsBound)
        {
            _rainVoiceId = Osmium.Sdk.Audio.PlaySound(rainLoopClipId, 0.01f, 0.0f, loop: true, bus: AudioBusId.Sfx);
        }
    }

    public static void StopWeatherBeds()
    {
        if (_rainVoiceId != 0 && World.IsBound)
        {
            World.StopSound(_rainVoiceId);
        }
        _rainVoiceId = 0u;
    }

    public static AcousticListenerSnapshot EvaluateAt(Vec3d listenerPos, WeatherKind3D weather, float weatherIntensity)
    {
        AcousticZonePreset dominant = AcousticZonePreset.OpenStreet;
        int bestPrio = int.MinValue;
        float bestW = 0.0f;

        float reverb = 0.22f;
        float muffling = 0.0f;
        float outdoor = 1.0f;

        for (int i = 0; i < _zones.Count; ++i)
        {
            var z = _zones[i];
            float w = z.EvaluateWeight(listenerPos);
            if (w <= 0.001f) continue;

            (float zr, float zm, float zo) = GetPresetParams(z.Preset);
            reverb = reverb + (zr - reverb) * w;
            muffling = muffling + (zm - muffling) * w;
            outdoor = outdoor + (zo - outdoor) * w;

            if (z.Priority > bestPrio || (z.Priority == bestPrio && w > bestW))
            {
                bestPrio = z.Priority;
                bestW = w;
                dominant = z.Preset;
            }
        }

        float wInt = Math.Clamp(weatherIntensity, 0.0f, 1.0f);
        float rainGain = weather == WeatherKind3D.Rain
            ? wInt * (0.14f + 0.48f * outdoor)
            : 0.0f;
        float windGain = (0.12f + (weather is WeatherKind3D.Rain or WeatherKind3D.Snow or WeatherKind3D.Overcast ? 0.22f * wInt : 0.08f))
                         * (0.25f + 0.75f * outdoor);

        return new AcousticListenerSnapshot(dominant, reverb, muffling, outdoor, rainGain, windGain);
    }

    public static void Tick(float dt, Vec3d listenerPos, WeatherKind3D weather, float weatherIntensity)
    {
        _snapshot = EvaluateAt(listenerPos, weather, weatherIntensity);

        if (_rainVoiceId != 0 && World.IsBound)
        {
            World.UpdateVoice(_rainVoiceId, Math.Clamp(_snapshot.RainBedGain, 0.001f, 0.85f), 0.0f);
        }

        if (weather == WeatherKind3D.Rain && weatherIntensity >= 0.45f && _thunderClipId != 0 && World.IsBound)
        {
            _thunderCooldownSec -= dt;
            if (_thunderCooldownSec <= 0.0f)
            {
                float pan = (float)(_rng.NextDouble() * 1.4 - 0.7);
                float vol = Math.Clamp((0.32f + 0.42f * weatherIntensity) * (0.45f + 0.55f * _snapshot.OutdoorExposure), 0.12f, 0.88f);
                Osmium.Sdk.Audio.PlaySound(_thunderClipId, vol, pan, loop: false, bus: AudioBusId.Sfx);
                _thunderCooldownSec = 11.0f + (float)_rng.NextDouble() * 14.0f;
            }
        }
    }

    private static (float Reverb, float Muffling, float OutdoorExposure) GetPresetParams(AcousticZonePreset preset) => preset switch
    {
        AcousticZonePreset.NarrowAlley => (0.46f, 0.14f, 0.78f),
        AcousticZonePreset.InteriorRoom => (0.34f, 0.68f, 0.18f),
        AcousticZonePreset.ConcreteTunnel => (0.82f, 0.42f, 0.26f),
        AcousticZonePreset.Underpass => (0.68f, 0.30f, 0.45f),
        _ => (0.22f, 0.0f, 1.0f),
    };
}
