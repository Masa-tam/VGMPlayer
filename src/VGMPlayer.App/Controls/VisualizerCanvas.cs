using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;
using VGMPlayer.Core;

namespace VGMPlayer.App.Controls;

/// <summary>
/// High-performance CPU-backed SkiaSharp visualizer surface rendered into a WPF WriteableBitmap.
/// Zero OpenTK/GL dependency and zero airspace issues.
/// </summary>
public abstract class SkiaBitmapControl : FrameworkElement
{
    private WriteableBitmap? _bitmap;
    private int _pixelWidth;
    private int _pixelHeight;

    protected SkiaBitmapControl()
    {
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 4 || h < 4)
            return;

        var dpi = VisualTreeHelper.GetDpi(this);
        int pw = Math.Max(4, (int)Math.Ceiling(w * dpi.DpiScaleX));
        int ph = Math.Max(4, (int)Math.Ceiling(h * dpi.DpiScaleY));

        if (_bitmap is null || _pixelWidth != pw || _pixelHeight != ph)
        {
            _bitmap = new WriteableBitmap(pw, ph, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32, null);
            _pixelWidth = pw;
            _pixelHeight = ph;
        }

        _bitmap.Lock();
        try
        {
            var info = new SKImageInfo(pw, ph, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info, _bitmap.BackBuffer, _bitmap.BackBufferStride);
            if (surface is not null)
            {
                var canvas = surface.Canvas;
                canvas.Save();
                canvas.Scale((float)dpi.DpiScaleX, (float)dpi.DpiScaleY);
                Draw(canvas, (float)w, (float)h);
                canvas.Restore();
            }
            _bitmap.AddDirtyRect(new Int32Rect(0, 0, pw, ph));
        }
        finally
        {
            _bitmap.Unlock();
        }

        drawingContext.DrawImage(_bitmap, new Rect(0, 0, w, h));
    }

    protected abstract void Draw(SKCanvas canvas, float width, float height);
}

public sealed class MasterVisualizerControl : SkiaBitmapControl
{
    private static readonly SKTypeface UiTypeface = ResolveJapaneseTypeface(SKFontStyle.Normal);
    private static readonly SKTypeface UiBoldTypeface = ResolveJapaneseTypeface(SKFontStyle.Bold);

    private VisualizerSnapshot? _snapshot;
    private bool _isDark = true;

    private static SKTypeface ResolveJapaneseTypeface(SKFontStyle style)
    {
        string[] candidates = ["Yu Gothic UI", "Meiryo UI", "Meiryo", "Noto Sans JP", "MS UI Gothic"];
        foreach (string name in candidates)
        {
            var tf = SKFontManager.Default.MatchFamily(name, style);
            if (tf is not null && tf.ContainsGlyph('あ') && tf.ContainsGlyph('A'))
                return tf;
            tf?.Dispose();
        }

        var matched = SKFontManager.Default.MatchCharacter("Yu Gothic UI", style, ["ja-JP", "ja"], 'あ');
        if (matched is not null)
            return matched;

        return SKFontManager.Default.MatchCharacter('あ') ?? SKTypeface.Default;
    }

    public void UpdateSnapshot(VisualizerSnapshot snapshot, bool isDark)
    {
        _snapshot = snapshot;
        _isDark = isDark;
        InvalidateVisual();
    }

