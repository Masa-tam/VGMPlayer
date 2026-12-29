using System.Collections.Concurrent;
using VGMPlayer.Native;

namespace VGMPlayer.Core;

public sealed class PlaybackEngine : IDisposable
{
    private const int RenderChunkFrames = 512;
    public const int ChipWaveformLength = 256;
    private const ulong MaxPcmCopySamples = 4 * 1024 * 1024;
    private const int MaxVisualQueueFrames = 256;

    private readonly IAudioOutput _audioOutput;
    private readonly PcmPitchService? _pcmPitchService;
    private readonly PcmRingBuffer _ringBuffer = new(32768);
    private readonly ConcurrentQueue<Action> _commands = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly Thread _renderThread;
    private readonly object _snapshotLock = new();

    private volatile bool _disposed;
    private volatile bool _stopRequested;
    private double? _pendingSeekSeconds;
    private readonly object _seekLock = new();

    // Audio settings
    private string? _deviceId;
    private int _latencyMs = 100;
    private uint _sampleRate = 48000;

    private sealed record TimedVisualFrame(
        long Frame,
        bool HasTotal,
        double? TotalSeconds,
        bool Fading,
        ulong CompletedLoops,
        float MasterPeakLDb,
        float MasterPeakRDb,
        float MasterPeakHoldLDb,
        float MasterPeakHoldRDb,
        float MasterRmsLDb,
        float MasterRmsRDb,
        bool Clipped,
        double MomentaryLufs,
        double ShortTermLufs,
        double IntegratedLufs,
        double TruePeakDb,
        float[] SpectrumDb,
        float[] SpectrumPeakHoldDb,
        float[] WaveformLeft,
        float[] WaveformRight,
        IReadOnlyList<ChipTrackView> Chips);

    // Render-thread owned state
    private VgmPlayerHandle? _player;
    private AudioDspPipeline _dsp = new(48000);
    private readonly Queue<TimedVisualFrame> _visualQueue = new();
    private TimedVisualFrame? _displayedVisualFrame;
    private long _lastVisualCaptureFrame;
    private TrackPlaybackSettings? _currentSettings;
    private VgmFormatInfo? _currentFormatInfo;
    private VgmInfo? _currentInfo;
    private VgmProgramInfo? _currentProgramInfo;
    private string _currentSongTitle = string.Empty;
    private string _currentSongArtist = string.Empty;
    private string _currentFallbackGame = string.Empty;
    private string _currentFallbackAuthor = string.Empty;
    private ResolvedPlaybackPlan? _currentPlan;
    private List<ChipTrackState> _tracks = [];
    private readonly HashSet<VgmChipKey> _desiredPeakChips = [];
    private float[] _masterChunk = new float[RenderChunkFrames * 2];
    private PlaybackStatus _status = PlaybackStatus.Stopped;
    private bool _audioActive;
    private bool _endNotified;
    private long _startFrame;
    private long _generatedFrame;
    private string? _lastError;
    private IReadOnlyList<VgmDiagnosticInfo> _warnings = [];

    // Cached desired DSP parameters
    private EqConfiguration _eqConfig = EqConfiguration.Flat;
    private bool _loudnessEnabled = true;
    private double _targetLufs = -18.0;
    private double _maxBoostDb = 12.0;
    private float _masterVolume = 1.0f;
    private VgmTapPoint _chipTapPoint = VgmTapPoint.After;
    private bool _pcmPitchEstimationEnabled;

    private VisualizerSnapshot _snapshot;

    public event Action? TrackEnded;
    public event Action<string>? ErrorOccurred;

    private sealed class ChipVoiceTrackState
    {
        public required uint Id { get; init; }
        public required string Name { get; init; }
        public required VgmVoiceKind Kind { get; init; }
        public required VgmVoiceCaps Capabilities { get; init; }
        public bool Mute { get; set; }
        public bool Solo { get; set; }
        public bool CheckedPcmSupport { get; set; }
        public bool SupportsPcm { get; set; }
        public ulong LastTrigger { get; set; }
        public ulong LastMaterial { get; set; }
        public VgmSampleKey? CachedSampleKey { get; set; }
    }

    private sealed class ChipVoicePeakState
    {
        public required uint VoiceId { get; init; }
        public required string Name { get; init; }
        public required VgmPeakPath Path { get; init; }
        public required uint BusMask { get; init; }
        public required VgmOutputRole[] ChannelRoles { get; init; }
        public VgmPeakState LastState { get; set; } = VgmPeakState.Disabled;
        public float LastRawPeak { get; set; }
        public float DisplayPeak { get; set; }
        public float LeftPeak { get; set; }
        public float RightPeak { get; set; }
        public bool HasStereo { get; set; }
        public bool Clipped { get; set; }

        public void Reset(VgmPeakState state = VgmPeakState.Disabled)
        {
            LastState = state;
            LastRawPeak = 0f;
            DisplayPeak = 0f;
            LeftPeak = 0f;
            RightPeak = 0f;
            HasStereo = false;
            Clipped = false;
        }
    }

    private sealed class ChipTrackState
    {
        public required VgmChipKey Key { get; init; }
        public required string DisplayName { get; init; }
        public required string CoreId { get; init; }
        public required string CoreVersion { get; init; }
        public required ulong ClockHz { get; init; }
        public required uint Channels { get; init; }
        public required ulong RateNum { get; init; }
        public required ulong RateDen { get; init; }
        public required VgmSelection Selection { get; init; }
        public double Gain { get; set; } = 1.0;
        public bool Mute { get; set; }
        public bool Solo { get; set; }
        public required float[] TapBuffer { get; init; }
        public float PeakL { get; set; }
        public float PeakR { get; set; }
        public float PeakHoldL { get; set; }
        public float PeakHoldR { get; set; }
        public float RmsL { get; set; }
        public float RmsR { get; set; }
        public bool Clipped { get; set; }
        public float[] WaveL { get; } = new float[ChipWaveformLength];
        public float[] WaveR { get; } = new float[ChipWaveformLength];
        public int WaveIdx { get; set; }
        public float RegisterActivity { get; set; }
        public float StreamActivity { get; set; }
        public bool CanVoiceSolo { get; set; }
        public List<ChipVoiceTrackState> Voices { get; set; } = [];
        public bool SupportsPeaks { get; init; }
        public bool PeaksEnabled { get; set; }
        public bool IsPeakOnlyVoices { get; init; }
        public List<ChipVoicePeakState> PeakSlots { get; init; } = [];
        public Dictionary<uint, ChipVoicePeakState> PeakSlotsById { get; init; } = [];
    }

    public PlaybackEngine(IAudioOutput audioOutput, PcmPitchService? pcmPitchService = null)
    {
        _audioOutput = audioOutput;
        _pcmPitchService = pcmPitchService;
        _snapshot = CreateEmptySnapshot();
        _renderThread = new Thread(RenderLoop)
        {
            Name = "VGMPlayer.RenderThread",
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
        };
        _renderThread.Start();
    }

    public VisualizerSnapshot GetSnapshot()
    {
        lock (_snapshotLock)
            return _snapshot;
    }

    public IReadOnlyDictionary<VgmChipKey, (double Gain, bool Mute, bool Solo)> GetCurrentChipControls()
    {
        var snap = GetSnapshot();
        var dict = new Dictionary<VgmChipKey, (double, bool, bool)>();
        foreach (var c in snap.Chips)
            dict[c.Key] = (c.Gain, c.Mute, c.Solo);
        return dict;
    }

