using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using VGMPlayer.App.Audio;
using VGMPlayer.App.Controls;
using VGMPlayer.App.Dialogs;
using VGMPlayer.App.Interop;
using VGMPlayer.Core;
using VGMPlayer.Data;
using VGMPlayer.Native;

namespace VGMPlayer.App;

public partial class MainWindow : Window
{
    private readonly VgmDatabase _db;
    private readonly AppSettings _settings;
    private readonly PcmPitchService _pcmPitchService;
    private readonly PlaybackEngine _engine;
    private readonly AnalysisWorker _analyzer;
    private readonly DispatcherTimer _uiTimer;
    private GlobalMediaKeys? _mediaKeys;
    private TrayIconService? _trayIcon;

    private readonly ObservableCollection<TrackRecord> _visibleTracks = [];
    private readonly ObservableCollection<PlaylistRecord> _playlists = [];
    private readonly List<EqPreset> _eqPresets = [];
    private readonly Slider[] _eqSliders = new Slider[BiquadEq15.BandCount];
    private readonly TextBlock[] _eqValueLabels = new TextBlock[BiquadEq15.BandCount];

    private List<TrackRecord> _playQueue = [];
    private int _playQueueIndex = -1;
    private long? _playQueuePlaylistId;
    private readonly ShuffleQueue _shuffleQueue = new();
    private readonly Random _rng = new();

    private long? _activePlaylistId;
    private long? _currentPlayingTrackId;
    private int _currentPlayingSubsong = -1;
    private List<ChipFilterCondition> _chipFilters = [];
    private bool _matchAllChips = true;
    private bool _dualChipOnly;
    private string _statusFilter = "All";

    private bool _isDraggingSeek;
    private bool _suppressEqEvents;
    private bool _isMuted;
    private float _preMuteVolume = 0.85f;
    private bool _forceExit;
    private bool _isClosing;
    private bool _isRefreshingLibrary;
    private bool _isDark = true;
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly HashSet<long> _analysisFailedIds = [];
    private string? _lastAnalysisError;

    private Point _dragStartPoint;
    private TrackRecord? _draggedTrack;

    // Chip mixer UI cache keyed by track keys
    private string _chipMixerSignature = string.Empty;
    private string? _chipMixerTrackPath;
    private bool _suppressChipMixerEvents;
    private readonly Dictionary<VgmChipKey, ChipRowUi> _chipRows = [];

    private sealed class VoiceRowUi
    {
        public required Border Led { get; init; }
        public required TextBlock FreqText { get; init; }
        public required TextBlock PanText { get; init; }
        public required ProgressBar LevelBar { get; init; }
        public required Button PcmEditBtn { get; init; }
        public required ToggleButton MuteBtn { get; init; }
        public required ToggleButton SoloBtn { get; init; }
        public ChipVoiceView? LatestVoice { get; set; }
        public ChipVoiceView? LastPcmVoice { get; set; }
        public bool LastClipped { get; set; }
    }

    private sealed class ChipRowUi
    {
        public required ChipScopeMeterControl ScopeMeter { get; init; }
        public ChipKeyboardControl? Keyboard { get; init; }
        public Expander? VoiceExpander { get; init; }
        public required Border RegLed { get; init; }
        public required Border DacLed { get; init; }
        public required Slider GainSlider { get; init; }
        public required ToggleButton MuteBtn { get; init; }
        public required ToggleButton SoloBtn { get; init; }
        public required TextBlock GainText { get; init; }
        public Dictionary<uint, VoiceRowUi> Voices { get; } = [];
    }

