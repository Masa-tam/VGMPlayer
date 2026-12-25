using VGMPlayer.Native;

namespace VGMPlayer.Core;

public sealed record LoudnessAnalysisResult(
    double IntegratedLufs,
    double TruePeakDb,
    double SamplePeakDb,
    ulong MeasuredTicks,
    string ConfigHash,
    IReadOnlyList<ResolvedChipCoreVersion>? AnalyzedCores = null);

/// <summary>
/// ITU-R BS.1770-4 / EBU R128 loudness meter supporting Momentary (400 ms), Short-term (3 s), and gated Integrated LUFS.
/// </summary>
public sealed class LoudnessMeter
{
    private const double AbsoluteGateDb = -70.0;
    private const double RelativeGateOffsetDb = -10.0;
    private const int ShortTermBlockCount = 30; // 30 * 100ms = 3.0s
    private const int MomentaryBlockCount = 4;  // 4 * 100ms = 400ms

    private struct Biquad
    {
        public double B0, B1, B2, A1, A2;
        public double Z1L, Z2L, Z1R, Z2R;
        public void Reset() => Z1L = Z2L = Z1R = Z2R = 0.0;
    }

    private Biquad _shelf;
    private Biquad _highPass;
    private double _sampleRate = 48000.0;
    private int _stepFrames = 4800; // 100 ms

    private double _stepEnergyAcc;
    private int _stepFrameAcc;

    private readonly double[] _recentSteps = new double[ShortTermBlockCount];
    private int _recentStepIdx;
    private int _recentStepCount;

    private readonly List<double> _integratedBlocks = new(1024);

    public double MomentaryLufs { get; private set; } = double.NegativeInfinity;
    public double ShortTermLufs { get; private set; } = double.NegativeInfinity;
    public double IntegratedLufs { get; private set; } = double.NegativeInfinity;

    public LoudnessMeter(double sampleRate = 48000.0)
    {
        SetSampleRate(sampleRate);
    }

    public void SetSampleRate(double sampleRate)
    {
        _sampleRate = Math.Max(8000.0, sampleRate);
        _stepFrames = Math.Max(80, (int)Math.Round(_sampleRate * 0.1));
        ComputeKWeightingCoefficients(_sampleRate, out _shelf, out _highPass);
        Reset();
    }

    public void Reset()
    {
        _shelf.Reset();
        _highPass.Reset();
        _stepEnergyAcc = 0.0;
        _stepFrameAcc = 0;
        Array.Clear(_recentSteps);
        _recentStepIdx = 0;
        _recentStepCount = 0;
        _integratedBlocks.Clear();
        MomentaryLufs = double.NegativeInfinity;
        ShortTermLufs = double.NegativeInfinity;
        IntegratedLufs = double.NegativeInfinity;
    }

    public void Process(ReadOnlySpan<float> interleavedStereo, int frames, bool trackIntegrated = true)
    {
        for (int f = 0; f < frames; f++)
        {
            double l = interleavedStereo[f * 2];
            double r = interleavedStereo[f * 2 + 1];
            if (!double.IsFinite(l)) l = 0.0;
            if (!double.IsFinite(r)) r = 0.0;

            double sl = _shelf.B0 * l + _shelf.Z1L;
            _shelf.Z1L = _shelf.B1 * l - _shelf.A1 * sl + _shelf.Z2L;
            _shelf.Z2L = _shelf.B2 * l - _shelf.A2 * sl;

            double hl = _highPass.B0 * sl + _highPass.Z1L;
            _highPass.Z1L = _highPass.B1 * sl - _highPass.A1 * hl + _highPass.Z2L;
            _highPass.Z2L = _highPass.B2 * sl - _highPass.A2 * hl;

            double sr = _shelf.B0 * r + _shelf.Z1R;
            _shelf.Z1R = _shelf.B1 * r - _shelf.A1 * sr + _shelf.Z2R;
            _shelf.Z2R = _shelf.B2 * r - _shelf.A2 * sr;

            double hr = _highPass.B0 * sr + _highPass.Z1R;
            _highPass.Z1R = _highPass.B1 * sr - _highPass.A1 * hr + _highPass.Z2R;
            _highPass.Z2R = _highPass.B2 * sr - _highPass.A2 * hr;

            _stepEnergyAcc += hl * hl + hr * hr;
            _stepFrameAcc++;

            if (_stepFrameAcc >= _stepFrames)
            {
                double meanSq = _stepEnergyAcc / _stepFrameAcc;
                _stepEnergyAcc = 0.0;
                _stepFrameAcc = 0;

                PushStep(meanSq, trackIntegrated);
            }
        }
    }