    public void Play(TrackPlaybackSettings settings)
    {
        Enqueue(() => LoadAndPlayInternal(settings));
    }

    public void Pause()
    {
        Enqueue(() =>
        {
            if (_status != PlaybackStatus.Playing)
                return;
            _audioOutput.Pause();
            _status = PlaybackStatus.Paused;
            PublishSnapshot(force: true);
        });
    }

    public void Resume()
    {
        Enqueue(() =>
        {
            if (_status != PlaybackStatus.Paused || _player is null)
                return;
            ResumeInternal();
            PublishSnapshot(force: true);
        });
    }

    public void TogglePause()
    {
        Enqueue(() =>
        {
            if (_status == PlaybackStatus.Playing)
            {
                _audioOutput.Pause();
                _status = PlaybackStatus.Paused;
            }
            else if (_status == PlaybackStatus.Paused && _player is not null)
            {
                ResumeInternal();
            }
            PublishSnapshot(force: true);
        });
    }

    private void ResumeInternal()
    {
        if (!_audioActive)
        {
            if (!_ringBuffer.Ended && _ringBuffer.BufferedFrames == 0)
                FillBufferInitial();
            _audioOutput.Start(_ringBuffer, _sampleRate, _deviceId, _latencyMs);
            _audioActive = true;
        }
        else
        {
            _audioOutput.Resume();
        }
        _status = PlaybackStatus.Playing;
    }

    public void Stop()
    {
        Enqueue(() =>
        {
            StopInternal();
            PublishSnapshot(force: true);
        });
    }

    public void SeekSeconds(double seconds)
    {
        lock (_seekLock)
            _pendingSeekSeconds = Math.Max(0.0, double.IsFinite(seconds) ? seconds : 0.0);
        _signal.Set();
    }

    public void SetMasterVolume(float linearVolume)
    {
        Enqueue(() =>
        {
            _masterVolume = Math.Clamp(linearVolume, 0f, 2f);
            _dsp.SetMasterVolume(_masterVolume, immediate: false);
        });
    }

    public void SetEqConfiguration(EqConfiguration config)
    {
        var copy = config.DeepCopy();
        Enqueue(() =>
        {
            _eqConfig = copy;
            _dsp.ConfigureEq(_eqConfig);
            PublishSnapshot(force: true);
        });
    }

    public void SetEnabledPeakChips(IEnumerable<VgmChipKey> keys)
    {
        var desired = new HashSet<VgmChipKey>(keys);
        Enqueue(() =>
        {
            _desiredPeakChips.Clear();
            foreach (var k in desired)
                _desiredPeakChips.Add(k);

            if (_player is not null)
            {
                foreach (var t in _tracks)
                {
                    if (!t.SupportsPeaks)
                        continue;

                    bool want = _desiredPeakChips.Contains(t.Key);
                    if (want == t.PeaksEnabled)
                        continue;

                    if (_player.TrySetPeaksEnabled(t.Key, want))
                    {
                        t.PeaksEnabled = want;
                        if (!want)
                        {
                            foreach (var slot in t.PeakSlots)
                                slot.Reset(VgmPeakState.Disabled);
                        }
                        else
                        {
                            _player.TryClearPeaks(t.Key);
                            foreach (var slot in t.PeakSlots)
                                slot.Reset(VgmPeakState.Empty);
                        }
                    }
                }
            }

            PublishSnapshot(force: true);
        });
    }

    public void SetPcmPitchEstimationEnabled(bool enabled)
    {
        Enqueue(() =>
        {
            if (_pcmPitchEstimationEnabled == enabled)
                return;
            _pcmPitchEstimationEnabled = enabled;
            if (!enabled)
            {
                foreach (var t in _tracks)
                {
                    foreach (var v in t.Voices)
                    {
                        v.CachedSampleKey = null;
                        v.LastTrigger = 0;
                        v.LastMaterial = 0;
                    }
                }
                _visualQueue.Clear();
                _displayedVisualFrame = null;
                _lastVisualCaptureFrame = _generatedFrame;
            }
            PublishSnapshot(force: true);
        });
    }

    public void SetLoudnessSettings(bool enabled, double targetLufs, double maxBoostDb = 12.0)
    {
        Enqueue(() =>
        {
            _loudnessEnabled = enabled;
            _targetLufs = targetLufs;
            _maxBoostDb = maxBoostDb;
            double effectiveTarget = _currentSettings?.TargetLufs ?? targetLufs;
            _dsp.ConfigureLoudness(_loudnessEnabled, effectiveTarget, _currentSettings?.MeasuredLufs, _maxBoostDb);
            PublishSnapshot(force: true);
        });
    }

    public void UpdateCurrentTrackLoudness(string filePath, double targetLufs, double? measuredLufs, int subsong = -1)
    {
        Enqueue(() =>
        {
            if (_currentSettings is null ||
                !string.Equals(_currentSettings.FilePath, filePath, StringComparison.OrdinalIgnoreCase) ||
                _currentSettings.Subsong != subsong)
                return;

            _currentSettings = _currentSettings with
            {
                TargetLufs = targetLufs,
                MeasuredLufs = measuredLufs,
            };
            _dsp.ConfigureLoudness(_loudnessEnabled, targetLufs, measuredLufs, _maxBoostDb);
            PublishSnapshot(force: true);
        });
    }

    public void SetChipGain(VgmChipKey key, double gain)
    {
        Enqueue(() =>
        {
            if (_player is null || _status is PlaybackStatus.Stopped or PlaybackStatus.Error)
                return;
            var tr = _tracks.FirstOrDefault(t => t.Key == key);
            if (tr is null)
                return;
            double g = Math.Clamp(double.IsFinite(gain) ? gain : 1.0, 0.0, 4.0);
            _player.SetTrackControl(key, VgmControlField.Gain, g);
            tr.Gain = g;
            PublishSnapshot(force: true);
        });
    }

    public void SetChipMute(VgmChipKey key, bool mute)
    {
        Enqueue(() =>
        {
            if (_player is null || _status is PlaybackStatus.Stopped or PlaybackStatus.Error)
                return;
            var tr = _tracks.FirstOrDefault(t => t.Key == key);
            if (tr is null)
                return;
            _player.SetTrackControl(key, VgmControlField.Mute, mute ? 1.0 : 0.0);
            tr.Mute = mute;
            PublishSnapshot(force: true);
        });
    }

    public void SetChipSolo(VgmChipKey key, bool solo)
    {
        Enqueue(() =>
        {
            if (_player is null || _status is PlaybackStatus.Stopped or PlaybackStatus.Error)
                return;
            var tr = _tracks.FirstOrDefault(t => t.Key == key);
            if (tr is null)
                return;
            _player.SetTrackControl(key, VgmControlField.Solo, solo ? 1.0 : 0.0);
            tr.Solo = solo;
            PublishSnapshot(force: true);
        });
    }

    public void SetChipTapPoint(VgmTapPoint point)
    {
        Enqueue(() =>
        {
            _chipTapPoint = point;
            PublishSnapshot(force: true);
        });
    }

    public void SetVoiceMute(VgmChipKey chipKey, uint voiceId, bool mute)
    {
        Enqueue(() =>
        {
            if (_player is null || _status is PlaybackStatus.Stopped or PlaybackStatus.Error)
                return;
            var tr = _tracks.FirstOrDefault(t => t.Key == chipKey);
            var voice = tr?.Voices.FirstOrDefault(v => v.Id == voiceId);
            if (tr is null || voice is null || !voice.Capabilities.HasFlag(VgmVoiceCaps.Mute))
                return;
            _player.SetVoiceControl(chipKey, voiceId, VgmControlField.Mute, mute);
            voice.Mute = mute;
            PublishSnapshot(force: true);
        });
    }

