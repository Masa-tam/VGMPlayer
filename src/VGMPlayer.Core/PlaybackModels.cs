using System.Security.Cryptography;
using System.Text;
using VGMPlayer.Native;

namespace VGMPlayer.Core;

public enum LoopModeSetting
{
    Auto = 0,
    Repeats = 1,
    Unbounded = 2,
}

public enum PlaybackRepeatMode
{
    Sequential = 0,
    RepeatOne = 1,
    RepeatAll = 2,
    Shuffle = 3,
}

public enum PlaybackStatus
{
    Stopped = 0,
    Playing = 1,
    Paused = 2,
    Error = 3,
}

public enum LoudnessNormalizationMode
{
    Track = 0,
    Playlist = 1,
}

public sealed record BankSettings
{
    public string? OpnaRhythmPath { get; init; }
    public bool CheckOpnaCrc { get; init; }
    public uint OpnaCrc32 { get; init; }
    public string? Opl4RomPath { get; init; }
    public bool CheckOpl4Crc { get; init; }
    public uint Opl4Crc32 { get; init; }
    public string? OpllMelodyPath { get; init; }
    public string? OpllRhythmPath { get; init; }
    public string? OpllBankPath { get; init; }
    public string? Vrc7MelodyPath { get; init; }
    public uint MelodyMode { get; init; } // 0 = reference CRC, 1 = custom 120-byte melody
}

public sealed record ResolvedChipCoreVersion(
    uint ChipId,
    uint Variant,
    uint Instance,
    string CoreId,
    string Version,
    string Revision);

public sealed record TrackPlaybackSettings
{
    public required string FilePath { get; init; }
    public VgmPlayerFormat? Format { get; init; }
    public int Subsong { get; init; } = -1;
    public ulong? ProgramDurationMs { get; init; }
    public ulong? ProgramFadeMs { get; init; }
    public VgmParseMode ParseMode { get; init; } = VgmParseMode.Compat;
    public LoopModeSetting LoopMode { get; init; } = LoopModeSetting.Auto;
    public ulong Repeats { get; init; }
    public double FadeSeconds { get; init; } = 3.0;
    public uint SampleRate { get; init; } = 48000;
    public double TargetLufs { get; init; } = -18.0;
    public double? MeasuredLufs { get; init; }
    public BankSettings Banks { get; init; } = new();
    public IReadOnlyDictionary<VgmChipKey, string>? CoreChoices { get; init; }
    public IReadOnlyList<(uint ChipId, uint Variant, uint Instance)>? UsedChips { get; init; }
    public IReadOnlyList<ResolvedChipCoreVersion>? ResolvedCoreVersions { get; init; }
    public IReadOnlyDictionary<VgmChipKey, (double Gain, bool Mute, bool Solo)>? InitialChipControls { get; init; }

