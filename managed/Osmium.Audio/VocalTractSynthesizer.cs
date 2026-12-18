namespace Osmium.Audio;

public sealed record VoiceProfile(
    string Name,
    float BasePitchHz,
    float VocalTractScale,
    float Breathiness,
    float Grit,
    float SpeechRate,
    bool UseRadioFilter,
    float ReverbWet,
    uint Seed)
{
    /// <summary>Deep authoritative armored sentinel voice with subtle helmet comms resonance.</summary>
    public static VoiceProfile EnforcerBaritone => new(
        "Enforcer", BasePitchHz: 104.0f, VocalTractScale: 0.91f, Breathiness: 0.14f, Grit: 0.24f,
        SpeechRate: 1.02f, UseRadioFilter: true, ReverbWet: 0.16f, Seed: 0x51A2B311u);

    /// <summary>Agile mid-baritone tactical scout / mercenary voice (unmasked outdoor acoustics).</summary>
    public static VoiceProfile MercenaryTenor => new(
        "Mercenary", BasePitchHz: 132.0f, VocalTractScale: 1.00f, Breathiness: 0.18f, Grit: 0.14f,
        SpeechRate: 1.12f, UseRadioFilter: false, ReverbWet: 0.20f, Seed: 0x79C4D123u);

    /// <summary>Crisp alto tactical officer / commander voice.</summary>
    public static VoiceProfile TacticalOfficerAlto => new(
        "Officer", BasePitchHz: 196.0f, VocalTractScale: 1.16f, Breathiness: 0.22f, Grit: 0.06f,
        SpeechRate: 1.08f, UseRadioFilter: false, ReverbWet: 0.18f, Seed: 0x9E21F447u);

    /// <summary>Tactical radio dispatch voice with tight VHF comms compression and squelch.</summary>
    public static VoiceProfile RadioDispatch => new(
        "Dispatch", BasePitchHz: 168.0f, VocalTractScale: 1.11f, Breathiness: 0.12f, Grit: 0.10f,
        SpeechRate: 1.10f, UseRadioFilter: true, ReverbWet: 0.08f, Seed: 0x33A8E771u);
}

/// <summary>
/// Clean-room 48 kHz Stereo Physical Vocal-Tract & Glottal-Pulse Voice Synthesis Engine.
/// Uses a Rosenberg/LF-inspired glottal wave with organic pitch jitter/shimmer, subglottal
/// aspiration breath, plosive stop closures + VOT bursts, fricative noise shaping, and a
/// 5-formant co-articulated vocal tract resonator bank (F1..F5) to synthesize lifelike
/// human speech barks for NPCs and world radio comms.
/// </summary>
public static class VocalTractSynthesizer
{
    private readonly record struct PhonemeSpec(
        float F1, float F2, float F3, float F4, float F5,
        float B1, float B2, float B3,
        float Voicing, float Aspiration, float Frication, float FricFreqHz,
        float DurationMs, bool IsPlosive, bool IsPause);

    private readonly record struct TimedPhoneme(PhonemeSpec Spec, float StartSec, float EndSec, float Stress);