    public double FinalizeIntegrated()
    {
        if (_integratedBlocks.Count == 0 && _stepFrameAcc > 0)
        {
            // Very short track (< 400ms): compute energy directly
            double meanSq = _stepEnergyAcc / _stepFrameAcc;
            double lufs = EnergyToLufs(meanSq);
            IntegratedLufs = lufs >= AbsoluteGateDb ? lufs : double.NegativeInfinity;
            return IntegratedLufs;
        }

        if (_integratedBlocks.Count == 0)
            return double.NegativeInfinity;

        double absThreshold = Math.Pow(10.0, (AbsoluteGateDb + 0.691) / 10.0);
        double absSum = 0.0;
        int absCount = 0;
        foreach (double e in _integratedBlocks)
        {
            if (e > absThreshold)
            {
                absSum += e;
                absCount++;
            }
        }
        if (absCount == 0)
        {
            IntegratedLufs = double.NegativeInfinity;
            return IntegratedLufs;
        }

        double ungatedMean = absSum / absCount;
        double relThreshold = ungatedMean * Math.Pow(10.0, RelativeGateOffsetDb / 10.0);
        double relSum = 0.0;
        int relCount = 0;
        foreach (double e in _integratedBlocks)
        {
            if (e > relThreshold && e > absThreshold)
            {
                relSum += e;
                relCount++;
            }
        }
        IntegratedLufs = relCount > 0 ? EnergyToLufs(relSum / relCount) : double.NegativeInfinity;
        return IntegratedLufs;
    }

    private void PushStep(double stepMeanSq, bool trackIntegrated)
    {
        _recentSteps[_recentStepIdx] = stepMeanSq;
        _recentStepIdx = (_recentStepIdx + 1) % ShortTermBlockCount;
        if (_recentStepCount < ShortTermBlockCount)
            _recentStepCount++;

        int mCount = Math.Min(_recentStepCount, MomentaryBlockCount);
        double mSum = 0.0;
        for (int i = 0; i < mCount; i++)
        {
            int idx = (_recentStepIdx - 1 - i + ShortTermBlockCount) % ShortTermBlockCount;
            mSum += _recentSteps[idx];
        }
        double mMean = mSum / mCount;
        MomentaryLufs = EnergyToLufs(mMean);

        double sSum = 0.0;
        for (int i = 0; i < _recentStepCount; i++)
        {
            int idx = (_recentStepIdx - 1 - i + ShortTermBlockCount) % ShortTermBlockCount;
            sSum += _recentSteps[idx];
        }
        ShortTermLufs = EnergyToLufs(sSum / _recentStepCount);

        if (trackIntegrated && _recentStepCount >= MomentaryBlockCount)
        {
            _integratedBlocks.Add(mMean);
            if (_integratedBlocks.Count % 10 == 0)
                FinalizeIntegrated();
        }
    }

    public static double EnergyToLufs(double meanSq)
        => meanSq > 1e-12 ? -0.691 + 10.0 * Math.Log10(meanSq) : double.NegativeInfinity;

    public static double ComputeGainDb(double? measuredLufs, double targetLufs, double maxBoostDb = 12.0)
    {
        if (measuredLufs is null || !double.IsFinite(measuredLufs.Value) || measuredLufs.Value <= -70.0)
            return 0.0;
        if (!double.IsFinite(targetLufs))
            return 0.0;
        double delta = targetLufs - measuredLufs.Value;
        return Math.Min(delta, maxBoostDb);
    }

    public static double? ComputePlaylistLufs(IEnumerable<(double IntegratedLufs, ulong WeightTicks)> analyzedTracks)
    {
        double weightedEnergySum = 0.0;
        double totalWeight = 0.0;

        foreach (var (lufs, weightTicks) in analyzedTracks)
        {
            if (!double.IsFinite(lufs) || lufs <= -70.0)
                continue;

            double energy = Math.Pow(10.0, (lufs + 0.691) / 10.0);
            double weight = weightTicks > 0 ? weightTicks : 1.0;
            weightedEnergySum += energy * weight;
            totalWeight += weight;
        }

        if (totalWeight <= 0.0)
            return null;

        return EnergyToLufs(weightedEnergySum / totalWeight);
    }

