using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using VGMPlayer.App.Audio;
using VGMPlayer.Core;
using VGMPlayer.Data;
using VGMPlayer.Native;

namespace VGMPlayer.App.Dialogs;

public partial class SettingsDialog : Window
{
    private readonly AppSettings _settings;
    private readonly VgmDatabase? _db;
    private readonly List<(uint ChipId, ComboBox Combo)> _coreCombos = [];

    public SettingsDialog(AppSettings settings, VgmDatabase? db = null)
    {
        InitializeComponent();
        _settings = settings;
        _db = db;
        if (_db is null)
            DbActionsPanel.Visibility = Visibility.Collapsed;
        LoadFromSettings();
    }

    private void LoadFromSettings()
    {
        var devices = WasapiAudioOutput.EnumerateDevices();
        DeviceCombo.ItemsSource = devices;
        DeviceCombo.SelectedValue = string.IsNullOrEmpty(_settings.AudioDeviceId) ? string.Empty : _settings.AudioDeviceId;
        if (DeviceCombo.SelectedIndex < 0)
            DeviceCombo.SelectedIndex = 0;

        SelectByTag(SampleRateCombo, _settings.SampleRate.ToString(CultureInfo.InvariantCulture));
        SelectByTag(LatencyCombo, _settings.BufferLatencyMs.ToString(CultureInfo.InvariantCulture));
        SelectByTag(ThemeCombo, _settings.Theme);
        SelectByTag(LanguageCombo, _settings.UiLanguage);
        MinimizeToTrayCheck.IsChecked = _settings.MinimizeToTrayOnClose;
        PcmPitchEstimationCheck.IsChecked = _settings.PcmPitchEstimationEnabled;

        SelectByTag(LoopModeCombo, _settings.DefaultLoopMode.ToString());
        RepeatsBox.Text = _settings.DefaultRepeats.ToString(CultureInfo.InvariantCulture);
        FadeBox.Text = _settings.DefaultFadeSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        SelectByTag(ParseModeCombo, _settings.DefaultParseMode.ToString());

        LoudnessEnabledCheck.IsChecked = _settings.LoudnessEnabled;
        SelectByTag(LoudnessModeCombo, _settings.LoudnessMode.ToString());
        TargetLufsBox.Text = _settings.TargetLufs.ToString("0.0", CultureInfo.InvariantCulture);
        MaxBoostBox.Text = _settings.MaxBoostDb.ToString("0.0", CultureInfo.InvariantCulture);

        OpnaRhythmBox.Text = _settings.Banks.OpnaRhythmPath ?? string.Empty;
        CheckOpnaCrcCheck.IsChecked = _settings.Banks.CheckOpnaCrc;
        OpnaCrcBox.Text = _settings.Banks.OpnaCrc32 != 0 ? _settings.Banks.OpnaCrc32.ToString("X8") : string.Empty;
        Opl4RomBox.Text = _settings.Banks.Opl4RomPath ?? string.Empty;
        CheckOpl4CrcCheck.IsChecked = _settings.Banks.CheckOpl4Crc;
        Opl4CrcBox.Text = _settings.Banks.Opl4Crc32 != 0 ? _settings.Banks.Opl4Crc32.ToString("X8") : string.Empty;
        OpllBankBox.Text = _settings.Banks.OpllBankPath ?? string.Empty;
        OpllMelodyBox.Text = _settings.Banks.OpllMelodyPath ?? string.Empty;
        OpllRhythmBox.Text = _settings.Banks.OpllRhythmPath ?? string.Empty;
        Vrc7MelodyBox.Text = _settings.Banks.Vrc7MelodyPath ?? string.Empty;
        SelectByTag(MelodyModeCombo, _settings.Banks.MelodyMode.ToString(CultureInfo.InvariantCulture));

        BuildCoreChoicesUi();
        VersionInfoText.Text = FormatVersionInfo();
    }

    private static string FormatVersionInfo()
    {
        var asm = typeof(SettingsDialog).Assembly;
        string? rawVersion = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(rawVersion))
            rawVersion = asm.GetName().Version?.ToString(3) ?? "1.0.0";
        int plusIdx = rawVersion.IndexOf('+');
        string appVer = plusIdx >= 0 ? rawVersion[..plusIdx] : rawVersion;

        string libVerPath = System.IO.Path.Combine(AppContext.BaseDirectory, "THIRD_PARTY", "libvgmplay", "VERSION.txt");
        string? libVer = null;
        try
        {
            if (System.IO.File.Exists(libVerPath))
                libVer = System.IO.File.ReadAllText(libVerPath).Trim();
        }
        catch
        {
            libVer = null;
        }