    public string ComputeAnalysisConfigHash()
    {
        bool checkAll = UsedChips is null;
        bool hasOpna = checkAll || UsedChips!.Any(c => c.ChipId == (uint)VgmChipId.Ym2608);
        bool hasOpl4 = checkAll || UsedChips!.Any(c => c.ChipId == (uint)VgmChipId.Ymf278b);
        bool hasYm2413 = checkAll || UsedChips!.Any(c => c.ChipId == (uint)VgmChipId.Ym2413 && c.Variant == 0);
        bool hasVrc7 = checkAll || UsedChips!.Any(c => c.ChipId == (uint)VgmChipId.Ym2413 && c.Variant == 1);

        var sb = new StringBuilder();
        sb.Append("v3|").Append((int)ParseMode).Append('|');
        if (Subsong >= 0)
            sb.Append($"sub:{Subsong}|");
        if (ProgramDurationMs.HasValue)
            sb.Append($"pdur:{ProgramDurationMs.Value}|");

        if (hasOpna)
        {
            sb.Append("opna:")
              .Append(Banks.OpnaRhythmPath ?? "").Append('|')
              .Append(Banks.CheckOpnaCrc ? Banks.OpnaCrc32.ToString("X8") : "").Append('|');
        }
        if (hasOpl4)
        {
            sb.Append("opl4:")
              .Append(Banks.Opl4RomPath ?? "").Append('|')
              .Append(Banks.CheckOpl4Crc ? Banks.Opl4Crc32.ToString("X8") : "").Append('|');
        }
        if (hasYm2413)
        {
            sb.Append("opll:")
              .Append(Banks.OpllMelodyPath ?? "").Append('|')
              .Append(Banks.OpllRhythmPath ?? "").Append('|')
              .Append(Banks.OpllBankPath ?? "").Append('|')
              .Append(Banks.MelodyMode).Append('|');
        }
        if (hasVrc7)
        {
            sb.Append("vrc7:")
              .Append(Banks.Vrc7MelodyPath ?? "").Append('|')
              .Append(Banks.MelodyMode).Append('|');
        }

        if (CoreChoices is not null)
        {
            foreach (var kv in CoreChoices.OrderBy(k => k.Key.Chip).ThenBy(k => k.Key.Instance))
            {
                bool applies = checkAll || (kv.Key.Instance == VgmConstants.AllInstances
                    ? UsedChips!.Any(c => c.ChipId == kv.Key.Chip)
                    : UsedChips!.Any(c => c.ChipId == kv.Key.Chip && c.Instance == kv.Key.Instance));
                if (applies)
                    sb.Append($"{kv.Key.Chip:X2}:{kv.Key.Instance}={kv.Value};");
            }
        }
        if (ResolvedCoreVersions is not null)
        {
            foreach (var c in ResolvedCoreVersions
                .OrderBy(x => x.ChipId)
                .ThenBy(x => x.Variant)
                .ThenBy(x => x.Instance))
            {
                sb.Append($"core:{c.ChipId:X2}/{c.Variant}:{c.Instance}={c.CoreId}@{c.Version}#{c.Revision};");
            }
        }
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash);
    }
}

public sealed record ResolvedPlaybackPlan(
    VgmOpenConfig OpenConfig,
    VgmLimitsConfig LimitsConfig,
    bool IsUnbounded,
    ulong EffectiveRepeats,
    double AppliedFadeSeconds,
    double? EstimatedTotalSeconds);

public static class LoopOptionsBuilder
{
    public static ResolvedPlaybackPlan Build(
        VgmInfo info,
        VgmHeaderLoopInfo headerLoop,
        TrackPlaybackSettings settings,
        VgmLimitsConfig baseLimits,
        VgmOpenConfig baseOptions)
    {
        var limits = new VgmLimitsConfig
        {
            Input = baseLimits.Input,
            Decoded = baseLimits.Decoded,
            Gd3 = baseLimits.Gd3,
            Banks = baseLimits.Banks,
            Memory = baseLimits.Memory,
            Commands = baseLimits.Commands,
            SameTick = baseLimits.SameTick,
            StreamWrites = baseLimits.StreamWrites,
        };

        var opts = new VgmOpenConfig
        {
            Rate = settings.SampleRate,
            Quality = VgmQuality.Sinc,
            MasterGain = 1.0,
        };

        bool hasLoop = info.LoopTicks > 0;
        double fadeSec = double.IsFinite(settings.FadeSeconds) && settings.FadeSeconds >= 0
            ? settings.FadeSeconds
            : 3.0;

        if (!hasLoop)
        {
            opts.LoopMode = VgmLoopMode.Repeat;
            opts.Repeats = 0;
            opts.LimitTicks = 0;
            opts.FadeSeconds = 0;
            return new ResolvedPlaybackPlan(opts, limits, false, 0, 0, info.Ticks / 44100.0);
        }

        if (settings.LoopMode == LoopModeSetting.Unbounded)
        {
            opts.LoopMode = VgmLoopMode.Unbounded;
            opts.LimitTicks = 0;
            opts.FadeSeconds = 0;
            limits.StreamWrites = ulong.MaxValue;
            return new ResolvedPlaybackPlan(opts, limits, true, 0, 0, null);
        }

        ulong repeats = settings.LoopMode == LoopModeSetting.Auto
            ? (ulong)headerLoop.AutoRepeats
            : settings.Repeats;

        ulong fadeTicks = (ulong)Math.Ceiling(fadeSec * 44100.0);

        ulong totalTicks = info.Ticks;
        if (repeats > 0 && info.LoopTicks > 0)
        {
            if (repeats > (ulong.MaxValue - totalTicks) / info.LoopTicks)
                throw new OverflowException("Calculated loop duration overflows 64-bit tick range.");
            totalTicks += repeats * info.LoopTicks;
        }
        if (fadeTicks > ulong.MaxValue - totalTicks)
            throw new OverflowException("Calculated fade duration overflows 64-bit tick range.");
        totalTicks += fadeTicks;

        // Per libvgmplay render.cpp, fade_seconds applies inside total_frames.
        // Using UNBOUNDED + explicit limit_ticks causes libvgmplay to wrap back to loop point
        // after `repeats` passes and fade out cleanly across the extra `fadeTicks`.
        opts.LoopMode = VgmLoopMode.Unbounded;
        opts.LimitTicks = totalTicks;
        opts.FadeSeconds = fadeSec;

        return new ResolvedPlaybackPlan(opts, limits, false, repeats, fadeSec, totalTicks / 44100.0);
    }
}