    protected override void Draw(SKCanvas canvas, float width, float height)
    {
        var bg = _isDark ? new SKColor(0x13, 0x16, 0x1C) : new SKColor(0xF8, 0xFA, 0xFC);
        var panel = _isDark ? new SKColor(0x1B, 0x1F, 0x28) : new SKColor(0xFF, 0xFF, 0xFF);
        var grid = _isDark ? new SKColor(0x2D, 0x34, 0x42) : new SKColor(0xDC, 0xE3, 0xEC);
        var text = _isDark ? new SKColor(0xE6, 0xEA, 0xF2) : new SKColor(0x1A, 0x23, 0x32);
        var muted = _isDark ? new SKColor(0x8C, 0x96, 0xAA) : new SKColor(0x5D, 0x6B, 0x80);
        var accent = _isDark ? new SKColor(0x38, 0xBD, 0xF8) : new SKColor(0x02, 0x84, 0xC7);
        var green = new SKColor(0x34, 0xD3, 0x99);
        var amber = new SKColor(0xFB, 0xBF, 0x24);
        var red = new SKColor(0xF8, 0x71, 0x71);

        canvas.Clear(bg);

        using var panelPaint = new SKPaint { Color = panel, IsAntialias = true };
        using var borderPaint = new SKPaint { Color = grid, IsStroke = true, StrokeWidth = 1f, IsAntialias = true };
        using var labelFont = new SKFont(UiTypeface, 10f);
        using var titleFont = new SKFont(UiBoldTypeface, 10.5f);
        using var textPaint = new SKPaint { Color = text, IsAntialias = true };
        using var mutedPaint = new SKPaint { Color = muted, IsAntialias = true };

        float pad = 8f;
        float meterH = 62f;
        float remaining = Math.Max(120f, height - meterH - pad * 4);
        float specH = remaining * 0.56f;
        float waveH = remaining * 0.44f;

        // 1. Stereo Level Meter + LUFS readout
        var meterRect = new SKRect(pad, pad, width - pad, pad + meterH);
        DrawCard(canvas, meterRect, panelPaint, borderPaint);
        DrawStereoMeters(canvas, meterRect, _snapshot, grid, textPaint, mutedPaint, labelFont, titleFont, green, amber, red);

        // 2. Spectrum Analyzer
        var specRect = new SKRect(pad, meterRect.Bottom + pad, width - pad, meterRect.Bottom + pad + specH);
        DrawCard(canvas, specRect, panelPaint, borderPaint);
        DrawSpectrum(canvas, specRect, _snapshot, grid, mutedPaint, labelFont, titleFont, accent, green, amber, red);

        // 3. Stereo Oscilloscope
        var waveRect = new SKRect(pad, specRect.Bottom + pad, width - pad, specRect.Bottom + pad + waveH);
        DrawCard(canvas, waveRect, panelPaint, borderPaint);
        DrawWaveform(canvas, waveRect, _snapshot, grid, mutedPaint, titleFont, accent, amber);
    }

    private static void DrawCard(SKCanvas canvas, SKRect rect, SKPaint fill, SKPaint border)
    {
        canvas.DrawRoundRect(rect, 6f, 6f, fill);
        canvas.DrawRoundRect(rect, 6f, 6f, border);
    }

    private static void DrawStereoMeters(
        SKCanvas canvas, SKRect rect, VisualizerSnapshot? snap,
        SKColor grid, SKPaint textPaint, SKPaint mutedPaint,
        SKFont labelFont, SKFont titleFont,
        SKColor green, SKColor amber, SKColor red)
    {
        float left = rect.Left + 10f;
        float right = rect.Right - 10f;
        float barLeft = left + 18f;
        float barRight = right - 110f;
        if (barRight < barLeft + 40f)
            barRight = right;

        canvas.DrawText("レベルメーター (L / R) & ラウドネス (最終出力)", left, rect.Top + 14f, titleFont, mutedPaint);

        float pL = snap?.MasterPeakLeftDb ?? -90f;
        float pR = snap?.MasterPeakRightDb ?? -90f;
        float hL = snap?.MasterPeakHoldLeftDb ?? -90f;
        float hR = snap?.MasterPeakHoldRightDb ?? -90f;
        float rL = snap?.MasterRmsLeftDb ?? -90f;
        float rR = snap?.MasterRmsRightDb ?? -90f;

        DrawMeterBar(canvas, "L", new SKRect(barLeft, rect.Top + 21f, barRight, rect.Top + 32f), pL, rL, hL, grid, mutedPaint, labelFont, green, amber, red);
        DrawMeterBar(canvas, "R", new SKRect(barLeft, rect.Top + 37f, barRight, rect.Top + 48f), pR, rR, hR, grid, mutedPaint, labelFont, green, amber, red);

        // dB scale ticks (avoid -1/0 overlap)
        float[] ticks = [-60f, -36f, -24f, -12f, -6f, 0f];
        foreach (float db in ticks)
        {
            float tx = barLeft + DbToNorm(db, -60f, 0f) * (barRight - barLeft);
            string label = db == 0f ? "0" : $"{db:0}";
            float offset = db == 0f ? -4f : -7f;
            canvas.DrawText(label, tx + offset, rect.Top + 58f, labelFont, mutedPaint);
        }

        // LUFS summary on right side
        if (right - barRight >= 90f)
        {
            float rx = barRight + 10f;
            string mStr = FormatLufs(snap?.MomentaryLufs ?? double.NegativeInfinity);
            string sStr = FormatLufs(snap?.ShortTermLufs ?? double.NegativeInfinity);
            string iStr = FormatLufs(snap?.IntegratedLufs ?? double.NegativeInfinity);
            string tpStr = snap is not null && snap.TruePeakDb > -100 ? $"{snap.TruePeakDb:F1}" : "-∞";
            canvas.DrawText($"M: {mStr}  I: {iStr}", rx, rect.Top + 30f, labelFont, textPaint);
            canvas.DrawText($"S: {sStr}", rx, rect.Top + 43f, labelFont, mutedPaint);
            using var tpPaint = new SKPaint { Color = (snap?.Clipped == true) ? red : mutedPaint.Color, IsAntialias = true };
            canvas.DrawText($"TP: {tpStr} dBTP", rx, rect.Top + 56f, labelFont, tpPaint);
        }
    }