    public void SetVoiceSolo(VgmChipKey chipKey, uint voiceId, bool solo)
    {
        Enqueue(() =>
        {
            if (_player is null || _status is PlaybackStatus.Stopped or PlaybackStatus.Error)
                return;
            var tr = _tracks.FirstOrDefault(t => t.Key == chipKey);
            var voice = tr?.Voices.FirstOrDefault(v => v.Id == voiceId);
            if (tr is null || voice is null || !tr.CanVoiceSolo)
                return;
            _player.SetVoiceControl(chipKey, voiceId, VgmControlField.Solo, solo);
            voice.Solo = solo;
            PublishSnapshot(force: true);
        });
    }

    public void ClearAllChipMuteSolo()
    {
        Enqueue(() =>
        {
            if (_player is null || _status is PlaybackStatus.Stopped or PlaybackStatus.Error)
                return;
            foreach (var tr in _tracks)
            {
                _player.SetTrackControl(tr.Key, VgmControlField.Mute, 0.0);
                _player.SetTrackControl(tr.Key, VgmControlField.Solo, 0.0);
                tr.Mute = false;
                tr.Solo = false;
                foreach (var v in tr.Voices)
                {
                    if (v.Capabilities.HasFlag(VgmVoiceCaps.Mute))
                    {
                        _player.SetVoiceControl(tr.Key, v.Id, VgmControlField.Mute, false);
                        v.Mute = false;
                    }
                    if (tr.CanVoiceSolo)
                    {
                        _player.SetVoiceControl(tr.Key, v.Id, VgmControlField.Solo, false);
                        v.Solo = false;
                    }
                }
            }
            PublishSnapshot(force: true);
        });
    }

    public void ResetAllChipControls()
    {
        Enqueue(() =>
        {
            if (_player is null || _status is PlaybackStatus.Stopped or PlaybackStatus.Error)
                return;
            foreach (var tr in _tracks)
            {
                _player.SetTrackControl(tr.Key, VgmControlField.Gain, 1.0);
                _player.SetTrackControl(tr.Key, VgmControlField.Mute, 0.0);
                _player.SetTrackControl(tr.Key, VgmControlField.Solo, 0.0);
                tr.Gain = 1.0;
                tr.Mute = false;
                tr.Solo = false;
                foreach (var v in tr.Voices)
                {
                    if (v.Capabilities.HasFlag(VgmVoiceCaps.Mute))
                    {
                        _player.SetVoiceControl(tr.Key, v.Id, VgmControlField.Mute, false);
                        v.Mute = false;
                    }
                    if (tr.CanVoiceSolo)
                    {
                        _player.SetVoiceControl(tr.Key, v.Id, VgmControlField.Solo, false);
                        v.Solo = false;
                    }
                }
            }
            PublishSnapshot(force: true);
        });
    }

    public void ConfigureAudioOutput(string? deviceId, uint sampleRate, int latencyMs)
    {
        Enqueue(() =>
        {
            bool rateChanged = sampleRate != _sampleRate;
            bool deviceOrLatencyChanged = !string.Equals(deviceId, _deviceId, StringComparison.Ordinal) || latencyMs != _latencyMs;

            _deviceId = deviceId;
            _sampleRate = sampleRate;
            _latencyMs = Math.Clamp(latencyMs, 20, 500);

            if (_player is null || _currentSettings is null || _status == PlaybackStatus.Stopped)
                return;

            double currentSec = GetAudiblePositionSeconds();
            bool wasPaused = _status == PlaybackStatus.Paused;

            if (rateChanged)
            {
                var updated = _currentSettings with { SampleRate = sampleRate };
                LoadAndPlayInternal(updated);
                if (_player is not null && currentSec > 0.05)
                    PerformSeekInternal(currentSec);
                if (wasPaused && _status == PlaybackStatus.Playing)
                {
                    _audioOutput.Pause();
                    _status = PlaybackStatus.Paused;
                }
            }
            else if (deviceOrLatencyChanged)
            {
                _audioOutput.Stop();
                _audioActive = false;
                if (!wasPaused && _status == PlaybackStatus.Playing)
                {
                    _audioOutput.Start(_ringBuffer, _sampleRate, _deviceId, _latencyMs);
                    _audioActive = true;
                }
            }

            PublishSnapshot(force: true);
        });
    }

    public bool Shutdown(TimeSpan timeout)
    {
        if (_disposed)
            return true;
        _disposed = true;
        _stopRequested = true;
        _signal.Set();
        bool exited = _renderThread.Join(timeout);
        if (exited)
            _signal.Dispose();
        return exited;
    }

    public void Dispose()
    {
        Shutdown(TimeSpan.FromSeconds(3));
    }

    private void Enqueue(Action action)
    {
        if (_disposed)
            return;
        _commands.Enqueue(action);
        _signal.Set();
    }

    private void RenderLoop()
    {
        long lastPublishTick = 0;

        try
        {
            while (!_stopRequested)
            {
                while (!_stopRequested && _commands.TryDequeue(out var cmd))
                {
                    try
                    {
                        cmd();
                    }
                    catch (Exception ex)
                    {
                        HandlePlaybackError(ex);
                    }
                }

                double? seekTarget = null;
                lock (_seekLock)
                {
                    if (_pendingSeekSeconds.HasValue)
                    {
                        seekTarget = _pendingSeekSeconds;
                        _pendingSeekSeconds = null;
                    }
                }

                if (seekTarget.HasValue && _player is not null)
                {
                    try
                    {
                        PerformSeekInternal(seekTarget.Value);
                    }
                    catch (Exception ex)
                    {
                        HandlePlaybackError(ex);
                    }
                }

                if (_status == PlaybackStatus.Playing && _player is not null)
                {
                    try
                    {
                        FillBufferStep();
                    }
                    catch (Exception ex)
                    {
                        HandlePlaybackError(ex);
                    }

                    if (_ringBuffer.Ended && !_endNotified && _ringBuffer.BufferedFrames == 0)
                    {
                        _endNotified = true;
                        _audioOutput.Stop();
                        _audioActive = false;
                        _status = PlaybackStatus.Stopped;
                        PublishSnapshot(force: true);
                        if (!_disposed && !_stopRequested)
                            Task.Run(() => TrackEnded?.Invoke());
                    }
                }

                long now = Environment.TickCount64;
                if (now - lastPublishTick >= 16) // ~60 Hz UI snapshots
                {
                    if (_status == PlaybackStatus.Playing)
                        PublishSnapshot(force: false);
                    lastPublishTick = now;
                }

                bool needImmediateWork = !_commands.IsEmpty ||
                    (_status == PlaybackStatus.Playing && !_ringBuffer.Ended && _ringBuffer.AvailableToWrite() >= RenderChunkFrames);

                if (!needImmediateWork)
                    _signal.WaitOne(_status == PlaybackStatus.Playing ? 4 : 20);
            }
        }
        finally
        {
            // Dispose audio output on the same MTA render thread that created it (avoids STA/MTA COM deadlocks).
            try { StopInternal(); } catch { }
            try { _audioOutput.Dispose(); } catch { }
        }
    }

