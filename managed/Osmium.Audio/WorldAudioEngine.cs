using System.Buffers.Binary;
using Osmium.Sdk;

namespace Osmium.Audio;

public readonly record struct WorldSoundEvent(
    Vec3d Origin,
    float AudibleRadius,
    float AiLoudness,
    string KindTag,
    ulong SourceEntityId);

/// <summary>
/// Dedicated Osmium Engine 3D World Audio, Environmental Ambience, Acoustic Occlusion,
/// Real-Time Lip-Sync Envelope Extractor, and NPC Voice Director subsystem.
/// </summary>
public static class WorldAudioEngine
{
    private readonly record struct VoiceEntry(uint ClipId, string Subtitle);
    private sealed class ActiveSpeechState
    {
        public uint ClipId;
        public float ElapsedSec;
        public float DurationSec;
    }

    private const float EnvelopeRateHz = 60.0f;

    private static readonly Dictionary<string, List<VoiceEntry>> _voiceBanks = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<uint, float[]> _clipEnvelopes = new();
    private static readonly Dictionary<ulong, ActiveSpeechState> _npcSpeech = new();
    private static readonly Dictionary<ulong, float> _npcCooldowns = new();
    private static readonly List<uint> _ambienceVoices = new();
    private static readonly Random _rng = new(1337);

    private static float _globalVoiceCooldown;
    private static int _activeVoicePriority;
    private static float _subtitleTimer;
    private static string _activeSpeaker = string.Empty;
    private static string _activeSubtitle = string.Empty;

    /// <summary>
    /// Hooked by games or Osmium.Ai to propagate every physical world sound directly into NPC hearing.
    /// </summary>
    public static event Action<WorldSoundEvent>? OnWorldSoundEmitted;

    public static string ActiveSpeaker => _activeSpeaker;
    public static string ActiveSubtitle => _activeSubtitle;
    public static float SubtitleTimer => _subtitleTimer;
    public static bool HasActiveSubtitle => _subtitleTimer > 0.0f && !string.IsNullOrEmpty(_activeSubtitle);

    public static void Reset()
    {
        StopWorldAmbience();
        _voiceBanks.Clear();
        _clipEnvelopes.Clear();
        _npcSpeech.Clear();
        _npcCooldowns.Clear();
        _globalVoiceCooldown = 0.0f;
        _activeVoicePriority = 0;
        _subtitleTimer = 0.0f;
        _activeSpeaker = string.Empty;
        _activeSubtitle = string.Empty;
    }

    public static uint LoadClipFromAsset(string relPath)
    {
        if (string.IsNullOrWhiteSpace(relPath)) return 0u;
        string exeDir = Path.GetDirectoryName(Environment.ProcessPath) ?? Directory.GetCurrentDirectory();
        string c1 = Path.Combine(exeDir, relPath);
        string? resolved = File.Exists(c1) ? c1 : null;
        if (resolved == null)
        {
            string c2 = Path.Combine(Directory.GetCurrentDirectory(), relPath);
            if (File.Exists(c2)) resolved = c2;
        }
        if (resolved == null) return 0u;

        uint clipId = Osmium.Sdk.Audio.LoadWav(resolved);
        if (clipId != 0 && !_clipEnvelopes.ContainsKey(clipId))
        {
            float[] env = ExtractWavEnvelope60Hz(resolved);
            if (env.Length > 0) _clipEnvelopes[clipId] = env;
        }
        return clipId;
    }