    private static void DrawMeterBar(
        SKCanvas canvas, string label, SKRect bar,
        float peakDb, float rmsDb, float holdDb,
        SKColor grid, SKPaint mutedPaint, SKFont labelFont,
        SKColor green, SKColor amber, SKColor red)
    {
        canvas.DrawText(label, bar.Left - 14f, bar.Bottom - 1f, labelFont, mutedPaint);

        using var bgPaint = new SKPaint { Color = grid.WithAlpha(110) };
        canvas.DrawRoundRect(bar, 2f, 2f, bgPaint);

        float rmsNorm = DbToNorm(rmsDb, -60f, 0f);
        float peakNorm = DbToNorm(peakDb, -60f, 0f);
        float holdNorm = DbToNorm(holdDb, -60f, 0f);

        using var shader = SKShader.CreateLinearGradient(
            new SKPoint(bar.Left, 0), new SKPoint(bar.Right, 0),
            [green, green, amber, red],
            [0.0f, 0.7f, 0.9f, 1.0f],
            SKShaderTileMode.Clamp);

        if (peakNorm > 0.002f)
        {
            using var peakPaint = new SKPaint { Shader = shader, Color = SKColors.White.WithAlpha(135) };
            canvas.DrawRoundRect(new SKRect(bar.Left, bar.Top, bar.Left + bar.Width * peakNorm, bar.Bottom), 2f, 2f, peakPaint);
        }

        if (rmsNorm > 0.002f)
        {
            using var rmsPaint = new SKPaint { Shader = shader };
            canvas.DrawRoundRect(new SKRect(bar.Left, bar.Top + 1f, bar.Left + bar.Width * rmsNorm, bar.Bottom - 1f), 2f, 2f, rmsPaint);
        }

        if (holdNorm > 0.01f)
        {
            float hx = bar.Left + bar.Width * holdNorm;
            using var holdPaint = new SKPaint { Color = holdDb >= -1f ? red : SKColors.White, StrokeWidth = 1.6f };
            canvas.DrawLine(hx, bar.Top, hx, bar.Bottom, holdPaint);
        }
    }