    public MainWindow()
    {
        InitializeComponent();

        string appDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VGMPlayer");
        _db = new VgmDatabase(Path.Combine(appDir, "vgmplayer.db"));
        _settings = _db.LoadSettings();

        _isDark = !string.Equals(_settings.Theme, "Light", StringComparison.OrdinalIgnoreCase);
        App.ApplyTheme(_settings.Theme);
        App.ApplyLanguage(AppLanguage.ResolveLanguageCode(_settings.UiLanguage, App.DebugLanguageOverride));
        AppLanguage.Changed += OnLanguageChanged;
#if DEBUG
        DebugLangToggleBtn.Visibility = Visibility.Visible;
        UpdateDebugLanguageButton();
#endif

        _pcmPitchService = new PcmPitchService(_db);
        _engine = new PlaybackEngine(new WasapiAudioOutput(), _pcmPitchService);
        _engine.TrackEnded += () => Dispatcher.BeginInvoke(OnTrackEnded);
        _engine.ErrorOccurred += msg => Dispatcher.BeginInvoke(() =>
        {
            StatusMessageText.Text = AppLanguage.T($"再生エラー: {msg}", $"Playback error: {msg}");
            MessageBox.Show(this, msg, AppLanguage.T("再生エラー", "Playback Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        });

        _analyzer = new AnalysisWorker(_db);
        _analyzer.AnalysisCompleted += rec => Dispatcher.BeginInvoke(() => OnAnalysisCompleted(rec));
        _analyzer.AnalysisFailed += (tid, msg) => Dispatcher.BeginInvoke(() =>
        {
            _analysisFailedIds.Add(tid);
            _lastAnalysisError = msg;
            StatusMessageText.Text = AppLanguage.T($"LUFS 解析失敗 (ID {tid}): {msg}", $"LUFS analysis failed (ID {tid}): {msg}");
        });

        TrackGrid.ItemsSource = _visibleTracks;
        PlaylistList.ItemsSource = _playlists;

        BuildEqSliders();
        LoadEqPresetsAndState();
        ApplySettingsToEngineAndUi();

        RefreshPlaylists();
        RefreshTrackList();
        EnqueueAllTracksNeedingAnalysis();

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
        _uiTimer.Tick += UiTimer_Tick;
        _uiTimer.Start();

        SourceInitialized += (_, _) => InitializeInteropServices();
        ContentRendered += MainWindow_ContentRendered;
        Closing += MainWindow_Closing;
        Closed += MainWindow_Closed;
    }

    private void MainWindow_ContentRendered(object? sender, EventArgs e)
    {
        ContentRendered -= MainWindow_ContentRendered;
        if (_db.LastMigration is not { } mig)
            return;

        string clearedLineJa = mig.ClearedAutoPcmPitchCount > 0
            ? $"\n• 不要になった PCM 自動推定キャッシュ {mig.ClearedAutoPcmPitchCount} 件を削除しました（手動補正データがある場合は保持）。"
            : string.Empty;
        string clearedLineEn = mig.ClearedAutoPcmPitchCount > 0
            ? $"\n• Cleared {mig.ClearedAutoPcmPitchCount} automatic PCM pitch cache entries (manual overrides were preserved)."
            : string.Empty;
        string backupLineJa = !string.IsNullOrEmpty(mig.BackupPath)
            ? $"\n\n移行前バックアップ:\n{mig.BackupPath}\n（旧バージョンへ戻す場合は、アプリを終了して上記ファイルを vgmplayer.db にリネームしてください。）"
            : string.Empty;
        string backupLineEn = !string.IsNullOrEmpty(mig.BackupPath)
            ? $"\n\nPre-migration backup:\n{mig.BackupPath}\n(To downgrade to an older version, close the app and rename this backup back to vgmplayer.db.)"
            : string.Empty;

        MessageBox.Show(
            this,
            AppLanguage.T(
                $"データベースを更新しました（v{mig.FromVersion} → v{mig.ToVersion}）。{clearedLineJa}\n\nこのデータベースは旧バージョンの VGMPlayer では開けません。{backupLineJa}",
                $"The database has been upgraded (v{mig.FromVersion} → v{mig.ToVersion}).{clearedLineEn}\n\nThis upgraded database cannot be opened by older versions of VGMPlayer.{backupLineEn}"),
            AppLanguage.T("データベース更新のお知らせ", "Database Upgraded"),
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void InitializeInteropServices()
    {
        try
        {
            _mediaKeys = new GlobalMediaKeys(this);
            _mediaKeys.PlayPausePressed += () => Dispatcher.BeginInvoke(() => _engine.TogglePause());
            _mediaKeys.NextPressed += () => Dispatcher.BeginInvoke(PlayNext);
            _mediaKeys.PreviousPressed += () => Dispatcher.BeginInvoke(PlayPrevious);
            _mediaKeys.StopPressed += () => Dispatcher.BeginInvoke(() => _engine.Stop());
        }
        catch
        {
            // Ignore hotkey registration failures
        }

        try
        {
            _trayIcon = new TrayIconService(this, "VGMPlayer");
            _trayIcon.ShowRequested += () => Dispatcher.BeginInvoke(RestoreFromTray);
            _trayIcon.PlayPauseRequested += () => Dispatcher.BeginInvoke(() => _engine.TogglePause());
            _trayIcon.NextRequested += () => Dispatcher.BeginInvoke(PlayNext);
            _trayIcon.PreviousRequested += () => Dispatcher.BeginInvoke(PlayPrevious);
            _trayIcon.ExitRequested += () => Dispatcher.BeginInvoke(() =>
            {
                _forceExit = true;
                Close();
            });
        }
        catch
        {
            // Ignore tray failures
        }
    }

    private void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_forceExit && _settings.MinimizeToTrayOnClose && _trayIcon is not null)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        _isClosing = true;
        _shutdownCts.Cancel();
        _uiTimer.Stop();
        try { _db.SaveSettings(_settings); } catch { }
        try { _mediaKeys?.Dispose(); } catch { }
        try { _trayIcon?.Dispose(); } catch { }
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _isClosing = true;
        _shutdownCts.Cancel();
        AppLanguage.Changed -= OnLanguageChanged;
        bool cleanExit = true;
        try
        {
            _uiTimer.Stop();
            try { _mediaKeys?.Dispose(); } catch { }
            try { _trayIcon?.Dispose(); } catch { }
            try { cleanExit &= _engine.Shutdown(TimeSpan.FromSeconds(2)); } catch { cleanExit = false; }
            try { cleanExit &= _analyzer.Shutdown(TimeSpan.FromSeconds(1.5)); } catch { cleanExit = false; }
            try { cleanExit &= _pcmPitchService.Shutdown(TimeSpan.FromSeconds(1.5)); } catch { cleanExit = false; }
            try { _db.Dispose(); } catch { }
            try { _shutdownCts.Dispose(); } catch { }
        }
        finally
        {
            Application.Current?.Shutdown();
            if (!cleanExit)
                Environment.Exit(0);
        }
    }

    private void ApplySettingsToEngineAndUi()
    {
        _engine.ConfigureAudioOutput(_settings.AudioDeviceId, _settings.SampleRate, _settings.BufferLatencyMs);
        _engine.SetLoudnessSettings(_settings.LoudnessEnabled, _settings.TargetLufs, _settings.MaxBoostDb);
        _engine.SetPcmPitchEstimationEnabled(_settings.PcmPitchEstimationEnabled);
        _engine.SetMasterVolume(_settings.MasterVolume);
        _engine.SetEqConfiguration(_settings.ToEqConfiguration());
        _engine.SetChipTapPoint(_settings.ChipMixerTapPoint);

        _suppressChipMixerEvents = true;
        try
        {
            ChipWaveToggle.IsChecked = _settings.ChipMixerShowWaveform;
            ChipKeyboardToggle.IsChecked = _settings.ChipMixerShowKeyboard;
            ChipTapPointBtn.Content = _settings.ChipMixerTapPoint == VgmTapPoint.Before ? "BEFORE" : "AFTER";
        }
        finally
        {
            _suppressChipMixerEvents = false;
        }

        LoudnessToggle.IsChecked = _settings.LoudnessEnabled;
        UpdateLoudnessModeButton();
        RefreshCurrentTrackLoudness();
        VolumeSlider.Value = _settings.MasterVolume;
        VolumeText.Text = $"{Math.Round(_settings.MasterVolume * 100)}%";
        UpdateRepeatModeButton();
        UpdateParseModeButton();
    }

    private double? ResolvePlaylistLufs(long? playlistId)
    {
        if (_settings.LoudnessMode != LoudnessNormalizationMode.Playlist || !playlistId.HasValue)
            return null;
        return _db.GetPlaylistLufs(playlistId.Value, _settings);
    }

    private void UpdateDebugLanguageButton()
    {
#if DEBUG
        DebugLangToggleBtn.Content = AppLanguage.IsJapanese ? "DBG: EN" : "DBG: JA";
#endif
    }

    private void DebugToggleLanguage_Click(object sender, RoutedEventArgs e)
    {
#if DEBUG
        App.ApplyLanguage(AppLanguage.IsJapanese ? "en" : "ja");
#endif
    }

    private void OnLanguageChanged()
    {
        if (_isClosing)
            return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnLanguageChanged);
            return;
        }

        UpdateDebugLanguageButton();
        UpdateLoudnessModeButton();
        UpdateRepeatModeButton();
        UpdateParseModeButton();
        UpdateViewHeaderText();
        UpdateChipFilterButtonUi();
        TrackCountText.Text = AppLanguage.T($"{_visibleTracks.Count} 曲", $"{_visibleTracks.Count} tracks");
        RebuildAddToPlaylistContextMenu();
        _chipMixerSignature = string.Empty;
        _trayIcon?.RefreshLocalization();
        MasterVisualizer.InvalidateVisual();
        TrackGrid.Items.Refresh();
        StatusMessageText.Text = AppLanguage.T(
            "準備完了（VGM / VGZ ファイルまたはフォルダをドラッグ＆ドロップして登録できます）",
            "Ready (drag & drop VGM / VGZ files or folders to register)");
    }

    private void UpdateLoudnessModeButton()
    {
        bool isPlaylist = _settings.LoudnessMode == LoudnessNormalizationMode.Playlist;
        LoudnessModeBtn.Content = isPlaylist
            ? AppLanguage.T("PL単位", "Playlist")
            : AppLanguage.T("曲単位", "Track");
        LoudnessModeBtn.ToolTip = isPlaylist
            ? AppLanguage.T("ラウドネス調整単位: プレイリスト単位（クリックで曲単位へ切替）", "Loudness scope: Playlist (click to switch to Track)")
            : AppLanguage.T("ラウドネス調整単位: 曲単位（クリックでプレイリスト単位へ切替）", "Loudness scope: Track (click to switch to Playlist)");
    }

    private void RefreshCurrentTrackLoudness()
    {
        var snap = _engine.GetSnapshot();
        if (string.IsNullOrEmpty(snap.CurrentFilePath) || snap.Status is PlaybackStatus.Stopped or PlaybackStatus.Error)
            return;

        TrackRecord? current = _currentPlayingTrackId.HasValue
            ? _db.GetTrackById(_currentPlayingTrackId.Value)
            : _db.GetTrackByPath(snap.CurrentFilePath, snap.ActiveSubsong);
        if (current is null)
            return;

        double? playlistLufs = ResolvePlaylistLufs(_playQueuePlaylistId);
        var eff = VgmDatabase.ResolvePlaybackSettings(current, _settings, playlistLufs, _currentPlayingSubsong >= 0 ? _currentPlayingSubsong : null);
        _engine.UpdateCurrentTrackLoudness(current.Path, eff.TargetLufs, eff.MeasuredLufs, eff.Subsong);
    }

    private void UpdateViewHeaderText()
    {
        if (_activePlaylistId.HasValue)
        {
            var pl = _playlists.FirstOrDefault(p => p.Id == _activePlaylistId.Value);
            string name = pl is not null
                ? AppLanguage.T($"プレイリスト: {pl.Name}", $"Playlist: {pl.Name}")
                : AppLanguage.T("プレイリスト", "Playlist");
            var stats = _db.GetPlaylistLufsStats(_activePlaylistId.Value, _settings);
            if (stats.PlaylistLufs.HasValue)
            {
                string countNote = stats.AnalyzedCount < stats.TotalCount
                    ? AppLanguage.T($" ({stats.AnalyzedCount}/{stats.TotalCount} 解析済)", $" ({stats.AnalyzedCount}/{stats.TotalCount} analyzed)")
                    : string.Empty;
                ViewHeaderText.Text = $"{name}  [PL LUFS: {stats.PlaylistLufs.Value:F1}{countNote}]";
            }
            else if (stats.TotalCount > 0)
            {
                ViewHeaderText.Text = AppLanguage.T($"{name}  [PL LUFS: 未解析]", $"{name}  [PL LUFS: Pending]");
            }
            else
            {
                ViewHeaderText.Text = name;
            }
            RemoveFromPlaylistMenu.IsEnabled = true;
        }
        else
        {
            ViewHeaderText.Text = AppLanguage.T("すべての曲", "All Tracks");
            RemoveFromPlaylistMenu.IsEnabled = false;
        }
    }

    private void ToggleLoudnessMode_Click(object sender, RoutedEventArgs e)
    {
        _settings.LoudnessMode = _settings.LoudnessMode == LoudnessNormalizationMode.Track
            ? LoudnessNormalizationMode.Playlist
            : LoudnessNormalizationMode.Track;
        _db.SaveSettings(_settings);
        UpdateLoudnessModeButton();
        RefreshCurrentTrackLoudness();
        StatusMessageText.Text = _settings.LoudnessMode == LoudnessNormalizationMode.Playlist
            ? AppLanguage.T("ラウドネス調整単位を「プレイリスト単位」に切り替えました（すべての曲ビューでは曲単位で適用）。", "Switched loudness normalization scope to Playlist (Track scope is used in All Tracks view).")
            : AppLanguage.T("ラウドネス調整単位を「曲単位」に切り替えました。", "Switched loudness normalization scope to Track.");
    }

    private void UpdateParseModeButton()
    {
        ParseModeStatusBtn.Content = _settings.DefaultParseMode == VgmParseMode.Compat
            ? AppLanguage.T("解析: Compat", "Parse: Compat")
            : AppLanguage.T("解析: Strict", "Parse: Strict");
    }

    private void ToggleParseMode_Click(object sender, RoutedEventArgs e)
    {
        _settings.DefaultParseMode = _settings.DefaultParseMode == VgmParseMode.Compat
            ? VgmParseMode.Strict
            : VgmParseMode.Compat;
        _db.SaveSettings(_settings);
        UpdateParseModeButton();
        RefreshTrackList();
        _analysisFailedIds.Clear();
        _lastAnalysisError = null;
        int queued = EnqueueAllTracksNeedingAnalysis();
        StatusMessageText.Text = queued > 0
            ? AppLanguage.T(
                $"既定の解析モードを {_settings.DefaultParseMode} に切り替えました（{queued} 曲の LUFS を再解析中）。",
                $"Switched default parse mode to {_settings.DefaultParseMode} (re-analyzing LUFS for {queued} tracks).")
            : AppLanguage.T(
                $"既定の解析モードを {_settings.DefaultParseMode} に切り替えました（次回再生・スキャンから適用）。",
                $"Switched default parse mode to {_settings.DefaultParseMode} (applies to subsequent playback/scans).");
    }

    private void UiTimer_Tick(object? sender, EventArgs e)
    {
        var snap = _engine.GetSnapshot();
        MasterVisualizer.UpdateSnapshot(snap, _isDark);

        bool isPlaying = snap.Status == PlaybackStatus.Playing;
        PlayIcon.Visibility = isPlaying ? Visibility.Collapsed : Visibility.Visible;
        PauseIcon.Visibility = isPlaying ? Visibility.Visible : Visibility.Collapsed;

        if (snap.Status == PlaybackStatus.Stopped || string.IsNullOrEmpty(snap.CurrentFilePath))
        {
            NowTitleText.Text = AppLanguage.T("再生停止中", "Stopped");
            NowSubText.Text = string.Empty;
            NowGainInfoText.Text = string.Empty;
            SubsongBar.Visibility = Visibility.Collapsed;
        }
        else
        {
            NowTitleText.Text = snap.Title;
            NowSubText.Text = string.Join(" — ", new[] { snap.Game, snap.Author }.Where(s => !string.IsNullOrWhiteSpace(s)));
            string fadeTag = snap.Fading ? AppLanguage.T(" [フェードアウト中]", " [Fading Out]") : string.Empty;
            string loopTag = snap.CompletedLoops > 0 ? $" [Loop {snap.CompletedLoops}]" : string.Empty;
            string fmtTag = snap.Format != VgmPlayerFormat.Vgm ? $"  |  {new VgmFormatInfo(snap.Format, snap.FormatVersion).FormatLabel}" : string.Empty;
            string lufsScope = _settings.LoudnessMode == LoudnessNormalizationMode.Playlist && _playQueuePlaylistId.HasValue
                ? "PL"
                : AppLanguage.T("曲", "Trk");
            NowGainInfoText.Text = AppLanguage.T(
                $"LUFS補正({lufsScope}): {snap.AppliedLoudnessGainDb:+0.0;-0.0;0.0} dB  |  EQプリアンプ: {snap.EffectivePreampDb:+0.0;-0.0;0.0} dB  |  {snap.SampleRate} Hz{fmtTag}{loopTag}{fadeTag}",
                $"LUFS Gain ({lufsScope}): {snap.AppliedLoudnessGainDb:+0.0;-0.0;0.0} dB  |  EQ Preamp: {snap.EffectivePreampDb:+0.0;-0.0;0.0} dB  |  {snap.SampleRate} Hz{fmtTag}{loopTag}{fadeTag}");
            if (snap.SupportsSubsongs && snap.ActiveSubsong >= 0)
            {
                SubsongBar.Visibility = Visibility.Visible;
                string totalLabel = snap.HasSubsongCount ? snap.SubsongCount.ToString() : $"{snap.SubsongLast + 1}?";
                SubsongText.Text = AppLanguage.T(
                    $"曲 {snap.ActiveSubsong + 1} / {totalLabel}",
                    $"Song {snap.ActiveSubsong + 1} / {totalLabel}");
            }
            else
            {
                SubsongBar.Visibility = Visibility.Collapsed;
            }
            _trayIcon?.UpdateTooltip($"VGMPlayer - {snap.Title}");
        }

        if (!_isDraggingSeek)
        {
            if (snap.HasTotal && snap.TotalSeconds.HasValue && snap.TotalSeconds.Value > 0)
            {
                SeekSlider.IsEnabled = true;
                SeekSlider.Maximum = snap.TotalSeconds.Value;
                SeekSlider.Value = Math.Clamp(snap.PositionSeconds, 0, snap.TotalSeconds.Value);
                TotalTimeText.Text = FormatTime(snap.TotalSeconds.Value);
            }
            else if (snap.Status is PlaybackStatus.Playing or PlaybackStatus.Paused)
            {
                SeekSlider.IsEnabled = false;
                TotalTimeText.Text = "∞";
            }
            else
            {
                SeekSlider.IsEnabled = false;
                SeekSlider.Value = 0;
                TotalTimeText.Text = "0:00";
            }
            PosTimeText.Text = FormatTime(snap.PositionSeconds);
        }

        UpdateChipMixer(snap);
        EqEffectivePreampText.Text = AppLanguage.T($"実効: {snap.EffectivePreampDb:+0.0;-0.0;0.0} dB", $"Eff: {snap.EffectivePreampDb:+0.0;-0.0;0.0} dB");

        var progress = _analyzer.GetProgressSnapshot();
        int failed = _analysisFailedIds.Count;
        if (progress.PendingCount > 0 || progress.IsAnalyzing)
        {
            AnalysisProgressBar.Visibility = Visibility.Visible;
            int done = progress.CompletedCount + progress.FailedCount;
            int total = progress.TotalCount;
            string failSuffix = failed > 0 ? AppLanguage.T($" / 失敗 {failed}", $" / fail {failed}") : string.Empty;
            if (total > 0)
            {
                AnalysisProgressBar.IsIndeterminate = false;
                double ratio = Math.Clamp((double)done / total, 0.0, 1.0);
                AnalysisProgressBar.Value = ratio;
                int pct = (int)Math.Floor(ratio * 100.0);
                string shortLabel = TruncateLabel(progress.CurrentTrackLabel, 24);
                string trackSuffix = !string.IsNullOrEmpty(shortLabel) ? $" — {shortLabel}" : string.Empty;
                AnalysisStatusText.Text = AppLanguage.T(
                    $"LUFS 解析中 {done}/{total} ({pct}%){failSuffix}{trackSuffix}",
                    $"LUFS {done}/{total} ({pct}%){failSuffix}{trackSuffix}");
            }
            else
            {
                AnalysisProgressBar.IsIndeterminate = true;
                AnalysisStatusText.Text = AppLanguage.T(
                    $"LUFS 解析中 (残り {progress.PendingCount} 曲{failSuffix})",
                    $"LUFS analyzing ({progress.PendingCount} left{failSuffix})");
            }

            string tooltip = AppLanguage.T(
                $"LUFS キャッシュ生成: {done} / {total} 曲完了 (残り {progress.PendingCount} 曲)",
                $"LUFS cache generation: {done} / {total} done ({progress.PendingCount} remaining)");
            if (!string.IsNullOrWhiteSpace(progress.CurrentTrackLabel))
                tooltip += AppLanguage.T($"\n解析中: {progress.CurrentTrackLabel}", $"\nAnalyzing: {progress.CurrentTrackLabel}");
            if (failed > 0 && !string.IsNullOrWhiteSpace(_lastAnalysisError))
                tooltip += AppLanguage.T($"\n直近エラー: {_lastAnalysisError}", $"\nLast error: {_lastAnalysisError}");
            AnalysisStatusPanel.ToolTip = tooltip;
        }
        else
        {
            AnalysisProgressBar.Visibility = Visibility.Collapsed;
            AnalysisProgressBar.IsIndeterminate = false;
            AnalysisProgressBar.Value = 0;
            if (failed > 0)
            {
                AnalysisStatusText.Text = AppLanguage.T($"LUFS 解析失敗: {failed} 曲", $"LUFS failed: {failed}");
                AnalysisStatusPanel.ToolTip = _lastAnalysisError;
            }
            else
            {
                AnalysisStatusText.Text = string.Empty;
                AnalysisStatusPanel.ToolTip = null;
            }
        }
    }

    private static string TruncateLabel(string? text, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;
        string trimmed = text.Trim();
        return trimmed.Length <= maxLength ? trimmed : $"{trimmed[..(maxLength - 1)]}…";
    }

    private void UpdateChipMixer(VisualizerSnapshot snap)
    {
        UpdateChipBalanceStatusUi(snap.CurrentFilePath);

        string sig = string.Join("|", snap.Chips.Select(c =>
            $"{c.Key.Chip:X2}:{c.Key.Instance}:{c.CoreId}:{(c.SupportsVoices ? 1 : 0)}:{(c.SupportsPeaks ? 1 : 0)}:{(c.IsPeakOnlyVoices ? 1 : 0)}:{c.Voices?.Count ?? 0}:{(c.Voices?.Any(v => v.IsPcmVoice || v.Kind == VgmVoiceKind.Pcm) == true ? 1 : 0)}:{(_settings.PcmPitchEstimationEnabled ? 1 : 0)}:{(_settings.ChipMixerShowWaveform ? 1 : 0)}:{(_settings.ChipMixerShowKeyboard ? 1 : 0)}"));
        if (sig != _chipMixerSignature)
        {
            _chipMixerSignature = sig;
            _chipMixerTrackPath = snap.CurrentFilePath;
            ChipMixerPanel.Children.Clear();
            _chipRows.Clear();

            if (snap.Chips.Count == 0)
            {
                SyncPeakObservationToEngine();
                ChipMixerPanel.Children.Add(new TextBlock
                {
                    Text = AppLanguage.T("再生中のチップはありません。", "No active chips."),
                    Margin = new Thickness(8),
                    Foreground = (Brush)FindResource("TextMutedBrush"),
                });
                return;
            }

            foreach (var chip in snap.Chips)
            {
                var card = new Border
                {
                    Background = (Brush)FindResource("PanelBrush"),
                    BorderBrush = (Brush)FindResource("BorderBrush"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(8, 6, 8, 6),
                    Margin = new Thickness(0, 0, 0, 6),
                };

                var stack = new StackPanel();
                var header = new DockPanel();
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(buttons, Dock.Right);

                var regLed = CreateActivityBadge("REG");
                var dacLed = CreateActivityBadge("DAC");
                buttons.Children.Add(regLed);
                buttons.Children.Add(dacLed);

                var key = chip.Key;
                var muteBtn = new ToggleButton { Content = "M", Width = 26, Padding = new Thickness(0, 1, 0, 1), Margin = new Thickness(4, 0, 3, 0), IsChecked = chip.Mute, ToolTip = AppLanguage.T("ミュート", "Mute") };
                var soloBtn = new ToggleButton { Content = "S", Width = 26, Padding = new Thickness(0, 1, 0, 1), IsChecked = chip.Solo, ToolTip = AppLanguage.T("ソロ", "Solo") };
                muteBtn.Click += (_, _) => { if (!_suppressChipMixerEvents) _engine.SetChipMute(key, muteBtn.IsChecked == true); };
                soloBtn.Click += (_, _) => { if (!_suppressChipMixerEvents) _engine.SetChipSolo(key, soloBtn.IsChecked == true); };
                buttons.Children.Add(muteBtn);
                buttons.Children.Add(soloBtn);

                var titleStack = new StackPanel();
                titleStack.Children.Add(new TextBlock
                {
                    Text = $"{chip.DisplayName} #{chip.Key.Instance}",
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 12,
                });
                string rateText = FormatNativeRate(chip.RateNum, chip.RateDen);
                string clockText = chip.ClockHz >= 1_000_000 ? $"{chip.ClockHz / 1_000_000.0:0.###} MHz" : $"{chip.ClockHz:N0} Hz";
                titleStack.Children.Add(new TextBlock
                {
                    Text = $"{chip.CoreId} v{chip.CoreVersion} · {clockText} · {rateText} · {chip.Channels}ch",
                    FontSize = 9.5,
                    Foreground = (Brush)FindResource("TextMutedBrush"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });

                header.Children.Add(buttons);
                header.Children.Add(titleStack);
                stack.Children.Add(header);

                var scopeMeter = new ChipScopeMeterControl
                {
                    Height = _settings.ChipMixerShowWaveform ? 68 : 22,
                    Margin = new Thickness(0, 5, 0, 5),
                };
                stack.Children.Add(scopeMeter);

                var gainRow = new DockPanel();
                var gainText = new TextBlock
                {
                    Text = FormatGainText(chip.Gain),
                    Width = 96,
                    TextAlignment = TextAlignment.Right,
                    FontSize = 10,
                    FontFamily = new FontFamily("Consolas"),
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = AppLanguage.T("ダブルクリックで 100% (0.0 dB) に戻す", "Double-click to reset to 100% (0.0 dB)"),
                };
                DockPanel.SetDock(gainText, Dock.Right);
                var gainSlider = new Slider
                {
                    Minimum = 0,
                    Maximum = 2.0,
                    Value = chip.Gain,
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = AppLanguage.T("ダブルクリックで 100% (0.0 dB) に戻す", "Double-click to reset to 100% (0.0 dB)"),
                };
                gainSlider.ValueChanged += (_, args) =>
                {
                    gainText.Text = FormatGainText(args.NewValue);
                    if (!_suppressChipMixerEvents)
                        _engine.SetChipGain(key, args.NewValue);
                };
                gainSlider.MouseDoubleClick += (_, args) =>
                {
                    gainSlider.Value = 1.0;
                    args.Handled = true;
                };
                gainText.MouseLeftButtonDown += (_, args) =>
                {
                    if (args.ClickCount == 2)
                        gainSlider.Value = 1.0;
                };
                gainRow.Children.Add(gainText);
                gainRow.Children.Add(gainSlider);
                stack.Children.Add(gainRow);

                ChipKeyboardControl? keyboard = null;
                if (chip.SupportsVoices && _settings.ChipMixerShowKeyboard)
                {
                    keyboard = new ChipKeyboardControl
                    {
                        Height = 36,
                        Margin = new Thickness(0, 5, 0, 2),
                    };
                    stack.Children.Add(keyboard);
                }

                var rowUi = new ChipRowUi
                {
                    ScopeMeter = scopeMeter,
                    Keyboard = keyboard,
                    RegLed = regLed,
                    DacLed = dacLed,
                    GainSlider = gainSlider,
                    MuteBtn = muteBtn,
                    SoloBtn = soloBtn,
                    GainText = gainText,
                };

                Expander? voiceExpander = null;
                if ((chip.SupportsVoices || chip.SupportsPeaks) && chip.Voices is not null && chip.Voices.Count > 0)
                {
                    bool showMuteSolo = !chip.IsPeakOnlyVoices && (chip.Voices.Any(v => v.CanMute) || chip.CanVoiceSolo);
                    string expanderHeader;
                    if (chip.IsPeakOnlyVoices)
                    {
                        bool hasDry = chip.Voices.Any(v => v.PeakPath == VgmPeakPath.DryOnly);
                        expanderHeader = AppLanguage.T(
                            $"チャンネル / Peak ({chip.Voices.Count}){(hasDry ? " [ピーク・DRY]" : " [ピーク]")}",
                            $"Channels / Peak ({chip.Voices.Count}){(hasDry ? " [Peak DRY]" : " [Peak]")}");
                    }
                    else
                    {
                        expanderHeader = AppLanguage.T(
                            $"チャンネル / Voice ({chip.Voices.Count}){(showMuteSolo ? "" : " [読取専用]")}",
                            $"Channels / Voice ({chip.Voices.Count}){(showMuteSolo ? "" : " [Read-Only]")}");
                    }

                    var expander = new Expander
                    {
                        Header = expanderHeader,
                        FontSize = 10.5,
                        Margin = new Thickness(0, 5, 0, 0),
                        Foreground = (Brush)FindResource("TextMutedBrush"),
                        IsExpanded = false,
                    };
                    expander.Expanded += (_, _) => SyncPeakObservationToEngine();
                    expander.Collapsed += (_, _) => SyncPeakObservationToEngine();
                    voiceExpander = expander;
                    var voiceList = new StackPanel { Margin = new Thickness(2, 4, 2, 0) };

                    string chipDisplay = $"{chip.DisplayName} #{chip.Key.Instance}";
                    bool showPcmCol = _settings.PcmPitchEstimationEnabled && chip.Voices.Any(v => v.IsPcmVoice || v.Kind == VgmVoiceKind.Pcm);
                    foreach (var v in chip.Voices)
                    {
                        var vRow = new Grid { Height = 20, Margin = new Thickness(0, 1, 0, 1) };
                        vRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
                        vRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
                        vRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(98) });
                        vRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
                        vRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        vRow.ColumnDefinitions.Add(new ColumnDefinition { Width = showPcmCol ? new GridLength(40) : new GridLength(0) });
                        vRow.ColumnDefinitions.Add(new ColumnDefinition { Width = showMuteSolo ? new GridLength(24) : new GridLength(0) });
                        vRow.ColumnDefinitions.Add(new ColumnDefinition { Width = showMuteSolo ? new GridLength(24) : new GridLength(0) });

                        var led = new Border
                        {
                            Width = 7,
                            Height = 7,
                            CornerRadius = new CornerRadius(3.5),
                            VerticalAlignment = VerticalAlignment.Center,
                            Background = new SolidColorBrush(Color.FromRgb(0x3F, 0x47, 0x56)),
                        };
                        Grid.SetColumn(led, 0);

                        var nameText = new TextBlock
                        {
                            Text = v.Name,
                            FontSize = 10,
                            VerticalAlignment = VerticalAlignment.Center,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            Foreground = (Brush)FindResource("TextBrush"),
                        };
                        Grid.SetColumn(nameText, 1);

                        var freqText = new TextBlock
                        {
                            Text = "-",
                            FontSize = 9.5,
                            FontFamily = new FontFamily("Consolas"),
                            VerticalAlignment = VerticalAlignment.Center,
                            Foreground = (Brush)FindResource("TextMutedBrush"),
                            TextTrimming = TextTrimming.CharacterEllipsis,
                        };
                        Grid.SetColumn(freqText, 2);

                        var panText = new TextBlock
                        {
                            Text = "",
                            FontSize = 9,
                            FontFamily = new FontFamily("Consolas"),
                            TextAlignment = TextAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                            Foreground = (Brush)FindResource("TextMutedBrush"),
                        };
                        Grid.SetColumn(panText, 3);

                        var levelBar = new ProgressBar
                        {
                            Minimum = 0,
                            Maximum = 1,
                            Value = 0,
                            Height = 7,
                            Margin = new Thickness(4, 0, 4, 0),
                            VerticalAlignment = VerticalAlignment.Center,
                            Foreground = (Brush)FindResource("AccentBrush"),
                        };
                        Grid.SetColumn(levelBar, 4);

                        uint voiceId = v.Id;
                        bool isPcmRow = v.IsPcmVoice || v.Kind == VgmVoiceKind.Pcm;
                        var pcmEditBtn = new Button
                        {
                            Content = AppLanguage.T("補正", "Tune"),
                            Width = 36,
                            Height = 18,
                            FontSize = 9,
                            Padding = new Thickness(2, 0, 2, 0),
                            Margin = new Thickness(0, 0, 3, 0),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                            Visibility = showPcmCol && isPcmRow ? Visibility.Visible : Visibility.Collapsed,
                            IsEnabled = false,
                            Opacity = 0.35,
                            ToolTip = AppLanguage.T("この PCM 素材の基準音程を手動補正", "Manually override reference pitch for this PCM sample"),
                        };
                        Grid.SetColumn(pcmEditBtn, 5);

                        var vMute = new ToggleButton
                        {
                            Content = "M",
                            Width = 22,
                            Height = 18,
                            FontSize = 9.5,
                            Padding = new Thickness(0),
                            IsChecked = v.Mute,
                            IsEnabled = v.CanMute,
                            Visibility = showMuteSolo ? Visibility.Visible : Visibility.Collapsed,
                            ToolTip = AppLanguage.T("チャンネルミュート", "Voice Mute"),
                        };
                        vMute.Click += (_, _) => { if (!_suppressChipMixerEvents) _engine.SetVoiceMute(key, voiceId, vMute.IsChecked == true); };
                        Grid.SetColumn(vMute, 6);

                        var vSolo = new ToggleButton
                        {
                            Content = "S",
                            Width = 22,
                            Height = 18,
                            FontSize = 9.5,
                            Padding = new Thickness(0),
                            IsChecked = v.Solo,
                            IsEnabled = chip.CanVoiceSolo,
                            Visibility = showMuteSolo ? Visibility.Visible : Visibility.Collapsed,
                            ToolTip = AppLanguage.T("チャンネルソロ", "Voice Solo"),
                        };
                        vSolo.Click += (_, _) => { if (!_suppressChipMixerEvents) _engine.SetVoiceSolo(key, voiceId, vSolo.IsChecked == true); };
                        Grid.SetColumn(vSolo, 7);

                        var vrUi = new VoiceRowUi
                        {
                            Led = led,
                            FreqText = freqText,
                            PanText = panText,
                            LevelBar = levelBar,
                            PcmEditBtn = pcmEditBtn,
                            MuteBtn = vMute,
                            SoloBtn = vSolo,
                            LatestVoice = v,
                        };
                        pcmEditBtn.Click += (_, _) =>
                        {
                            var target = vrUi.LatestVoice?.PcmCacheKey is not null
                                ? vrUi.LatestVoice
                                : vrUi.LastPcmVoice;
                            if (target is not null && target.PcmCacheKey is not null)
                            {
                                var dlg = new PcmPitchDialog(chipDisplay, target, _pcmPitchService) { Owner = this };
                                dlg.ShowDialog();
                            }
                        };

                        vRow.Children.Add(led);
                        vRow.Children.Add(nameText);
                        vRow.Children.Add(freqText);
                        vRow.Children.Add(panText);
                        vRow.Children.Add(levelBar);
                        vRow.Children.Add(pcmEditBtn);
                        vRow.Children.Add(vMute);
                        vRow.Children.Add(vSolo);
                        voiceList.Children.Add(vRow);

                        rowUi.Voices[voiceId] = vrUi;
                    }

                    expander.Content = voiceList;
                    stack.Children.Add(expander);
                }

                var chipRowWithExpander = new ChipRowUi
                {
                    ScopeMeter = rowUi.ScopeMeter,
                    Keyboard = rowUi.Keyboard,
                    VoiceExpander = voiceExpander,
                    RegLed = rowUi.RegLed,
                    DacLed = rowUi.DacLed,
                    GainSlider = rowUi.GainSlider,
                    MuteBtn = rowUi.MuteBtn,
                    SoloBtn = rowUi.SoloBtn,
                    GainText = rowUi.GainText,
                };
                foreach (var kv in rowUi.Voices)
                    chipRowWithExpander.Voices[kv.Key] = kv.Value;

                card.Child = stack;
                ChipMixerPanel.Children.Add(card);
                _chipRows[key] = chipRowWithExpander;
            }
            SyncPeakObservationToEngine();
        }
        else if (!string.Equals(_chipMixerTrackPath, snap.CurrentFilePath, StringComparison.OrdinalIgnoreCase))
        {
            _chipMixerTrackPath = snap.CurrentFilePath;
            foreach (var row in _chipRows.Values)
            {
                foreach (var vr in row.Voices.Values)
                    vr.LastPcmVoice = null;
            }
        }

        _suppressChipMixerEvents = true;
        try
        {
            foreach (var chip in snap.Chips)
            {
                if (!_chipRows.TryGetValue(chip.Key, out var row))
                    continue;

                row.ScopeMeter.Update(
                    chip.PeakLeftDb,
                    chip.PeakRightDb,
                    chip.PeakHoldLeftDb,
                    chip.PeakHoldRightDb,
                    chip.Clipped,
                    chip.WaveformLeft,
                    chip.WaveformRight,
                    _settings.ChipMixerShowWaveform,
                    _isDark);

                UpdateActivityBadge(row.RegLed, chip.RegisterActivity, isDac: false);
                UpdateActivityBadge(row.DacLed, chip.StreamActivity, isDac: true);

                if (Math.Abs(row.GainSlider.Value - chip.Gain) > 0.005)
                {
                    row.GainSlider.Value = chip.Gain;
                    row.GainText.Text = FormatGainText(chip.Gain);
                }
                if (row.MuteBtn.IsChecked != chip.Mute)
                    row.MuteBtn.IsChecked = chip.Mute;
                if (row.SoloBtn.IsChecked != chip.Solo)
                    row.SoloBtn.IsChecked = chip.Solo;

                if (chip.Voices is not null)
                {
                    List<KeyboardNoteState>? activeNotes = row.Keyboard is not null ? [] : null;
                    foreach (var v in chip.Voices)
                    {
                        if (!row.Voices.TryGetValue(v.Id, out var vr))
                            continue;

                        vr.LatestVoice = v;
                        if (v.IsPeakOnly)
                        {
                            bool litPeak = v.PeakDisplayLinear > 0.002f;
                            vr.Led.Background = litPeak
                                ? new SolidColorBrush(v.PeakClipped
                                    ? Color.FromRgb(0xF8, 0x71, 0x71)
                                    : Color.FromRgb(0x34, 0xD3, 0x99))
                                : new SolidColorBrush(_isDark ? Color.FromRgb(0x3F, 0x47, 0x56) : Color.FromRgb(0xCB, 0xD5, 0xE1));

                            string peakTooltip = FormatPeakTooltip(v);
                            vr.FreqText.Text = FormatPeakDb(v.PeakDisplayLinear);
                            vr.FreqText.ToolTip = peakTooltip;

                            if (v.PeakHasStereo && litPeak)
                            {
                                bool lOn = v.PeakLeftLinear > 0.002f;
                                bool rOn = v.PeakRightLinear > 0.002f;
                                vr.PanText.Text = lOn && rOn ? "LR" : (lOn ? "L" : (rOn ? "R" : string.Empty));
                            }
                            else
                            {
                                vr.PanText.Text = string.Empty;
                            }

                            vr.LevelBar.Value = PeakLinearToBarValue(v.PeakDisplayLinear);
                            vr.LevelBar.ToolTip = peakTooltip;
                            if (vr.LastClipped != v.PeakClipped)
                            {
                                vr.LastClipped = v.PeakClipped;
                                vr.LevelBar.Foreground = (Brush)FindResource(v.PeakClipped ? "DangerBrush" : "AccentBrush");
                            }

                            if (vr.PcmEditBtn.Visibility != Visibility.Hidden)
                                vr.PcmEditBtn.Visibility = Visibility.Hidden;
                            continue;
                        }

                        bool lit = (v.HasKeyOn && v.KeyOn) || (v.HasActive && v.Active);
                        if (activeNotes is not null && lit && v.HasNote)
                        {
                            activeNotes.Add(new KeyboardNoteState(
                                (int)v.MidiNote,
                                v.IsPcmManualPitch,
                                v.IsPcmVoice && !v.IsPcmManualPitch));
                        }

                        vr.Led.Background = lit
                            ? new SolidColorBrush(v.IsPcmManualPitch
                                ? Color.FromRgb(0xEC, 0x48, 0x99)
                                : v.IsPcmVoice && v.HasNote
                                    ? Color.FromRgb(0xF5, 0x9E, 0x0B)
                                    : Color.FromRgb(0x34, 0xD3, 0x99))
                            : new SolidColorBrush(_isDark ? Color.FromRgb(0x3F, 0x47, 0x56) : Color.FromRgb(0xCB, 0xD5, 0xE1));

                        if (v.HasNote)
                        {
                            string tag = v.IsPcmManualPitch
                                ? AppLanguage.T(" [手]", " [Man]")
                                : (v.IsPcmVoice ? AppLanguage.T(" [推]", " [Est]") : string.Empty);
                            vr.FreqText.Text = $"{v.NoteName}{v.Octave} {v.Cents:+0;-0;0}c{tag}";
                            vr.FreqText.ToolTip = v.PcmPeriodicity.HasValue
                                ? AppLanguage.T($"{v.FrequencyHz:F1} Hz / 周期性 {v.PcmPeriodicity.Value:F2}", $"{v.FrequencyHz:F1} Hz / periodicity {v.PcmPeriodicity.Value:F2}")
                                : $"{v.FrequencyHz:F1} Hz";
                        }
                        else if (v.IsPcmVoice && v.PcmSpeed > 0.0)
                        {
                            vr.FreqText.Text = $"{v.PcmSpeed / 1000.0:0.0} kS/s";
                            vr.FreqText.ToolTip = v.HasSamplePosition ? $"pos: {v.SamplePosition:N0}" : null;
                        }
                        else if (v.HasFrequency)
                        {
                            vr.FreqText.Text = FormatFrequencyNote(v.FrequencyHz);
                            vr.FreqText.ToolTip = $"{v.FrequencyHz:F1} Hz";
                        }
                        else
                        {
                            vr.FreqText.Text = "-";
                            vr.FreqText.ToolTip = null;
                        }

                        vr.PanText.Text = v.HasPan ? FormatPanMask(v.PanMask) : string.Empty;
                        if (chip.PeaksEnabled && v.SupportsPeak && v.PeakState != VgmPeakState.Unavailable)
                        {
                            vr.LevelBar.Value = PeakLinearToBarValue(v.PeakDisplayLinear);
                            vr.LevelBar.ToolTip = FormatPeakTooltip(v);
                            if (vr.LastClipped != v.PeakClipped)
                            {
                                vr.LastClipped = v.PeakClipped;
                                vr.LevelBar.Foreground = (Brush)FindResource(v.PeakClipped ? "DangerBrush" : "AccentBrush");
                            }
                        }
                        else
                        {
                            vr.LevelBar.Value = v.HasLevel ? NormalizeVoiceLevel(chip.Key.Chip, chip.CoreId, v.Kind, v.Level) : 0.0;
                            vr.LevelBar.ToolTip = v.HasLevel ? AppLanguage.T($"音量レジスタ値: {v.Level}", $"Volume register: {v.Level}") : null;
                            if (vr.LastClipped)
                            {
                                vr.LastClipped = false;
                                vr.LevelBar.Foreground = (Brush)FindResource("AccentBrush");
                            }
                        }
                        if (_settings.PcmPitchEstimationEnabled && v.IsPcmVoice && v.PcmCacheKey is not null && v.PcmSampleKey is not null)
                        {
                            if (v.PcmSpeed > 0.0 || vr.LastPcmVoice is null ||
                                !string.Equals(vr.LastPcmVoice.PcmCacheKey, v.PcmCacheKey, StringComparison.Ordinal))
                            {
                                vr.LastPcmVoice = v;
                            }
                        }

                        bool isPcmVoiceRow = _settings.PcmPitchEstimationEnabled && (v.IsPcmVoice || v.Kind == VgmVoiceKind.Pcm);
                        if (isPcmVoiceRow)
                        {
                            bool canEdit = vr.LastPcmVoice is not null;
                            if (vr.PcmEditBtn.Visibility != Visibility.Visible)
                                vr.PcmEditBtn.Visibility = Visibility.Visible;
                            if (vr.PcmEditBtn.IsEnabled != canEdit)
                                vr.PcmEditBtn.IsEnabled = canEdit;
                            double targetOpacity = canEdit ? 1.0 : 0.35;
                            if (Math.Abs(vr.PcmEditBtn.Opacity - targetOpacity) > 0.01)
                                vr.PcmEditBtn.Opacity = targetOpacity;
                        }
                        else if (vr.PcmEditBtn.Visibility != Visibility.Collapsed)
                        {
                            vr.PcmEditBtn.Visibility = Visibility.Collapsed;
                        }

                        if (vr.MuteBtn.IsChecked != v.Mute)
                            vr.MuteBtn.IsChecked = v.Mute;
                        if (vr.SoloBtn.IsChecked != v.Solo)
                            vr.SoloBtn.IsChecked = v.Solo;
                    }

                    if (row.Keyboard is not null && activeNotes is not null)
                        row.Keyboard.Update(activeNotes, _isDark);
                }
            }
        }
        finally
        {
            _suppressChipMixerEvents = false;
        }
    }

    private void RightPaneTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, RightPaneTabs))
            return;
        SyncPeakObservationToEngine();
    }

    private void SyncPeakObservationToEngine()
    {
        if (_engine is null)
            return;

        if (ReferenceEquals(RightPaneTabs?.SelectedItem, ChipMixerTab))
        {
            var enabled = new List<VgmChipKey>();
            foreach (var (key, row) in _chipRows)
            {
                if (row.VoiceExpander is { IsExpanded: true })
                    enabled.Add(key);
            }
            _engine.SetEnabledPeakChips(enabled);
        }
        else
        {
            _engine.SetEnabledPeakChips([]);
        }
    }

    private static double PeakLinearToBarValue(float linear)
    {
        if (!float.IsFinite(linear) || linear <= 0.0001f)
            return 0.0;
        double db = 20.0 * Math.Log10(linear);
        return Math.Clamp((db + 60.0) / 60.0, 0.0, 1.0);
    }

    private static string FormatPeakDb(float linear)
    {
        if (!float.IsFinite(linear) || linear <= 0.0001f)
            return "-∞ dB";
        double db = 20.0 * Math.Log10(linear);
        return db > 0.05 ? $"+{db:0.0} dB" : $"{db:0.0} dB";
    }

    private static string FormatPeakTooltip(ChipVoiceView v)
    {
        string pathNote = v.PeakPath == VgmPeakPath.DryOnly ? AppLanguage.T(" [DRY（エフェクト前）]", " [DRY (pre-FX)]") : string.Empty;
        string stateNote = v.PeakState switch
        {
            VgmPeakState.Disabled => AppLanguage.T("ピーク観測: 無効", "Peak meter: disabled"),
            VgmPeakState.Unavailable => AppLanguage.T("ピーク観測: 非対応（分離不能）", "Peak meter: unavailable"),
            _ => v.PeakHasStereo
                ? AppLanguage.T($"実測ピーク: L {FormatPeakDb(v.PeakLeftLinear)} / R {FormatPeakDb(v.PeakRightLinear)}{pathNote}", $"Voice peak: L {FormatPeakDb(v.PeakLeftLinear)} / R {FormatPeakDb(v.PeakRightLinear)}{pathNote}")
                : AppLanguage.T($"実測ピーク: {FormatPeakDb(v.PeakDisplayLinear)}{pathNote}", $"Voice peak: {FormatPeakDb(v.PeakDisplayLinear)}{pathNote}"),
        };
        return v.PeakClipped ? AppLanguage.T($"{stateNote}\n※ 0 dBFS 超え", $"{stateNote}\n* Exceeds 0 dBFS") : stateNote;
    }

    private Border CreateActivityBadge(string text) => new()
    {
        CornerRadius = new CornerRadius(3),
        Padding = new Thickness(4, 1, 4, 1),
        Margin = new Thickness(0, 0, 3, 0),
        Background = new SolidColorBrush(_isDark ? Color.FromRgb(0x28, 0x2F, 0x3C) : Color.FromRgb(0xE2, 0xE8, 0xF0)),
        Child = new TextBlock
        {
            Text = text,
            FontSize = 8.5,
            FontFamily = new FontFamily("Consolas"),
            Foreground = (Brush)FindResource("TextMutedBrush"),
        },
    };

    private void UpdateActivityBadge(Border badge, float activity, bool isDac)
    {
        if (activity > 0.05f)
        {
            byte alpha = (byte)Math.Clamp(80 + activity * 175f, 80f, 255f);
            badge.Background = isDac
                ? new SolidColorBrush(Color.FromArgb(alpha, 0xF5, 0x9E, 0x0B))
                : new SolidColorBrush(Color.FromArgb(alpha, 0x38, 0xBD, 0xF8));
            if (badge.Child is TextBlock tb)
                tb.Foreground = Brushes.Black;
        }
        else
        {
            badge.Background = new SolidColorBrush(_isDark ? Color.FromRgb(0x28, 0x2F, 0x3C) : Color.FromRgb(0xE2, 0xE8, 0xF0));
            if (badge.Child is TextBlock tb)
                tb.Foreground = (Brush)FindResource("TextMutedBrush");
        }
    }

    private void UpdateChipBalanceStatusUi(string? currentFilePath)
    {
        bool hasTrack = !string.IsNullOrEmpty(currentFilePath);
        SaveChipBalanceBtn.IsEnabled = hasTrack;
        if (!hasTrack)
        {
            ClearChipBalanceBtn.IsEnabled = false;
            ChipBalanceStatusText.Text = string.Empty;
            return;
        }

        var track = _visibleTracks.FirstOrDefault(t => string.Equals(t.Path, currentFilePath, StringComparison.OrdinalIgnoreCase))
                    ?? _playQueue.FirstOrDefault(t => string.Equals(t.Path, currentFilePath, StringComparison.OrdinalIgnoreCase));
        bool saved = track?.Override?.ChipControls is { Count: > 0 };
        ClearChipBalanceBtn.IsEnabled = saved;
        ChipBalanceStatusText.Text = saved ? AppLanguage.T("バランス保存済", "Saved Balance") : string.Empty;
    }

    private void ChipWaveToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressChipMixerEvents)
            return;
        _settings.ChipMixerShowWaveform = ChipWaveToggle.IsChecked == true;
        _db.SaveSettings(_settings);
        _chipMixerSignature = string.Empty;
    }

    private void ChipKeyboardToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressChipMixerEvents)
            return;
        _settings.ChipMixerShowKeyboard = ChipKeyboardToggle.IsChecked == true;
        _db.SaveSettings(_settings);
        _chipMixerSignature = string.Empty;
    }

    private void ChipTapPoint_Click(object sender, RoutedEventArgs e)
    {
        _settings.ChipMixerTapPoint = _settings.ChipMixerTapPoint == VgmTapPoint.After
            ? VgmTapPoint.Before
            : VgmTapPoint.After;
        ChipTapPointBtn.Content = _settings.ChipMixerTapPoint == VgmTapPoint.Before ? "BEFORE" : "AFTER";
        _db.SaveSettings(_settings);
        _engine.SetChipTapPoint(_settings.ChipMixerTapPoint);
    }

    private void ClearChipMuteSolo_Click(object sender, RoutedEventArgs e)
    {
        _engine.ClearAllChipMuteSolo();
    }

    private void ResetChipMixer_Click(object sender, RoutedEventArgs e)
    {
        _engine.ResetAllChipControls();
    }

    private void SaveChipBalance_Click(object sender, RoutedEventArgs e)
    {
        var snap = _engine.GetSnapshot();
        if (string.IsNullOrEmpty(snap.CurrentFilePath) || snap.Chips.Count == 0)
            return;

        var track = _db.GetTrackByPath(snap.CurrentFilePath);
        if (track is null)
            return;

        var controls = new Dictionary<string, ChipMixerControlOverride>();
        foreach (var chip in snap.Chips)
        {
            controls[AppSettings.FormatChipKey(chip.Key)] = new ChipMixerControlOverride(chip.Gain, chip.Mute, chip.Solo);
        }

        var ov = track.Override ?? new TrackOverrideRecord { TrackId = track.Id };
        ov.TrackId = track.Id;
        ov.ChipControls = controls;
        _db.SaveOverride(ov);

        ApplyOverrideToLoadedTrackCollections(track.Id, ov);
        UpdateChipBalanceStatusUi(snap.CurrentFilePath);
        StatusMessageText.Text = AppLanguage.T($"「{track.DisplayTitle}」のチップバランスを保存しました。", $"Saved chip balance for \"{track.DisplayTitle}\".");
    }

    private void ClearChipBalance_Click(object sender, RoutedEventArgs e)
    {
        var snap = _engine.GetSnapshot();
        if (string.IsNullOrEmpty(snap.CurrentFilePath))
            return;

        var track = _db.GetTrackByPath(snap.CurrentFilePath);
        if (track?.Override is null)
            return;

        var ov = track.Override;
        ov.ChipControls = null;
        if (IsOverrideEmpty(ov))
        {
            _db.DeleteOverride(track.Id);
            ApplyOverrideToLoadedTrackCollections(track.Id, null);
        }
        else
        {
            _db.SaveOverride(ov);
            ApplyOverrideToLoadedTrackCollections(track.Id, ov);
        }

        UpdateChipBalanceStatusUi(snap.CurrentFilePath);
        StatusMessageText.Text = AppLanguage.T($"「{track.DisplayTitle}」の保存済みチップバランスを解除しました。", $"Cleared saved chip balance for \"{track.DisplayTitle}\".");
    }

    private void ApplyOverrideToLoadedTrackCollections(long trackId, TrackOverrideRecord? ov)
    {
        foreach (var tr in _visibleTracks.Where(t => t.Id == trackId))
            tr.Override = ov;
        foreach (var tr in _playQueue.Where(t => t.Id == trackId))
            tr.Override = ov;
    }

    private static bool IsOverrideEmpty(TrackOverrideRecord ov)
        => ov.LoopMode is null &&
           ov.Repeats is null &&
           ov.FadeSeconds is null &&
           ov.TargetLufs is null &&
           ov.ParseMode is null &&
           (ov.CoreChoices is null || ov.CoreChoices.Count == 0) &&
           (ov.ChipControls is null || ov.ChipControls.Count == 0) &&
           ov.OpnaRhythmPath is null &&
           ov.CheckOpnaCrc is null &&
           ov.OpnaCrc32 is null &&
           ov.Opl4RomPath is null &&
           ov.CheckOpl4Crc is null &&
           ov.Opl4Crc32 is null &&
           ov.OpllMelodyPath is null &&
           ov.OpllRhythmPath is null &&
           ov.OpllBankPath is null &&
           ov.Vrc7MelodyPath is null &&
           ov.MelodyMode is null;

    private static string FormatGainText(double gain)
    {
        double pct = Math.Round(gain * 100);
        string db = gain > 0.0001 ? $"{20.0 * Math.Log10(gain):+0.0;-0.0;0.0} dB" : "-∞ dB";
        return $"{pct,3}% ({db})";
    }

    private static string FormatNativeRate(ulong rateNum, ulong rateDen)
    {
        if (rateDen == 0)
            return "? Hz";
        double hz = (double)rateNum / rateDen;
        return hz >= 1000.0 ? $"{hz / 1000.0:0.0} kHz" : $"{hz:0} Hz";
    }

    private static string FormatPanMask(uint panMask)
    {
        bool l = (panMask & 1u) != 0;
        bool r = (panMask & 2u) != 0;
        if (l && r) return "LR";
        if (l) return "L";
        if (r) return "R";
        return "-";
    }

    private static double NormalizeVoiceLevel(uint chipId, string coreId, VgmVoiceKind kind, uint level)
    {
        if (chipId == (uint)VgmChipId.S_Dsp)
            return Math.Clamp(level / 127.0, 0.0, 1.0);

        if (chipId == (uint)VgmChipId.Ps1Spu)
            return Math.Clamp(level / 32767.0, 0.0, 1.0);

        if (coreId.StartsWith("tetorica.nes", StringComparison.OrdinalIgnoreCase))
        {
            return kind switch
            {
                VgmVoiceKind.Dmc => Math.Clamp(level / 127.0, 0.0, 1.0),
                VgmVoiceKind.Wave => Math.Clamp(level / 32.0, 0.0, 1.0),
                _ => Math.Clamp(level / 15.0, 0.0, 1.0),
            };
        }

        if (coreId.StartsWith("mame.multipcm", StringComparison.OrdinalIgnoreCase))
            return Math.Clamp((127.0 - Math.Min(level, 127u)) / 127.0, 0.0, 1.0);

        if (coreId.StartsWith("mame.c140", StringComparison.OrdinalIgnoreCase) ||
            coreId.StartsWith("mame.rf5c68", StringComparison.OrdinalIgnoreCase) ||
            coreId.StartsWith("mame.rf5c164", StringComparison.OrdinalIgnoreCase))
            return Math.Clamp(level / 255.0, 0.0, 1.0);

        if (coreId.StartsWith("mame.huc6280", StringComparison.OrdinalIgnoreCase))
            return Math.Clamp((level & 0x1Fu) / 31.0, 0.0, 1.0);

        if (coreId.StartsWith("mame.scc", StringComparison.OrdinalIgnoreCase) ||
            coreId.StartsWith("mame.pokey", StringComparison.OrdinalIgnoreCase))
            return Math.Clamp((level & 0x0Fu) / 15.0, 0.0, 1.0);

        if (coreId.StartsWith("emu2149", StringComparison.OrdinalIgnoreCase))
        {
            if (level > 31u)
                return Math.Clamp((level & 0x3Fu) / 63.0, 0.0, 1.0); // AY8914 6-bit
            return (level & 0x10u) != 0 ? 1.0 : Math.Clamp((level & 0x0Fu) / 15.0, 0.0, 1.0);
        }

        if (coreId.StartsWith("ymfm.opn", StringComparison.OrdinalIgnoreCase))
        {
            // SSG volume register low 5 bits (bit 4 = envelope mode)
            return (level & 0x10u) != 0 ? 1.0 : Math.Clamp((level & 0x0Fu) / 15.0, 0.0, 1.0);
        }

        // PSG / OPLL cores report attenuation (0 = loudest, 15 = quietest)
        return Math.Clamp((15.0 - Math.Min(level, 15u)) / 15.0, 0.0, 1.0);
    }

    private static readonly string[] NoteNames = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];

    private static string FormatFrequencyNote(double hz)
    {
        if (!double.IsFinite(hz) || hz < 16.0 || hz > 22000.0)
            return "-";
        int midi = (int)Math.Round(69.0 + 12.0 * Math.Log2(hz / 440.0));
        string note = NoteNames[((midi % 12) + 12) % 12];
        int octave = (midi / 12) - 1;
        return $"{note}{octave} {hz:0}Hz";
    }

    // ---------------- Library & Playlist ----------------

    private void RefreshPlaylists()
    {
        long? prevSelected = _activePlaylistId;
        _playlists.Clear();
        foreach (var p in _db.GetPlaylists())
            _playlists.Add(p);

        if (prevSelected.HasValue)
        {
            var match = _playlists.FirstOrDefault(p => p.Id == prevSelected.Value);
            PlaylistList.SelectedItem = match;
        }
        RebuildAddToPlaylistContextMenu();
    }

    private void RebuildAddToPlaylistContextMenu()
    {
        AddToPlaylistMenu.Items.Clear();
        if (_playlists.Count == 0)
        {
            AddToPlaylistMenu.Items.Add(new MenuItem { Header = AppLanguage.T("(プレイリストがありません)", "(No playlists)"), IsEnabled = false });
            return;
        }

        foreach (var pl in _playlists)
        {
            var item = new MenuItem { Header = pl.Name, Tag = pl.Id };
            item.Click += (_, _) =>
            {
                var ids = GetSelectedTracks().Select(t => t.Id).ToList();
                if (ids.Count > 0)
                {
                    _db.AddPlaylistItems(pl.Id, ids);
                    RefreshPlaylists();
                    if (_activePlaylistId == pl.Id)
                        RefreshTrackList();
                    if (_playQueuePlaylistId == pl.Id)
                        RefreshCurrentTrackLoudness();
                    StatusMessageText.Text = AppLanguage.T($"「{pl.Name}」に {ids.Count} 曲追加しました。", $"Added {ids.Count} tracks to \"{pl.Name}\".");
                }
            };
            AddToPlaylistMenu.Items.Add(item);
        }
    }

    private void RefreshTrackList()
    {
        var query = new TrackSearchQuery
        {
            Text = SearchBox.Text,
            ChipFilters = _chipFilters,
            MatchAllChips = _matchAllChips,
            DualChipOnly = _dualChipOnly,
            WarningsOnly = _statusFilter == "Warn",
            OpnaOnly = _statusFilter == "Opna",
            UnanalyzedOnly = false,
            MissingOnly = _statusFilter == "Missing",
            PlaylistId = _activePlaylistId,
        };

        var rows = _db.SearchTracks(query);
        VgmDatabase.MarkAnalysisFreshness(rows, _settings);
        if (_statusFilter == "Unanalyzed")
            rows = rows.Where(r => r.Analysis is null || r.AnalysisStale).ToList();

        _visibleTracks.Clear();
        foreach (var r in rows)
            _visibleTracks.Add(r);

        TrackCountText.Text = AppLanguage.T($"{_visibleTracks.Count} 曲", $"{_visibleTracks.Count} tracks");
        UpdateViewHeaderText();

        UpdateChipFilterButtonUi();
    }

    private void UpdateChipFilterButtonUi()
    {
        int count = _chipFilters.Count + (_dualChipOnly ? 1 : 0);
        if (count == 0)
        {
            ChipFilterBtn.Content = AppLanguage.T("チップ絞り込み", "Chip Filter");
            ClearChipFilterBtn.Visibility = Visibility.Collapsed;
        }
        else
        {
            string mode = _matchAllChips ? "AND" : "OR";
            ChipFilterBtn.Content = AppLanguage.T($"チップ ({count}, {mode})", $"Chips ({count}, {mode})");
            ClearChipFilterBtn.Visibility = Visibility.Visible;
        }
    }

    private void EnqueueTrackById(long trackId, bool fileChanged, AppSettings settingsSnapshot, bool priority = false)
    {
        if (fileChanged)
            _analyzer.InvalidateTrack(trackId);
        var track = _db.GetTrackById(trackId);
        if (track is not null)
            _analyzer.EnqueueIfNeeded(track, settingsSnapshot, priority);
    }

    private int EnqueueTracksByIds(IEnumerable<long> trackIds, bool priority = false)
    {
        int count = 0;
        foreach (var track in _db.GetTracksByIds(trackIds))
        {
            if (_analyzer.EnqueueIfNeeded(track, _settings, priority))
                count++;
        }
        return count;
    }

    private int EnqueueAllTracksNeedingAnalysis()
    {
        int count = 0;
        foreach (var track in _db.SearchTracks(new TrackSearchQuery()))
        {
            if (_analyzer.EnqueueIfNeeded(track, _settings))
                count++;
        }
        return count;
    }

    private async Task ImportPathsAsync(IEnumerable<string> paths, long? targetPlaylistId, bool prioritize = false)
    {
        StatusMessageText.Text = AppLanguage.T("ファイルをスキャン中...", "Scanning files...");
        var errors = new List<string>();
        var progress = new Progress<(int Done, int Total, string File)>(p =>
            StatusMessageText.Text = AppLanguage.T($"スキャン中 ({p.Done}/{p.Total}): {p.File}", $"Scanning ({p.Done}/{p.Total}): {p.File}"));
        var settingsSnapshot = _settings.Clone();

        List<long> importedIds = await Task.Run(() =>
            LibraryScanner.ImportIntoDatabase(
                _db,
                paths,
                settingsSnapshot.DefaultParseMode,
                progress,
                errors: errors,
                onTrackImported: (id, fileChanged) => EnqueueTrackById(id, fileChanged, settingsSnapshot, priority: prioritize)));

        if (targetPlaylistId.HasValue && importedIds.Count > 0)
            _db.AddPlaylistItems(targetPlaylistId.Value, importedIds);

        RefreshPlaylists();
        RefreshTrackList();

        // Ensure any newly imported tracks needing analysis are queued if settings changed mid-scan
        EnqueueTracksByIds(importedIds, priority: prioritize);
        if (targetPlaylistId.HasValue && _playQueuePlaylistId == targetPlaylistId.Value)
            RefreshCurrentTrackLoudness();

        StatusMessageText.Text = errors.Count == 0
            ? AppLanguage.T($"{importedIds.Count} 曲を登録しました。", $"Registered {importedIds.Count} tracks.")
            : AppLanguage.T($"{importedIds.Count} 曲を登録しました（エラー {errors.Count} 件）。", $"Registered {importedIds.Count} tracks ({errors.Count} errors).");

        if (errors.Count > 0)
        {
            MessageBox.Show(this, string.Join("\n", errors.Take(15)), AppLanguage.T("一部ファイルの登録に失敗", "Some Files Failed to Register"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnAnalysisCompleted(TrackAnalysisRecord rec)
    {
        if (_isClosing)
            return;
        _analysisFailedIds.Remove(rec.TrackId);
        foreach (var tr in _visibleTracks.Where(t => t.Id == rec.TrackId))
        {
            tr.Analysis = rec;
            tr.AnalysisStale = !VgmDatabase.IsAnalysisValid(tr, _settings);
        }
        foreach (var tr in _playQueue.Where(t => t.Id == rec.TrackId))
        {
            tr.Analysis = rec;
            tr.AnalysisStale = !VgmDatabase.IsAnalysisValid(tr, _settings);
        }
        TrackGrid.Items.Refresh();

        if (_activePlaylistId.HasValue)
            UpdateViewHeaderText();

        RefreshCurrentTrackLoudness();
    }

    // ---------------- Playback ----------------

    private void PlayTrack(TrackRecord track, bool resetQueueFromVisible)
    {
        if (track.IsMissing)
        {
            MessageBox.Show(this, AppLanguage.T($"ファイルが見つかりません:\n{track.Path}", $"File not found:\n{track.Path}"), AppLanguage.T("再生エラー", "Playback Error"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (resetQueueFromVisible)
        {
            _playQueue = _visibleTracks.ToList();
            _playQueuePlaylistId = _activePlaylistId;
            _playQueueIndex = _playQueue.FindIndex(t =>
                track.PlaylistItemId.HasValue ? t.PlaylistItemId == track.PlaylistItemId : t.Id == track.Id);
            if (_settings.RepeatMode == PlaybackRepeatMode.Shuffle)
                _shuffleQueue.Reset(_playQueue.Count, _playQueueIndex, _rng);
        }

        _currentPlayingTrackId = track.Id;
        _currentPlayingSubsong = track.Subsong;
        var eff = VgmDatabase.ResolvePlaybackSettings(track, _settings, ResolvePlaylistLufs(_playQueuePlaylistId));
        _engine.Play(eff);
        _analyzer.EnqueueIfNeeded(track, _settings, priority: true);
        StatusMessageText.Text = AppLanguage.T($"再生中: {track.DisplayTitle}", $"Playing: {track.DisplayTitle}");
    }

    private void SwitchActiveSubsong(int delta)
    {
        var snap = _engine.GetSnapshot();
        if (!snap.SupportsSubsongs || snap.ActiveSubsong < 0 || !_currentPlayingTrackId.HasValue)
            return;

        var track = _db.GetTrackById(_currentPlayingTrackId.Value);
        if (track is null || track.IsMissing)
            return;

        int first = (int)snap.SubsongFirst;
        int last = (int)snap.SubsongLast;
        if (last <= first)
            return;

        int target = snap.ActiveSubsong + delta;
        if (target < first) target = last;
        if (target > last) target = first;

        _currentPlayingSubsong = target;
        var eff = VgmDatabase.ResolvePlaybackSettings(track, _settings, ResolvePlaylistLufs(_playQueuePlaylistId), subsongOverride: target);
        _engine.Play(eff);
        StatusMessageText.Text = AppLanguage.T(
            $"再生中: {track.DisplayTitle} (#{target + 1})",
            $"Playing: {track.DisplayTitle} (#{target + 1})");
    }

    private void SubsongPrev_Click(object sender, RoutedEventArgs e) => SwitchActiveSubsong(-1);
    private void SubsongNext_Click(object sender, RoutedEventArgs e) => SwitchActiveSubsong(1);

    private void OnTrackEnded()
    {
        if (_isClosing || _playQueue.Count == 0)
            return;

        if (_settings.RepeatMode == PlaybackRepeatMode.RepeatOne && _playQueueIndex >= 0 && _playQueueIndex < _playQueue.Count)
        {
            PlayTrack(_playQueue[_playQueueIndex], resetQueueFromVisible: false);
            return;
        }

        PlayNext(fromAutoEnd: true);
    }

    private void PlayNext(bool fromAutoEnd = false)
    {
        if (_playQueue.Count == 0)
            return;

        if (_settings.RepeatMode == PlaybackRepeatMode.Shuffle)
        {
            int? nextIdx = _shuffleQueue.Next(_playQueue.Count, _playQueueIndex, allowWrap: true, _rng);
            if (!nextIdx.HasValue)
                return;
            _playQueueIndex = nextIdx.Value;
        }
        else if (_playQueueIndex + 1 < _playQueue.Count)
        {
            _playQueueIndex++;
        }
        else if (_settings.RepeatMode == PlaybackRepeatMode.RepeatAll || !fromAutoEnd)
        {
            _playQueueIndex = 0;
        }
        else
        {
            StatusMessageText.Text = AppLanguage.T("再生キューが終了しました。", "End of playback queue.");
            return;
        }

        PlayTrack(_playQueue[_playQueueIndex], resetQueueFromVisible: false);
    }

    private void PlayPrevious()
    {
        if (_playQueue.Count == 0)
            return;

        var snap = _engine.GetSnapshot();
        if (snap.PositionSeconds > 3.0)
        {
            _engine.SeekSeconds(0);
            return;
        }

        if (_settings.RepeatMode == PlaybackRepeatMode.Shuffle)
            _playQueueIndex = _shuffleQueue.Previous(_playQueue.Count, _playQueueIndex, _rng);
        else
            _playQueueIndex = _playQueueIndex > 0 ? _playQueueIndex - 1 : _playQueue.Count - 1;
        PlayTrack(_playQueue[_playQueueIndex], resetQueueFromVisible: false);
    }

    // ---------------- EQ ----------------

    private void BuildEqSliders()
    {
        EqBandsGrid.Children.Clear();
        for (int i = 0; i < BiquadEq15.BandCount; i++)
        {
            int bandIdx = i;
            double freq = BiquadEq15.CenterFrequencies[i];
            string freqLabel = freq >= 1000 ? $"{freq / 1000:0.#}k" : $"{freq:0}";

            var col = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(1, 0, 1, 0) };
            var valText = new TextBlock { Text = "0", FontSize = 9.5, HorizontalAlignment = HorizontalAlignment.Center, Foreground = (Brush)FindResource("TextMutedBrush"), Margin = new Thickness(0, 0, 0, 4) };
            var slider = new Slider
            {
                Orientation = Orientation.Vertical,
                Minimum = BiquadEq15.MinGainDb,
                Maximum = BiquadEq15.MaxGainDb,
                Value = 0,
                Height = 220,
                TickFrequency = 3,
                TickPlacement = TickPlacement.Both,
                IsSnapToTickEnabled = false,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            slider.ValueChanged += (_, _) =>
            {
                if (_suppressEqEvents)
                    return;
                double v = Math.Round(slider.Value, 1);
                _eqValueLabels[bandIdx].Text = v == 0 ? "0" : $"{v:+0.#;-0.#}";
                _settings.EqBandsDb[bandIdx] = v;
                _engine.SetEqConfiguration(_settings.ToEqConfiguration());
            };
            var freqText = new TextBlock { Text = freqLabel, FontSize = 9.5, HorizontalAlignment = HorizontalAlignment.Center, Foreground = (Brush)FindResource("TextMutedBrush"), Margin = new Thickness(0, 4, 0, 0) };

            col.Children.Add(valText);
            col.Children.Add(slider);
            col.Children.Add(freqText);
            EqBandsGrid.Children.Add(col);
            _eqSliders[i] = slider;
            _eqValueLabels[i] = valText;
        }
    }

    private void LoadEqPresetsAndState()
    {
        _suppressEqEvents = true;
        try
        {
            _eqPresets.Clear();
            _eqPresets.AddRange(_db.GetEqPresets());
            EqPresetCombo.ItemsSource = null;
            EqPresetCombo.ItemsSource = _eqPresets;

            var active = _eqPresets.FirstOrDefault(p => string.Equals(p.Name, _settings.ActiveEqPresetName, StringComparison.Ordinal))
                         ?? _eqPresets.FirstOrDefault();
            EqPresetCombo.SelectedItem = active;

            EqEnabledToggle.IsChecked = _settings.EqEnabled;
            EqEnabledToggle.Content = _settings.EqEnabled ? "EQ ON" : "EQ OFF";
            EqAutoPreampCheck.IsChecked = _settings.EqAutoPreamp;
            EqPreampSlider.Value = _settings.EqPreampDb;
            EqPreampValueText.Text = $"{_settings.EqPreampDb:+0.0;-0.0;0.0} dB";

            for (int i = 0; i < BiquadEq15.BandCount; i++)
            {
                double v = i < _settings.EqBandsDb.Length ? _settings.EqBandsDb[i] : 0.0;
                _eqSliders[i].Value = v;
                _eqValueLabels[i].Text = v == 0 ? "0" : $"{v:+0.#;-0.#}";
            }
        }
        finally
        {
            _suppressEqEvents = false;
        }
    }

    private void EqEnabled_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEqEvents)
            return;
        _settings.EqEnabled = EqEnabledToggle.IsChecked == true;
        EqEnabledToggle.Content = _settings.EqEnabled ? "EQ ON" : "EQ OFF";
        _engine.SetEqConfiguration(_settings.ToEqConfiguration());
    }

    private void EqPreamp_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEqEvents || EqPreampSlider is null || EqAutoPreampCheck is null)
            return;
        _settings.EqAutoPreamp = EqAutoPreampCheck.IsChecked == true;
        _settings.EqPreampDb = Math.Round(EqPreampSlider.Value, 1);
        EqPreampValueText.Text = $"{_settings.EqPreampDb:+0.0;-0.0;0.0} dB";
        _engine.SetEqConfiguration(_settings.ToEqConfiguration());
    }

    private void EqPresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEqEvents || EqPresetCombo.SelectedItem is not EqPreset preset)
            return;

        _suppressEqEvents = true;
        try
        {
            _settings.ActiveEqPresetName = preset.Name;
            _settings.EqPreampDb = preset.PreampDb;
            _settings.EqAutoPreamp = preset.AutoPreamp;
            Array.Copy(preset.BandsDb, _settings.EqBandsDb, BiquadEq15.BandCount);

            EqPreampSlider.Value = preset.PreampDb;
            EqAutoPreampCheck.IsChecked = preset.AutoPreamp;
            EqPreampValueText.Text = $"{preset.PreampDb:+0.0;-0.0;0.0} dB";
            for (int i = 0; i < BiquadEq15.BandCount; i++)
            {
                _eqSliders[i].Value = preset.BandsDb[i];
                _eqValueLabels[i].Text = preset.BandsDb[i] == 0 ? "0" : $"{preset.BandsDb[i]:+0.#;-0.#}";
            }
        }
        finally
        {
            _suppressEqEvents = false;
        }
        _engine.SetEqConfiguration(_settings.ToEqConfiguration());
    }

    private void EqFlat_Click(object sender, RoutedEventArgs e)
    {
        _suppressEqEvents = true;
        try
        {
            _settings.EqPreampDb = 0.0;
            Array.Clear(_settings.EqBandsDb);
            EqPreampSlider.Value = 0.0;
            EqPreampValueText.Text = "0.0 dB";
            for (int i = 0; i < BiquadEq15.BandCount; i++)
            {
                _eqSliders[i].Value = 0.0;
                _eqValueLabels[i].Text = "0";
            }
        }
        finally
        {
            _suppressEqEvents = false;
        }
        _engine.SetEqConfiguration(_settings.ToEqConfiguration());
    }

    private void EqSaveNew_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new TextPromptDialog(AppLanguage.T("EQ プリセット保存", "Save EQ Preset"), AppLanguage.T("新しいプリセット名:", "New preset name:"), "Custom Preset") { Owner = this };
        if (dlg.ShowDialog() != true)
            return;

        var preset = new EqPreset(dlg.Value, false, _settings.EqPreampDb, _settings.EqAutoPreamp, (double[])_settings.EqBandsDb.Clone());
        _db.SaveEqPreset(preset);
        _settings.ActiveEqPresetName = preset.Name;
        LoadEqPresetsAndState();
    }

    private void EqOverwrite_Click(object sender, RoutedEventArgs e)
    {
        if (EqPresetCombo.SelectedItem is not EqPreset current)
            return;
        if (current.IsBuiltin)
        {
            MessageBox.Show(this, AppLanguage.T("内蔵プリセットは上書きできません。「新規保存」を使ってください。", "Built-in presets cannot be overwritten. Use \"Save New\" instead."), AppLanguage.T("EQ プリセット", "EQ Preset"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var updated = current with
        {
            PreampDb = _settings.EqPreampDb,
            AutoPreamp = _settings.EqAutoPreamp,
            BandsDb = (double[])_settings.EqBandsDb.Clone(),
        };
        _db.SaveEqPreset(updated);
        LoadEqPresetsAndState();
    }

    private void EqRename_Click(object sender, RoutedEventArgs e)
    {
        if (EqPresetCombo.SelectedItem is not EqPreset current || current.IsBuiltin)
        {
            MessageBox.Show(this, AppLanguage.T("内蔵プリセットは名前変更できません。", "Built-in presets cannot be renamed."), AppLanguage.T("EQ プリセット", "EQ Preset"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new TextPromptDialog(AppLanguage.T("EQ プリセット名変更", "Rename EQ Preset"), AppLanguage.T("新しい名前:", "New name:"), current.Name) { Owner = this };
        if (dlg.ShowDialog() != true)
            return;

        _db.RenameEqPreset(current.Name, dlg.Value);
        _settings.ActiveEqPresetName = dlg.Value;
        LoadEqPresetsAndState();
    }

    private void EqDelete_Click(object sender, RoutedEventArgs e)
    {
        if (EqPresetCombo.SelectedItem is not EqPreset current || current.IsBuiltin)
        {
            MessageBox.Show(this, AppLanguage.T("内蔵プリセットは削除できません。", "Built-in presets cannot be deleted."), AppLanguage.T("EQ プリセット", "EQ Preset"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (MessageBox.Show(this, AppLanguage.T($"プリセット「{current.Name}」を削除しますか？", $"Delete preset \"{current.Name}\"?"), AppLanguage.T("削除確認", "Confirm Delete"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _db.DeleteEqPreset(current.Name);
        _settings.ActiveEqPresetName = "Flat";
        LoadEqPresetsAndState();
    }

    // ---------------- UI Event Handlers ----------------

    private async void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = AppLanguage.T(
                "対応チップチューン (*.vgm;*.vgz;*.s98;*.kss;*.hes;*.nsf;*.spc;*.psf;*.minipsf)|*.vgm;*.vgz;*.s98;*.kss;*.hes;*.nsf;*.spc;*.psf;*.minipsf|VGM / VGZ (*.vgm;*.vgz)|*.vgm;*.vgz|S98 (*.s98)|*.s98|KSS (*.kss)|*.kss|HES (*.hes)|*.hes|NSF (*.nsf)|*.nsf|SPC (*.spc)|*.spc|PSF1 / MiniPSF (*.psf;*.minipsf)|*.psf;*.minipsf|すべて|*.*",
                "Supported Chiptunes (*.vgm;*.vgz;*.s98;*.kss;*.hes;*.nsf;*.spc;*.psf;*.minipsf)|*.vgm;*.vgz;*.s98;*.kss;*.hes;*.nsf;*.spc;*.psf;*.minipsf|VGM / VGZ (*.vgm;*.vgz)|*.vgm;*.vgz|S98 (*.s98)|*.s98|KSS (*.kss)|*.kss|HES (*.hes)|*.hes|NSF (*.nsf)|*.nsf|SPC (*.spc)|*.spc|PSF1 / MiniPSF (*.psf;*.minipsf)|*.psf;*.minipsf|All Files|*.*"),
            Multiselect = true,
        };
        if (dlg.ShowDialog(this) == true)
            await ImportPathsAsync(dlg.FileNames, _activePlaylistId, prioritize: true);
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = AppLanguage.T("VGM / VGZ ファイルを含むフォルダを選択", "Select Folder Containing VGM / VGZ Files") };
        if (dlg.ShowDialog(this) == true)
            await ImportPathsAsync([dlg.FolderName], _activePlaylistId);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded)
            RefreshTrackList();
    }

    private void ChipFilter_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new ChipFilterDialog(_chipFilters, _matchAllChips, _dualChipOnly) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _chipFilters = dlg.SelectedFilters;
            _matchAllChips = dlg.MatchAllChips;
            _dualChipOnly = dlg.DualChipOnly;
            RefreshTrackList();
        }
    }

    private void ClearChipFilter_Click(object sender, RoutedEventArgs e)
    {
        _chipFilters.Clear();
        _dualChipOnly = false;
        RefreshTrackList();
    }

    private void StatusFilterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (StatusFilterCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            _statusFilter = tag;
            if (IsLoaded)
                RefreshTrackList();
        }
    }

    private async void RefreshLibrary_Click(object sender, RoutedEventArgs e)
    {
        if (_isRefreshingLibrary)
            return;

        _isRefreshingLibrary = true;
        RefreshLibraryBtn.IsEnabled = false;
        _analysisFailedIds.Clear();
        _lastAnalysisError = null;
        StatusMessageText.Text = AppLanguage.T("ライブラリを更新中...", "Refreshing library...");
        var settingsSnapshot = _settings.Clone();
        var cancelToken = _shutdownCts.Token;
        int queuedAnalysis = 0;
        var progress = new Progress<(int Done, int Total, string File)>(p =>
            StatusMessageText.Text = AppLanguage.T($"ライブラリ検査中 ({p.Done}/{p.Total}): {p.File}", $"Checking library ({p.Done}/{p.Total}): {p.File}"));

        try
        {
            var result = await Task.Run(() => LibraryScanner.RefreshLibrary(
                _db,
                settingsSnapshot,
                progress,
                cancelToken,
                onTrackNeedsAnalysis: (id, invalidate) =>
                {
                    if (invalidate)
                        _analyzer.InvalidateTrack(id);
                    var tr = _db.GetTrackById(id);
                    if (tr is not null && _analyzer.EnqueueIfNeeded(tr, settingsSnapshot))
                        Interlocked.Increment(ref queuedAnalysis);
                }));

            if (_isClosing)
                return;

            RefreshPlaylists();
            RefreshTrackList();
            RefreshCurrentTrackLoudness();

            var parts = new List<string> { AppLanguage.T($"検査 {result.CheckedCount} 曲", $"Checked {result.CheckedCount}") };
            if (result.UpdatedCount > 0) parts.Add(AppLanguage.T($"更新 {result.UpdatedCount}", $"Updated {result.UpdatedCount}"));
            if (result.RecoveredCount > 0) parts.Add(AppLanguage.T($"復帰 {result.RecoveredCount}", $"Recovered {result.RecoveredCount}"));
            if (result.MissingCount > 0) parts.Add(AppLanguage.T($"欠損 {result.MissingCount}", $"Missing {result.MissingCount}"));
            if (result.ErrorCount > 0) parts.Add(AppLanguage.T($"エラー {result.ErrorCount}", $"Errors {result.ErrorCount}"));
            if (queuedAnalysis > 0) parts.Add(AppLanguage.T($"LUFS 解析投入 {queuedAnalysis}", $"LUFS queued {queuedAnalysis}"));

            StatusMessageText.Text = AppLanguage.T($"ライブラリ更新完了: {string.Join(" / ", parts)}", $"Library refresh complete: {string.Join(" / ", parts)}");

            if (result.Errors.Count > 0)
            {
                MessageBox.Show(
                    this,
                    string.Join("\n", result.Errors.Take(15)),
                    AppLanguage.T("一部ファイルの更新に失敗", "Some Files Failed to Refresh"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        catch (OperationCanceledException)
        {
            // Application shutting down during library refresh; next startup will resume automatically.
        }
        finally
        {
            _isRefreshingLibrary = false;
            RefreshLibraryBtn.IsEnabled = true;
        }
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SettingsDialog(_settings, _db) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _isDark = !string.Equals(_settings.Theme, "Light", StringComparison.OrdinalIgnoreCase);
            App.ApplyTheme(_settings.Theme);
            App.ApplyLanguage(AppLanguage.ResolveLanguageCode(_settings.UiLanguage, App.DebugLanguageOverride));
            _db.SaveSettings(_settings);
            ApplySettingsToEngineAndUi();
            _chipMixerSignature = string.Empty; // refresh theme colors
            RefreshTrackList();
            _analysisFailedIds.Clear();
            _lastAnalysisError = null;
            EnqueueAllTracksNeedingAnalysis();
            StatusMessageText.Text = AppLanguage.T("設定を保存しました。", "Settings saved.");
        }
    }

    private void ToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        _isDark = !_isDark;
        _settings.Theme = _isDark ? "Dark" : "Light";
        App.ApplyTheme(_settings.Theme);
        _db.SaveSettings(_settings);
        _chipMixerSignature = string.Empty;
    }

    private void SelectAllTracks_Click(object sender, RoutedEventArgs e)
    {
        PlaylistList.SelectedItem = null;
        _activePlaylistId = null;
        RefreshTrackList();
    }

    private void PlaylistList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _activePlaylistId = (PlaylistList.SelectedItem as PlaylistRecord)?.Id;
        RefreshTrackList();
    }

    private void CreatePlaylist_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new TextPromptDialog(AppLanguage.T("新規プレイリスト", "New Playlist"), AppLanguage.T("プレイリスト名:", "Playlist name:"), AppLanguage.T("新しいプレイリスト", "New Playlist")) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            long id = _db.CreatePlaylist(dlg.Value);
            _activePlaylistId = id;
            RefreshPlaylists();
            RefreshTrackList();
        }
    }

    private void RenamePlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (PlaylistList.SelectedItem is not PlaylistRecord pl)
            return;
        var dlg = new TextPromptDialog(AppLanguage.T("プレイリスト名変更", "Rename Playlist"), AppLanguage.T("新しい名前:", "New name:"), pl.Name) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _db.RenamePlaylist(pl.Id, dlg.Value);
            RefreshPlaylists();
            RefreshTrackList();
        }
    }

    private void DuplicatePlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (PlaylistList.SelectedItem is not PlaylistRecord pl)
            return;
        var dlg = new TextPromptDialog(AppLanguage.T("プレイリスト複製", "Duplicate Playlist"), AppLanguage.T("複製先の名前:", "Duplicate name:"), AppLanguage.T($"{pl.Name} (コピー)", $"{pl.Name} (Copy)")) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            long newId = _db.DuplicatePlaylist(pl.Id, dlg.Value);
            _activePlaylistId = newId;
            RefreshPlaylists();
            RefreshTrackList();
        }
    }

    private void DeletePlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (PlaylistList.SelectedItem is not PlaylistRecord pl)
            return;
        if (MessageBox.Show(this, AppLanguage.T($"プレイリスト「{pl.Name}」を削除しますか？（元ファイルやライブラリ登録は保持されます）", $"Delete playlist \"{pl.Name}\"? (Files and library entries will be kept.)"), AppLanguage.T("削除確認", "Confirm Delete"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _db.DeletePlaylist(pl.Id);
        if (_activePlaylistId == pl.Id)
            _activePlaylistId = null;
        if (_playQueuePlaylistId == pl.Id)
        {
            _playQueuePlaylistId = null;
            RefreshCurrentTrackLoudness();
        }
        RefreshPlaylists();
        RefreshTrackList();
    }

    private async void ImportM3u_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = AppLanguage.T("M3U プレイリスト (*.m3u;*.m3u8)|*.m3u;*.m3u8|すべて|*.*", "M3U Playlists (*.m3u;*.m3u8)|*.m3u;*.m3u8|All Files|*.*") };
        if (dlg.ShowDialog(this) != true)
            return;

        try
        {
            var entries = M3uPlaylistCodec.Import(dlg.FileName);
            string plName = Path.GetFileNameWithoutExtension(dlg.FileName);
            long plId = _db.CreatePlaylist(plName);

            var trackIds = new List<long>();
            foreach (var entry in entries)
            {
                var existing = _db.GetTrackByPath(entry.FilePath, entry.Subsong);
                if (existing is not null)
                {
                    trackIds.Add(existing.Id);
                }
                else if (File.Exists(entry.FilePath))
                {
                    try
                    {
                        var scanned = await Task.Run(() => LibraryScanner.ScanFile(
                            entry.FilePath,
                            _settings.DefaultParseMode,
                            entry.Subsong,
                            entry.Title,
                            entry.DurationMs,
                            entry.FadeMs));
                        long id = _db.UpsertTrack(scanned, out bool fileChanged);
                        trackIds.Add(id);
                        EnqueueTrackById(id, fileChanged, _settings);
                    }
                    catch
                    {
                        // Register missing/unreadable placeholder
                        trackIds.Add(_db.UpsertTrack(new TrackRecord { Path = entry.FilePath, Subsong = entry.Subsong, Status = "エラー" }));
                    }
                }
                else
                {
                    trackIds.Add(_db.UpsertTrack(new TrackRecord { Path = entry.FilePath, Subsong = entry.Subsong, Status = "欠損" }));
                }
            }

            _db.AddPlaylistItems(plId, trackIds);
            _activePlaylistId = plId;
            RefreshPlaylists();
            RefreshTrackList();
            EnqueueTracksByIds(trackIds);
            StatusMessageText.Text = AppLanguage.T($"「{plName}」に {trackIds.Count} 曲をインポートしました。", $"Imported {trackIds.Count} tracks into \"{plName}\".");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, AppLanguage.T($"インポートに失敗しました:\n{ex.Message}", $"Import failed:\n{ex.Message}"), AppLanguage.T("M3U インポート", "M3U Import"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ExportM3u_Click(object sender, RoutedEventArgs e)
    {
        if (!_activePlaylistId.HasValue)
        {
            MessageBox.Show(this, AppLanguage.T("エクスポートするプレイリストを選択してください。", "Select a playlist to export."), AppLanguage.T("M3U エクスポート", "M3U Export"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var pl = _playlists.FirstOrDefault(p => p.Id == _activePlaylistId.Value);
        var dlg = new SaveFileDialog
        {
            Filter = "M3U8 (UTF-8) (*.m3u8)|*.m3u8|M3U (UTF-8) (*.m3u)|*.m3u",
            FileName = $"{pl?.Name ?? "playlist"}.m3u8",
        };
        if (dlg.ShowDialog(this) != true)
            return;

        try
        {
            var entries = _visibleTracks.Select(t => new M3uEntry(
                t.Path,
                (int)Math.Round(t.Ticks / 44100.0),
                t.DisplayTitle,
                t.Subsong,
                t.IsProgramFormat && t.DurationMs > 0 ? t.DurationMs : null,
                t.IsProgramFormat && t.FadeMs > 0 ? t.FadeMs : null,
                t.IsProgramFormat ? t.FormatShortName : null)).ToList();
            M3uPlaylistCodec.Export(dlg.FileName, entries);
            StatusMessageText.Text = AppLanguage.T($"プレイリストを出力しました: {dlg.FileName}", $"Exported playlist: {dlg.FileName}");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, AppLanguage.T($"エクスポートに失敗しました:\n{ex.Message}", $"Export failed:\n{ex.Message}"), AppLanguage.T("M3U エクスポート", "M3U Export"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void TrackGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (TrackGrid.SelectedItem is TrackRecord track)
            PlayTrack(track, resetQueueFromVisible: true);
    }

    private void PlaySelectedTrack_Click(object sender, RoutedEventArgs e)
    {
        if (TrackGrid.SelectedItem is TrackRecord track)
            PlayTrack(track, resetQueueFromVisible: true);
    }

    private void RemoveFromPlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (!_activePlaylistId.HasValue)
            return;
        var selected = GetSelectedTracks().Where(t => t.PlaylistItemId.HasValue).ToList();
        foreach (var tr in selected)
            _db.RemovePlaylistItem(tr.PlaylistItemId!.Value);

        RefreshPlaylists();
        RefreshTrackList();
        RefreshCurrentTrackLoudness();
    }

    private void DeleteFromLibrary_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedTracks();
        if (selected.Count == 0)
            return;
        if (MessageBox.Show(this, AppLanguage.T($"{selected.Count} 曲をライブラリから登録解除しますか？（元ファイルは削除されません）", $"Remove {selected.Count} tracks from the library? (Source files will not be deleted.)"), AppLanguage.T("登録解除確認", "Confirm Removal"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        foreach (var tr in selected.DistinctBy(t => t.Id))
            _db.RemoveTrack(tr.Id);

        RefreshPlaylists();
        RefreshTrackList();
        RefreshCurrentTrackLoudness();
    }

    private void OpenTrackOverride_Click(object sender, RoutedEventArgs e)
    {
        if (TrackGrid.SelectedItem is not TrackRecord track)
            return;

        var dlg = new TrackOverrideDialog(track, _settings) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            if (dlg.ResetRequested)
            {
                _db.DeleteOverride(track.Id);
                track.Override = null;
            }
            else if (dlg.ResultOverride is not null)
            {
                _db.SaveOverride(dlg.ResultOverride);
                track.Override = dlg.ResultOverride;
            }

            RefreshTrackList();
            var fresh = _db.GetTrackById(track.Id);
            if (fresh is not null)
                _analyzer.EnqueueIfNeeded(fresh, _settings, priority: true);
            RefreshCurrentTrackLoudness();
            StatusMessageText.Text = AppLanguage.T($"「{track.DisplayTitle}」の個別設定を更新しました。", $"Updated per-track settings for \"{track.DisplayTitle}\".");
        }
    }

    private async void ExpandSubsongs_Click(object sender, RoutedEventArgs e)
    {
        if (TrackGrid.SelectedItem is not TrackRecord track || !track.IsProgramFormat)
        {
            MessageBox.Show(this, AppLanguage.T("サブソング展開に対応した実行型形式（KSS / HES / NSF）を選択してください。", "Select a program-format track (KSS / HES / NSF) to expand subsongs."), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (track.IsMissing)
        {
            MessageBox.Show(this, AppLanguage.T("元ファイルが見つかりません。", "Source file not found."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        uint startSong = track.FirstSong;
        uint endSong = track.LastSong;

        if (track.SongCount > 1)
        {
            var confirm = MessageBox.Show(
                this,
                AppLanguage.T(
                    $"「{track.DisplayTitle}」の全 {track.SongCount} 曲（#{startSong + 1}〜#{endSong + 1}）をサブソングとしてライブラリへ登録しますか？",
                    $"Expand all {track.SongCount} subsongs (#{startSong + 1}-#{endSong + 1}) of \"{track.DisplayTitle}\" into the library?"),
                AppLanguage.T("サブソング展開", "Expand Subsongs"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes)
                return;
        }
        else if (endSong > startSong)
        {
            var prompt = new TextPromptDialog(
                AppLanguage.T("サブソング範囲を指定", "Specify Subsong Range"),
                AppLanguage.T(
                    $"展開する曲番号（1始まり）または範囲（例: 1-10、最大 {endSong + 1}）:",
                    $"Subsong number (1-based) or range to expand (e.g. 1-10, max {endSong + 1}):"),
                "1-10")
            { Owner = this };
            if (prompt.ShowDialog() != true)
                return;

            string[] parts = prompt.Value.Trim().Split('-', 2);
            if (parts.Length == 1 && uint.TryParse(parts[0].Trim(), out uint single) && single >= 1)
            {
                startSong = single - 1;
                endSong = single - 1;
            }
            else if (parts.Length == 2 &&
                     uint.TryParse(parts[0].Trim(), out uint s1) &&
                     uint.TryParse(parts[1].Trim(), out uint s2) &&
                     s1 >= 1 && s2 >= s1)
            {
                startSong = s1 - 1;
                endSong = s2 - 1;
            }
            else
            {
                MessageBox.Show(this, AppLanguage.T("有効な曲番号または範囲を入力してください。", "Enter a valid subsong number or range."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }
        else
        {
            MessageBox.Show(this, AppLanguage.T("この曲には展開可能な複数サブソングがありません。", "This track does not contain multiple subsongs to expand."), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            var parseMode = track.Override?.ParseMode ?? _settings.DefaultParseMode;
            long? targetPlaylistId = _activePlaylistId;
            StatusMessageText.Text = AppLanguage.T("サブソングを展開中...", "Expanding subsongs...");
            var addedIds = await Task.Run(() =>
                LibraryScanner.ExpandSubsongsIntoDatabase(_db, track.Path, parseMode, startSong, endSong));
            if (targetPlaylistId.HasValue && addedIds.Count > 0)
                _db.AddPlaylistItems(targetPlaylistId.Value, addedIds);

            RefreshPlaylists();
            RefreshTrackList();
            StatusMessageText.Text = AppLanguage.T(
                $"{addedIds.Count} 件のサブソングを登録しました。",
                $"Registered {addedIds.Count} subsongs.");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, AppLanguage.T($"サブソング展開に失敗しました:\n{ex.Message}", $"Failed to expand subsongs:\n{ex.Message}"), Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ReanalyzeSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedTracks();
        int queued = 0;
        foreach (var tr in selected)
        {
            if (tr.IsMissing)
                continue;
            _analysisFailedIds.Remove(tr.Id);
            _analyzer.Enqueue(tr.Id, VgmDatabase.ResolvePlaybackSettings(tr, _settings), priority: true, force: true, displayLabel: tr.DisplayTitle);
            queued++;
        }
        StatusMessageText.Text = queued > 0
            ? AppLanguage.T($"{queued} 曲を優先再解析キューへ追加しました。", $"Queued {queued} tracks for priority re-analysis.")
            : AppLanguage.T("再解析可能な曲が選択されていません。", "No tracks available for re-analysis are selected.");
    }

    private void ExportWav_Click(object sender, RoutedEventArgs e)
    {
        TrackRecord? track = TrackGrid.SelectedItem as TrackRecord;
        long? exportPlaylistId = _activePlaylistId;
        if (track is null)
        {
            var snap = _engine.GetSnapshot();
            if (!string.IsNullOrEmpty(snap.CurrentFilePath))
            {
                track = _currentPlayingTrackId.HasValue
                    ? _db.GetTrackById(_currentPlayingTrackId.Value)
                    : _db.GetTrackByPath(snap.CurrentFilePath, snap.ActiveSubsong);
                exportPlaylistId = _playQueuePlaylistId;
            }
        }

        if (track is null)
        {
            MessageBox.Show(this, AppLanguage.T("WAV 出力する曲を選択してください。", "Select a track to export as WAV."), AppLanguage.T("WAV 出力", "Export WAV"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        bool usePlaylistLufs = _settings.LoudnessMode == LoudnessNormalizationMode.Playlist && exportPlaylistId.HasValue;
        double? playlistLufs = null;
        string loudnessSummary;
        if (usePlaylistLufs)
        {
            var pl = _playlists.FirstOrDefault(p => p.Id == exportPlaylistId!.Value);
            var stats = _db.GetPlaylistLufsStats(exportPlaylistId!.Value, _settings);
            playlistLufs = stats.PlaylistLufs;
            var effTmp = VgmDatabase.ResolvePlaybackSettings(track, _settings, playlistLufs);
            if (!_settings.LoudnessEnabled)
            {
                loudnessSummary = AppLanguage.T("ラウドネス正規化: OFF", "Loudness Normalization: OFF");
            }
            else if (playlistLufs.HasValue)
            {
                double gainDb = LoudnessMeter.ComputeGainDb(effTmp.MeasuredLufs, effTmp.TargetLufs, _settings.MaxBoostDb);
                loudnessSummary = AppLanguage.T(
                    $"ラウドネス: プレイリスト単位「{pl?.Name ?? "?"}」 ({playlistLufs.Value:F1} → {effTmp.TargetLufs:F1} LUFS / {gainDb:+0.0;-0.0;0.0} dB)",
                    $"Loudness: Playlist \"{pl?.Name ?? "?"}\" ({playlistLufs.Value:F1} → {effTmp.TargetLufs:F1} LUFS / {gainDb:+0.0;-0.0;0.0} dB)");
            }
            else
            {
                double gainDb = LoudnessMeter.ComputeGainDb(effTmp.MeasuredLufs, effTmp.TargetLufs, _settings.MaxBoostDb);
                loudnessSummary = effTmp.MeasuredLufs.HasValue
                    ? AppLanguage.T(
                        $"ラウドネス: プレイリスト未解析のため曲単位 ({effTmp.MeasuredLufs.Value:F1} → {effTmp.TargetLufs:F1} LUFS / {gainDb:+0.0;-0.0;0.0} dB)",
                        $"Loudness: Track (playlist pending) ({effTmp.MeasuredLufs.Value:F1} → {effTmp.TargetLufs:F1} LUFS / {gainDb:+0.0;-0.0;0.0} dB)")
                    : AppLanguage.T("ラウドネス: 未解析 (0.0 dB)", "Loudness: Pending (0.0 dB)");
            }
        }
        else
        {
            var effTmp = VgmDatabase.ResolvePlaybackSettings(track, _settings);
            if (!_settings.LoudnessEnabled)
            {
                loudnessSummary = AppLanguage.T("ラウドネス正規化: OFF", "Loudness Normalization: OFF");
            }
            else if (effTmp.MeasuredLufs.HasValue)
            {
                double gainDb = LoudnessMeter.ComputeGainDb(effTmp.MeasuredLufs, effTmp.TargetLufs, _settings.MaxBoostDb);
                loudnessSummary = AppLanguage.T(
                    $"ラウドネス: 曲単位 ({effTmp.MeasuredLufs.Value:F1} → {effTmp.TargetLufs:F1} LUFS / {gainDb:+0.0;-0.0;0.0} dB)",
                    $"Loudness: Track ({effTmp.MeasuredLufs.Value:F1} → {effTmp.TargetLufs:F1} LUFS / {gainDb:+0.0;-0.0;0.0} dB)");
            }
            else
            {
                loudnessSummary = AppLanguage.T("ラウドネス: 曲単位（未解析 / 0.0 dB）", "Loudness: Track (pending / 0.0 dB)");
            }
        }

        var eff = VgmDatabase.ResolvePlaybackSettings(track, _settings, playlistLufs);
        var currentSnap = _engine.GetSnapshot();
        IReadOnlyDictionary<VgmChipKey, (double Gain, bool Mute, bool Solo)>? chipCtrls =
            !string.IsNullOrEmpty(currentSnap.CurrentFilePath) &&
            string.Equals(currentSnap.CurrentFilePath, track.Path, StringComparison.OrdinalIgnoreCase)
                ? _engine.GetCurrentChipControls()
                : eff.InitialChipControls;
        var dlg = new WavExportDialog(
            track.DisplayTitle,
            eff,
            _settings.LoudnessEnabled,
            _settings.MaxBoostDb,
            _settings.ToEqConfiguration(),
            _isMuted ? 0f : _settings.MasterVolume,
            chipCtrls,
            loudnessSummary)
        {
            Owner = this
        };
        dlg.ShowDialog();
    }

    // ---------------- Drag & Drop ----------------

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
            e.Effects = DragDropEffects.Copy;
        else
            e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            bool prioritize = files.Length <= 20 && !files.Any(Directory.Exists);
            await ImportPathsAsync(files, null, prioritize: prioritize);
            e.Handled = true;
        }
    }

    private void PlaylistList_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void PlaylistList_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetData(DataFormats.FileDrop) is not string[] files)
            return;

        long? targetPlId = _activePlaylistId;
        if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is PlaylistRecord hoveredPl)
            targetPlId = hoveredPl.Id;

        bool prioritize = files.Length <= 20 && !files.Any(Directory.Exists);
        await ImportPathsAsync(files, targetPlId, prioritize: prioritize);
        e.Handled = true;
    }

    private void TrackGrid_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(null);
        _draggedTrack = FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject)?.DataContext as TrackRecord;
    }

    private void TrackGrid_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_activePlaylistId.HasValue || e.LeftButton != MouseButtonState.Pressed || _draggedTrack is null)
            return;

        Point pos = e.GetPosition(null);
        Vector diff = _dragStartPoint - pos;
        if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
        {
            DragDrop.DoDragDrop(TrackGrid, new DataObject("VgmPlaylistTrack", _draggedTrack), DragDropEffects.Move);
            _draggedTrack = null;
        }
    }

    private void TrackGrid_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
            e.Effects = DragDropEffects.Copy;
        else if (_activePlaylistId.HasValue && e.Data.GetDataPresent("VgmPlaylistTrack"))
            e.Effects = DragDropEffects.Move;
        else
            e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private async void TrackGrid_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            bool prioritize = files.Length <= 20 && !files.Any(Directory.Exists);
            await ImportPathsAsync(files, _activePlaylistId, prioritize: prioritize);
            e.Handled = true;
            return;
        }

        if (_activePlaylistId.HasValue && e.Data.GetDataPresent("VgmPlaylistTrack") &&
            e.Data.GetData("VgmPlaylistTrack") is TrackRecord source &&
            FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject)?.DataContext is TrackRecord target &&
            !ReferenceEquals(source, target))
        {
            int oldIdx = _visibleTracks.IndexOf(source);
            int newIdx = _visibleTracks.IndexOf(target);
            if (oldIdx >= 0 && newIdx >= 0)
            {
                _visibleTracks.Move(oldIdx, newIdx);
                var orderedIds = _visibleTracks.Where(t => t.PlaylistItemId.HasValue).Select(t => t.PlaylistItemId!.Value).ToList();
                _db.ReorderPlaylistItems(_activePlaylistId.Value, orderedIds);
            }
            e.Handled = true;
        }
    }

    // ---------------- Transport ----------------

    private void PlayPause_Click(object sender, RoutedEventArgs e)
    {
        var snap = _engine.GetSnapshot();
        if (snap.Status == PlaybackStatus.Stopped)
        {
            if (TrackGrid.SelectedItem is TrackRecord sel)
            {
                PlayTrack(sel, resetQueueFromVisible: true);
            }
            else if (_visibleTracks.Count > 0)
            {
                if (_settings.RepeatMode == PlaybackRepeatMode.Shuffle)
                {
                    _playQueue = _visibleTracks.ToList();
                    _playQueuePlaylistId = _activePlaylistId;
                    _shuffleQueue.Reset(_playQueue.Count, currentIndex: -1, _rng);
                    _playQueueIndex = _shuffleQueue.Order[0];
                    var first = _playQueue[_playQueueIndex];
                    TrackGrid.SelectedItem = first;
                    TrackGrid.ScrollIntoView(first);
                    PlayTrack(first, resetQueueFromVisible: false);
                }
                else
                {
                    PlayTrack(_visibleTracks[0], resetQueueFromVisible: true);
                }
            }
        }
        else
        {
            _engine.TogglePause();
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => _engine.Stop();
    private void PrevTrack_Click(object sender, RoutedEventArgs e) => PlayPrevious();
    private void NextTrack_Click(object sender, RoutedEventArgs e) => PlayNext();

    private void CycleRepeatMode_Click(object sender, RoutedEventArgs e)
    {
        _settings.RepeatMode = _settings.RepeatMode switch
        {
            PlaybackRepeatMode.Sequential => PlaybackRepeatMode.RepeatAll,
            PlaybackRepeatMode.RepeatAll => PlaybackRepeatMode.RepeatOne,
            PlaybackRepeatMode.RepeatOne => PlaybackRepeatMode.Shuffle,
            _ => PlaybackRepeatMode.Sequential,
        };
        if (_settings.RepeatMode == PlaybackRepeatMode.Shuffle && _playQueue.Count > 0)
            _shuffleQueue.Reset(_playQueue.Count, _playQueueIndex, _rng);
        UpdateRepeatModeButton();
    }

    private void UpdateRepeatModeButton()
    {
        RepeatModeBtn.Content = _settings.RepeatMode switch
        {
            PlaybackRepeatMode.RepeatAll => AppLanguage.T("全リピート", "Repeat All"),
            PlaybackRepeatMode.RepeatOne => AppLanguage.T("1曲リピ", "Repeat One"),
            PlaybackRepeatMode.Shuffle => AppLanguage.T("シャッフル", "Shuffle"),
            _ => AppLanguage.T("順次", "Sequential"),
        };
    }

    private void SeekSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _isDraggingSeek = true;
    }

    private void SeekSlider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isDraggingSeek)
        {
            _isDraggingSeek = false;
            _engine.SeekSeconds(SeekSlider.Value);
        }
    }

    private void SeekSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isDraggingSeek)
            PosTimeText.Text = FormatTime(e.NewValue);
    }

    private void LoudnessToggle_Changed(object sender, RoutedEventArgs e)
    {
        _settings.LoudnessEnabled = LoudnessToggle.IsChecked == true;
        _engine.SetLoudnessSettings(_settings.LoudnessEnabled, _settings.TargetLufs, _settings.MaxBoostDb);
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (VolumeText is null)
            return;
        float v = (float)e.NewValue;
        _settings.MasterVolume = v;
        VolumeText.Text = $"{Math.Round(v * 100)}%";
        if (!_isMuted)
            _engine.SetMasterVolume(v);
    }

    private void MuteBtn_Changed(object sender, RoutedEventArgs e)
    {
        _isMuted = MuteBtn.IsChecked == true;
        if (_isMuted)
        {
            _preMuteVolume = _settings.MasterVolume;
            MuteBtn.Content = "🔇";
            _engine.SetMasterVolume(0f);
        }
        else
        {
            MuteBtn.Content = "🔊";
            _engine.SetMasterVolume(_preMuteVolume);
        }
    }

    private List<TrackRecord> GetSelectedTracks()
        => TrackGrid.SelectedItems.OfType<TrackRecord>().ToList();

    private static string FormatTime(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0)
            seconds = 0;
        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"m\:ss");
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match)
                return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }
}