    private static readonly Dictionary<string, PhonemeSpec> Phonemes = new(StringComparer.OrdinalIgnoreCase)
    {
        // Vowels & diphthongs
        ["AA"] = new(730, 1090, 2440, 3400, 4450, 90, 110, 170, 1.00f, 0.08f, 0.00f, 3500, 118, false, false), // father / contact
        ["AE"] = new(660, 1720, 2410, 3500, 4500, 85, 115, 165, 1.00f, 0.08f, 0.00f, 3500, 112, false, false), // that / flank
        ["AH"] = new(600, 1190, 2390, 3380, 4400, 80, 105, 160, 1.00f, 0.09f, 0.00f, 3500, 92,  false, false), // huh / something
        ["AO"] = new(570, 840,  2410, 3350, 4380, 85, 100, 160, 1.00f, 0.08f, 0.00f, 3400, 115, false, false), // all / lost
        ["EH"] = new(530, 1840, 2480, 3520, 4520, 75, 105, 165, 1.00f, 0.08f, 0.00f, 3600, 102, false, false), // sector / there
        ["ER"] = new(490, 1350, 1690, 3300, 4350, 75, 105, 140, 1.00f, 0.09f, 0.00f, 3200, 115, false, false), // heard / sector
        ["EY"] = new(440, 2120, 2680, 3580, 4580, 70, 105, 170, 1.00f, 0.07f, 0.00f, 3600, 124, false, false), // stay / hey
        ["IH"] = new(390, 1990, 2550, 3550, 4560, 68, 100, 165, 1.00f, 0.08f, 0.00f, 3600, 86,  false, false), // in / visual
        ["IY"] = new(275, 2290, 3010, 3720, 4700, 62, 95,  175, 1.00f, 0.07f, 0.00f, 3800, 114, false, false), // see / moving
        ["OW"] = new(460, 890,  2420, 3360, 4420, 78, 98,  160, 1.00f, 0.08f, 0.00f, 3200, 122, false, false), // hold / open
        ["UW"] = new(305, 870,  2240, 3300, 4320, 68, 95,  155, 1.00f, 0.09f, 0.00f, 3100, 114, false, false), // who / move
        ["AY"] = new(680, 1340, 2520, 3520, 4520, 82, 110, 165, 1.00f, 0.08f, 0.00f, 3600, 130, false, false), // fire / I
        ["AW"] = new(690, 1040, 2360, 3360, 4400, 85, 108, 165, 1.00f, 0.08f, 0.00f, 3400, 130, false, false), // around / now

        // Nasals & Liquids & Glides
        ["M"]  = new(280, 920,  2180, 3250, 4250, 70, 140, 220, 0.85f, 0.05f, 0.00f, 2500, 74,  false, false),
        ["N"]  = new(290, 1480, 2480, 3350, 4350, 72, 145, 220, 0.85f, 0.05f, 0.00f, 2800, 70,  false, false),
        ["NG"] = new(295, 1980, 2450, 3350, 4350, 75, 150, 230, 0.84f, 0.05f, 0.00f, 2800, 78,  false, false),
        ["L"]  = new(350, 1060, 2680, 3480, 4480, 75, 120, 190, 0.92f, 0.06f, 0.00f, 3000, 68,  false, false),
        ["R"]  = new(420, 1280, 1640, 3280, 4320, 75, 115, 150, 0.92f, 0.06f, 0.00f, 3000, 68,  false, false),
        ["W"]  = new(310, 720,  2280, 3300, 4300, 70, 105, 175, 0.92f, 0.06f, 0.00f, 2800, 66,  false, false),
        ["Y"]  = new(290, 2180, 2880, 3650, 4620, 68, 105, 175, 0.92f, 0.06f, 0.00f, 3400, 62,  false, false),

        // Fricatives & Sibilants
        ["H"]  = new(520, 1420, 2450, 3450, 4450, 120, 180, 240, 0.08f, 0.92f, 0.22f, 2400, 72, false, false),
        ["S"]  = new(320, 1650, 2700, 3800, 5200, 140, 220, 300, 0.00f, 0.10f, 0.95f, 6400, 92, false, false),
        ["SH"] = new(340, 1950, 2650, 3600, 4700, 130, 200, 260, 0.00f, 0.12f, 0.92f, 3400, 96, false, false),
        ["F"]  = new(380, 1320, 2400, 3500, 4600, 150, 230, 290, 0.00f, 0.25f, 0.52f, 4800, 82, false, false),
        ["TH"] = new(360, 1520, 2550, 3550, 4650, 145, 220, 280, 0.05f, 0.22f, 0.45f, 5200, 76, false, false),
        ["DH"] = new(360, 1500, 2520, 3520, 4620, 130, 190, 250, 0.65f, 0.14f, 0.34f, 4400, 62, false, false),
        ["Z"]  = new(320, 1620, 2680, 3780, 5100, 130, 200, 260, 0.62f, 0.08f, 0.72f, 5900, 80, false, false),
        ["V"]  = new(360, 1300, 2380, 3480, 4560, 130, 190, 250, 0.68f, 0.14f, 0.36f, 4200, 68, false, false),

        // Plosives & Affricates
        ["P"]  = new(360, 1080, 2300, 3350, 4400, 110, 160, 220, 0.00f, 0.65f, 0.45f, 2200, 74, true, false),
        ["T"]  = new(340, 1750, 2620, 3650, 4800, 110, 160, 220, 0.00f, 0.60f, 0.78f, 4600, 72, true, false),
        ["K"]  = new(350, 1450, 2450, 3480, 4550, 110, 160, 220, 0.00f, 0.62f, 0.62f, 3100, 76, true, false),
        ["B"]  = new(340, 1020, 2280, 3320, 4380, 100, 150, 210, 0.55f, 0.20f, 0.25f, 1800, 66, true, false),
        ["D"]  = new(330, 1680, 2580, 3600, 4720, 100, 150, 210, 0.58f, 0.18f, 0.36f, 3800, 64, true, false),
        ["G"]  = new(330, 1420, 2420, 3450, 4500, 100, 150, 210, 0.56f, 0.20f, 0.32f, 2700, 68, true, false),
        ["CH"] = new(340, 1900, 2640, 3620, 4720, 120, 180, 240, 0.00f, 0.38f, 0.90f, 3700, 94, true, false),

        // Pauses
        ["_"]  = new(450, 1400, 2400, 3400, 4400, 120, 160, 220, 0.00f, 0.00f, 0.00f, 3000, 58,  false, true),
        ["__"] = new(450, 1400, 2400, 3400, 4400, 120, 160, 220, 0.00f, 0.00f, 0.00f, 3000, 165, false, true),
    };