public sealed record OpenPlaybackResult(
    VgmFormatInfo FormatInfo,
    VgmInfo Info,
    VgmProgramInfo? ProgramInfo,
    ResolvedPlaybackPlan Plan,
    uint? ActiveSongId);

public static class ChiptuneTrackOpener
{
    public const ulong DefaultAnalysisDurationMs = 180_000;
    public const ulong MaxAnalysisDurationMs = 300_000;

    public static void SupplyProgramResources(VgmPlayerHandle player, string filePath)
    {
        string? baseDir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (string.IsNullOrEmpty(baseDir))
            baseDir = Environment.CurrentDirectory;
        string normalizedBase = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                                + Path.DirectorySeparatorChar;

        var attempted = new HashSet<string>(StringComparer.Ordinal);
        for (int pass = 0; pass < 64; pass++)
        {
            var prog = player.GetProgramInfo();
            if (prog.Missing == 0)
                return;

            var resources = player.GetResources();
            bool addedAny = false;
            var missingNames = new List<string>();

            foreach (var res in resources)
            {
                if (res.Supplied)
                    continue;

                if (string.IsNullOrWhiteSpace(res.Name) ||
                    res.Name.Contains(':') ||
                    Path.IsPathRooted(res.Name))
                {
                    throw new InvalidDataException(AppLanguage.T(
                        $"不正な依存リソース名です: {res.Name}",
                        $"Invalid dependent resource name: {res.Name}"));
                }

                string relPath = res.Name.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
                string[] segments = relPath.Split(Path.DirectorySeparatorChar, StringSplitOptions.None);
                if (segments.Any(s => s.Length == 0 || s == "." || s == ".."))
                {
                    throw new InvalidDataException(AppLanguage.T(
                        $"不正な依存リソースパスです: {res.Name}",
                        $"Invalid dependent resource path: {res.Name}"));
                }

                string fullCandidate = Path.GetFullPath(Path.Combine(baseDir, relPath));
                if (!fullCandidate.StartsWith(normalizedBase, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(AppLanguage.T(
                        $"依存リソースが元ファイルのディレクトリ外を参照しています: {res.Name}",
                        $"Dependent resource escapes the source directory: {res.Name}"));
                }

                if (!File.Exists(fullCandidate))
                {
                    missingNames.Add(res.Name);
                    continue;
                }

                if (!attempted.Add(res.Name))
                    continue;

                byte[] resBytes = File.ReadAllBytes(fullCandidate);
                player.AddResource(res.Name, resBytes);
                addedAny = true;
            }

            if (missingNames.Count > 0 && !addedAny)
            {
                string joined = string.Join(", ", missingNames);
                throw new FileNotFoundException(AppLanguage.T(
                    $"必要な依存ファイルが見つかりません（{joined}）。元ファイルと同じ相対位置に配置してください。",
                    $"Required dependent file(s) not found ({joined}). Place them alongside the source file."));
            }

            if (!addedAny)
                break;
        }
    }

    public static OpenPlaybackResult OpenForPlayback(
        VgmPlayerHandle player,
        ReadOnlySpan<byte> fileBytes,
        TrackPlaybackSettings settings,
        VgmLimitsConfig baseLimits,
        VgmOpenConfig baseOptions)
    {
        var formatInfo = player.GetFormatInfo();
        var info = player.GetInfo();

        if (!formatInfo.Format.IsProgramFormat())
        {
            var headerLoop = formatInfo.Format == VgmPlayerFormat.Vgm
                ? VgmHeaderReader.ReadLoopInfo(fileBytes)
                : new VgmHeaderLoopInfo(0, 0, 0, 0);
            var plan = LoopOptionsBuilder.Build(info, headerLoop, settings, baseLimits, baseOptions);
            ExternalBankLoader.ApplyCoreChoices(player, settings.CoreChoices);
            ExternalBankLoader.OpenWithBanks(player, plan.OpenConfig, settings.Banks);
            return new OpenPlaybackResult(formatInfo, info, null, plan, null);
        }

        SupplyProgramResources(player, settings.FilePath);
        var initialProg = player.GetProgramInfo();
        uint activeSong = settings.Subsong >= 0 ? (uint)settings.Subsong : initialProg.Initial;

        var opts = new VgmOpenConfig
        {
            Rate = settings.SampleRate,
            Quality = VgmQuality.Sinc,
            MasterGain = 1.0,
            FadeSeconds = 0.0,
            LoopMode = settings.LoopMode == LoopModeSetting.Unbounded ? VgmLoopMode.Unbounded : VgmLoopMode.Auto,
            LimitTicks = 0,
        };

        ApplyProgramCoreChoicesAndBanks(player, opts, settings);

        var progOpts = new VgmProgramOpenConfig
        {
            SongId = activeSong,
        };
        if (settings.LoopMode != LoopModeSetting.Unbounded)
        {
            if (settings.ProgramDurationMs.HasValue)
                progOpts.DurationMs = settings.ProgramDurationMs.Value;
            if (settings.ProgramFadeMs.HasValue)
                progOpts.FadeMs = settings.ProgramFadeMs.Value;
        }

        player.OpenProgram(opts, progOpts);

        var afterProg = player.GetProgramInfo();
        var pos = player.GetPosition();
        double? totalSec = pos.HasTotal && pos.Rate > 0 ? (double)pos.TotalFrames / pos.Rate : null;
        var resolvedPlan = new ResolvedPlaybackPlan(
            opts,
            baseLimits,
            IsUnbounded: afterProg.Unbounded || !pos.HasTotal,
            EffectiveRepeats: 0,
            AppliedFadeSeconds: afterProg.FadeMs / 1000.0,
            EstimatedTotalSeconds: totalSec);

        return new OpenPlaybackResult(formatInfo, info, afterProg, resolvedPlan, afterProg.Selected);
    }

    public static ulong OpenForAnalysis(
        VgmPlayerHandle player,
        TrackPlaybackSettings settings,
        uint analysisRate)
    {
        var formatInfo = player.GetFormatInfo();
        var info = player.GetInfo();

        if (!formatInfo.Format.IsProgramFormat())
        {
            ExternalBankLoader.ApplyCoreChoices(player, settings.CoreChoices);
            var opts = new VgmOpenConfig
            {
                Rate = analysisRate,
                LoopMode = VgmLoopMode.Repeat,
                Quality = VgmQuality.Linear,
                Repeats = 0,
                LimitTicks = 0,
                FadeSeconds = 0,
                MasterGain = 1.0,
            };
            ExternalBankLoader.OpenWithBanks(player, opts, settings.Banks);
            return info.Ticks;
        }

        SupplyProgramResources(player, settings.FilePath);
        var initialProg = player.GetProgramInfo();
        uint activeSong = settings.Subsong >= 0 ? (uint)settings.Subsong : initialProg.Initial;

        ulong durationMs = settings.ProgramDurationMs ?? 0;
        if (durationMs == 0 && player.TryGetSongInfo(activeSong, out var songInfo) && songInfo.DurationMs > 0)
            durationMs = songInfo.DurationMs;
        if (durationMs == 0 && initialProg.DurationMs > 0)
            durationMs = initialProg.DurationMs;
        if (durationMs == 0)
            durationMs = DefaultAnalysisDurationMs;
        if (durationMs > MaxAnalysisDurationMs)
            durationMs = MaxAnalysisDurationMs;

        var progOpts = new VgmProgramOpenConfig
        {
            SongId = activeSong,
            DurationMs = durationMs,
            FadeMs = 0,
        };

        var openOpts = new VgmOpenConfig
        {
            Rate = analysisRate,
            LoopMode = VgmLoopMode.Auto,
            Quality = VgmQuality.Linear,
            Repeats = 0,
            LimitTicks = 0,
            FadeSeconds = 0,
            MasterGain = 1.0,
        };

        ApplyProgramCoreChoicesAndBanks(player, openOpts, settings);
        player.OpenProgram(openOpts, progOpts);

        return info.Ticks > 0 ? info.Ticks : (ulong)Math.Round(durationMs * 44.1);
    }

    private static void ApplyProgramCoreChoicesAndBanks(
        VgmPlayerHandle player,
        VgmOpenConfig opts,
        TrackPlaybackSettings settings)
    {
        if (settings.CoreChoices is not null && settings.CoreChoices.Count > 0)
        {
            var chips = player.GetChips();
            var catalog = VgmStandardCoreCatalog.GetStandardCores();
            foreach (var (key, coreId) in settings.CoreChoices)
            {
                if (string.IsNullOrWhiteSpace(coreId))
                    continue;
                bool hasMatchingChip = key.Instance == VgmConstants.AllInstances
                    ? chips.Any(c => c.Key.Chip == key.Chip)
                    : chips.Any(c => c.Key == key);
                if (!hasMatchingChip)
                    continue;
                // Only apply core choices for chips that have registered standard cores (skips S-DSP, PS1 SPU, etc.)
                if (catalog.Any(c => c.Chip == key.Chip && c.Id == coreId))
                    player.Choose(key, coreId, fromConfig: true);
            }
        }

        try
        {
            ExternalBankLoader.ApplyTo(player, opts, settings.Banks);
        }
        catch (VgmPlayerException ex) when (ex.Status == VgmStatus.Unsupported)
        {
            // Program formats without bank support ignore required_bank query.
        }
    }
}

public static class ExternalBankLoader
{
    public const int Opl4RomBytes = 2 * 1024 * 1024;