    private void LoadAndPlayInternal(TrackPlaybackSettings settings)
    {
        StopInternal();
        _lastError = null;
        _endNotified = false;

        byte[] data = File.ReadAllBytes(settings.FilePath);
        var (limits, defaults) = VgmPlayerHandle.GetDefaults();

        var effectiveSettings = settings with { SampleRate = _sampleRate };
        var player = new VgmPlayerHandle();
        try
        {
            player.AddStandard();
            player.Probe(data, effectiveSettings.ParseMode, limits);
            var opened = ChiptuneTrackOpener.OpenForPlayback(player, data, effectiveSettings, limits, defaults);
            var formatInfo = opened.FormatInfo;
            var info = opened.Info;
            var progInfo = opened.ProgramInfo;
            var plan = opened.Plan;

            string songTitle = string.Empty;
            string songArtist = string.Empty;
            if (opened.ActiveSongId.HasValue && player.TryGetSongInfo(opened.ActiveSongId.Value, out var songInfo))
            {
                songTitle = songInfo.Title;
                songArtist = songInfo.Artist;
            }

            string fallbackGame = string.Empty;
            string fallbackAuthor = string.Empty;
            if (formatInfo.Format == VgmPlayerFormat.Nsf && data.Length >= 0x80 &&
                data[0] == 'N' && data[1] == 'E' && data[2] == 'S' && data[3] == 'M' && data[4] == 0x1A)
            {
                fallbackGame = ReadNullTerminatedUtf8(data.AsSpan(0x0E, 32));
                fallbackAuthor = ReadNullTerminatedUtf8(data.AsSpan(0x2E, 32));
            }

            var trackInfos = player.GetTracks();
            _tracks = trackInfos.Select(t =>
            {
                var voices = player.GetVoices(t.Key);
                var voiceStates = voices.Select(v => new ChipVoiceTrackState
                {
                    Id = v.Id,
                    Name = v.Name,
                    Kind = v.Kind,
                    Capabilities = v.Capabilities,
                    Mute = v.Mute,
                    Solo = v.Solo,
                }).ToList();

                double initGain = t.Gain;
                bool initMute = t.Mute;
                bool initSolo = t.Solo;
                if (effectiveSettings.InitialChipControls is not null &&
                    effectiveSettings.InitialChipControls.TryGetValue(t.Key, out var ctrl))
                {
                    initGain = Math.Clamp(double.IsFinite(ctrl.Gain) ? ctrl.Gain : 1.0, 0.0, 4.0);
                    initMute = ctrl.Mute;
                    initSolo = ctrl.Solo;
                    player.SetTrackControl(t.Key, VgmControlField.Gain, initGain);
                    player.SetTrackControl(t.Key, VgmControlField.Mute, initMute ? 1.0 : 0.0);
                    player.SetTrackControl(t.Key, VgmControlField.Solo, initSolo ? 1.0 : 0.0);
                }

                var peakInfos = player.GetPeakInfos(t.Key);
                var peakSlots = peakInfos.Select(pi => new ChipVoicePeakState
                {
                    VoiceId = pi.VoiceId,
                    Name = pi.Name,
                    Path = pi.Path,
                    BusMask = pi.BusMask,
                    ChannelRoles = pi.ChannelRoles,
                }).ToList();
                var peakSlotsById = new Dictionary<uint, ChipVoicePeakState>(peakSlots.Count);
                foreach (var ps in peakSlots)
                    peakSlotsById[ps.VoiceId] = ps;

                bool supportsPeaks = peakSlots.Count > 0;
                bool isPeakOnlyVoices = voiceStates.Count == 0 && supportsPeaks;
                bool enableNow = supportsPeaks && _desiredPeakChips.Contains(t.Key);
                if (enableNow && player.TrySetPeaksEnabled(t.Key, true))
                {
                    foreach (var ps in peakSlots)
                        ps.LastState = VgmPeakState.Empty;
                }
                else
                {
                    enableNow = false;
                }

                return new ChipTrackState
                {
                    Key = t.Key,
                    DisplayName = t.DisplayName,
                    CoreId = string.IsNullOrWhiteSpace(t.Core.Id) ? "(built-in)" : t.Core.Id,
                    CoreVersion = t.Core.Version,
                    ClockHz = t.ClockHz,
                    Channels = t.Channels,
                    RateNum = t.RateNum,
                    RateDen = t.RateDen,
                    Selection = t.Selection,
                    Gain = initGain,
                    Mute = initMute,
                    Solo = initSolo,
                    TapBuffer = new float[RenderChunkFrames * 2],
                    Voices = voiceStates,
                    CanVoiceSolo = voiceStates.Count > 0 && voiceStates.All(v => v.Capabilities.HasFlag(VgmVoiceCaps.Mute)),
                    SupportsPeaks = supportsPeaks,
                    PeaksEnabled = enableNow,
                    IsPeakOnlyVoices = isPeakOnlyVoices,
                    PeakSlots = peakSlots,
                    PeakSlotsById = peakSlotsById,
                };
            }).ToList();

            player.TrySetObserver(OnObservedEvent);

            _warnings = player.GetWarnings();
            _player = player;
            _currentSettings = effectiveSettings;
            _currentFormatInfo = formatInfo;
            _currentInfo = info;
            _currentProgramInfo = progInfo;
            _currentSongTitle = songTitle;
            _currentSongArtist = songArtist;
            _currentFallbackGame = fallbackGame;
            _currentFallbackAuthor = fallbackAuthor;
            _currentPlan = plan;

            _dsp.SetSampleRate(_sampleRate);
            _dsp.ConfigureEq(_eqConfig);
            _dsp.ConfigureLoudness(_loudnessEnabled, effectiveSettings.TargetLufs, effectiveSettings.MeasuredLufs, _maxBoostDb);
            _dsp.SetMasterVolume(_masterVolume, immediate: true);
            _dsp.SetLimiter(true, -1.0);

            _startFrame = 0;
            _generatedFrame = 0;
            _visualQueue.Clear();
            _displayedVisualFrame = null;
            _lastVisualCaptureFrame = 0;
            _ringBuffer.Reset(0);
            _status = PlaybackStatus.Playing;

            // Pre-fill ring buffer before starting the device
            FillBufferInitial();
            _audioOutput.Start(_ringBuffer, _sampleRate, _deviceId, _latencyMs);
            _audioActive = true;
            PublishSnapshot(force: true);
        }
        catch
        {
            player.Dispose();
            throw;
        }
    }

    private void PerformSeekInternal(double seconds)
    {
        if (_player is null || _currentInfo is null)
            return;

        bool wasPaused = _status == PlaybackStatus.Paused;
        if (_audioActive)
        {
            _audioOutput.Stop();
            _audioActive = false;
        }

        ulong targetFrame = (ulong)Math.Floor(Math.Max(0.0, seconds) * _sampleRate);
        var pos = _player.GetPosition();
        if (pos.HasTotal && targetFrame > pos.TotalFrames)
            targetFrame = pos.TotalFrames;

        _player.Seek(targetFrame);
        _dsp.ResetStateForSeek();
        foreach (var t in _tracks)
        {
            t.PeakL = t.PeakR = t.PeakHoldL = t.PeakHoldR = t.RmsL = t.RmsR = 0f;
            t.Clipped = false;
            t.RegisterActivity = 0f;
            t.StreamActivity = 0f;
            Array.Clear(t.WaveL);
            Array.Clear(t.WaveR);
            t.WaveIdx = 0;
        }

        _startFrame = (long)targetFrame;
        _generatedFrame = (long)targetFrame;
        _visualQueue.Clear();
        _displayedVisualFrame = null;
        _lastVisualCaptureFrame = (long)targetFrame;
        _endNotified = false;
        _ringBuffer.Reset(_startFrame);

        if (!wasPaused)
        {
            FillBufferInitial();
            _audioOutput.Start(_ringBuffer, _sampleRate, _deviceId, _latencyMs);
            _audioActive = true;
            _status = PlaybackStatus.Playing;
        }
        else
        {
            _status = PlaybackStatus.Paused;
        }

        PublishSnapshot(force: true);
    }