    private static void DrawSpectrum(
        SKCanvas canvas, SKRect rect, VisualizerSnapshot? snap,
        SKColor grid, SKPaint mutedPaint, SKFont labelFont, SKFont titleFont,
        SKColor accent, SKColor green, SKColor amber, SKColor red)
    {
        canvas.DrawText("スペクトラムアナライザー (FFT / 対数軸)", rect.Left + 10f, rect.Top + 15f, titleFont, mutedPaint);

        var plot = new SKRect(rect.Left + 10f, rect.Top + 22f, rect.Right - 10f, rect.Bottom - 18f);
        if (plot.Width < 10 || plot.Height < 10)
            return;

        using var gridPaint = new SKPaint { Color = grid.WithAlpha(120), StrokeWidth = 1f };
        foreach (float db in new[] { -72f, -54f, -36f, -18f, 0f })
        {
            float y = plot.Bottom - DbToNorm(db, -84f, 0f) * plot.Height;
            canvas.DrawLine(plot.Left, y, plot.Right, y, gridPaint);
        }

        double[] freqs = [50, 100, 250, 500, 1000, 2500, 5000, 10000, 16000];
        double minLog = Math.Log(20.0);
        double maxLog = Math.Log(20000.0);
        foreach (double f in freqs)
        {
            float t = (float)((Math.Log(f) - minLog) / (maxLog - minLog));
            float x = plot.Left + t * plot.Width;
            canvas.DrawLine(x, plot.Top, x, plot.Bottom, gridPaint);
            string lbl = f >= 1000 ? $"{f / 1000:0.#}k" : $"{f:0}";
            canvas.DrawText(lbl, x - 8f, plot.Bottom + 12f, labelFont, mutedPaint);
        }

        if (snap is null || snap.SpectrumDb.Length == 0)
            return;

        int bins = snap.SpectrumDb.Length;
        float barW = plot.Width / bins;
        float gap = Math.Min(1.5f, barW * 0.22f);

        using var barShader = SKShader.CreateLinearGradient(
            new SKPoint(0, plot.Bottom), new SKPoint(0, plot.Top),
            [accent, green, amber, red],
            [0.0f, 0.55f, 0.85f, 1.0f],
            SKShaderTileMode.Clamp);
        using var barPaint = new SKPaint { Shader = barShader };
        using var holdPaint = new SKPaint { Color = accent.WithAlpha(220), StrokeWidth = 1.4f };

        for (int i = 0; i < bins; i++)
        {
            float norm = DbToNorm(snap.SpectrumDb[i], -84f, 0f);
            float holdNorm = DbToNorm(snap.SpectrumPeakHoldDb[i], -84f, 0f);
            float x0 = plot.Left + i * barW + gap * 0.5f;
            float x1 = plot.Left + (i + 1) * barW - gap * 0.5f;
            float y = plot.Bottom - norm * plot.Height;
            if (norm > 0.005f)
                canvas.DrawRect(new SKRect(x0, y, Math.Max(x0 + 1f, x1), plot.Bottom), barPaint);

            if (holdNorm > 0.01f)
            {
                float hy = plot.Bottom - holdNorm * plot.Height;
                canvas.DrawLine(x0, hy, Math.Max(x0 + 1f, x1), hy, holdPaint);
            }
        }
    }

    private static void DrawWaveform(
        SKCanvas canvas, SKRect rect, VisualizerSnapshot? snap,
        SKColor grid, SKPaint mutedPaint, SKFont titleFont,
        SKColor leftColor, SKColor rightColor)
    {
        canvas.DrawText("リアルタイム波形 (L: 青 / R: 琥珀)", rect.Left + 10f, rect.Top + 15f, titleFont, mutedPaint);

        var plot = new SKRect(rect.Left + 10f, rect.Top + 22f, rect.Right - 10f, rect.Bottom - 8f);
        if (plot.Width < 10 || plot.Height < 10)
            return;

        using var gridPaint = new SKPaint { Color = grid.WithAlpha(120), StrokeWidth = 1f };
        float midY = (plot.Top + plot.Bottom) * 0.5f;
        canvas.DrawLine(plot.Left, midY, plot.Right, midY, gridPaint);
        canvas.DrawLine(plot.Left, plot.Top, plot.Right, plot.Top, gridPaint);
        canvas.DrawLine(plot.Left, plot.Bottom, plot.Right, plot.Bottom, gridPaint);

        if (snap is null || snap.WaveformLeft.Length < 2)
            return;

        DrawWavePath(canvas, plot, snap.WaveformRight, rightColor.WithAlpha(175));
        DrawWavePath(canvas, plot, snap.WaveformLeft, leftColor);
    }

