using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using VGMPlayer.Core;
using VGMPlayer.Data;
using VGMPlayer.Native;

namespace VGMPlayer.App.Dialogs;

public partial class TrackOverrideDialog : Window
{
    private readonly TrackRecord _track;

    public TrackOverrideRecord? ResultOverride { get; private set; }
    public bool ResetRequested { get; private set; }

    public TrackOverrideDialog(TrackRecord track, AppSettings appSettings)
    {
        InitializeComponent();
        _track = track;
        TrackTitleText.Text = track.DisplayTitle;
        TrackPathText.Text = track.Path;

        var ov = track.Override;
        SelectByTag(LoopModeCombo, ov?.LoopMode?.ToString() ?? string.Empty);
        RepeatsBox.Text = ov?.Repeats?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        FadeBox.Text = ov?.FadeSeconds?.ToString("0.###", CultureInfo.InvariantCulture) ?? string.Empty;
        DurationBox.Text = ov?.DurationSeconds?.ToString("0.###", CultureInfo.InvariantCulture) ?? string.Empty;
        DurationBox.IsEnabled = track.IsProgramFormat;
        TargetLufsBox.Text = ov?.TargetLufs?.ToString("0.0", CultureInfo.InvariantCulture) ?? string.Empty;
        SelectByTag(ParseModeCombo, ov?.ParseMode?.ToString() ?? string.Empty);

        OpnaRhythmBox.Text = ov?.OpnaRhythmPath ?? string.Empty;
        Opl4RomBox.Text = ov?.Opl4RomPath ?? string.Empty;
        OpllBankBox.Text = ov?.OpllBankPath ?? string.Empty;
        OpllMelodyBox.Text = ov?.OpllMelodyPath ?? string.Empty;
        OpllRhythmBox.Text = ov?.OpllRhythmPath ?? string.Empty;
        Vrc7MelodyBox.Text = ov?.Vrc7MelodyPath ?? string.Empty;
        SelectByTag(MelodyModeCombo, ov?.MelodyMode?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);

        LoadDiagnostics(track, appSettings);
    }

