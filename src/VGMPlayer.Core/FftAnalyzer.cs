namespace VGMPlayer.Core;

/// <summary>
/// Radix-2 Cooley-Tukey FFT analyzer with Hann window and logarithmic display binning.
/// </summary>
public sealed class FftAnalyzer
{
    public const int FftSize = 2048;
    public const int DisplayBins = 64;
    private const float MinDb = -90f;
    private const float MaxDb = 0f;

    private readonly float[] _window = new float[FftSize];
    private readonly float[] _monoRing = new float[FftSize];
    private readonly double[] _re = new double[FftSize];
    private readonly double[] _im = new double[FftSize];
    private readonly float[] _smoothedDb = new float[DisplayBins];
    private readonly float[] _peakHoldDb = new float[DisplayBins];
    private int _writeIdx;
    private double _windowNorm;

    public FftAnalyzer()
    {
        double sum = 0.0;
        for (int i = 0; i < FftSize; i++)
        {
            double w = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (FftSize - 1)));
            _window[i] = (float)w;
            sum += w;
        }
        _windowNorm = 2.0 / Math.Max(1.0, sum);
        Reset();
    }

    public void Reset()
    {
        Array.Clear(_monoRing);
        _writeIdx = 0;
        Array.Fill(_smoothedDb, MinDb);
        Array.Fill(_peakHoldDb, MinDb);
    }

    public void PushInterleaved(ReadOnlySpan<float> stereo, int frames)
    {
        for (int f = 0; f < frames; f++)
        {
            float m = 0.5f * (stereo[f * 2] + stereo[f * 2 + 1]);
            _monoRing[_writeIdx] = float.IsFinite(m) ? m : 0f;
            _writeIdx++;
            if (_writeIdx == FftSize)
                _writeIdx = 0;
        }
    }

    public void ComputeDisplayBins(double sampleRate, float[] outDb, float[] outPeakHoldDb)
    {
        for (int i = 0; i < FftSize; i++)
        {
            int srcIdx = (_writeIdx + i) % FftSize;
            _re[i] = _monoRing[srcIdx] * _window[i];
            _im[i] = 0.0;
        }

        RunFftInPlace(_re, _im);

        double nyquist = sampleRate * 0.5;
        double minFreq = 20.0;
        double maxFreq = Math.Min(20000.0, nyquist);
        double logRatio = Math.Log(maxFreq / minFreq);
        int halfSize = FftSize / 2;

        for (int b = 0; b < DisplayBins; b++)
        {
            double fLow = minFreq * Math.Exp(logRatio * b / DisplayBins);
            double fHigh = minFreq * Math.Exp(logRatio * (b + 1) / DisplayBins);

            int kStart = Math.Clamp((int)Math.Floor(fLow * FftSize / sampleRate), 1, halfSize - 1);
            int kEnd = Math.Clamp((int)Math.Ceiling(fHigh * FftSize / sampleRate), kStart, halfSize - 1);

            double maxMag = 0.0;
            for (int k = kStart; k <= kEnd; k++)
            {
                double mag = Math.Sqrt(_re[k] * _re[k] + _im[k] * _im[k]) * _windowNorm;
                if (mag > maxMag)
                    maxMag = mag;
            }

            float db = maxMag > 1e-6 ? (float)(20.0 * Math.Log10(maxMag)) : MinDb;
            db = Math.Clamp(db, MinDb, MaxDb);

            // Fast rise, gentle release for smooth display
            _smoothedDb[b] = db > _smoothedDb[b]
                ? db
                : _smoothedDb[b] * 0.78f + db * 0.22f;

            if (_smoothedDb[b] >= _peakHoldDb[b])
                _peakHoldDb[b] = _smoothedDb[b];
            else
                _peakHoldDb[b] = Math.Max(MinDb, _peakHoldDb[b] - 0.6f);

            outDb[b] = _smoothedDb[b];
            outPeakHoldDb[b] = _peakHoldDb[b];
        }
    }

    private static void RunFftInPlace(double[] re, double[] im)
    {
        int n = re.Length;
        int j = 0;
        for (int i = 1; i < n; i++)
        {
            int bit = n >> 1;
            while ((j & bit) != 0)
            {
                j ^= bit;
                bit >>= 1;
            }
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }

        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = -2.0 * Math.PI / len;
            double wLenRe = Math.Cos(ang);
            double wLenIm = Math.Sin(ang);
            int half = len >> 1;
            for (int i = 0; i < n; i += len)
            {
                double wRe = 1.0;
                double wIm = 0.0;
                for (int k = 0; k < half; k++)
                {
                    int even = i + k;
                    int odd = even + half;
                    double tRe = re[odd] * wRe - im[odd] * wIm;
                    double tIm = re[odd] * wIm + im[odd] * wRe;
                    re[odd] = re[even] - tRe;
                    im[odd] = im[even] - tIm;
                    re[even] += tRe;
                    im[even] += tIm;

                    double nextWRe = wRe * wLenRe - wIm * wLenIm;
                    wIm = wRe * wLenIm + wIm * wLenRe;
                    wRe = nextWRe;
                }
            }
        }
    }
}