    public static void OpenWithBanks(VgmPlayerHandle player, VgmOpenConfig opts, BankSettings banks)
    {
        ApplyTo(player, opts, banks);

        bool hasOpl4 = player.GetChips().Any(c => c.Key.ChipId == VgmChipId.Ymf278b);
        if (hasOpl4 && !string.IsNullOrWhiteSpace(banks.Opl4RomPath))
        {
            byte[] rom = ReadExactFile(banks.Opl4RomPath, Opl4RomBytes, AppLanguage.T("YMF278B (OPL4) 波形 ROM", "YMF278B (OPL4) Wave ROM"));
            if (banks.CheckOpl4Crc)
            {
                uint actualCrc = ComputeCrc32(rom);
                if (actualCrc != banks.Opl4Crc32)
                    throw new InvalidDataException(
                        AppLanguage.T(
                            $"YMF278B (OPL4) 波形 ROM の CRC32 が一致しません（期待: {banks.Opl4Crc32:X8}、実際: {actualCrc:X8}）。",
                            $"YMF278B (OPL4) Wave ROM CRC32 mismatch (expected: {banks.Opl4Crc32:X8}, actual: {actualCrc:X8})."));
            }

            try
            {
                player.OpenWithOpl4Rom(opts, rom, banks.CheckOpl4Crc ? banks.Opl4Crc32 : null);
                return;
            }
            catch (VgmPlayerException ex) when (ex.Status == VgmStatus.InvalidArgument && IsEmbeddedOpl4RomConflict(ex))
            {
                // Song already embeds its own 0x84 OPL4 ROM block; fall back cleanly to embedded ROM.
                player.Open(opts);
                return;
            }
        }

        player.Open(opts);
    }

