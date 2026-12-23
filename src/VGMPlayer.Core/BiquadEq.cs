namespace VGMPlayer.Core;

public sealed record EqPreset(
    string Name,
    bool IsBuiltin,
    double PreampDb,
    bool AutoPreamp,
    double[] BandsDb)
{
    public static EqPreset CreateFlat() => new("Flat", true, 0.0, true, new double[BiquadEq15.BandCount]);

    public static IReadOnlyList<EqPreset> CreateBuiltins() =>
    [
        CreateFlat(),
        new("Warm Bass", true, 0.0, true, [3.0, 4.0, 3.5, 2.0, 1.0, 0.0, -0.5, -0.5, 0.0, 0.5, 0.5, 0.0, -0.5, -1.0, -1.0]),
        new("Bright Chiptune", true, 0.0, true, [1.5, 1.0, 0.5, 0.0, -0.5, -0.5, 0.0, 0.5, 1.0, 2.0, 2.5, 3.0, 2.5, 2.0, 1.0]),
        new("FM Punch", true, 0.0, true, [2.0, 3.0, 2.5, 1.0, -1.0, -1.5, -0.5, 1.0, 1.5, 2.0, 2.5, 1.5, 1.0, 0.5, 0.0]),
        new("Soft Mid", true, 0.0, true, [1.0, 1.5, 1.0, 0.5, 0.0, -1.0, -2.0, -2.5, -2.0, -1.0, 0.0, 0.5, 1.0, 1.0, 0.5]),
    ];
}

public sealed record EqConfiguration(
    bool Enabled,
    double PreampDb,
    bool AutoPreamp,
    double[] BandsDb)
{
    public static EqConfiguration Flat => new(false, 0.0, true, new double[BiquadEq15.BandCount]);

    public EqConfiguration DeepCopy()
    {
        var copy = new double[BiquadEq15.BandCount];
        Array.Copy(BandsDb, copy, Math.Min(BandsDb.Length, BiquadEq15.BandCount));
        return new EqConfiguration(Enabled, PreampDb, AutoPreamp, copy);
    }
}

/// <summary>
/// ISO 2/3 octave 15-band stereo graphic equalizer implemented with Direct Form II Transposed RBJ peaking biquads.
/// </summary>
public sealed class BiquadEq15
{
    public const int BandCount = 15;
    public const double MinGainDb = -12.0;
    public const double MaxGainDb = 12.0;
    private const double DefaultQ = 2.15;

    public static readonly double[] CenterFrequencies =
    [
        25, 40, 63, 100, 160, 250, 400, 630, 1000, 1600, 2500, 4000, 6300, 10000, 16000
    ];

    private struct BiquadState
    {
        public double B0, B1, B2, A1, A2;
        public double Z1L, Z2L, Z1R, Z2R;

        public void Reset()
        {
            Z1L = Z2L = Z1R = Z2R = 0.0;
        }
    }

    private readonly BiquadState[] _bands = new BiquadState[BandCount];
    private double _sampleRate = 48000.0;
    private double _preampLinear = 1.0;
    private double _effectivePreampDb;
    private bool _enabled;

    public double EffectivePreampDb => _effectivePreampDb;
    public bool Enabled => _enabled;

    public BiquadEq15(double sampleRate = 48000.0)
    {
        _sampleRate = Math.Max(8000.0, sampleRate);
        Configure(EqConfiguration.Flat);
    }

    public void SetSampleRate(double sampleRate, EqConfiguration currentConfig)
    {
        _sampleRate = Math.Max(8000.0, sampleRate);
        Configure(currentConfig);
    }

    public void Reset()
    {
        for (int i = 0; i < BandCount; i++)
            _bands[i].Reset();
    }