    private static void ComputeKWeightingCoefficients(double fs, out Biquad shelf, out Biquad highPass)
    {
        // ITU-R BS.1770-4 Stage 1: pre-filter high shelf
        const double f0Shelf = 1681.974450955533;
        const double gShelf = 3.999843853973347;
        const double qShelf = 0.7071752369554196;

        double k1 = Math.Tan(Math.PI * f0Shelf / fs);
        double vh = Math.Pow(10.0, gShelf / 20.0);
        double vb = Math.Pow(vh, 0.4996667741545416);
        double a0_1 = 1.0 + k1 / qShelf + k1 * k1;
        shelf = new Biquad
        {
            B0 = (vh + vb * k1 / qShelf + k1 * k1) / a0_1,
            B1 = 2.0 * (k1 * k1 - vh) / a0_1,
            B2 = (vh - vb * k1 / qShelf + k1 * k1) / a0_1,
            A1 = 2.0 * (k1 * k1 - 1.0) / a0_1,
            A2 = (1.0 - k1 / qShelf + k1 * k1) / a0_1,
        };

        // ITU-R BS.1770-4 Stage 2: RLB weighting high-pass
        const double f0Hp = 38.13547087602444;
        const double qHp = 0.5003270373238773;

        double k2 = Math.Tan(Math.PI * f0Hp / fs);
        double a0_2 = 1.0 + k2 / qHp + k2 * k2;
        highPass = new Biquad
        {
            B0 = 1.0 / a0_2,
            B1 = -2.0 / a0_2,
            B2 = 1.0 / a0_2,
            A1 = 2.0 * (k2 * k2 - 1.0) / a0_2,
            A2 = (1.0 - k2 / qHp + k2 * k2) / a0_2,
        };
    }
}

public static class LoudnessAnalyzer
{
    public static LoudnessAnalysisResult AnalyzeFile(
        TrackPlaybackSettings settings,
        CancellationToken cancellationToken = default)
    {
        const uint analysisRate = 48000;
        byte[] data = File.ReadAllBytes(settings.FilePath);
        cancellationToken.ThrowIfCancellationRequested();

        var (limits, defaults) = VgmPlayerHandle.GetDefaults();
        using var player = new VgmPlayerHandle();
        player.AddStandard();
        player.Probe(data, settings.ParseMode, limits);
        var info = player.GetInfo();

        ExternalBankLoader.ApplyCoreChoices(player, settings.CoreChoices);

        var opts = new VgmOpenConfig
        {
            Rate = analysisRate,
            LoopMode = VgmLoopMode.Repeat,
            Quality = VgmQuality.Linear, // faster offline analysis with negligible LUFS impact
            Repeats = 0,                 // measure single pass (intro + loop once if looped)
            LimitTicks = 0,
            FadeSeconds = 0,
            MasterGain = 1.0,
        };
        ExternalBankLoader.ApplyTo(player, opts, settings.Banks);
        player.Open(opts);

        var analyzedCores = player.GetTracks()
            .Select(t => new ResolvedChipCoreVersion(
                t.Key.Chip,
                t.Core.Variant,
                t.Key.Instance,
                t.Core.Id,
                t.Core.Version,
                t.Core.Revision))
            .ToList();

        var meter = new LoudnessMeter(analysisRate);
        var truePeak = new TruePeakDetector();
        float samplePeak = 0f;

        const ulong chunkFrames = 2048;
        float[] pcm = new float[chunkFrames * 2];

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ulong frames = player.Pull(pcm, chunkFrames);
            if (frames == 0)
                break;

            int n = (int)frames;
            meter.Process(pcm, n, trackIntegrated: true);
            for (int f = 0; f < n; f++)
            {
                float l = pcm[f * 2];
                float r = pcm[f * 2 + 1];
                truePeak.ProcessFrame(l, r);
                float sp = Math.Max(Math.Abs(l), Math.Abs(r));
                if (sp > samplePeak)
                    samplePeak = sp;
            }
        }

        double integrated = meter.FinalizeIntegrated();
        double samplePeakDb = samplePeak > 1e-9f ? 20.0 * Math.Log10(samplePeak) : -180.0;
        return new LoudnessAnalysisResult(
            integrated,
            truePeak.MaxTruePeakDb,
            samplePeakDb,
            info.Ticks,
            settings.ComputeAnalysisConfigHash(),
            analyzedCores);
    }
}