    private void StopInternal()
    {
        if (_audioActive)
        {
            _audioOutput.Stop();
            _audioActive = false;
        }

        try { _player?.TrySetObserver(null); } catch { }
        _player?.Dispose();
        _player = null;
        _tracks.Clear();
        _warnings = [];
        _currentFormatInfo = null;
        _currentInfo = null;
        _currentProgramInfo = null;
        _currentSongTitle = string.Empty;
        _currentSongArtist = string.Empty;
        _currentFallbackGame = string.Empty;
        _currentFallbackAuthor = string.Empty;
        _currentPlan = null;
        _startFrame = 0;
        _generatedFrame = 0;
        _visualQueue.Clear();
        _displayedVisualFrame = null;
        _lastVisualCaptureFrame = 0;
        _endNotified = false;
        _ringBuffer.Reset(0);
        _dsp.ResetMeters();
        if (_status != PlaybackStatus.Error)
            _status = PlaybackStatus.Stopped;
    }

    private void FillBufferInitial()
    {
        // Keep ~1x latencyMs pre-filled in the ring buffer (plus WASAPI's own buffer) to minimize visual/control lag.
        int targetPreFill = Math.Min(_ringBuffer.CapacityFrames - RenderChunkFrames,
            Math.Max(RenderChunkFrames * 3, (int)(_sampleRate * _latencyMs / 1000)));

        while (!_ringBuffer.Ended && _ringBuffer.BufferedFrames < targetPreFill && _ringBuffer.AvailableToWrite() >= RenderChunkFrames)
            PullOneChunk();
    }

    private void FillBufferStep()
    {
        if (_ringBuffer.Ended)
            return;

        int desiredFill = Math.Min(_ringBuffer.CapacityFrames - RenderChunkFrames,
            Math.Max(RenderChunkFrames * 3, (int)(_sampleRate * _latencyMs / 1000)));

        int pulls = 0;
        while (!_ringBuffer.Ended && _ringBuffer.BufferedFrames < desiredFill && _ringBuffer.AvailableToWrite() >= RenderChunkFrames && pulls < 8)
        {
            PullOneChunk();
            pulls++;
        }
    }

    private void PullOneChunk()
    {
        if (_player is null)
            return;

        ulong frames;
        if (_tracks.Count > 0)
        {
            var taps = new VgmTapRequest[_tracks.Count];
            for (int i = 0; i < _tracks.Count; i++)
            {
                taps[i] = new VgmTapRequest(_tracks[i].Key, _chipTapPoint, _tracks[i].TapBuffer, RenderChunkFrames);
            }
            frames = _player.PullWithTaps(_masterChunk, RenderChunkFrames, taps);
        }
        else
        {
            frames = _player.Pull(_masterChunk, RenderChunkFrames);
        }

        if (frames == 0)
        {
            _ringBuffer.Ended = true;
            return;
        }

        int n = (int)frames;
        UpdateChipMeters(n);

        _dsp.Process(_masterChunk, n, updateMeters: true);
        _ringBuffer.Write(_masterChunk, n);
        _generatedFrame += n;

        int visualStepFrames = Math.Max(RenderChunkFrames, (int)(_sampleRate / 100));
        if (_displayedVisualFrame is null && _visualQueue.Count == 0 ||
            _generatedFrame - _lastVisualCaptureFrame >= visualStepFrames)
        {
            CaptureTimedVisualFrame(_generatedFrame);
            _lastVisualCaptureFrame = _generatedFrame;
        }
    }

    private void OnObservedEvent(VgmObservedEvent ev)
    {
        if (ev.Replay)
            return;

        if (ev.IsReset)
        {
            foreach (var tr in _tracks)
            {
                tr.RegisterActivity = 0f;
                tr.StreamActivity = 0f;
                var resetState = tr.PeaksEnabled ? VgmPeakState.Empty : VgmPeakState.Disabled;
                foreach (var slot in tr.PeakSlots)
                    slot.Reset(resetState);
            }
            return;
        }

        var target = _tracks.FirstOrDefault(t => t.Key == ev.Key)
                     ?? (ev.Key.Chip == (uint)VgmChipId.Sn76489 && ev.Key.Instance == 1
                         ? _tracks.FirstOrDefault(t => t.Key.Chip == (uint)VgmChipId.Sn76489 && t.Key.Instance == 0)
                         : null);
        if (target is null)
            return;

        if (ev.Stream)
            target.StreamActivity = 1f;
        else if (ev.IsWrite || ev.IsMemory)
            target.RegisterActivity = 1f;
    }

    private void UpdateChipMeters(int frames)
    {
        foreach (var tr in _tracks)
        {
            float pL = 0f, pR = 0f;
            double sL = 0.0, sR = 0.0;
            float[] buf = tr.TapBuffer;
            for (int f = 0; f < frames; f++)
            {
                float l = buf[f * 2];
                float r = buf[f * 2 + 1];
                float al = Math.Abs(l);
                float ar = Math.Abs(r);
                if (al > pL) pL = al;
                if (ar > pR) pR = ar;
                if (al >= 0.999f || ar >= 0.999f) tr.Clipped = true;
                sL += l * l;
                sR += r * r;

                tr.WaveL[tr.WaveIdx] = l;
                tr.WaveR[tr.WaveIdx] = r;
                tr.WaveIdx = (tr.WaveIdx + 1) % ChipWaveformLength;
            }
            float rL = (float)Math.Sqrt(sL / frames);
            float rR = (float)Math.Sqrt(sR / frames);

            tr.PeakL = pL > tr.PeakL ? pL : tr.PeakL * 0.7f + pL * 0.3f;
            tr.PeakR = pR > tr.PeakR ? pR : tr.PeakR * 0.7f + pR * 0.3f;
            tr.RmsL = rL > tr.RmsL ? rL : tr.RmsL * 0.75f + rL * 0.25f;
            tr.RmsR = rR > tr.RmsR ? rR : tr.RmsR * 0.75f + rR * 0.25f;

            if (pL >= tr.PeakHoldL) tr.PeakHoldL = pL;
            else tr.PeakHoldL *= 0.985f;
            if (pR >= tr.PeakHoldR) tr.PeakHoldR = pR;
            else tr.PeakHoldR *= 0.985f;

            tr.RegisterActivity *= 0.82f;
            if (tr.RegisterActivity < 0.02f) tr.RegisterActivity = 0f;
            tr.StreamActivity *= 0.82f;
            if (tr.StreamActivity < 0.02f) tr.StreamActivity = 0f;
        }
    }

    private void HandlePlaybackError(Exception ex)
    {
        _lastError = ex.Message;
        _status = PlaybackStatus.Error;
        StopInternal();
        PublishSnapshot(force: true);
        Task.Run(() => ErrorOccurred?.Invoke(ex.Message));
    }

    private long GetAudibleFrame()
    {
        long devDelayFrames = (long)_sampleRate * Math.Max(0, _audioOutput.EstimatedOutputDelayMs) / 1000;
        long totalDelayFrames = devDelayFrames + _dsp.LimiterLookaheadSamples;
        long played = _ringBuffer.ReadFrames;
        return played > _startFrame + totalDelayFrames ? played - totalDelayFrames : _startFrame;
    }