    private static bool IsEmbeddedOpl4RomConflict(VgmPlayerException ex)
    {
        string msg = ex.Diagnostic?.Message ?? ex.Message;
        return msg.Contains("0x84", StringComparison.OrdinalIgnoreCase)
               || msg.Contains("embedded", StringComparison.OrdinalIgnoreCase)
               || msg.Contains("already", StringComparison.OrdinalIgnoreCase);
    }

    public static void ApplyTo(VgmPlayerHandle player, VgmOpenConfig opts, BankSettings banks)
    {
        var chips = player.GetChips();
        bool hasOpna = chips.Any(c => c.Key.ChipId == VgmChipId.Ym2608);

        if (hasOpna && !string.IsNullOrWhiteSpace(banks.OpnaRhythmPath))
        {
            byte[] rom = ReadExactFile(banks.OpnaRhythmPath, 8192, AppLanguage.T("OPNA リズム ROM", "OPNA Rhythm ROM"));
            opts.OpnaRhythm = rom;
            if (banks.CheckOpnaCrc)
            {
                opts.CheckCrc = true;
                opts.OpnaCrc32 = banks.OpnaCrc32;
            }
        }

        var requiredBank = player.GetRequiredBank();
        if (requiredBank == VgmBankKind.Ym2413)
        {
            if (!string.IsNullOrWhiteSpace(banks.OpllBankPath))
            {
                opts.OpllBank = ReadExactFile(banks.OpllBankPath, 144, AppLanguage.T("YM2413 一体音色バンク", "YM2413 Combined Instrument Bank"));
                opts.MelodyMode = 0;
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(banks.OpllMelodyPath))
                {
                    opts.OpllMelody = ReadExactFile(banks.OpllMelodyPath, 120, AppLanguage.T("YM2413 旋律音色", "YM2413 Melody Bank"));
                    opts.MelodyMode = banks.MelodyMode;
                }
                if (!string.IsNullOrWhiteSpace(banks.OpllRhythmPath))
                {
                    opts.OpllRhythm = ReadExactFile(banks.OpllRhythmPath, 24, AppLanguage.T("YM2413 リズム音色", "YM2413 Rhythm Bank"));
                }
            }
        }
        else if (requiredBank == VgmBankKind.Vrc7)
        {
            if (!string.IsNullOrWhiteSpace(banks.Vrc7MelodyPath))
            {
                opts.Vrc7Melody = ReadExactFile(banks.Vrc7MelodyPath, 120, AppLanguage.T("VRC7 旋律音色", "VRC7 Melody Bank"));
                opts.MelodyMode = banks.MelodyMode;
            }
        }
    }

