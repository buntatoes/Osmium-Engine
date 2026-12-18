using System.Buffers.Binary;
using System.Text;

namespace Osmium.Audio;

/// <summary>
/// Shared 48 kHz Stereo physical acoustics DSP foundation for Osmium.Audio.
/// Matches Osmium Engine's native WASAPI output format (48,000 Hz, 2-channel PCM16).
/// </summary>
public static class AcousticDsp
{
    public const int SampleRate = 48000;
    public const int Channels = 2;

    public static float NextWhite(ref uint seed)
    {
        seed ^= seed << 13;
        seed ^= seed >> 17;
        seed ^= seed << 5;
        return ((seed & 0xFFFFFFu) / 8388608.0f) - 1.0f;
    }

    public static float SoftClip(float x, float drive = 1.0f)
    {
        float y = x * drive;
        return MathF.Tanh(y);
    }

    public static void NormalizeStereo(float[] left, float[] right, float targetPeak = 0.90f)
    {
        float peak = 0.0001f;
        for (int i = 0; i < left.Length; ++i)
        {
            float a = MathF.Abs(left[i]);
            float b = MathF.Abs(right[i]);
            if (a > peak) peak = a;
            if (b > peak) peak = b;
        }
        float scale = targetPeak / peak;
        for (int i = 0; i < left.Length; ++i)
        {
            left[i] = SoftClip(left[i] * scale, 1.05f);
            right[i] = SoftClip(right[i] * scale, 1.05f);
        }
    }

    public static void ApplyOutdoorReverb(float[] left, float[] right, float wet, float decay)
    {
        int n = left.Length;
        int[] dL = [1493, 1987, 2539, 3181];
        int[] dR = [1553, 2053, 2617, 3251];
        var combsL = dL.Select(d => new float[d]).ToArray();
        var combsR = dR.Select(d => new float[d]).ToArray();
        var idxL = new int[4];
        var idxR = new int[4];
        var lpL = new float[4];
        var lpR = new float[4];

        for (int i = 0; i < n; ++i)
        {
            float inL = left[i];
            float inR = right[i];
            float sumL = 0.0f;
            float sumR = 0.0f;
            for (int c = 0; c < 4; ++c)
            {
                float oL = combsL[c][idxL[c]];
                float oR = combsR[c][idxR[c]];
                lpL[c] = lpL[c] * 0.42f + oL * 0.58f;
                lpR[c] = lpR[c] * 0.42f + oR * 0.58f;
                combsL[c][idxL[c]] = inL + lpL[c] * decay;
                combsR[c][idxR[c]] = inR + lpR[c] * decay;
                idxL[c] = (idxL[c] + 1) % combsL[c].Length;
                idxR[c] = (idxR[c] + 1) % combsR[c].Length;
                sumL += oL * 0.25f;
                sumR += oR * 0.25f;
            }
            left[i] = inL * (1.0f - wet * 0.32f) + (sumL * 0.78f + sumR * 0.22f) * wet;
            right[i] = inR * (1.0f - wet * 0.32f) + (sumR * 0.78f + sumL * 0.22f) * wet;
        }
    }

    public static void WriteWavStereo16(string path, float[] left, float[] right)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        int frames = Math.Min(left.Length, right.Length);
        int dataBytes = frames * Channels * 2;
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);

        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataBytes);
        bw.Write(Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write((short)Channels);
        bw.Write(SampleRate);
        bw.Write(SampleRate * Channels * 2);
        bw.Write((short)(Channels * 2));
        bw.Write((short)16);
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataBytes);

        byte[] pcm = new byte[dataBytes];
        for (int i = 0; i < frames; ++i)
        {
            short sL = (short)Math.Clamp((int)(Math.Clamp(left[i], -1.0f, 1.0f) * 32767.0f), -32768, 32767);
            short sR = (short)Math.Clamp((int)(Math.Clamp(right[i], -1.0f, 1.0f) * 32767.0f), -32768, 32767);
            int o = i * 4;
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(o, 2), sL);
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(o + 2, 2), sR);
        }
        bw.Write(pcm);
    }
}

public struct SvfFilter
{
    private float _low;
    private float _band;

    public float ProcessLow(float input, float cutoffHz, float q = 0.75f)
    {
        float f = Math.Clamp(2.0f * MathF.Sin(MathF.PI * Math.Clamp(cutoffHz, 20.0f, 20000.0f) / AcousticDsp.SampleRate), 0.001f, 0.92f);
        float damp = Math.Clamp(1.0f / MathF.Max(0.5f, q), 0.08f, 1.9f);
        float high = input - _low - damp * _band;
        _band += f * high;
        _low += f * _band;
        return _low;
    }

    public float ProcessBand(float input, float cutoffHz, float q = 1.4f)
    {
        float f = Math.Clamp(2.0f * MathF.Sin(MathF.PI * Math.Clamp(cutoffHz, 20.0f, 20000.0f) / AcousticDsp.SampleRate), 0.001f, 0.92f);
        float damp = Math.Clamp(1.0f / MathF.Max(0.5f, q), 0.05f, 1.9f);
        float high = input - _low - damp * _band;
        _band += f * high;
        _low += f * _band;
        return _band;
    }

    public float ProcessHigh(float input, float cutoffHz, float q = 0.75f)
    {
        float f = Math.Clamp(2.0f * MathF.Sin(MathF.PI * Math.Clamp(cutoffHz, 20.0f, 20000.0f) / AcousticDsp.SampleRate), 0.001f, 0.92f);
        float damp = Math.Clamp(1.0f / MathF.Max(0.5f, q), 0.08f, 1.9f);
        float high = input - _low - damp * _band;
        _band += f * high;
        _low += f * _band;
        return high;
    }
}

/// <summary>
/// 2nd-order digital Klatt formant resonator (pole pair) for human vocal tract modeling.
/// </summary>
public struct FormantResonator
{
    private float _y1;
    private float _y2;

    public float Process(float input, float freqHz, float bandwidthHz)
    {
        float f = Math.Clamp(freqHz, 80.0f, 12000.0f);
        float bw = Math.Clamp(bandwidthHz, 35.0f, 2500.0f);
        float r = MathF.Exp(-MathF.PI * bw / AcousticDsp.SampleRate);
        float a2 = -r * r;
        float a1 = 2.0f * r * MathF.Cos(2.0f * MathF.PI * f / AcousticDsp.SampleRate);
        float gain = 1.0f - a1 - a2;
        float y = gain * input + a1 * _y1 + a2 * _y2;
        _y2 = _y1;
        _y1 = y;
        return y;
    }
}