    private double GetAudiblePositionSeconds()
    {
        if (_sampleRate == 0)
            return 0.0;
        return (double)GetAudibleFrame() / _sampleRate;
    }

    private void CaptureTimedVisualFrame(long frameEnd)
    {
        if (_player is null)
            return;

        bool hasTotal = false;
        double? totalSeconds = null;
        bool fading = false;
        ulong loops = 0;

        try
        {
            var pos = _player.GetPosition();
            hasTotal = pos.HasTotal;
            totalSeconds = pos.HasTotal ? (double)pos.TotalFrames / _sampleRate : null;
            fading = pos.Fading;
            loops = pos.CompletedLoops;
        }
        catch
        {
            // Keep defaults on shutdown race
        }

        _dsp.CaptureMeters(
            out float pLDb, out float pRDb,
            out float hLDb, out float hRDb,
            out float rLDb, out float rRDb,
            out bool clipped,
            out float[] specDb, out float[] specHoldDb,
            out float[] waveL, out float[] waveR);

        var chipViews = CaptureChipViews();

        var frame = new TimedVisualFrame(
            frameEnd,
            hasTotal,
            totalSeconds,
            fading,
            loops,
            pLDb,
            pRDb,
            hLDb,
            hRDb,
            rLDb,
            rRDb,
            clipped,
            _dsp.MomentaryLufs,
            _dsp.ShortTermLufs,
            _dsp.IntegratedLufs,
            _dsp.TruePeakDb,
            specDb,
            specHoldDb,
            waveL,
            waveR,
            chipViews);

        while (_visualQueue.Count >= MaxVisualQueueFrames)
            _visualQueue.Dequeue();
        _visualQueue.Enqueue(frame);
    }