    private static void DrawWavePath(SKCanvas canvas, SKRect plot, float[] samples, SKColor color)
    {
        int n = samples.Length;
        // Simple rising zero-crossing trigger in the first quarter for stable oscilloscope view
        int start = 0;
        int searchLimit = n / 4;
        for (int i = 1; i < searchLimit; i++)
        {
            if (samples[i - 1] < 0f && samples[i] >= 0f)
            {
                start = i;
                break;
            }
        }

        int count = n - start;
        if (count < 2)
            return;

        float midY = (plot.Top + plot.Bottom) * 0.5f;
        float amp = plot.Height * 0.46f;

        using var path = new SKPath();
        for (int i = 0; i < count; i++)
        {
            float x = plot.Left + (float)i / (count - 1) * plot.Width;
            float s = Math.Clamp(samples[start + i], -1f, 1f);
            float y = midY - s * amp;
            if (i == 0) path.MoveTo(x, y);
            else path.LineTo(x, y);
        }

        using var paint = new SKPaint
        {
            Color = color,
            IsStroke = true,
            StrokeWidth = 1.4f,
            IsAntialias = true,
        };
        canvas.DrawPath(path, paint);
    }

    private static float DbToNorm(float db, float minDb, float maxDb)
        => Math.Clamp((db - minDb) / (maxDb - minDb), 0f, 1f);

    private static string FormatLufs(double val)
        => double.IsFinite(val) && val > -70.0 ? $"{val:F1}" : "-∞";
}

public sealed class MiniLevelMeterControl : SkiaBitmapControl
{
    private float _leftDb = -90f;
    private float _rightDb = -90f;
    private bool _isDark = true;

    public void UpdateLevels(float leftDb, float rightDb, bool isDark)
    {
        if (Math.Abs(_leftDb - leftDb) < 0.25f && Math.Abs(_rightDb - rightDb) < 0.25f && _isDark == isDark)
            return;
        _leftDb = leftDb;
        _rightDb = rightDb;
        _isDark = isDark;
        InvalidateVisual();
    }

    protected override void Draw(SKCanvas canvas, float width, float height)
    {
        var track = _isDark ? new SKColor(0x2A, 0x30, 0x3D) : new SKColor(0xDE, 0xE5, 0xEE);
        var green = new SKColor(0x34, 0xD3, 0x99);
        var amber = new SKColor(0xFB, 0xBF, 0x24);
        var red = new SKColor(0xF8, 0x71, 0x71);

        canvas.Clear(SKColors.Transparent);
        using var bg = new SKPaint { Color = track };
        using var shader = SKShader.CreateLinearGradient(
            new SKPoint(0, 0), new SKPoint(width, 0),
            [green, green, amber, red],
            [0.0f, 0.7f, 0.9f, 1.0f],
            SKShaderTileMode.Clamp);
        using var fg = new SKPaint { Shader = shader };

        float h = (height - 2f) * 0.5f;
        var lRect = new SKRect(0, 0, width, h);
        var rRect = new SKRect(0, h + 2f, width, height);

        canvas.DrawRoundRect(lRect, 2f, 2f, bg);
        canvas.DrawRoundRect(rRect, 2f, 2f, bg);

        float ln = Math.Clamp((_leftDb + 60f) / 60f, 0f, 1f);
        float rn = Math.Clamp((_rightDb + 60f) / 60f, 0f, 1f);
        if (ln > 0.01f)
            canvas.DrawRoundRect(new SKRect(0, 0, width * ln, h), 2f, 2f, fg);
        if (rn > 0.01f)
            canvas.DrawRoundRect(new SKRect(0, h + 2f, width * rn, height), 2f, 2f, fg);
    }
}

public sealed class ChipScopeMeterControl : SkiaBitmapControl
{
    private static readonly SKTypeface MonoTypeface = SKTypeface.FromFamilyName("Consolas") ?? SKTypeface.Default;

    private float _peakLDb = -90f;
    private float _peakRDb = -90f;
    private float _holdLDb = -90f;
    private float _holdRDb = -90f;
    private bool _clipped;
    private float[]? _waveL;
    private float[]? _waveR;
    private bool _showWaveform = true;
    private bool _isDark = true;