    public void Configure(EqConfiguration config)
    {
        _enabled = config.Enabled;

        double maxPositiveBoost = 0.0;
        for (int i = 0; i < BandCount; i++)
        {
            double gainDb = i < config.BandsDb.Length
                ? Math.Clamp(config.BandsDb[i], MinGainDb, MaxGainDb)
                : 0.0;

            if (gainDb > maxPositiveBoost)
                maxPositiveBoost = gainDb;

            ComputePeakingCoefficients(ref _bands[i], CenterFrequencies[i], _sampleRate, DefaultQ, gainDb);
        }

        double manualPreamp = Math.Clamp(config.PreampDb, MinGainDb, MaxGainDb);
        _effectivePreampDb = config.AutoPreamp ? manualPreamp - maxPositiveBoost : manualPreamp;
        _preampLinear = _enabled ? Math.Pow(10.0, _effectivePreampDb / 20.0) : 1.0;
    }

    public void ProcessInPlace(Span<float> interleavedStereo, int frames)
    {
        if (!_enabled || frames <= 0)
            return;

        double preamp = _preampLinear;
        for (int f = 0; f < frames; f++)
        {
            int idx = f * 2;
            double l = interleavedStereo[idx] * preamp;
            double r = interleavedStereo[idx + 1] * preamp;

            for (int b = 0; b < BandCount; b++)
            {
                ref var s = ref _bands[b];
                double outL = s.B0 * l + s.Z1L;
                s.Z1L = s.B1 * l - s.A1 * outL + s.Z2L;
                s.Z2L = s.B2 * l - s.A2 * outL;
                l = outL;

                double outR = s.B0 * r + s.Z1R;
                s.Z1R = s.B1 * r - s.A1 * outR + s.Z2R;
                s.Z2R = s.B2 * r - s.A2 * outR;
                r = outR;
            }

            interleavedStereo[idx] = float.IsFinite((float)l) ? (float)l : 0f;
            interleavedStereo[idx + 1] = float.IsFinite((float)r) ? (float)r : 0f;
        }
    }

    public double EvaluateMagnitudeDb(double freqHz)
    {
        double w = 2.0 * Math.PI * Math.Clamp(freqHz, 1.0, _sampleRate * 0.499) / _sampleRate;
        double cosW = Math.Cos(w);
        double sinW = Math.Sin(w);
        double cos2W = Math.Cos(2.0 * w);
        double sin2W = Math.Sin(2.0 * w);

        double magSq = _preampLinear * _preampLinear;
        for (int b = 0; b < BandCount; b++)
        {
            ref var s = ref _bands[b];
            double numRe = s.B0 + s.B1 * cosW + s.B2 * cos2W;
            double numIm = -(s.B1 * sinW + s.B2 * sin2W);
            double denRe = 1.0 + s.A1 * cosW + s.A2 * cos2W;
            double denIm = -(s.A1 * sinW + s.A2 * sin2W);

            double num = numRe * numRe + numIm * numIm;
            double den = Math.Max(1e-24, denRe * denRe + denIm * denIm);
            magSq *= num / den;
        }

        return 10.0 * Math.Log10(Math.Max(1e-12, magSq));
    }

    private static void ComputePeakingCoefficients(
        ref BiquadState s,
        double freqHz,
        double sampleRate,
        double q,
        double gainDb)
    {
        double clampedFreq = Math.Clamp(freqHz, 10.0, sampleRate * 0.45);
        if (Math.Abs(gainDb) < 1e-4)
        {
            s.B0 = 1.0;
            s.B1 = 0.0;
            s.B2 = 0.0;
            s.A1 = 0.0;
            s.A2 = 0.0;
            return;
        }

        double a = Math.Pow(10.0, gainDb / 40.0);
        double w0 = 2.0 * Math.PI * clampedFreq / sampleRate;
        double cosW0 = Math.Cos(w0);
        double alpha = Math.Sin(w0) / (2.0 * q);

        double b0 = 1.0 + alpha * a;
        double b1 = -2.0 * cosW0;
        double b2 = 1.0 - alpha * a;
        double a0 = 1.0 + alpha / a;
        double a1 = -2.0 * cosW0;
        double a2 = 1.0 - alpha / a;

        double invA0 = 1.0 / a0;
        s.B0 = b0 * invA0;
        s.B1 = b1 * invA0;
        s.B2 = b2 * invA0;
        s.A1 = a1 * invA0;
        s.A2 = a2 * invA0;
    }
}