    private void LoadDiagnostics(TrackRecord track, AppSettings appSettings)
    {
        var meta = new StringBuilder();
        meta.AppendLine(AppLanguage.T(
            $"形式: {track.FormatText}    長さ: {track.DurationText}",
            $"Format: {track.FormatText}    Length: {track.DurationText}"));
        meta.AppendLine(AppLanguage.T(
            $"ゲーム: {track.DisplayGame}    システム: {track.DisplaySystem}",
            $"Game: {track.DisplayGame}    System: {track.DisplaySystem}"));
        meta.AppendLine(AppLanguage.T(
            $"作曲者: {track.DisplayAuthor}    日付: {track.ReleaseDate}",
            $"Author: {track.DisplayAuthor}    Date: {track.ReleaseDate}"));
        meta.AppendLine(AppLanguage.T(
            $"LUFS: {track.LufsText}    作成者: {track.Creator}",
            $"LUFS: {track.LufsText}    Packager: {track.Creator}"));
        if (!string.IsNullOrWhiteSpace(track.AnalyzedCoresSummary))
            meta.AppendLine(AppLanguage.T($"解析コア: {track.AnalyzedCoresSummary}", $"Analyzed cores: {track.AnalyzedCoresSummary}"));
        if (!string.IsNullOrWhiteSpace(track.Notes))
            meta.AppendLine(AppLanguage.T($"注記: {track.Notes}", $"Notes: {track.Notes}"));
        MetaText.Text = meta.ToString().TrimEnd();

        var chipsSb = new StringBuilder();
        foreach (var c in track.Chips)
            chipsSb.AppendLine($"• {c.DisplayName} #{c.Instance}  ({c.ClockHz:N0} Hz, ID=0x{c.ChipId:X2}, Var={c.Variant})");
        ChipsBox.Text = chipsSb.Length > 0 ? chipsSb.ToString().TrimEnd() : AppLanguage.T("(なし)", "(None)");

        var wb = new StringBuilder();
        try
        {
            if (track.IsMissing)
            {
                WarningsBox.Text = AppLanguage.T("元ファイルが見つかりません。", "Source file not found.");
                return;
            }
            var settings = VgmDatabase.ResolvePlaybackSettings(track, appSettings);
            wb.AppendLine(AppLanguage.T(
                $"実効解析モード: {settings.ParseMode} ({(int)settings.ParseMode})",
                $"Effective parse mode: {settings.ParseMode} ({(int)settings.ParseMode})"));

            byte[] data = System.IO.File.ReadAllBytes(track.Path);
            var (limits, defaults) = VgmPlayerHandle.GetDefaults();
            using var player = new VgmPlayerHandle();
            player.AddStandard();
            player.Probe(data, settings.ParseMode, limits);
            var info = player.GetInfo();
            var volSb = new StringBuilder();
            for (ulong i = 0; i < info.ChipCount; i++)
            {
                var ch = player.GetChip(i);
                string volPart = string.Empty;
                try
                {
                    var vol = player.GetVolume(i);
                    string ssgPart = vol.HasSsg
                        ? $", SSG ×{vol.EffectiveSsg:0.###}" + (vol.Ssg != vol.EffectiveSsg / Math.Max(1e-9, vol.Master) ? AppLanguage.T(" (補正済)", " (adjusted)") : string.Empty)
                        : string.Empty;
                    volPart = $" [Main ×{vol.EffectiveMain:0.###}{ssgPart}]";
                }
                catch
                {
                    // Some formats/pseudo-chips may not expose volume info.
                }
                volSb.AppendLine($"• {ch.DisplayName} #{ch.Key.Instance}  ({ch.ClockHz:N0} Hz, ID=0x{ch.Key.Chip:X2}, Var={ch.Variant}){volPart}");
            }
            if (player.TryGetNsfMix(out var nsfMix))
            {
                var exps = nsfMix.GetDeclaredExpansionNames();
                if (exps.Count > 0)
                    volSb.AppendLine(AppLanguage.T($"NSF 拡張音源: {string.Join(", ", exps)}", $"NSF expansions: {string.Join(", ", exps)}"));
            }
            if (volSb.Length > 0)
                ChipsBox.Text = volSb.ToString().TrimEnd();

            var resources = player.GetResources();
            if (resources.Count > 0)
            {
                wb.AppendLine(AppLanguage.T("依存リソース:", "Dependent resources:"));
                foreach (var res in resources)
                    wb.AppendLine($"  - {res.Name}");
            }

            ChiptuneTrackOpener.OpenForPlayback(player, data, settings, limits, defaults);

            var warns = player.GetWarnings();
            if (warns.Count == 0)
            {
                wb.AppendLine(AppLanguage.T("警告はありません。", "No warnings."));
            }
            else
            {
                foreach (var w in warns)
                    wb.AppendLine($"[{w.Status}] {w.Message}" + (w.HasSource ? $" (offset=0x{w.Offset:X}, tick={w.Tick})" : ""));
            }
            WarningsBox.Text = wb.ToString().TrimEnd();
        }
        catch (Exception ex)
        {
            wb.AppendLine(AppLanguage.T($"検査エラー: {ex.Message}", $"Inspection error: {ex.Message}"));
            WarningsBox.Text = wb.ToString().TrimEnd();
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        ulong? repeats = null;
        if (!string.IsNullOrWhiteSpace(RepeatsBox.Text))
        {
            if (!ulong.TryParse(RepeatsBox.Text.Trim(), out ulong r))
            {
                MessageBox.Show(this, AppLanguage.T("追加ループ回数は 0 以上の整数で入力してください。", "Extra loops must be a non-negative integer."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            repeats = r;
        }

        double? fade = null;
        if (!string.IsNullOrWhiteSpace(FadeBox.Text))
        {
            if (!double.TryParse(FadeBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double f) || f < 0)
            {
                MessageBox.Show(this, AppLanguage.T("フェード秒数は 0 以上の数値で入力してください。", "Fade duration must be a non-negative number."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            fade = f;
        }

        double? durationSec = null;
        if (!string.IsNullOrWhiteSpace(DurationBox.Text))
        {
            if (!double.TryParse(DurationBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) || d <= 0)
            {
                MessageBox.Show(this, AppLanguage.T("演奏時間は 0 より大きい数値で入力してください。", "Duration must be a positive number."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            durationSec = d;
        }

        double? targetLufs = null;
        if (!string.IsNullOrWhiteSpace(TargetLufsBox.Text))
        {
            if (!double.TryParse(TargetLufsBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double l) || l < -60 || l > 0)
            {
                MessageBox.Show(this, AppLanguage.T("目標 LUFS は -60.0 〜 0.0 で入力してください。", "Target LUFS must be between -60.0 and 0.0."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            targetLufs = l;
        }

        string loopTag = (LoopModeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;
        string parseTag = (ParseModeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;
        string melodyTag = (MelodyModeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;

        if (!string.IsNullOrWhiteSpace(OpllBankBox.Text) &&
            (!string.IsNullOrWhiteSpace(OpllMelodyBox.Text) || !string.IsNullOrWhiteSpace(OpllRhythmBox.Text)))
        {
            MessageBox.Show(this, AppLanguage.T("YM2413 一体バンクと旋律/リズム個別指定は併用できません。", "YM2413 combined bank cannot be used together with separate melody/rhythm banks."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string? opl4Path = NullIfEmpty(Opl4RomBox.Text);
        ResultOverride = new TrackOverrideRecord
        {
            TrackId = _track.Id,
            LoopMode = string.IsNullOrEmpty(loopTag) ? null : Enum.Parse<LoopModeSetting>(loopTag),
            Repeats = repeats,
            FadeSeconds = fade,
            DurationSeconds = durationSec,
            TargetLufs = targetLufs,
            ParseMode = string.IsNullOrEmpty(parseTag) ? null : Enum.Parse<VgmParseMode>(parseTag),
            CoreChoices = _track.Override?.CoreChoices,
            ChipControls = _track.Override?.ChipControls,
            OpnaRhythmPath = NullIfEmpty(OpnaRhythmBox.Text),
            Opl4RomPath = opl4Path,
            CheckOpnaCrc = _track.Override?.CheckOpnaCrc,
            OpnaCrc32 = _track.Override?.OpnaCrc32,
            CheckOpl4Crc = opl4Path is not null ? _track.Override?.CheckOpl4Crc : null,
            Opl4Crc32 = opl4Path is not null ? _track.Override?.Opl4Crc32 : null,
            OpllBankPath = NullIfEmpty(OpllBankBox.Text),
            OpllMelodyPath = NullIfEmpty(OpllMelodyBox.Text),
            OpllRhythmPath = NullIfEmpty(OpllRhythmBox.Text),
            Vrc7MelodyPath = NullIfEmpty(Vrc7MelodyBox.Text),
            MelodyMode = string.IsNullOrEmpty(melodyTag) ? null : uint.Parse(melodyTag, CultureInfo.InvariantCulture),
        };
        DialogResult = true;
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        ResetRequested = true;
        DialogResult = true;
    }

    private void BrowseOpna_Click(object sender, RoutedEventArgs e) => Browse(OpnaRhythmBox);
    private void BrowseOpl4_Click(object sender, RoutedEventArgs e) => Browse(Opl4RomBox);
    private void BrowseOpllBank_Click(object sender, RoutedEventArgs e) => Browse(OpllBankBox);
    private void BrowseOpllMelody_Click(object sender, RoutedEventArgs e) => Browse(OpllMelodyBox);
    private void BrowseOpllRhythm_Click(object sender, RoutedEventArgs e) => Browse(OpllRhythmBox);
    private void BrowseVrc7Melody_Click(object sender, RoutedEventArgs e) => Browse(Vrc7MelodyBox);

    private void Browse(TextBox box)
    {
        var dlg = new OpenFileDialog { Filter = AppLanguage.T("音色 / ROM (*.bin;*.rom)|*.bin;*.rom|すべて|*.*", "Banks / ROM (*.bin;*.rom)|*.bin;*.rom|All Files|*.*") };
        if (dlg.ShowDialog(this) == true)
            box.Text = dlg.FileName;
    }

    private static string? NullIfEmpty(string s)
    {
        string t = s.Trim();
        return string.IsNullOrEmpty(t) ? null : t;
    }

    private static void SelectByTag(ComboBox combo, string tag)
    {
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem item && string.Equals(item.Tag as string, tag, StringComparison.Ordinal))
            {
                combo.SelectedIndex = i;
                return;
            }
        }
        combo.SelectedIndex = 0;
    }
}