    public void Update(
        float peakLDb,
        float peakRDb,
        float holdLDb,
        float holdRDb,
        bool clipped,
        float[]? waveL,
        float[]? waveR,
        bool showWaveform,
        bool isDark)
    {
        _peakLDb = peakLDb;
        _peakRDb = peakRDb;
        _holdLDb = holdLDb;
        _holdRDb = holdRDb;
        _clipped = clipped;
        _waveL = waveL;
        _waveR = waveR;
        _showWaveform = showWaveform;
        _isDark = isDark;
        InvalidateVisual();
    }

    protected override void Draw(SKCanvas canvas, float width, float height)
    {
        var scopeBg = _isDark ? new SKColor(0x10, 0x13, 0x19) : new SKColor(0xF1, 0xF5, 0xF9);
        var border = _isDark ? new SKColor(0x2A, 0x31, 0x40) : new SKColor(0xCB, 0xD5, 0xE1);
        var trackBg = _isDark ? new SKColor(0x25, 0x2B, 0x37) : new SKColor(0xDE, 0xE5, 0xEE);
        var textColor = _isDark ? new SKColor(0xC8, 0xD0, 0xDE) : new SKColor(0x33, 0x41, 0x55);
        var holdColor = _isDark ? new SKColor(0xF8, 0xFA, 0xFC) : new SKColor(0x0F, 0x17, 0x2A);
        var leftColor = _isDark ? new SKColor(0x38, 0xBD, 0xF8) : new SKColor(0x02, 0x84, 0xC7);
        var rightColor = _isDark ? new SKColor(0xA7, 0x8B, 0xFA) : new SKColor(0x7C, 0x3A, 0xED);
        var green = new SKColor(0x34, 0xD3, 0x99);
        var amber = new SKColor(0xFB, 0xBF, 0x24);
        var red = new SKColor(0xF8, 0x71, 0x71);

        canvas.Clear(SKColors.Transparent);

        float meterTop = 0f;
        if (_showWaveform && height >= 42f)
        {
            float scopeHeight = height - 24f;
            var scopeRect = new SKRect(0.5f, 0.5f, width - 0.5f, scopeHeight - 0.5f);
            using var bgPaint = new SKPaint { Color = scopeBg, IsAntialias = true };
            using var borderPaint = new SKPaint { Color = border, IsStroke = true, StrokeWidth = 1f, IsAntialias = true };
            canvas.DrawRoundRect(scopeRect, 3f, 3f, bgPaint);
            canvas.DrawRoundRect(scopeRect, 3f, 3f, borderPaint);

            float midY = (scopeRect.Top + scopeRect.Bottom) * 0.5f;
            using var zeroPaint = new SKPaint { Color = border.WithAlpha(140), IsStroke = true, StrokeWidth = 1f };
            canvas.DrawLine(scopeRect.Left + 2f, midY, scopeRect.Right - 2f, midY, zeroPaint);

            if (_waveL is not null && _waveL.Length > 1)
            {
                if (_waveR is not null && _waveR.Length == _waveL.Length)
                    DrawMiniWave(canvas, scopeRect, _waveR, rightColor.WithAlpha(170));
                DrawMiniWave(canvas, scopeRect, _waveL, leftColor);
            }

            meterTop = scopeHeight + 4f;
        }

        const float dbLabelWidth = 54f;
        float barWidth = Math.Max(20f, width - dbLabelWidth - 6f);
        float meterHeight = Math.Max(12f, height - meterTop);
        float halfH = (meterHeight - 2f) * 0.5f;

        using var trackPaint = new SKPaint { Color = trackBg };
        using var shader = SKShader.CreateLinearGradient(
            new SKPoint(0, 0), new SKPoint(barWidth, 0),
            [green, green, amber, red],
            [0.0f, 0.7f, 0.9f, 1.0f],
            SKShaderTileMode.Clamp);
        using var fgPaint = new SKPaint { Shader = shader };
        using var holdPaint = new SKPaint { Color = holdColor, StrokeWidth = 1.5f };

        var lBg = new SKRect(0, meterTop, barWidth, meterTop + halfH);
        var rBg = new SKRect(0, meterTop + halfH + 2f, barWidth, meterTop + meterHeight);
        canvas.DrawRoundRect(lBg, 2f, 2f, trackPaint);
        canvas.DrawRoundRect(rBg, 2f, 2f, trackPaint);

        float ln = Math.Clamp((_peakLDb + 60f) / 60f, 0f, 1f);
        float rn = Math.Clamp((_peakRDb + 60f) / 60f, 0f, 1f);
        if (ln > 0.005f)
            canvas.DrawRoundRect(new SKRect(0, lBg.Top, barWidth * ln, lBg.Bottom), 2f, 2f, fgPaint);
        if (rn > 0.005f)
            canvas.DrawRoundRect(new SKRect(0, rBg.Top, barWidth * rn, rBg.Bottom), 2f, 2f, fgPaint);

        float hl = Math.Clamp((_holdLDb + 60f) / 60f, 0f, 1f);
        float hr = Math.Clamp((_holdRDb + 60f) / 60f, 0f, 1f);
        if (hl > 0.01f)
            canvas.DrawLine(barWidth * hl, lBg.Top, barWidth * hl, lBg.Bottom, holdPaint);
        if (hr > 0.01f)
            canvas.DrawLine(barWidth * hr, rBg.Top, barWidth * hr, rBg.Bottom, holdPaint);

        float maxDb = Math.Max(_peakLDb, _peakRDb);
        string dbText = _clipped ? "CLIP!" : (maxDb <= -89f ? "-∞ dB" : $"{maxDb:F1} dB");
        using var font = new SKFont(MonoTypeface, 9.5f);
        using var textPaint = new SKPaint { Color = _clipped ? red : textColor, IsAntialias = true };
        float textY = meterTop + meterHeight * 0.5f + 3.2f;
        canvas.DrawText(dbText, width, textY, SKTextAlign.Right, font, textPaint);
    }

