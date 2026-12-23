namespace VGMPlayer.Core;

public sealed class AudioDspPipeline
{
    public const int WaveformLength = 512;

    private readonly BiquadEq15 _eq;
    private readonly TruePeakLimiter _limiter;
    private readonly LoudnessMeter _loudness;
    private readonly TruePeakDetector _postTruePeak;
    private readonly FftAnalyzer _fft;

    private EqConfiguration _eqConfig = EqConfiguration.Flat;
    private double _sampleRate = 48000.0;
    private bool _loudnessEnabled = true;
    private double _targetLufs = -18.0;
    private double? _measuredLufs;
    private double _maxBoostDb = 12.0;
    private double _loudnessGainDb;
    private double _loudnessGainLinear = 1.0;

    private float _masterVolCurrent = 1.0f;
    private float _masterVolTarget = 1.0f;
    private int _masterVolRampRemaining;

    private float _peakL;
    private float _peakR;
    private float _peakHoldL;
    private float _peakHoldR;
    private float _rmsL;
    private float _rmsR;
    private bool _clipped;

    private readonly float[] _waveL = new float[WaveformLength];
    private readonly float[] _waveR = new float[WaveformLength];
    private int _waveIdx;

    private readonly float[] _specDb = new float[FftAnalyzer.DisplayBins];
    private readonly float[] _specHoldDb = new float[FftAnalyzer.DisplayBins];

    public double SampleRate => _sampleRate;
    public double AppliedLoudnessGainDb => _loudnessGainDb;
    public double EffectivePreampDb => _eq.EffectivePreampDb;
    public double MomentaryLufs => _loudness.MomentaryLufs;
    public double ShortTermLufs => _loudness.ShortTermLufs;
    public double IntegratedLufs => _loudness.IntegratedLufs;
    public double TruePeakDb => _postTruePeak.MaxTruePeakDb;
    public int LimiterLookaheadSamples => _limiter.LookaheadSamples;

    public AudioDspPipeline(double sampleRate = 48000.0)
    {
        _sampleRate = Math.Max(8000.0, sampleRate);
        _eq = new BiquadEq15(_sampleRate);
        _limiter = new TruePeakLimiter(_sampleRate, -1.0);
        _loudness = new LoudnessMeter(_sampleRate);
        _postTruePeak = new TruePeakDetector();
        _fft = new FftAnalyzer();
        Array.Fill(_specDb, -90f);
        Array.Fill(_specHoldDb, -90f);
        UpdateLoudnessGain();
    }

    public void SetSampleRate(double sampleRate)
    {
        _sampleRate = Math.Max(8000.0, sampleRate);
        _eq.SetSampleRate(_sampleRate, _eqConfig);
        _limiter.SetSampleRate(_sampleRate);
        _loudness.SetSampleRate(_sampleRate);
        ResetMeters();
    }

    public void ConfigureEq(EqConfiguration config)
    {
        _eqConfig = config.DeepCopy();
        _eq.Configure(_eqConfig);
    }

    public void ConfigureLoudness(bool enabled, double targetLufs, double? measuredLufs, double maxBoostDb = 12.0)
    {
        _loudnessEnabled = enabled;
        _targetLufs = targetLufs;
        _measuredLufs = measuredLufs;
        _maxBoostDb = maxBoostDb;
        UpdateLoudnessGain();
    }

    public void SetMasterVolume(float volumeLinear, bool immediate = false)
    {
        float clamped = Math.Clamp(float.IsFinite(volumeLinear) ? volumeLinear : 1.0f, 0.0f, 2.0f);
        _masterVolTarget = clamped;
        if (immediate)
        {
            _masterVolCurrent = clamped;
            _masterVolRampRemaining = 0;
        }
        else
        {
            _masterVolRampRemaining = Math.Max(1, (int)Math.Round(_sampleRate / 200.0)); // ~5 ms ramp
        }
    }

    public void SetLimiter(bool enabled, double ceilingDb = -1.0)
    {
        _limiter.Enabled = enabled;
        _limiter.SetCeilingDb(ceilingDb);
    }

    public void ResetStateForSeek()
    {
        _eq.Reset();
        _limiter.Reset();
        _masterVolCurrent = _masterVolTarget;
        _masterVolRampRemaining = 0;
        ResetMeters();
    }

    public void ResetMeters()
    {
        _loudness.Reset();
        _postTruePeak.Reset();
        _fft.Reset();
        _peakL = _peakR = _peakHoldL = _peakHoldR = _rmsL = _rmsR = 0f;
        _clipped = false;
        Array.Clear(_waveL);
        Array.Clear(_waveR);
        _waveIdx = 0;
        Array.Fill(_specDb, -90f);
        Array.Fill(_specHoldDb, -90f);
    }

