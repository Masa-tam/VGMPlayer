using System.Globalization;
using System.Text;
using System.Windows;
using VGMPlayer.Core;

namespace VGMPlayer.App.Dialogs;

public partial class PcmPitchDialog : Window
{
    private readonly ChipVoiceView _voice;
    private readonly PcmPitchService _service;

    public PcmPitchDialog(string chipName, ChipVoiceView voice, PcmPitchService service)
    {
        InitializeComponent();
        _voice = voice;
        _service = service;

        VoiceHeaderText.Text = $"{chipName} — {voice.Name}";

        var sb = new StringBuilder();
        if (voice.PcmSampleKey is { } sk)
            sb.AppendLine(AppLanguage.T(
                $"形式: {sk.Format}  /  サンプル数: {sk.SampleCount:N0}  /  ID: {sk.Sha256Hex[..12]}…",
                $"Format: {sk.Format}  /  Samples: {sk.SampleCount:N0}  /  ID: {sk.Sha256Hex[..12]}…"));
        sb.AppendLine(AppLanguage.T(
            $"現在の再生速度: {voice.PcmSpeed:F1} samples/s ({voice.PcmSpeed / 1000.0:F2} kS/s)",
            $"Current playback rate: {voice.PcmSpeed:F1} samples/s ({voice.PcmSpeed / 1000.0:F2} kS/s)"));

        if (voice.PcmCacheKey is not null && service.TryGetEntry(voice.PcmCacheKey, out var entry))
        {
            if (entry.HasPitch)
            {
                double autoHz = entry.CyclesPerSample * voice.PcmSpeed;
                string per = entry.HasPeriodicity
                    ? AppLanguage.T($" (周期性 {entry.Periodicity:F2})", $" (periodicity {entry.Periodicity:F2})")
                    : string.Empty;
                sb.AppendLine(AppLanguage.T($"自動推定: {autoHz:F1} Hz{per}", $"Auto-estimated: {autoHz:F1} Hz{per}"));
            }
            else
            {
                sb.AppendLine(AppLanguage.T("自動推定: 判定不能", "Auto-estimated: undetermined"));
            }

            if (entry.ManualCyclesPerSample.HasValue)
            {
                double manHz = entry.ManualCyclesPerSample.Value * voice.PcmSpeed;
                sb.Append(AppLanguage.T($"手動補正: {manHz:F1} Hz (適用中)", $"Manual override: {manHz:F1} Hz (active)"));
                PitchInputBox.Text = manHz.ToString("0.0", CultureInfo.InvariantCulture);
            }
            else
            {
                ClearBtn.IsEnabled = false;
                if (voice.HasNote)
                    PitchInputBox.Text = $"{voice.NoteName}{voice.Octave}";
                else if (voice.HasFrequency && voice.FrequencyHz > 0)
                    PitchInputBox.Text = voice.FrequencyHz.ToString("0.0", CultureInfo.InvariantCulture);
            }
        }
        else
        {
            ClearBtn.IsEnabled = false;
            sb.Append(AppLanguage.T("キャッシュ: 未登録", "Cache: none"));
        }

        SampleInfoText.Text = sb.ToString().TrimEnd();
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_voice.PcmCacheKey is null || _voice.PcmSampleKey is null || _voice.PcmSpeed <= 0.0)
        {
            MessageBox.Show(
                this,
                AppLanguage.T(
                    "この PCM 音声はまだ識別されていないか、再生速度が不明です。",
                    "This PCM sample has not been identified yet or its playback rate is unknown."),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!PcmPitchService.TryParseNoteOrHz(PitchInputBox.Text, 440.0, out double refHz))
        {
            MessageBox.Show(
                this,
                AppLanguage.T(
                    "音名（例: C4, A#3, Eb5）または周波数 Hz（16〜24000）を入力してください。",
                    "Enter a note name (e.g. C4, A#3, Eb5) or frequency in Hz (16–24000)."),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _service.SetManualPitch(
            _voice.PcmCacheKey,
            _voice.PcmSampleKey,
            _voice.PcmRelStart,
            _voice.PcmHasLoop,
            _voice.PcmRelLoop,
            refHz,
            _voice.PcmSpeed);

        DialogResult = true;
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (_voice.PcmCacheKey is not null)
            _service.ClearManualPitch(_voice.PcmCacheKey);
        DialogResult = true;
    }
}