        string libPart = string.IsNullOrWhiteSpace(libVer)
            ? $"libvgmplay (ABI {VgmConstants.PlayerMajor}.{VgmConstants.PlayerMinor})"
            : $"libvgmplay {libVer} (ABI {VgmConstants.PlayerMajor}.{VgmConstants.PlayerMinor})";
        return $"VGMPlayer v{appVer}  |  {libPart}  |  MIT";
    }

    private void BuildCoreChoicesUi()
    {
        CoreChoicesPanel.Children.Clear();
        _coreCombos.Clear();

        try
        {
            using var player = new VgmPlayerHandle();
            player.AddStandard();
            var cores = player.GetCores();

            var multiChips = cores
                .GroupBy(c => c.Chip)
                .Select(g => (ChipId: g.Key, CoreIds: g.Select(x => x.Id).Distinct().OrderBy(x => x).ToList()))
                .Where(x => x.CoreIds.Count > 1)
                .OrderBy(x => x.ChipId)
                .ToList();

            foreach (var item in multiChips)
            {
                var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
                panel.Children.Add(new TextBlock
                {
                    Text = $"{VgmChipNames.GetDisplayName(item.ChipId, 0)} (ID: 0x{item.ChipId:X2})",
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 0, 0, 4),
                });

                var combo = new ComboBox();
                combo.Items.Add(new ComboBoxItem { Content = AppLanguage.T("自動 (既定)", "Auto (Default)"), Tag = string.Empty });
                foreach (string id in item.CoreIds)
                    combo.Items.Add(new ComboBoxItem { Content = id, Tag = id });

                string key = AppSettings.FormatChipKey(VgmChipKey.ForAllInstances((VgmChipId)item.ChipId));
                string selected = _settings.CoreChoices.TryGetValue(key, out string? v) ? v : string.Empty;
                SelectByTag(combo, selected);

                panel.Children.Add(combo);
                CoreChoicesPanel.Children.Add(panel);
                _coreCombos.Add((item.ChipId, combo));
            }
        }
        catch (Exception ex)
        {
            CoreChoicesPanel.Children.Add(new TextBlock
            {
                Text = AppLanguage.T($"コア一覧の取得に失敗しました: {ex.Message}", $"Failed to enumerate sound cores: {ex.Message}"),
                TextWrapping = TextWrapping.Wrap,
            });
        }
    }

    private void LoopModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RepeatsBox is null || FadeBox is null)
            return;
        string? tag = (LoopModeCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        RepeatsBox.IsEnabled = tag == "Repeats";
        FadeBox.IsEnabled = tag != "Unbounded";
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!ulong.TryParse(RepeatsBox.Text.Trim(), out ulong repeats))
        {
            ShowInvalid(AppLanguage.T("追加ループ回数は 0 以上の整数で入力してください。", "Extra loops must be a non-negative integer."));
            return;
        }
        if (!double.TryParse(FadeBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double fade) || fade < 0)
        {
            ShowInvalid(AppLanguage.T("フェード秒数は 0 以上の数値で入力してください。", "Fade duration must be a non-negative number."));
            return;
        }
        if (!double.TryParse(TargetLufsBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double targetLufs) || targetLufs < -60 || targetLufs > 0)
        {
            ShowInvalid(AppLanguage.T("目標 LUFS は -60.0 〜 0.0 の範囲で入力してください。", "Target LUFS must be between -60.0 and 0.0."));
            return;
        }
        if (!double.TryParse(MaxBoostBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double maxBoost) || maxBoost < 0 || maxBoost > 30)
        {
            ShowInvalid(AppLanguage.T("最大ブースト上限は 0.0 〜 30.0 dB の範囲で入力してください。", "Max boost must be between 0.0 and 30.0 dB."));
            return;
        }

        uint opnaCrc = 0;
        bool checkOpnaCrc = CheckOpnaCrcCheck.IsChecked == true;
        if (checkOpnaCrc)
        {
            if (!uint.TryParse(OpnaCrcBox.Text.Trim().Replace("0x", "", StringComparison.OrdinalIgnoreCase),
                NumberStyles.HexNumber, CultureInfo.InvariantCulture, out opnaCrc))
            {
                ShowInvalid(AppLanguage.T("OPNA リズム ROM の CRC32 は 16 進数で入力してください。", "OPNA rhythm ROM CRC32 must be a valid hex value."));
                return;
            }
        }

        uint opl4Crc = 0;
        bool checkOpl4Crc = CheckOpl4CrcCheck.IsChecked == true;
        if (checkOpl4Crc)
        {
            if (!uint.TryParse(Opl4CrcBox.Text.Trim().Replace("0x", "", StringComparison.OrdinalIgnoreCase),
                NumberStyles.HexNumber, CultureInfo.InvariantCulture, out opl4Crc))
            {
                ShowInvalid(AppLanguage.T("YMF278B (OPL4) 波形 ROM の CRC32 は 16 進数で入力してください。", "YMF278B (OPL4) wave ROM CRC32 must be a valid hex value."));
                return;
            }
        }

        if (!string.IsNullOrWhiteSpace(OpllBankBox.Text) &&
            (!string.IsNullOrWhiteSpace(OpllMelodyBox.Text) || !string.IsNullOrWhiteSpace(OpllRhythmBox.Text)))
        {
            ShowInvalid(AppLanguage.T(
                "YM2413 一体音色バンク (144B) と旋律/リズム個別指定 (120B/24B) は併用できません。",
                "YM2413 combined bank (144 B) cannot be used together with separate melody/rhythm banks (120 B / 24 B)."));
            return;
        }

        _settings.AudioDeviceId = string.IsNullOrEmpty(DeviceCombo.SelectedValue as string) ? null : DeviceCombo.SelectedValue as string;
        _settings.SampleRate = uint.Parse(GetSelectedTag(SampleRateCombo, "48000"), CultureInfo.InvariantCulture);
        _settings.BufferLatencyMs = int.Parse(GetSelectedTag(LatencyCombo, "100"), CultureInfo.InvariantCulture);
        _settings.Theme = GetSelectedTag(ThemeCombo, "Dark");
        _settings.UiLanguage = GetSelectedTag(LanguageCombo, "Auto");
        _settings.MinimizeToTrayOnClose = MinimizeToTrayCheck.IsChecked == true;
        _settings.PcmPitchEstimationEnabled = PcmPitchEstimationCheck.IsChecked == true;

        _settings.DefaultLoopMode = Enum.Parse<LoopModeSetting>(GetSelectedTag(LoopModeCombo, "Auto"));
        _settings.DefaultRepeats = repeats;
        _settings.DefaultFadeSeconds = fade;
        _settings.DefaultParseMode = Enum.Parse<VgmParseMode>(GetSelectedTag(ParseModeCombo, "Compat"));

        _settings.LoudnessEnabled = LoudnessEnabledCheck.IsChecked == true;
        _settings.LoudnessMode = Enum.Parse<LoudnessNormalizationMode>(GetSelectedTag(LoudnessModeCombo, "Track"));
        _settings.TargetLufs = targetLufs;
        _settings.MaxBoostDb = maxBoost;

        _settings.Banks = new BankSettings
        {
            OpnaRhythmPath = NullIfEmpty(OpnaRhythmBox.Text),
            CheckOpnaCrc = checkOpnaCrc,
            OpnaCrc32 = opnaCrc,
            Opl4RomPath = NullIfEmpty(Opl4RomBox.Text),
            CheckOpl4Crc = checkOpl4Crc,
            Opl4Crc32 = opl4Crc,
            OpllBankPath = NullIfEmpty(OpllBankBox.Text),
            OpllMelodyPath = NullIfEmpty(OpllMelodyBox.Text),
            OpllRhythmPath = NullIfEmpty(OpllRhythmBox.Text),
            Vrc7MelodyPath = NullIfEmpty(Vrc7MelodyBox.Text),
            MelodyMode = uint.Parse(GetSelectedTag(MelodyModeCombo, "0"), CultureInfo.InvariantCulture),
        };

        _settings.CoreChoices.Clear();
        foreach (var (chipId, combo) in _coreCombos)
        {
            string val = GetSelectedTag(combo, string.Empty);
            if (!string.IsNullOrEmpty(val))
            {
                string key = AppSettings.FormatChipKey(VgmChipKey.ForAllInstances((VgmChipId)chipId));
                _settings.CoreChoices[key] = val;
            }
        }

        DialogResult = true;
    }

    private void BrowseOpna_Click(object sender, RoutedEventArgs e) => BrowseFile(OpnaRhythmBox, AppLanguage.T("OPNA リズム ROM (*.rom;*.bin)|*.rom;*.bin|すべて|*.*", "OPNA Rhythm ROM (*.rom;*.bin)|*.rom;*.bin|All Files|*.*"));
    private void ClearOpna_Click(object sender, RoutedEventArgs e) => OpnaRhythmBox.Text = string.Empty;
    private void BrowseOpl4_Click(object sender, RoutedEventArgs e) => BrowseFile(Opl4RomBox, AppLanguage.T("OPL4 波形 ROM (*.rom;*.bin)|*.rom;*.bin|すべて|*.*", "OPL4 Wave ROM (*.rom;*.bin)|*.rom;*.bin|All Files|*.*"));
    private void ClearOpl4_Click(object sender, RoutedEventArgs e) => Opl4RomBox.Text = string.Empty;
    private void BrowseOpllBank_Click(object sender, RoutedEventArgs e) => BrowseFile(OpllBankBox, AppLanguage.T("YM2413 一体バンク (*.bin)|*.bin|すべて|*.*", "YM2413 Combined Bank (*.bin)|*.bin|All Files|*.*"));
    private void ClearOpllBank_Click(object sender, RoutedEventArgs e) => OpllBankBox.Text = string.Empty;
    private void BrowseOpllMelody_Click(object sender, RoutedEventArgs e) => BrowseFile(OpllMelodyBox, AppLanguage.T("YM2413 旋律音色 (*.bin)|*.bin|すべて|*.*", "YM2413 Melody Bank (*.bin)|*.bin|All Files|*.*"));
    private void ClearOpllMelody_Click(object sender, RoutedEventArgs e) => OpllMelodyBox.Text = string.Empty;
    private void BrowseOpllRhythm_Click(object sender, RoutedEventArgs e) => BrowseFile(OpllRhythmBox, AppLanguage.T("YM2413 リズム音色 (*.bin)|*.bin|すべて|*.*", "YM2413 Rhythm Bank (*.bin)|*.bin|All Files|*.*"));
    private void ClearOpllRhythm_Click(object sender, RoutedEventArgs e) => OpllRhythmBox.Text = string.Empty;
    private void BrowseVrc7Melody_Click(object sender, RoutedEventArgs e) => BrowseFile(Vrc7MelodyBox, AppLanguage.T("VRC7 旋律音色 (*.bin)|*.bin|すべて|*.*", "VRC7 Melody Bank (*.bin)|*.bin|All Files|*.*"));
    private void ClearVrc7Melody_Click(object sender, RoutedEventArgs e) => Vrc7MelodyBox.Text = string.Empty;

    private void BrowseFile(TextBox target, string filter)
    {
        var dlg = new OpenFileDialog { Filter = filter };
        if (dlg.ShowDialog(this) == true)
            target.Text = dlg.FileName;
    }

    private void BackupDatabase_Click(object sender, RoutedEventArgs e)
    {
        if (_db is null)
            return;

        string defaultName = $"vgmplayer-backup-{DateTime.Now:yyyyMMdd-HHmmss}.db";
        var dlg = new SaveFileDialog
        {
            Title = AppLanguage.T("データベースのバックアップ保存先", "Save Database Backup"),
            Filter = AppLanguage.T("SQLite データベース (*.db)|*.db|すべて|*.*", "SQLite Database (*.db)|*.db|All Files|*.*"),
            FileName = defaultName,
            InitialDirectory = System.IO.Path.GetDirectoryName(_db.DatabasePath) ?? string.Empty,
        };
        if (dlg.ShowDialog(this) != true)
            return;

        try
        {
            string saved = _db.CreateBackup(dlg.FileName);
            MessageBox.Show(this,
                AppLanguage.T($"バックアップを作成しました:\n{saved}", $"Backup created:\n{saved}"),
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                AppLanguage.T($"バックアップの作成に失敗しました:\n{ex.Message}", $"Failed to create backup:\n{ex.Message}"),
                Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_db is null)
            return;

        string? dir = System.IO.Path.GetDirectoryName(_db.DatabasePath);
        if (string.IsNullOrEmpty(dir) || !System.IO.Directory.Exists(dir))
            return;

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                AppLanguage.T($"フォルダを開けませんでした:\n{ex.Message}", $"Failed to open folder:\n{ex.Message}"),
                Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ShowInvalid(string msg) => MessageBox.Show(this, msg, AppLanguage.T("入力エラー", "Input Error"), MessageBoxButton.OK, MessageBoxImage.Warning);

    private static string? NullIfEmpty(string text)
    {
        string trimmed = text.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    private static string GetSelectedTag(ComboBox combo, string fallback)
        => (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? fallback;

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
        if (combo.Items.Count > 0)
            combo.SelectedIndex = 0;
    }
}
