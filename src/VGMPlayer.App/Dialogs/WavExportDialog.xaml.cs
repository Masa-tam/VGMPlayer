using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using VGMPlayer.Core;
using VGMPlayer.Native;

namespace VGMPlayer.App.Dialogs;

public partial class WavExportDialog : Window
{
    private readonly TrackPlaybackSettings _settings;
    private readonly bool _loudnessEnabled;
    private readonly double _maxBoostDb;
    private readonly EqConfiguration _eq;
    private readonly float _masterVolume;
    private readonly IReadOnlyDictionary<VgmChipKey, (double Gain, bool Mute, bool Solo)>? _chipControls;
    private CancellationTokenSource? _cts;
    private bool _running;

    public WavExportDialog(
        string trackTitle,
        TrackPlaybackSettings settings,
        bool loudnessEnabled,
        double maxBoostDb,
        EqConfiguration eq,
        float masterVolume,
        IReadOnlyDictionary<VgmChipKey, (double Gain, bool Mute, bool Solo)>? chipControls,
        string? loudnessSummary = null)
    {
        InitializeComponent();
        _settings = settings;
        _loudnessEnabled = loudnessEnabled;
        _maxBoostDb = maxBoostDb;
        _eq = eq;
        _masterVolume = masterVolume;
        _chipControls = chipControls;

        TrackNameText.Text = trackTitle;
        string defaultOut = Path.ChangeExtension(settings.FilePath, ".wav");
        OutputPathBox.Text = defaultOut;
        FormatCombo.SelectedIndex = 0;

        for (int i = 0; i < RateCombo.Items.Count; i++)
        {
            if (RateCombo.Items[i] is ComboBoxItem item &&
                string.Equals(item.Tag as string, settings.SampleRate.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
            {
                RateCombo.SelectedIndex = i;
                break;
            }
        }
        if (RateCombo.SelectedIndex < 0)
            RateCombo.SelectedIndex = 1;

        LoudnessInfoText.Text = loudnessSummary ?? string.Empty;
        LoudnessInfoText.Visibility = string.IsNullOrEmpty(loudnessSummary) ? Visibility.Collapsed : Visibility.Visible;
        LoudnessInfoText.Opacity = ApplyDspCheck.IsChecked == true ? 1.0 : 0.5;
    }

    private void ApplyDspCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (ApplyChipControlsCheck is not null)
            ApplyChipControlsCheck.IsEnabled = ApplyDspCheck.IsChecked == true;
        if (LoudnessInfoText is not null)
            LoudnessInfoText.Opacity = ApplyDspCheck.IsChecked == true ? 1.0 : 0.5;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Filter = AppLanguage.T("WAV ファイル (*.wav)|*.wav", "WAV Files (*.wav)|*.wav"),
            FileName = Path.GetFileName(OutputPathBox.Text),
        };
        if (dlg.ShowDialog(this) == true)
            OutputPathBox.Text = dlg.FileName;
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        string outPath = OutputPathBox.Text.Trim();
        if (string.IsNullOrEmpty(outPath))
        {
            MessageBox.Show(this, AppLanguage.T("出力先ファイルパスを指定してください。", "Please specify an output file path."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_settings.LoopMode == LoopModeSetting.Unbounded)
        {
            MessageBox.Show(this, AppLanguage.T("無期限ループ設定の曲は WAV 出力できません。", "Cannot export a track configured for unbounded looping to WAV."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var fmt = (FormatCombo.SelectedItem as ComboBoxItem)?.Tag as string == "F32" ? VgmWavFormat.F32 : VgmWavFormat.S16;
        uint rate = uint.Parse((RateCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "48000", CultureInfo.InvariantCulture);

        var opts = new WavExportOptions(
            outPath,
            fmt,
            rate,
            ApplyDspCheck.IsChecked == true,
            ApplyChipControlsCheck.IsChecked == true,
            _loudnessEnabled,
            _settings.TargetLufs,
            _settings.MeasuredLufs,
            _maxBoostDb,
            _eq,
            _masterVolume,
            _chipControls);

        _cts = new CancellationTokenSource();
        _running = true;
        ExportBtn.IsEnabled = false;
        CancelBtn.Content = AppLanguage.T("キャンセル", "Cancel");
        StatusText.Text = AppLanguage.T("出力中...", "Exporting...");
        ExportProgress.Value = 0;

        var progress = new Progress<double>(v =>
        {
            ExportProgress.Value = v;
            StatusText.Text = AppLanguage.T($"出力中... {v * 100:F0}%", $"Exporting... {v * 100:F0}%");
        });

        try
        {
            await Task.Run(() => WavExporter.Export(_settings, opts, progress, _cts.Token));
            StatusText.Text = AppLanguage.T("出力が完了しました。", "Export completed.");
            MessageBox.Show(this, AppLanguage.T($"WAV 出力が完了しました:\n{outPath}", $"WAV export completed:\n{outPath}"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = AppLanguage.T("キャンセルしました。", "Canceled.");
        }
        catch (Exception ex)
        {
            StatusText.Text = AppLanguage.T($"エラー: {ex.Message}", $"Error: {ex.Message}");
            MessageBox.Show(this, AppLanguage.T($"WAV 出力に失敗しました:\n{ex.Message}", $"WAV export failed:\n{ex.Message}"), Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _running = false;
            _cts?.Dispose();
            _cts = null;
            ExportBtn.IsEnabled = true;
            CancelBtn.Content = AppLanguage.T("閉じる", "Close");
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_running)
        {
            _cts?.Cancel();
            return;
        }
        Close();
    }
}