    public static void ApplyCoreChoices(VgmPlayerHandle player, IReadOnlyDictionary<VgmChipKey, string>? choices)
    {
        if (choices is null || choices.Count == 0)
            return;

        var chips = player.GetChips();
        foreach (var (key, coreId) in choices)
        {
            if (string.IsNullOrWhiteSpace(coreId))
                continue;

            bool matches = key.Instance == VgmConstants.AllInstances
                ? chips.Any(c => c.Key.Chip == key.Chip)
                : chips.Any(c => c.Key == key);
            if (matches)
                player.Choose(key, coreId, fromConfig: true);
        }
    }

    private static byte[] ReadExactFile(string path, int expectedBytes, string label)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException(
                AppLanguage.T($"{label}ファイルが見つかりません: {path}", $"{label} file not found: {path}"),
                path);

        byte[] data = File.ReadAllBytes(path);
        if (data.Length != expectedBytes)
            throw new InvalidDataException(
                AppLanguage.T(
                    $"{label}のサイズが不正です（期待: {expectedBytes} バイト、実際: {data.Length} バイト）: {path}",
                    $"Invalid {label} file size (expected: {expectedBytes} bytes, actual: {data.Length} bytes): {path}"));

        return data;
    }

    public static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }
}

public sealed record AudioDeviceInfo(string Id, string Name, bool IsDefault);

public interface IAudioOutput : IDisposable
{
    int LatencyMs { get; }
    void Start(PcmRingBuffer buffer, uint sampleRate, string? deviceId, int latencyMs);
    void Stop();
    void Pause();
    void Resume();
}