    public void Process(Span<float> interleavedStereo, int frames, bool updateMeters = true)
    {
        if (frames <= 0)
            return;

        // 1. Loudness normalization gain
        float lGain = (float)_loudnessGainLinear;
        if (Math.Abs(lGain - 1.0f) > 1e-6f)
        {
            for (int i = 0; i < frames * 2; i++)
                interleavedStereo[i] *= lGain;
        }

        // 2. EQ preamp + 15-band biquad EQ
        _eq.ProcessInPlace(interleavedStereo, frames);

        // 3. Master volume with ~5 ms smoothing
        for (int f = 0; f < frames; f++)
        {
            if (_masterVolRampRemaining > 0)
            {
                _masterVolCurrent += (_masterVolTarget - _masterVolCurrent) / _masterVolRampRemaining;
                _masterVolRampRemaining--;
                if (_masterVolRampRemaining == 0)
                    _masterVolCurrent = _masterVolTarget;
            }
            int idx = f * 2;
            interleavedStereo[idx] *= _masterVolCurrent;
            interleavedStereo[idx + 1] *= _masterVolCurrent;
        }

        // 4. Brickwall true-peak limiter (-1.0 dBTP)
        _limiter.ProcessInPlace(interleavedStereo, frames);

        if (!updateMeters)
            return;

        // 5. Post-limiter meters, waveform, FFT, and LUFS
        _loudness.Process(interleavedStereo, frames, trackIntegrated: true);
        _fft.PushInterleaved(interleavedStereo, frames);

        float blockPeakL = 0f;
        float blockPeakR = 0f;
        double sumSqL = 0.0;
        double sumSqR = 0.0;

        for (int f = 0; f < frames; f++)
        {
            float l = interleavedStereo[f * 2];
            float r = interleavedStereo[f * 2 + 1];
            float al = Math.Abs(l);
            float ar = Math.Abs(r);

            if (al > blockPeakL) blockPeakL = al;
            if (ar > blockPeakR) blockPeakR = ar;
            if (al >= 0.999f || ar >= 0.999f) _clipped = true;

            sumSqL += l * l;
            sumSqR += r * r;

            _postTruePeak.ProcessFrame(l, r);

            _waveL[_waveIdx] = l;
            _waveR[_waveIdx] = r;
            _waveIdx = (_waveIdx + 1) % WaveformLength;
        }

        float blockRmsL = (float)Math.Sqrt(sumSqL / frames);
        float blockRmsR = (float)Math.Sqrt(sumSqR / frames);

        _peakL = blockPeakL > _peakL ? blockPeakL : _peakL * 0.7f + blockPeakL * 0.3f;
        _peakR = blockPeakR > _peakR ? blockPeakR : _peakR * 0.7f + blockPeakR * 0.3f;
        _rmsL = blockRmsL > _rmsL ? blockRmsL : _rmsL * 0.75f + blockRmsL * 0.25f;
        _rmsR = blockRmsR > _rmsR ? blockRmsR : _rmsR * 0.75f + blockRmsR * 0.25f;

        if (blockPeakL >= _peakHoldL) _peakHoldL = blockPeakL;
        else _peakHoldL *= 0.985f;

        if (blockPeakR >= _peakHoldR) _peakHoldR = blockPeakR;
        else _peakHoldR *= 0.985f;
    }

    public void CaptureMeters(
        out float peakLDb, out float peakRDb,
        out float holdLDb, out float holdRDb,
        out float rmsLDb, out float rmsRDb,
        out bool clipped,
        out float[] specDb, out float[] specHoldDb,
        out float[] waveL, out float[] waveR)
    {
        peakLDb = LinearToDb(_peakL);
        peakRDb = LinearToDb(_peakR);
        holdLDb = LinearToDb(_peakHoldL);
        holdRDb = LinearToDb(_peakHoldR);
        rmsLDb = LinearToDb(_rmsL);
        rmsRDb = LinearToDb(_rmsR);
        clipped = _clipped;

        _fft.ComputeDisplayBins(_sampleRate, _specDb, _specHoldDb);
        specDb = (float[])_specDb.Clone();
        specHoldDb = (float[])_specHoldDb.Clone();

        waveL = new float[WaveformLength];
        waveR = new float[WaveformLength];
        for (int i = 0; i < WaveformLength; i++)
        {
            int idx = (_waveIdx + i) % WaveformLength;
            waveL[i] = _waveL[idx];
            waveR[i] = _waveR[idx];
        }
    }

    public static float LinearToDb(float linear)
        => linear > 1e-5f ? Math.Max(-90f, 20f * MathF.Log10(linear)) : -90f;

    private void UpdateLoudnessGain()
    {
        _loudnessGainDb = _loudnessEnabled
            ? LoudnessMeter.ComputeGainDb(_measuredLufs, _targetLufs, _maxBoostDb)
            : 0.0;
        _loudnessGainLinear = Math.Pow(10.0, _loudnessGainDb / 20.0);
    }
}