    // High-accuracy tactical dialogue pronunciation dictionary + fallback grapheme-to-phoneme
    private static readonly Dictionary<string, string[]> Lexicon = new(StringComparer.OrdinalIgnoreCase)
    {
        ["huh"]       = ["H", "AH"],
        ["who"]       = ["H", "UW"],
        ["whos"]      = ["H", "UW", "Z"],
        ["there"]     = ["DH", "EH", "R"],
        ["hold"]      = ["H", "OW", "L", "D"],
        ["on"]        = ["AA", "N"],
        ["i"]         = ["AY"],
        ["heard"]     = ["H", "ER", "D"],
        ["something"] = ["S", "AH", "M", "TH", "IH", "NG"],
        ["checking"]  = ["CH", "EH", "K", "IH", "NG"],
        ["the"]       = ["DH", "AH"],
        ["sector"]    = ["S", "EH", "K", "T", "ER"],
        ["contact"]   = ["K", "AA", "N", "T", "AE", "K", "T"],
        ["target"]    = ["T", "AA", "R", "G", "IH", "T"],
        ["spotted"]   = ["S", "P", "AA", "T", "IH", "D"],
        ["moving"]    = ["M", "UW", "V", "IH", "NG"],
        ["in"]        = ["IH", "N"],
        ["open"]      = ["OW", "P", "EH", "N"],
        ["fire"]      = ["F", "AY", "ER"],
        ["lost"]      = ["L", "AO", "S", "T"],
        ["visual"]    = ["V", "IH", "SH", "UW", "AH", "L"],
        ["stay"]      = ["S", "T", "EY"],
        ["sharp"]     = ["SH", "AA", "R", "P"],
        ["hey"]       = ["H", "EY"],
        ["did"]       = ["D", "IH", "D"],
        ["you"]       = ["Y", "UW"],
        ["see"]       = ["S", "IY"],
        ["that"]      = ["DH", "AE", "T"],
        ["they"]      = ["DH", "EY"],
        ["are"]       = ["AA", "R"],
        ["lock"]      = ["L", "AA", "K"],
        ["flanking"]  = ["F", "L", "AE", "NG", "K", "IH", "NG"],
        ["around"]    = ["AH", "R", "AW", "N", "D"],
        ["now"]       = ["N", "AW"],
        ["clear"]     = ["K", "L", "IY", "R"],
        ["hostile"]   = ["H", "AA", "S", "T", "AY", "L"],
        ["down"]      = ["D", "AW", "N"],
        ["perimeter"] = ["P", "ER", "IH", "M", "IH", "T", "ER"],
        ["alert"]     = ["AH", "L", "ER", "T"],
    };

    public static void SynthesizeLineToWav(string outWavPath, string text, VoiceProfile profile)
    {
        var (left, right) = SynthesizeLine(text, profile);
        AcousticDsp.WriteWavStereo16(outWavPath, left, right);
    }