    private static void DrawMiniWave(SKCanvas canvas, SKRect rect, float[] samples, SKColor color)
    {
        int n = samples.Length;
        int start = 0;
        int searchLimit = n / 4;
        for (int i = 1; i < searchLimit; i++)
        {
            if (samples[i - 1] < 0f && samples[i] >= 0f)
            {
                start = i;
                break;
            }
        }

        int count = n - start;
        if (count < 2)
            return;

        float left = rect.Left + 2f;
        float w = Math.Max(1f, rect.Width - 4f);
        float midY = (rect.Top + rect.Bottom) * 0.5f;
        float amp = (rect.Height - 6f) * 0.46f;

        using var path = new SKPath();
        for (int i = 0; i < count; i++)
        {
            float x = left + (float)i / (count - 1) * w;
            float s = Math.Clamp(samples[start + i], -1f, 1f);
            float y = midY - s * amp;
            if (i == 0) path.MoveTo(x, y);
            else path.LineTo(x, y);
        }

        using var paint = new SKPaint
        {
            Color = color,
            IsStroke = true,
            StrokeWidth = 1.2f,
            IsAntialias = true,
        };
        canvas.DrawPath(path, paint);
    }
}

public readonly record struct KeyboardNoteState(int Midi, bool IsManualPcm, bool IsAutoPcm);

public sealed class ChipKeyboardControl : SkiaBitmapControl
{
    private const int MinMidi = 24;  // C1
    private const int MaxMidi = 108; // C8
    private static readonly int[] WhiteOffsets = [0, 2, 4, 5, 7, 9, 11];
    private static readonly bool[] IsBlackSemitone = [false, true, false, true, false, false, true, false, true, false, true, false];
    private static readonly SKTypeface LabelTypeface = SKTypeface.FromFamilyName("Consolas") ?? SKTypeface.Default;

    private List<KeyboardNoteState> _notes = [];
    private string _lastSig = string.Empty;
    private bool _isDark = true;

    public void Update(IReadOnlyList<KeyboardNoteState> activeNotes, bool isDark)
    {
        var sigBuilder = new System.Text.StringBuilder();
        sigBuilder.Append(isDark ? 'D' : 'L');
        for (int i = 0; i < activeNotes.Count; i++)
        {
            var n = activeNotes[i];
            sigBuilder.Append(',').Append(n.Midi).Append(n.IsManualPcm ? 'M' : n.IsAutoPcm ? 'A' : 'S');
        }
        string sig = sigBuilder.ToString();
        if (sig == _lastSig)
            return;

        _lastSig = sig;
        _isDark = isDark;
        _notes = activeNotes.Count > 0 ? activeNotes.ToList() : [];
        InvalidateVisual();
    }