public sealed record ChipVoiceView(
    uint Id,
    string Name,
    VgmVoiceKind Kind,
    bool CanMute,
    bool CanState,
    bool Mute,
    bool Solo,
    bool HasActive,
    bool Active,
    bool HasKeyOn,
    bool KeyOn,
    bool HasFrequency,
    double FrequencyHz,
    bool HasLevel,
    uint Level,
    bool HasInstrument,
    uint Instrument,
    bool HasPan,
    uint PanMask,
    bool HasNote = false,
    uint MidiNote = 0,
    int Octave = 0,
    string NoteName = "",
    double Cents = 0.0,
    bool IsPcmVoice = false,
    double PcmSpeed = 0.0,
    string? PcmCacheKey = null,
    VgmSampleKey? PcmSampleKey = null,
    ulong PcmRelStart = 0,
    bool PcmHasLoop = false,
    ulong PcmRelLoop = 0,
    VgmPcmSource? PcmPitchSource = null,
    bool IsPcmManualPitch = false,
    double? PcmPeriodicity = null,
    ulong SamplePosition = 0,
    bool HasSamplePosition = false,
    bool IsPeakOnly = false,
    bool SupportsPeak = false,
    VgmPeakPath PeakPath = VgmPeakPath.Direct,
    VgmPeakState PeakState = VgmPeakState.Disabled,
    float PeakLinear = 0f,
    float PeakDisplayLinear = 0f,
    float PeakLeftLinear = 0f,
    float PeakRightLinear = 0f,
    bool PeakHasStereo = false,
    bool PeakClipped = false);

public sealed record ChipTrackView(
    VgmChipKey Key,
    string DisplayName,
    string CoreId,
    string CoreVersion,
    ulong ClockHz,
    double Gain,
    bool Mute,
    bool Solo,
    float PeakLeftDb,
    float PeakRightDb,
    float RmsLeftDb,
    float RmsRightDb,
    uint Channels = 2,
    ulong RateNum = 48000,
    ulong RateDen = 1,
    VgmSelection Selection = VgmSelection.Default,
    float PeakHoldLeftDb = -90f,
    float PeakHoldRightDb = -90f,
    bool Clipped = false,
    float[]? WaveformLeft = null,
    float[]? WaveformRight = null,
    float RegisterActivity = 0f,
    float StreamActivity = 0f,
    bool SupportsVoices = false,
    bool CanVoiceSolo = false,
    IReadOnlyList<ChipVoiceView>? Voices = null,
    bool SupportsPeaks = false,
    bool PeaksEnabled = false,
    bool IsPeakOnlyVoices = false);

public sealed record VisualizerSnapshot(
    PlaybackStatus Status,
    string? CurrentFilePath,
    string Title,
    string Game,
    string Author,
    uint SampleRate,
    double PositionSeconds,
    double? TotalSeconds,
    bool HasTotal,
    bool Fading,
    ulong CompletedLoops,
    float MasterPeakLeftDb,
    float MasterPeakRightDb,
    float MasterPeakHoldLeftDb,
    float MasterPeakHoldRightDb,
    float MasterRmsLeftDb,
    float MasterRmsRightDb,
    bool Clipped,
    double MomentaryLufs,
    double ShortTermLufs,
    double IntegratedLufs,
    double TruePeakDb,
    double AppliedLoudnessGainDb,
    double EffectivePreampDb,
    float[] SpectrumDb,
    float[] SpectrumPeakHoldDb,
    float[] WaveformLeft,
    float[] WaveformRight,
    IReadOnlyList<ChipTrackView> Chips,
    IReadOnlyList<VgmDiagnosticInfo> Warnings,
    string? LastErrorMessage,
    VgmTapPoint ChipTapPoint = VgmTapPoint.After,
    VgmPlayerFormat Format = VgmPlayerFormat.Vgm,
    uint FormatVersion = 0,
    int ActiveSubsong = -1,
    uint SubsongFirst = 0,
    uint SubsongLast = 0,
    bool HasSubsongCount = false,
    uint SubsongCount = 1,
    bool SupportsSubsongs = false);