    public static (float[] Left, float[] Right) SynthesizeLine(string text, VoiceProfile profile)
    {
        bool isQuestion = text.Contains('?');
        bool isUrgent = text.Contains('!');
        var timeline = BuildTimeline(text, profile.SpeechRate, isUrgent, out float totalSec);

        // Add subtle leading/trailing air + radio squelch tail
        float leadPad = profile.UseRadioFilter ? 0.08f : 0.04f;
        float tailPad = profile.UseRadioFilter ? 0.28f : 0.32f;
        float duration = leadPad + totalSec + tailPad;
        int n = Math.Max(AcousticDsp.SampleRate / 4, (int)(duration * AcousticDsp.SampleRate));

        var mono = new float[n];
        uint seed = profile.Seed ^ (uint)text.GetHashCode();

        // Cascaded 5-formant vocal tract + fricative/radiation filters
        FormantResonator f1 = default, f2 = default, f3 = default, f4 = default, f5 = default;
        SvfFilter fricBp = default, aspHp = default, chestLp = default, radioHp = default, radioLp = default;

        float glottalPhase = 0.0f;
        float prevSample = 0.0f;
        float jitterWalk = 0.0f;
        float shimmerWalk = 0.0f;

        // Smoothed formant trajectories for natural human co-articulation
        float curF1 = 500, curF2 = 1400, curF3 = 2450, curF4 = 3450, curF5 = 4450;
        float curB1 = 90, curB2 = 120, curB3 = 180;
        float curVoicing = 0.0f, curAsp = 0.0f, curFric = 0.0f, curFricFreq = 3800.0f;

        int segIdx = 0;
        for (int i = 0; i < n; ++i)
        {
            float t = i / (float)AcousticDsp.SampleRate;
            float speechT = t - leadPad;

            // Optional tactical radio PTT squelch click at start & end
            float radioClick = 0.0f;
            if (profile.UseRadioFilter)
            {
                if (t >= 0.01f && t < 0.055f)
                {
                    float u = (t - 0.01f) / 0.045f;
                    radioClick = (MathF.Sin(2.0f * MathF.PI * 1950.0f * t) * 0.22f + AcousticDsp.NextWhite(ref seed) * 0.14f) *
                                 MathF.Sin(u * MathF.PI) * MathF.Exp(-u * 3.5f);
                }
                else if (speechT >= totalSec + 0.03f && speechT < totalSec + 0.095f)
                {
                    float u = (speechT - (totalSec + 0.03f)) / 0.065f;
                    radioClick = AcousticDsp.NextWhite(ref seed) * 0.20f * MathF.Sin(u * MathF.PI);
                }
            }

            if (speechT < 0.0f || speechT > totalSec || timeline.Count == 0)
            {
                mono[i] = radioClick;
                continue;
            }

            while (segIdx + 1 < timeline.Count && speechT >= timeline[segIdx].EndSec)
            {
                segIdx++;
            }

            var cur = timeline[segIdx];
            float segDur = MathF.Max(0.015f, cur.EndSec - cur.StartSec);
            float localU = Math.Clamp((speechT - cur.StartSec) / segDur, 0.0f, 1.0f);
            float uGlobal = Math.Clamp(speechT / MathF.Max(0.1f, totalSec), 0.0f, 1.0f);

            // Co-articulation targets scaled by speaker's vocal tract length
            float vt = profile.VocalTractScale;
            float tF1 = cur.Spec.F1 * vt;
            float tF2 = cur.Spec.F2 * vt;
            float tF3 = cur.Spec.F3 * vt;
            float tF4 = cur.Spec.F4 * vt;
            float tF5 = cur.Spec.F5 * vt;

            // Smooth exponential formant glide (~18ms time constant for lifelike tongue/lip transitions)
            const float smooth = 0.0028f;
            curF1 += (tF1 - curF1) * smooth;
            curF2 += (tF2 - curF2) * smooth;
            curF3 += (tF3 - curF3) * smooth;
            curF4 += (tF4 - curF4) * smooth;
            curF5 += (tF5 - curF5) * smooth;
            curB1 += (cur.Spec.B1 - curB1) * smooth;
            curB2 += (cur.Spec.B2 - curB2) * smooth;
            curB3 += (cur.Spec.B3 - curB3) * smooth;
            curFricFreq += (cur.Spec.FricFreqHz - curFricFreq) * 0.006f;

            // Plosive envelope: brief closure silence (0..0.42), sharp burst (0.42..0.58), aspiration/VOT (0.58..1.0)
            float targetV = cur.Spec.Voicing;
            float targetA = cur.Spec.Aspiration;
            float targetF = cur.Spec.Frication;
            float burstPulse = 0.0f;
            if (cur.Spec.IsPlosive)
            {
                if (localU < 0.42f)
                {
                    targetV *= 0.15f;
                    targetA = 0.0f;
                    targetF = 0.0f;
                }
                else if (localU < 0.56f)
                {
                    float bu = (localU - 0.42f) / 0.14f;
                    burstPulse = MathF.Sin(bu * MathF.PI) * 1.45f;
                    targetV *= 0.35f;
                    targetA *= 1.15f;
                    targetF *= 1.35f;
                }
            }
            else if (cur.Spec.IsPause)
            {
                targetV = 0.0f;
                targetA = 0.0f;
                targetF = 0.0f;
            }

            curVoicing += (targetV - curVoicing) * 0.012f;
            curAsp += (targetA - curAsp) * 0.014f;
            curFric += (targetF - curFric) * 0.014f;

            // Natural human F0 prosody contour (stress peaks + question rise or statement fall + vibrato + micro-jitter)
            float prosody = 1.0f;
            if (isQuestion)
            {
                prosody += -0.05f * MathF.Sin(uGlobal * MathF.PI) + 0.30f * MathF.Pow(uGlobal, 2.2f);
            }
            else if (isUrgent)
            {
                prosody += 0.14f * MathF.Sin(uGlobal * MathF.PI * 1.15f) + 0.06f * cur.Stress - 0.10f * uGlobal;
            }
            else
            {
                prosody += 0.06f * MathF.Sin(uGlobal * MathF.PI) + 0.05f * cur.Stress - 0.16f * uGlobal;
            }

            jitterWalk = jitterWalk * 0.996f + AcousticDsp.NextWhite(ref seed) * 0.004f;
            shimmerWalk = shimmerWalk * 0.992f + AcousticDsp.NextWhite(ref seed) * 0.008f;
            float f0 = profile.BasePitchHz * prosody * (1.0f + jitterWalk * 0.35f + 0.006f * MathF.Sin(2.0f * MathF.PI * 5.2f * t));

            // Rosenberg / LF glottal derivative pulse (open phase 0..0.44, sharp return 0.44..0.58, closed 0.58..1.0)
            glottalPhase += f0 / AcousticDsp.SampleRate;
            if (glottalPhase >= 1.0f) glottalPhase -= 1.0f;

            float glottal;
            const float tp = 0.42f;
            const float tn = 0.56f;
            if (glottalPhase < tp)
            {
                float x = glottalPhase / tp;
                glottal = 0.5f * MathF.Sin(MathF.PI * x) + 0.25f * MathF.Sin(2.0f * MathF.PI * x);
            }
            else if (glottalPhase < tn)
            {
                float x = (glottalPhase - tp) / (tn - tp);
                glottal = -1.15f * MathF.Sin(MathF.PI * x); // Crisp vocal-fold closure excitation
            }
            else
            {
                glottal = 0.0f;
            }

            // Add subtle vocal grit (subharmonic roughness for rugged male soldiers) + shimmer
            if (profile.Grit > 0.01f)
            {
                float gritMod = 1.0f + profile.Grit * (0.35f * MathF.Sin(MathF.PI * f0 * t) + 0.28f * AcousticDsp.NextWhite(ref seed));
                glottal *= gritMod;
            }
            glottal *= (1.0f + shimmerWalk * 0.6f);

            float noise = AcousticDsp.NextWhite(ref seed);
            float breath = aspHp.ProcessHigh(noise, 950.0f, 0.75f) * (curAsp + profile.Breathiness * curVoicing * 0.38f);
            float source = glottal * curVoicing * (0.95f + 0.22f * cur.Stress) + breath * 0.42f;

            // 5-formant cascaded vocal tract
            float tract = f1.Process(source, curF1, curB1);
            tract = f2.Process(tract, curF2, curB2);
            tract = f3.Process(tract, curF3, curB3);
            tract = f4.Process(tract, curF4, 240.0f);
            tract = f5.Process(tract, curF5, 320.0f);

            // Warm chest fundamental + lip radiation (+6dB/oct presence clarity)
            float chest = chestLp.ProcessLow(glottal * curVoicing, 240.0f, 0.7f) * 0.28f;
            float radiated = (tract - prevSample * 0.58f) + chest;
            prevSample = tract;

            // Parallel consonant frication & plosive release burst
            float fricSig = fricBp.ProcessBand(noise, curFricFreq, 2.2f) * (curFric * 0.62f + burstPulse * 0.45f);
            float voice = radiated * 1.35f + fricSig;

            // Optional tactical helmet/VHF radio processing
            if (profile.UseRadioFilter)
            {
                voice = radioHp.ProcessHigh(voice, 340.0f, 0.85f);
                voice = radioLp.ProcessLow(voice, 3450.0f, 0.90f);
                voice = AcousticDsp.SoftClip(voice, 1.95f) * 0.78f + AcousticDsp.NextWhite(ref seed) * 0.008f;
            }

            mono[i] = voice + radioClick;
        }

        // Convert to stereo with realistic early courtyard reflections + subtle spatial width
        var left = new float[n];
        var right = new float[n];
        int tapL = (int)(0.011f * AcousticDsp.SampleRate);
        int tapR = (int)(0.017f * AcousticDsp.SampleRate);
        for (int i = 0; i < n; ++i)
        {
            float dry = mono[i];
            float erL = i >= tapL ? mono[i - tapL] * 0.16f : 0.0f;
            float erR = i >= tapR ? mono[i - tapR] * 0.15f : 0.0f;
            left[i] = dry + erL;
            right[i] = dry + erR;
        }

        if (profile.ReverbWet > 0.01f)
        {
            AcousticDsp.ApplyOutdoorReverb(left, right, profile.ReverbWet, 0.48f);
        }
        AcousticDsp.NormalizeStereo(left, right, 0.88f);
        return (left, right);
    }