    private List<ChipTrackView> CaptureChipViews() => _tracks.Select(t =>
        {
            var waveL = new float[ChipWaveformLength];
            var waveR = new float[ChipWaveformLength];
            for (int i = 0; i < ChipWaveformLength; i++)
            {
                int idx = (t.WaveIdx + i) % ChipWaveformLength;
                waveL[i] = t.WaveL[idx];
                waveR[i] = t.WaveR[idx];
            }

            if (t.SupportsPeaks && t.PeaksEnabled && _player is not null)
            {
                bool anyValid = false;
                foreach (var slot in t.PeakSlots)
                {
                    if (!_player.TryReadVoicePeak(t.Key, slot.VoiceId, slot.ChannelRoles, out var p))
                        continue;

                    if (p.State == VgmPeakState.Valid)
                    {
                        anyValid = true;
                        slot.LastState = VgmPeakState.Valid;
                        slot.LastRawPeak = p.MaxPeak;
                        slot.LeftPeak = p.LeftPeak;
                        slot.RightPeak = p.RightPeak;
                        slot.HasStereo = p.HasStereo;
                        slot.Clipped = p.MaxPeak > 1.0f;
                        slot.DisplayPeak = p.MaxPeak >= slot.DisplayPeak
                            ? p.MaxPeak
                            : MathF.Max(p.MaxPeak, slot.DisplayPeak * 0.80f);
                        if (slot.DisplayPeak < 0.0005f)
                            slot.DisplayPeak = 0f;
                    }
                    else if (p.State == VgmPeakState.Empty)
                    {
                        if (_status == PlaybackStatus.Playing)
                        {
                            slot.DisplayPeak *= 0.88f;
                            if (slot.DisplayPeak < 0.0005f)
                                slot.DisplayPeak = 0f;
                        }
                        if (slot.LastState != VgmPeakState.Valid)
                            slot.LastState = VgmPeakState.Empty;
                    }
                    else
                    {
                        slot.Reset(p.State);
                    }
                }

                if (anyValid && _status == PlaybackStatus.Playing)
                    _player.TryClearPeaks(t.Key);
            }

            List<ChipVoiceView>? voiceViews = null;
            if (t.Voices.Count > 0)
            {
                voiceViews = new List<ChipVoiceView>(t.Voices.Count);
                foreach (var v in t.Voices)
                {
                    bool canMute = v.Capabilities.HasFlag(VgmVoiceCaps.Mute);
                    bool canState = v.Capabilities.HasFlag(VgmVoiceCaps.State);
                    bool hasState = false;
                    VgmVoiceState vs = new(VgmVoiceValidFields.None, 0, 0, v.Kind, false, false, 0, 0, 0, 0, 0);
                    VgmPitchInfo? officialPitch = null;
                    if (canState && _player is not null && _player.TryGetVoiceStateWithPitch(t.Key, v.Id, 440.0, out var fetched, out var fetchedPitch))
                    {
                        hasState = true;
                        vs = fetched;
                        officialPitch = fetchedPitch;
                    }

                    var vf = vs.ValidFields;
                    bool hasFreq = vf.HasFlag(VgmVoiceValidFields.Frequency);
                    double freqHz = vs.FrequencyHz;
                    bool hasNote = officialPitch is not null;
                    uint midiNote = officialPitch?.Midi ?? 0;
                    int octave = officialPitch?.Octave ?? 0;
                    string noteName = officialPitch?.Name ?? string.Empty;
                    double cents = officialPitch?.Cents ?? 0.0;

                    bool isPcmVoice = false;
                    double pcmSpeed = 0.0;
                    string? pcmCacheKey = null;
                    VgmSampleKey? pcmSampleKey = null;
                    ulong pcmRelStart = 0;
                    bool pcmHasLoop = false;
                    ulong pcmRelLoop = 0;
                    VgmPcmSource? pcmPitchSource = null;
                    bool isPcmManualPitch = false;
                    double? pcmPeriodicity = null;

                    if (_player is not null && (v.SupportsPcm || !v.CheckedPcmSupport))
                    {
                        bool ok = _player.TryGetPcmState(t.Key, v.Id, out var ticket);
                        if (!v.CheckedPcmSupport)
                        {
                            v.CheckedPcmSupport = true;
                            v.SupportsPcm = ok;
                        }
                        if (ok)
                        {
                            isPcmVoice = true;
                            var pf = (VgmPcmValidFields)ticket.State.ValidFields;
                            if (pf.HasFlag(VgmPcmValidFields.Speed) && double.IsFinite(ticket.State.Speed))
                                pcmSpeed = ticket.State.Speed;

                            if (_pcmPitchEstimationEnabled &&
                                _pcmPitchService is not null &&
                                pf.HasFlag(VgmPcmValidFields.Complete) &&
                                ticket.State.Length > 0)
                            {
                                bool keyChanged = (v.CachedSampleKey is null && v.LastTrigger == 0 && v.LastMaterial == 0)
                                    || v.LastTrigger != ticket.State.Trigger
                                    || v.LastMaterial != ticket.State.Material;
                                if (keyChanged || v.CachedSampleKey is null)
                                {
                                    if (_player.TryIdentifyPcm(ticket, out var sk))
                                    {
                                        v.CachedSampleKey = sk;
                                        v.LastTrigger = ticket.State.Trigger;
                                        v.LastMaterial = ticket.State.Material;
                                    }
                                    else
                                    {
                                        v.CachedSampleKey = null;
                                    }
                                }

                                if (v.CachedSampleKey is { } sampleKey)
                                {
                                    pcmSampleKey = sampleKey;
                                    pcmRelStart = ticket.State.Start >= ticket.State.Origin ? ticket.State.Start - ticket.State.Origin : 0;
                                    pcmHasLoop = pf.HasFlag(VgmPcmValidFields.Loop);
                                    pcmRelLoop = pcmHasLoop && ticket.State.Loop >= ticket.State.Origin ? ticket.State.Loop - ticket.State.Origin : 0;

                                    if (_pcmPitchService is not null)
                                    {
                                        bool resolvedOk = _pcmPitchService.TryResolveCached(
                                            sampleKey,
                                            ticket.State,
                                            440.0,
                                            out var pcmPitch,
                                            out isPcmManualPitch,
                                            out pcmPeriodicity,
                                            out bool hasEntry,
                                            out var cKey);
                                        pcmCacheKey = cKey;

                                        if (resolvedOk)
                                        {
                                            pcmPitchSource = pcmPitch.Source;
                                            if (pcmPitch.HasFrequency)
                                            {
                                                hasFreq = true;
                                                freqHz = pcmPitch.FrequencyHz;
                                            }
                                            if (pcmPitch.HasNote && pcmPitch.Note is not null)
                                            {
                                                hasNote = true;
                                                midiNote = pcmPitch.Note.Midi;
                                                octave = pcmPitch.Note.Octave;
                                                noteName = pcmPitch.Note.Name;
                                                cents = pcmPitch.Note.Cents;
                                            }
                                        }
                                        else if (!hasEntry && ticket.State.Length <= MaxPcmCopySamples)
                                        {
                                            var buf = new short[(int)ticket.State.Length];
                                            if (_player.TryCopyPcmSamples(ticket, 0, buf, out _))
                                                _pcmPitchService.EnqueueAnalysis(cKey, sampleKey, ticket.State, buf);
                                        }
                                    }
                                }
                            }
                        }
                    }

                    t.PeakSlotsById.TryGetValue(v.Id, out var ps);
                    voiceViews.Add(new ChipVoiceView(
                        v.Id,
                        v.Name,
                        hasState ? vs.Kind : v.Kind,
                        canMute,
                        canState,
                        v.Mute,
                        v.Solo,
                        vf.HasFlag(VgmVoiceValidFields.Active),
                        vs.Active,
                        vf.HasFlag(VgmVoiceValidFields.KeyOn),
                        vs.KeyOn,
                        hasFreq,
                        freqHz,
                        vf.HasFlag(VgmVoiceValidFields.Level),
                        vs.Level,
                        vf.HasFlag(VgmVoiceValidFields.Instrument),
                        vs.Instrument,
                        vf.HasFlag(VgmVoiceValidFields.Pan),
                        vs.PanMask,
                        hasNote,
                        midiNote,
                        octave,
                        noteName,
                        cents,
                        isPcmVoice,
                        pcmSpeed,
                        pcmCacheKey,
                        pcmSampleKey,
                        pcmRelStart,
                        pcmHasLoop,
                        pcmRelLoop,
                        pcmPitchSource,
                        isPcmManualPitch,
                        pcmPeriodicity,
                        vs.SamplePosition,
                        vf.HasFlag(VgmVoiceValidFields.Position),
                        IsPeakOnly: false,
                        SupportsPeak: ps is not null,
                        PeakPath: ps?.Path ?? VgmPeakPath.Direct,
                        PeakState: ps?.LastState ?? VgmPeakState.Disabled,
                        PeakLinear: ps?.LastRawPeak ?? 0f,
                        PeakDisplayLinear: ps?.DisplayPeak ?? 0f,
                        PeakLeftLinear: ps?.LeftPeak ?? 0f,
                        PeakRightLinear: ps?.RightPeak ?? 0f,
                        PeakHasStereo: ps?.HasStereo ?? false,
                        PeakClipped: ps?.Clipped ?? false));
                }
            }
            else if (t.IsPeakOnlyVoices)
            {
                voiceViews = new List<ChipVoiceView>(t.PeakSlots.Count);
                foreach (var slot in t.PeakSlots)
                {
                    voiceViews.Add(new ChipVoiceView(
                        slot.VoiceId,
                        slot.Name,
                        VgmVoiceKind.Tone,
                        CanMute: false,
                        CanState: false,
                        Mute: false,
                        Solo: false,
                        HasActive: false,
                        Active: false,
                        HasKeyOn: false,
                        KeyOn: false,
                        HasFrequency: false,
                        FrequencyHz: 0.0,
                        HasLevel: false,
                        Level: 0,
                        HasInstrument: false,
                        Instrument: 0,
                        HasPan: false,
                        PanMask: 0,
                        IsPeakOnly: true,
                        SupportsPeak: true,
                        PeakPath: slot.Path,
                        PeakState: slot.LastState,
                        PeakLinear: slot.LastRawPeak,
                        PeakDisplayLinear: slot.DisplayPeak,
                        PeakLeftLinear: slot.LeftPeak,
                        PeakRightLinear: slot.RightPeak,
                        PeakHasStereo: slot.HasStereo,
                        PeakClipped: slot.Clipped));
                }
            }

            return new ChipTrackView(
                t.Key,
                t.DisplayName,
                t.CoreId,
                t.CoreVersion,
                t.ClockHz,
                t.Gain,
                t.Mute,
                t.Solo,
                AudioDspPipeline.LinearToDb(t.PeakL),
                AudioDspPipeline.LinearToDb(t.PeakR),
                AudioDspPipeline.LinearToDb(t.RmsL),
                AudioDspPipeline.LinearToDb(t.RmsR),
                t.Channels,
                t.RateNum,
                t.RateDen,
                t.Selection,
                AudioDspPipeline.LinearToDb(t.PeakHoldL),
                AudioDspPipeline.LinearToDb(t.PeakHoldR),
                t.Clipped,
                waveL,
                waveR,
                t.RegisterActivity,
                t.StreamActivity,
                t.Voices.Count > 0,
                t.CanVoiceSolo,
                voiceViews,
                t.SupportsPeaks,
                t.PeaksEnabled,
                t.IsPeakOnlyVoices);
        }).ToList();

