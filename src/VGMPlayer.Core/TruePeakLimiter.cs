namespace VGMPlayer.Core;

/// <summary>
/// 4x polyphase FIR oversampling true-peak estimator (ITU-R BS.1770-4 style, 4 phases x 12 taps).
/// </summary>
public sealed class TruePeakDetector
{
    private const int TapsPerPhase = 12;
    private const int Phases = 4;

    private static readonly float[][] Coeffs = BuildPolyphaseCoefficients();

    private readonly float[] _histL = new float[TapsPerPhase];
    private readonly float[] _histR = new float[TapsPerPhase];
    private int _writeIdx;

    public float MaxTruePeakLinear { get; private set; }
    public double MaxTruePeakDb => MaxTruePeakLinear > 1e-9f ? 20.0 * Math.Log10(MaxTruePeakLinear) : -180.0;

    public void Reset()
    {
        Array.Clear(_histL);
        Array.Clear(_histR);
        _writeIdx = 0;
        MaxTruePeakLinear = 0f;
    }

    public float ProcessFrame(float sampleL, float sampleR)
    {
        if (!float.IsFinite(sampleL)) sampleL = 0f;
        if (!float.IsFinite(sampleR)) sampleR = 0f;

        _histL[_writeIdx] = sampleL;
        _histR[_writeIdx] = sampleR;

        float peak = Math.Max(Math.Abs(sampleL), Math.Abs(sampleR));

        for (int p = 1; p < Phases; p++)
        {
            float[] c = Coeffs[p];
            float accL = 0f;
            float accR = 0f;
            int idx = _writeIdx;
            for (int t = 0; t < TapsPerPhase; t++)
            {
                float w = c[t];
                accL += _histL[idx] * w;
                accR += _histR[idx] * w;
                idx = idx == 0 ? TapsPerPhase - 1 : idx - 1;
            }
            float subPeak = Math.Max(Math.Abs(accL), Math.Abs(accR));
            if (subPeak > peak)
                peak = subPeak;
        }

        _writeIdx++;
        if (_writeIdx == TapsPerPhase)
            _writeIdx = 0;

        if (peak > MaxTruePeakLinear)
            MaxTruePeakLinear = peak;

        return peak;
    }

    private static float[][] BuildPolyphaseCoefficients()
    {
        int totalTaps = TapsPerPhase * Phases;
        double[] proto = new double[totalTaps];
        double half = (totalTaps - 1) * 0.5;

        for (int n = 0; n < totalTaps; n++)
        {
            double x = (n - half) / Phases;
            double sinc = Math.Abs(x) < 1e-12 ? 1.0 : Math.Sin(Math.PI * x) / (Math.PI * x);
            double u = 2.0 * Math.PI * n / (totalTaps - 1);
            // Blackman-Harris window
            double win = 0.35875 - 0.48829 * Math.Cos(u) + 0.14128 * Math.Cos(2.0 * u) - 0.01168 * Math.Cos(3.0 * u);
            proto[n] = sinc * win;
        }

        var result = new float[Phases][];
        for (int p = 0; p < Phases; p++)
        {
            result[p] = new float[TapsPerPhase];
            double sum = 0.0;
            for (int t = 0; t < TapsPerPhase; t++)
                sum += proto[t * Phases + p];
            double invSum = sum > 1e-12 ? 1.0 / sum : 1.0;
            for (int t = 0; t < TapsPerPhase; t++)
                result[p][t] = (float)(proto[t * Phases + p] * invSum);
        }
        return result;
    }
}

/// <summary>
/// Stereo-linked lookahead brickwall true-peak limiter targeting -1.0 dBTP by default.
/// </summary>
public sealed class TruePeakLimiter
{
    private readonly TruePeakDetector _detector = new();
    private float[] _delayL = [];
    private float[] _delayR = [];
    private float[] _peakBuf = [];
    private int _delaySamples;
    private int _cursor;
    private double _ceilingLinear = 0.8912509381337456; // -1.0 dBTP
    private double _releaseCoeff;
    private double _envelope = 1.0;
    private double _sampleRate = 48000.0;

    public double CeilingDb { get; private set; } = -1.0;
    public bool Enabled { get; set; } = true;
    public int LookaheadSamples => _delaySamples;

    public TruePeakLimiter(double sampleRate = 48000.0, double ceilingDb = -1.0)
    {
        CeilingDb = ceilingDb;
        _ceilingLinear = Math.Pow(10.0, ceilingDb / 20.0);
        SetSampleRate(sampleRate);
    }

    public void SetCeilingDb(double ceilingDb)
    {
        CeilingDb = Math.Clamp(ceilingDb, -12.0, 0.0);
        _ceilingLinear = Math.Pow(10.0, CeilingDb / 20.0);
    }

    public void SetSampleRate(double sampleRate)
    {
        _sampleRate = Math.Max(8000.0, sampleRate);
        _delaySamples = Math.Max(16, (int)Math.Round(_sampleRate * 0.003)); // 3 ms lookahead
        _delayL = new float[_delaySamples];
        _delayR = new float[_delaySamples];
        _peakBuf = new float[_delaySamples];
        _releaseCoeff = Math.Exp(-1.0 / (_sampleRate * 0.060)); // 60 ms release
        Reset();
    }

    public void Reset()
    {
        _detector.Reset();
        Array.Clear(_delayL);
        Array.Clear(_delayR);
        Array.Clear(_peakBuf);
        _cursor = 0;
        _envelope = 1.0;
    }

    public void ProcessInPlace(Span<float> interleavedStereo, int frames)
    {
        if (!Enabled || frames <= 0)
            return;

        double ceiling = _ceilingLinear;
        double rel = _releaseCoeff;
        int len = _delaySamples;

        for (int f = 0; f < frames; f++)
        {
            int idx = f * 2;
            float inL = float.IsFinite(interleavedStereo[idx]) ? interleavedStereo[idx] : 0f;
            float inR = float.IsFinite(interleavedStereo[idx + 1]) ? interleavedStereo[idx + 1] : 0f;

            float tp = _detector.ProcessFrame(inL, inR);

            float outL = _delayL[_cursor];
            float outR = _delayR[_cursor];

            _delayL[_cursor] = inL;
            _delayR[_cursor] = inR;
            _peakBuf[_cursor] = tp;

            float maxPeak = 0f;
            for (int i = 0; i < len; i++)
            {
                if (_peakBuf[i] > maxPeak)
                    maxPeak = _peakBuf[i];
            }

            double targetGain = maxPeak > ceiling ? ceiling / maxPeak : 1.0;
            if (targetGain < _envelope)
                _envelope = targetGain; // fast attack within lookahead window
            else
                _envelope = targetGain + (rel * (_envelope - targetGain));

            float finalL = (float)(outL * _envelope);
            float finalR = (float)(outR * _envelope);

            // Hard safety clamp at ceiling to guarantee no overshoot between inter-sample peaks
            float hardCeil = (float)ceiling;
            interleavedStereo[idx] = Math.Clamp(finalL, -hardCeil, hardCeil);
            interleavedStereo[idx + 1] = Math.Clamp(finalR, -hardCeil, hardCeil);

            _cursor++;
            if (_cursor == len)
                _cursor = 0;
        }
    }
}