    private static List<TimedPhoneme> BuildTimeline(string text, float speechRate, bool urgent, out float totalSec)
    {
        var list = new List<TimedPhoneme>();
        float rateScale = 1.0f / Math.Clamp(speechRate * (urgent ? 1.08f : 1.0f), 0.65f, 1.65f);
        float t = 0.0f;

        string[] tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int w = 0; w < tokens.Length; ++w)
        {
            string raw = tokens[w];
            bool hasMajorPause = raw.EndsWith('.') || raw.EndsWith('!') || raw.EndsWith('?') || raw.EndsWith(',');
            string clean = new string(raw.Where(char.IsLetter).ToArray()).ToLowerInvariant();
            if (clean.Length == 0) continue;

            string[] phs = Lexicon.TryGetValue(clean, out var found) ? found : FallbackGraphemeToPhoneme(clean);
            float wordStress = (w == 0 || urgent || hasMajorPause) ? 1.0f : 0.65f;

            for (int p = 0; p < phs.Length; ++p)
            {
                if (!Phonemes.TryGetValue(phs[p], out var spec)) spec = Phonemes["AH"];
                float dur = (spec.DurationMs * 0.001f) * rateScale * (p == phs.Length - 1 && hasMajorPause ? 1.18f : 1.0f);
                list.Add(new TimedPhoneme(spec, t, t + dur, p == 0 ? wordStress : wordStress * 0.78f));
                t += dur;
            }

            if (w + 1 < tokens.Length)
            {
                var pause = hasMajorPause ? Phonemes["__"] : Phonemes["_"];
                float pd = (pause.DurationMs * 0.001f) * rateScale;
                list.Add(new TimedPhoneme(pause, t, t + pd, 0.0f));
                t += pd;
            }
        }