    protected override void Draw(SKCanvas canvas, float width, float height)
    {
        var bg = _isDark ? new SKColor(0x10, 0x13, 0x19) : new SKColor(0xE2, 0xE8, 0xF0);
        var whiteKey = _isDark ? new SKColor(0xDC, 0xE2, 0xEC) : new SKColor(0xFF, 0xFF, 0xFF);
        var whiteBorder = _isDark ? new SKColor(0x28, 0x2F, 0x3C) : new SKColor(0x94, 0xA3, 0xB8);
        var blackKey = _isDark ? new SKColor(0x1E, 0x24, 0x30) : new SKColor(0x1E, 0x29, 0x3B);
        var synthActive = new SKColor(0x38, 0xBD, 0xF8);
        var autoPcmActive = new SKColor(0xF5, 0x9E, 0x0B);
        var manualPcmActive = new SKColor(0xEC, 0x48, 0x99);
        var labelColor = _isDark ? new SKColor(0x47, 0x55, 0x69) : new SKColor(0x64, 0x74, 0x8B);

        canvas.Clear(bg);

        // Count white keys (C1..C8 inclusive = 50 white keys)
        const int totalWhite = 50;
        float whiteW = width / totalWhite;
        float blackW = whiteW * 0.62f;
        float blackH = height * 0.60f;

        var noteMap = new Dictionary<int, KeyboardNoteState>(_notes.Count);
        foreach (var n in _notes)
        {
            if (n.Midi is < MinMidi or > MaxMidi)
                continue;
            if (!noteMap.TryGetValue(n.Midi, out var existing) || n.IsManualPcm || (n.IsAutoPcm && !existing.IsManualPcm))
                noteMap[n.Midi] = n;
        }

        using var whitePaint = new SKPaint { IsAntialias = false };
        using var borderPaint = new SKPaint { Color = whiteBorder, IsStroke = true, StrokeWidth = 0.7f };
        using var font = new SKFont(LabelTypeface, 7.5f);
        using var textPaint = new SKPaint { Color = labelColor, IsAntialias = true };

        // Draw white keys
        int wIdx = 0;
        for (int midi = MinMidi; midi <= MaxMidi; midi++)
        {
            int semi = midi % 12;
            if (IsBlackSemitone[semi])
                continue;

            float x = wIdx * whiteW;
            var rect = new SKRect(x, 0, x + whiteW, height);
            whitePaint.Color = noteMap.TryGetValue(midi, out var st)
                ? (st.IsManualPcm ? manualPcmActive : st.IsAutoPcm ? autoPcmActive : synthActive)
                : whiteKey;

            canvas.DrawRect(rect, whitePaint);
            canvas.DrawRect(rect, borderPaint);

            if (semi == 0 && midi is >= 36 and <= 96 && whiteW >= 7f)
            {
                int octave = (midi / 12) - 1;
                canvas.DrawText($"C{octave}", x + 1.5f, height - 2.5f, SKTextAlign.Left, font, textPaint);
            }
            wIdx++;
        }

        // Draw black keys
        using var blackPaint = new SKPaint { IsAntialias = false };
        wIdx = 0;
        for (int midi = MinMidi; midi <= MaxMidi; midi++)
        {
            int semi = midi % 12;
            if (!IsBlackSemitone[semi])
            {
                wIdx++;
                continue;
            }

            float x = wIdx * whiteW - blackW * 0.5f;
            var rect = new SKRect(x, 0, x + blackW, blackH);
            blackPaint.Color = noteMap.TryGetValue(midi, out var st)
                ? (st.IsManualPcm ? manualPcmActive : st.IsAutoPcm ? autoPcmActive : synthActive)
                : blackKey;

            canvas.DrawRect(rect, blackPaint);
            canvas.DrawRect(rect, borderPaint);
        }
    }
}