    private void PublishSnapshot(bool force)
    {
        if (!force && _status == PlaybackStatus.Paused)
            return;

        long audibleFrame = GetAudibleFrame();
        if (_displayedVisualFrame is null && _visualQueue.Count > 0)
            _displayedVisualFrame = _visualQueue.Dequeue();
        while (_visualQueue.Count > 0 && _visualQueue.Peek().Frame <= audibleFrame)
            _displayedVisualFrame = _visualQueue.Dequeue();

        var vf = _displayedVisualFrame;
        bool hasTotal = vf?.HasTotal ?? false;
        double? totalSeconds = vf?.TotalSeconds;
        bool fading = vf?.Fading ?? false;
        ulong loops = vf?.CompletedLoops ?? 0;

        if (vf is null && _player is not null && _currentPlan is not null)
        {
            try
            {
                var pos = _player.GetPosition();
                hasTotal = pos.HasTotal;
                totalSeconds = pos.HasTotal ? (double)pos.TotalFrames / _sampleRate : null;
                fading = pos.Fading;
                loops = pos.CompletedLoops;
            }
            catch
            {
                // Keep defaults on shutdown race
            }
        }

        float pLDb = vf?.MasterPeakLDb ?? -90f;
        float pRDb = vf?.MasterPeakRDb ?? -90f;
        float hLDb = vf?.MasterPeakHoldLDb ?? -90f;
        float hRDb = vf?.MasterPeakHoldRDb ?? -90f;
        float rLDb = vf?.MasterRmsLDb ?? -90f;
        float rRDb = vf?.MasterRmsRDb ?? -90f;
        bool clipped = vf?.Clipped ?? false;
        double mLufs = vf?.MomentaryLufs ?? double.NegativeInfinity;
        double sLufs = vf?.ShortTermLufs ?? double.NegativeInfinity;
        double iLufs = vf?.IntegratedLufs ?? double.NegativeInfinity;
        double tpDb = vf?.TruePeakDb ?? -180.0;
        float[] specDb = vf?.SpectrumDb ?? CreateSilentSpectrum();
        float[] specHoldDb = vf?.SpectrumPeakHoldDb ?? CreateSilentSpectrum();
        float[] waveL = vf?.WaveformLeft ?? new float[AudioDspPipeline.WaveformLength];
        float[] waveR = vf?.WaveformRight ?? new float[AudioDspPipeline.WaveformLength];

        var chipViews = vf is not null
            ? OverlayLiveControls(vf.Chips)
            : CaptureChipViews();

        var format = _currentFormatInfo?.Format ?? VgmPlayerFormat.Vgm;
        uint formatVersion = _currentFormatInfo?.FormatVersion ?? 0;
        bool supportsSubsongs = _currentProgramInfo is not null && _currentProgramInfo.Last > _currentProgramInfo.First;
        int activeSubsong = _currentProgramInfo is not null ? (int)_currentProgramInfo.Selected : -1;

        bool hasOwnTitle = !string.IsNullOrWhiteSpace(_currentSongTitle) ||
                           (_currentInfo is not null && (!string.IsNullOrWhiteSpace(_currentInfo.TitleJp) || !string.IsNullOrWhiteSpace(_currentInfo.TitleEn)));
        string title = _currentInfo is not null
            ? (AppLanguage.IsJapanese
                ? FirstNonEmpty(_currentSongTitle, _currentInfo.TitleJp, _currentInfo.TitleEn, _currentFallbackGame, Path.GetFileNameWithoutExtension(_currentSettings?.FilePath ?? ""))
                : FirstNonEmpty(_currentSongTitle, _currentInfo.TitleEn, _currentInfo.TitleJp, _currentFallbackGame, Path.GetFileNameWithoutExtension(_currentSettings?.FilePath ?? "")))
            : string.Empty;
        if (!string.IsNullOrEmpty(title) && supportsSubsongs && activeSubsong >= 0 && !hasOwnTitle)
            title = $"{title} #{activeSubsong + 1}";

        string game = _currentInfo is not null
            ? (AppLanguage.IsJapanese
                ? FirstNonEmpty(_currentInfo.GameJp, _currentInfo.GameEn, _currentFallbackGame, !string.IsNullOrWhiteSpace(_currentSongTitle) ? FirstNonEmpty(_currentInfo.TitleJp, _currentInfo.TitleEn) : string.Empty)
                : FirstNonEmpty(_currentInfo.GameEn, _currentInfo.GameJp, _currentFallbackGame, !string.IsNullOrWhiteSpace(_currentSongTitle) ? FirstNonEmpty(_currentInfo.TitleEn, _currentInfo.TitleJp) : string.Empty))
            : string.Empty;
        string author = _currentInfo is not null
            ? (AppLanguage.IsJapanese
                ? FirstNonEmpty(_currentSongArtist, _currentInfo.AuthorJp, _currentInfo.AuthorEn, _currentFallbackAuthor)
                : FirstNonEmpty(_currentSongArtist, _currentInfo.AuthorEn, _currentInfo.AuthorJp, _currentFallbackAuthor))
            : string.Empty;

        var snap = new VisualizerSnapshot(
            _status,
            _currentSettings?.FilePath,
            title,
            game,
            author,
            _sampleRate,
            GetAudiblePositionSeconds(),
            totalSeconds,
            hasTotal,
            fading,
            loops,
            pLDb,
            pRDb,
            hLDb,
            hRDb,
            rLDb,
            rRDb,
            clipped,
            mLufs,
            sLufs,
            iLufs,
            tpDb,
            _dsp.AppliedLoudnessGainDb,
            _dsp.EffectivePreampDb,
            specDb,
            specHoldDb,
            waveL,
            waveR,
            chipViews,
            _warnings,
            _lastError,
            _chipTapPoint,
            format,
            formatVersion,
            activeSubsong,
            _currentProgramInfo?.First ?? 0,
            _currentProgramInfo?.Last ?? 0,
            _currentProgramInfo?.HasCount ?? false,
            _currentProgramInfo?.Count ?? 1,
            supportsSubsongs);

        lock (_snapshotLock)
            _snapshot = snap;
    }

    private List<ChipTrackView> OverlayLiveControls(IReadOnlyList<ChipTrackView> capturedChips)
    {
        var result = new List<ChipTrackView>(capturedChips.Count);
        foreach (var cv in capturedChips)
        {
            var live = _tracks.FirstOrDefault(t => t.Key == cv.Key);
            if (live is null)
            {
                result.Add(cv);
                continue;
            }

            IReadOnlyList<ChipVoiceView>? voices = cv.Voices;
            if (voices is not null && voices.Count > 0)
            {
                var updatedVoices = new List<ChipVoiceView>(voices.Count);
                foreach (var v in voices)
                {
                    var lv = live.Voices.FirstOrDefault(x => x.Id == v.Id);
                    bool mute = lv?.Mute ?? v.Mute;
                    bool solo = lv?.Solo ?? v.Solo;
                    if (!live.PeaksEnabled && v.SupportsPeak)
                    {
                        updatedVoices.Add(v with
                        {
                            Mute = mute,
                            Solo = solo,
                            PeakState = VgmPeakState.Disabled,
                            PeakLinear = 0f,
                            PeakDisplayLinear = 0f,
                            PeakLeftLinear = 0f,
                            PeakRightLinear = 0f,
                            PeakHasStereo = false,
                            PeakClipped = false,
                        });
                    }
                    else
                    {
                        updatedVoices.Add(v with { Mute = mute, Solo = solo });
                    }
                }
                voices = updatedVoices;
            }

            result.Add(cv with
            {
                Gain = live.Gain,
                Mute = live.Mute,
                Solo = live.Solo,
                PeaksEnabled = live.PeaksEnabled,
                Voices = voices,
            });
        }
        return result;
    }

    private static float[] CreateSilentSpectrum()
    {
        var spec = new float[FftAnalyzer.DisplayBins];
        Array.Fill(spec, -90f);
        return spec;
    }

    private static string FirstNonEmpty(params string[] values)
        => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? string.Empty;

    private static string ReadNullTerminatedUtf8(ReadOnlySpan<byte> span)
    {
        int nul = span.IndexOf((byte)0);
        var slice = nul >= 0 ? span[..nul] : span;
        return System.Text.Encoding.UTF8.GetString(slice).Trim();
    }

    private static VisualizerSnapshot CreateEmptySnapshot()
    {
        var spec = new float[FftAnalyzer.DisplayBins];
        Array.Fill(spec, -90f);
        return new VisualizerSnapshot(
            PlaybackStatus.Stopped, null, string.Empty, string.Empty, string.Empty, 48000,
            0, null, false, false, 0,
            -90f, -90f, -90f, -90f, -90f, -90f, false,
            double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity, -180.0,
            0.0, 0.0,
            spec, (float[])spec.Clone(),
            new float[AudioDspPipeline.WaveformLength], new float[AudioDspPipeline.WaveformLength],
            [], [], null);
    }
}