        totalSec = t;
        return list;
    }

    private static string[] FallbackGraphemeToPhoneme(string word)
    {
        var res = new List<string>();
        int i = 0;
        while (i < word.Length)
        {
            string two = i + 1 < word.Length ? word.Substring(i, 2) : "";
            switch (two)
            {
                case "sh": res.Add("SH"); i += 2; continue;
                case "ch": res.Add("CH"); i += 2; continue;
                case "th": res.Add("TH"); i += 2; continue;
                case "ng": res.Add("NG"); i += 2; continue;
                case "ee": case "ea": res.Add("IY"); i += 2; continue;
                case "oo": res.Add("UW"); i += 2; continue;
                case "ou": case "ow": res.Add("AW"); i += 2; continue;
                case "ar": res.Add("AA"); res.Add("R"); i += 2; continue;
                case "er": case "ir": case "ur": res.Add("ER"); i += 2; continue;
            }

            char c = word[i++];
            res.Add(c switch
            {
                'a' => "AE", 'e' => "EH", 'i' => "IH", 'o' => "AA", 'u' => "AH",
                'b' => "B", 'c' => "K", 'd' => "D", 'f' => "F", 'g' => "G",
                'h' => "H", 'j' => "CH", 'k' => "K", 'l' => "L", 'm' => "M",
                'n' => "N", 'p' => "P", 'q' => "K", 'r' => "R", 's' => "S",
                't' => "T", 'v' => "V", 'w' => "W", 'x' => "K", 'y' => "Y", 'z' => "Z",
                _ => "AH",
            });
        }
        return res.Count > 0 ? res.ToArray() : ["AH"];
    }
}