    /// <summary>
    /// Extracts a 60 Hz normalized RMS amplitude envelope from a 16-bit PCM WAV file for real-time lip-sync.
    /// </summary>
    public static float[] ExtractWavEnvelope60Hz(string wavPath)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(wavPath);
            if (bytes.Length < 44) return Array.Empty<float>();
            int channels = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(22, 2));
            int sampleRate = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(24, 4));
            int bitsPerSample = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(34, 2));
            if (channels <= 0 || sampleRate <= 0 || bitsPerSample != 16) return Array.Empty<float>();

            // Locate "data" chunk cleanly
            int offset = 12;
            int dataOffset = -1;
            int dataBytes = 0;
            while (offset + 8 <= bytes.Length)
            {
                bool isData = bytes[offset] == 'd' && bytes[offset + 1] == 'a' && bytes[offset + 2] == 't' && bytes[offset + 3] == 'a';
                int chunkLen = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset + 4, 4));
                if (isData)
                {
                    dataOffset = offset + 8;
                    dataBytes = Math.Min(chunkLen, bytes.Length - dataOffset);
                    break;
                }
                offset += 8 + Math.Max(0, chunkLen) + (chunkLen & 1);
            }
            if (dataOffset < 0 || dataBytes < 4) return Array.Empty<float>();

            int frameBytes = channels * 2;
            int totalFrames = dataBytes / frameBytes;
            int framesPerBin = Math.Max(1, (int)(sampleRate / EnvelopeRateHz));
            int binCount = Math.Max(1, (totalFrames + framesPerBin - 1) / framesPerBin);
            var env = new float[binCount];
            float peak = 0.001f;

            for (int b = 0; b < binCount; ++b)
            {
                int fStart = b * framesPerBin;
                int fEnd = Math.Min(totalFrames, fStart + framesPerBin);
                double sumSq = 0.0;
                int cnt = 0;
                for (int f = fStart; f < fEnd; f += 2)
                {
                    int p = dataOffset + f * frameBytes;
                    short s = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(p, 2));
                    float nf = s / 32768.0f;
                    sumSq += nf * nf;
                    cnt++;
                }
                float rms = cnt > 0 ? (float)Math.Sqrt(sumSq / cnt) : 0.0f;
                env[b] = rms;
                if (rms > peak) peak = rms;
            }

            // Normalize + lightly smooth syllabic envelope
            float inv = 1.0f / peak;
            float prev = 0.0f;
            for (int b = 0; b < binCount; ++b)
            {
                float norm = Math.Clamp(MathF.Pow(env[b] * inv, 0.72f), 0.0f, 1.0f);
                prev = prev * 0.35f + norm * 0.65f;
                env[b] = prev;
            }
            return env;
        }
        catch
        {
            return Array.Empty<float>();
        }
    }

    /// <summary>
    /// Returns the real-time normalized speech jaw/lip-sync amplitude [0..1] for a speaking NPC.
    /// </summary>
    public static float GetSpeechAmplitude(ulong npcEntityId)
    {
        if (!_npcSpeech.TryGetValue(npcEntityId, out var st)) return 0.0f;
        if (!_clipEnvelopes.TryGetValue(st.ClipId, out var env) || env.Length == 0)
        {
            // Smooth syllabic fallback if envelope was not pre-extracted
            return st.ElapsedSec < st.DurationSec
                ? 0.45f + 0.45f * MathF.Abs(MathF.Sin(st.ElapsedSec * 22.0f))
                : 0.0f;
        }
        int idx = (int)(st.ElapsedSec * EnvelopeRateHz);
        if (idx < 0 || idx >= env.Length) return 0.0f;
        return env[idx];
    }

    public static bool IsNpcSpeaking(ulong npcEntityId) => _npcSpeech.ContainsKey(npcEntityId);

    public static void StartWorldAmbience(uint windClipId, uint cityClipId, float windVolume = 0.24f, float cityVolume = 0.20f)
    {
        StopWorldAmbience();
        if (windClipId != 0)
        {
            uint v = Osmium.Sdk.Audio.PlaySound(windClipId, windVolume, 0.0f, loop: true, bus: AudioBusId.Sfx);
            if (v != 0) _ambienceVoices.Add(v);
        }
        if (cityClipId != 0)
        {
            uint v = Osmium.Sdk.Audio.PlaySound(cityClipId, cityVolume, 0.0f, loop: true, bus: AudioBusId.Sfx);
            if (v != 0) _ambienceVoices.Add(v);
        }
    }

    public static void StopWorldAmbience()
    {
        for (int i = 0; i < _ambienceVoices.Count; ++i)
        {
            World.StopSound(_ambienceVoices[i]);
        }
        _ambienceVoices.Clear();
    }

    public static void RegisterVoiceLine(string archetypeKey, string stateTag, uint clipId, string subtitle)
    {
        if (clipId == 0) return;
        string key = $"{archetypeKey}:{stateTag}";
        if (!_voiceBanks.TryGetValue(key, out var list))
        {
            list = new List<VoiceEntry>();
            _voiceBanks[key] = list;
        }
        list.Add(new VoiceEntry(clipId, subtitle));
    }

    public static void Tick(float dt)
    {
        if (dt <= 0.0f) return;
        if (_globalVoiceCooldown > 0.0f)
        {
            _globalVoiceCooldown = MathF.Max(0.0f, _globalVoiceCooldown - dt);
            if (_globalVoiceCooldown <= 0.0f) _activeVoicePriority = 0;
        }
        if (_subtitleTimer > 0.0f)
        {
            _subtitleTimer = MathF.Max(0.0f, _subtitleTimer - dt);
            if (_subtitleTimer <= 0.0f)
            {
                _activeSpeaker = string.Empty;
                _activeSubtitle = string.Empty;
            }
        }
        if (_npcCooldowns.Count > 0)
        {
            var keys = _npcCooldowns.Keys.ToArray();
            foreach (ulong k in keys)
            {
                float rem = _npcCooldowns[k] - dt;
                if (rem <= 0.0f) _npcCooldowns.Remove(k);
                else _npcCooldowns[k] = rem;
            }
        }
        if (_npcSpeech.Count > 0)
        {
            var skeys = _npcSpeech.Keys.ToArray();
            foreach (ulong k in skeys)
            {
                var st = _npcSpeech[k];
                st.ElapsedSec += dt;
                if (st.ElapsedSec >= st.DurationSec) _npcSpeech.Remove(k);
            }
        }
    }

    /// <summary>
    /// Computes physical 3D stereo attenuation, azimuth pan, and optional wall occlusion against Camera3D.
    /// </summary>
    public static uint Play3D(
        uint clipId,
        Vec3d worldPos,
        float baseVolume = 0.85f,
        float maxDistance = 38.0f,
        AudioBusId bus = AudioBusId.Sfx,
        bool occlusionCheck = true,
        ulong ignoreEntityId = 0)
    {
        if (clipId == 0 || !World.IsBound) return 0u;
        var cam = World.GetCamera3D();
        Vec3d delta = worldPos - cam.Position;
        float dist = (float)Math.Sqrt(delta.X * delta.X + delta.Y * delta.Y + delta.Z * delta.Z);
        if (dist >= maxDistance) return 0u;

        float norm = Math.Clamp(dist / MathF.Max(1.0f, maxDistance), 0.0f, 1.0f);
        float atten = 1.0f / (1.0f + norm * norm * 6.5f) * (1.0f - norm * 0.45f);

        if (occlusionCheck && dist > 2.0f)
        {
            Vec3 dir = new((float)(delta.X / dist), (float)(delta.Y / dist), (float)(delta.Z / dist));
            if (Physics3D.Raycast(cam.Position + dir * 0.4f, dir, dist - 0.7f, out RaycastHit3D hit) &&
                hit.Hit != 0 && hit.Entity != ignoreEntityId)
            {
                atten *= 0.52f;
            }
        }

        Vec3 right = new(MathF.Cos(cam.YawRad), 0.0f, MathF.Sin(cam.YawRad));
        float pan = 0.0f;
        if (dist > 0.25f)
        {
            float nx = (float)(delta.X / dist);
            float nz = (float)(delta.Z / dist);
            pan = Math.Clamp((nx * right.X + nz * right.Z) * 0.88f, -0.92f, 0.92f);
        }

        float finalVol = Math.Clamp(baseVolume * atten, 0.02f, 1.0f);
        return Osmium.Sdk.Audio.PlaySound(clipId, finalVol, pan, loop: false, bus: bus);
    }

    public static uint EmitWorldSound(
        uint clipId,
        Vec3d origin,
        float baseVolume,
        float audibleRadius,
        float aiLoudness,
        string kindTag,
        ulong sourceEntityId = 0,
        AudioBusId bus = AudioBusId.Sfx,
        bool occlusionCheck = true)
    {
        uint voice = clipId != 0
            ? Play3D(clipId, origin, baseVolume, MathF.Max(audibleRadius * 1.35f, 28.0f), bus, occlusionCheck, sourceEntityId)
            : 0u;

        OnWorldSoundEmitted?.Invoke(new WorldSoundEvent(origin, audibleRadius, aiLoudness, kindTag, sourceEntityId));
        return voice;
    }

    public static bool SpeakNpcBark(
        ulong npcEntityId,
        string speakerName,
        string archetypeKey,
        string stateTag,
        Vec3d npcPos,
        int priority = 1,
        float npcCooldownSec = 3.2f)
    {
        if (priority <= _activeVoicePriority && _globalVoiceCooldown > 0.0f) return false;
        if (_npcCooldowns.TryGetValue(npcEntityId, out float rem) && rem > 0.0f && priority < 3) return false;

        string key = $"{archetypeKey}:{stateTag}";
        if (!_voiceBanks.TryGetValue(key, out var entries) || entries.Count == 0) return false;

        var chosen = entries[_rng.Next(entries.Count)];
        Play3D(chosen.ClipId, npcPos + new Vec3d(0.0, 0.65, 0.0), baseVolume: 0.96f, maxDistance: 44.0f,
            bus: AudioBusId.Sfx, occlusionCheck: true, ignoreEntityId: npcEntityId);

        float dur = _clipEnvelopes.TryGetValue(chosen.ClipId, out var env) && env.Length > 0
            ? (env.Length / EnvelopeRateHz)
            : 1.85f;
        _npcSpeech[npcEntityId] = new ActiveSpeechState { ClipId = chosen.ClipId, ElapsedSec = 0.0f, DurationSec = dur };

        _npcCooldowns[npcEntityId] = npcCooldownSec;
        _globalVoiceCooldown = priority >= 3 ? 1.35f : 1.85f;
        _activeVoicePriority = priority;
        _activeSpeaker = speakerName;
        _activeSubtitle = chosen.Subtitle;
        _subtitleTimer = MathF.Max(2.6f, dur + 0.9f);

        OnWorldSoundEmitted?.Invoke(new WorldSoundEvent(npcPos, 18.0f, 0.25f, "VoiceCallout", npcEntityId));
        return true;
    }

    public static void DrawActiveSubtitleHud(float viewportW, float viewportH)
    {
        if (!HasActiveSubtitle || !World.IsBound) return;
        string line = $"{_activeSpeaker}: \"{_activeSubtitle}\"";
        float w = Math.Clamp(line.Length * 9.2f + 36.0f, 260.0f, MathF.Min(680.0f, viewportW - 40.0f));
        float x = (viewportW - w) * 0.5f;
        float y = viewportH - 76.0f;
        UiCanvas.DrawPanel(x, y, w, 34.0f,
            new ColorRgba8(8, 12, 22, 212), new ColorRgba8(98, 222, 255, 200), 1.5f);
        UiCanvas.DrawText(x + 16.0f, y + 10.0f, 1.25f, new ColorRgba8(245, 250, 255, 255), line);
    }
}
