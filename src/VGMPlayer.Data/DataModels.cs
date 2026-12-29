using VGMPlayer.Core;
using VGMPlayer.Native;

namespace VGMPlayer.Data;

public sealed class AppSettings
{
    public string? AudioDeviceId { get; set; }
    public uint SampleRate { get; set; } = 48000;
    public int BufferLatencyMs { get; set; } = 100;
    public float MasterVolume { get; set; } = 0.85f;
    public bool LoudnessEnabled { get; set; } = true;
    public LoudnessNormalizationMode LoudnessMode { get; set; } = LoudnessNormalizationMode.Track;
    public double TargetLufs { get; set; } = -18.0;
    public double MaxBoostDb { get; set; } = 12.0;
    public LoopModeSetting DefaultLoopMode { get; set; } = LoopModeSetting.Auto;
    public ulong DefaultRepeats { get; set; }
    public double DefaultFadeSeconds { get; set; } = 3.0;
    public VgmParseMode DefaultParseMode { get; set; } = VgmParseMode.Compat;
    public PlaybackRepeatMode RepeatMode { get; set; } = PlaybackRepeatMode.Sequential;
    public string Theme { get; set; } = "Dark";
    public string UiLanguage { get; set; } = "Auto";
    public bool MinimizeToTrayOnClose { get; set; }
    public bool PcmPitchEstimationEnabled { get; set; }
    public bool ChipMixerShowWaveform { get; set; } = true;
    public bool ChipMixerShowKeyboard { get; set; } = true;
    public VgmTapPoint ChipMixerTapPoint { get; set; } = VgmTapPoint.After;
    public string ActiveEqPresetName { get; set; } = "Flat";
    public bool EqEnabled { get; set; }
    public double EqPreampDb { get; set; }
    public bool EqAutoPreamp { get; set; } = true;
    public double[] EqBandsDb { get; set; } = new double[BiquadEq15.BandCount];
    public BankSettings Banks { get; set; } = new();
    public Dictionary<string, string> CoreChoices { get; set; } = new();

    public AppSettings Clone() => new()
    {
        AudioDeviceId = AudioDeviceId,
        SampleRate = SampleRate,
        BufferLatencyMs = BufferLatencyMs,
        MasterVolume = MasterVolume,
        LoudnessEnabled = LoudnessEnabled,
        LoudnessMode = LoudnessMode,
        TargetLufs = TargetLufs,
        MaxBoostDb = MaxBoostDb,
        DefaultLoopMode = DefaultLoopMode,
        DefaultRepeats = DefaultRepeats,
        DefaultFadeSeconds = DefaultFadeSeconds,
        DefaultParseMode = DefaultParseMode,
        RepeatMode = RepeatMode,
        Theme = Theme,
        UiLanguage = UiLanguage,
        MinimizeToTrayOnClose = MinimizeToTrayOnClose,
        PcmPitchEstimationEnabled = PcmPitchEstimationEnabled,
        ChipMixerShowWaveform = ChipMixerShowWaveform,
        ChipMixerShowKeyboard = ChipMixerShowKeyboard,
        ChipMixerTapPoint = ChipMixerTapPoint,
        ActiveEqPresetName = ActiveEqPresetName,
        EqEnabled = EqEnabled,
        EqPreampDb = EqPreampDb,
        EqAutoPreamp = EqAutoPreamp,
        EqBandsDb = EqBandsDb.Length == BiquadEq15.BandCount ? (double[])EqBandsDb.Clone() : new double[BiquadEq15.BandCount],
        Banks = Banks with { },
        CoreChoices = new Dictionary<string, string>(CoreChoices),
    };

    public EqConfiguration ToEqConfiguration() => new(
        EqEnabled,
        EqPreampDb,
        EqAutoPreamp,
        EqBandsDb.Length == BiquadEq15.BandCount ? (double[])EqBandsDb.Clone() : new double[BiquadEq15.BandCount]);

    public IReadOnlyDictionary<VgmChipKey, string> ToChipKeyChoices()
        => ParseChipKeyChoices(CoreChoices);

    public static Dictionary<VgmChipKey, string> ParseChipKeyChoices(IReadOnlyDictionary<string, string>? raw)
    {
        var result = new Dictionary<VgmChipKey, string>();
        if (raw is null)
            return result;

        foreach (var (key, val) in raw)
        {
            if (string.IsNullOrWhiteSpace(val))
                continue;
            var parts = key.Split(':');
            if (parts.Length == 2 &&
                uint.TryParse(parts[0], System.Globalization.NumberStyles.HexNumber, null, out uint chip) &&
                uint.TryParse(parts[1], out uint inst))
            {
                result[new VgmChipKey(chip, inst)] = val;
            }
        }
        return result;
    }

    public static string FormatChipKey(VgmChipKey key) => $"{key.Chip:X2}:{key.Instance}";
}

public sealed record TrackChipRecord(
    uint ChipId,
    uint Variant,
    uint Instance,
    ulong ClockHz,
    ulong RequiredCaps)
{
    public string DisplayName => VgmChipNames.GetDisplayName(ChipId, Variant);
}

public sealed record TrackAnalysisRecord(
    long TrackId,
    string ConfigHash,
    double IntegratedLufs,
    double TruePeakDb,
    double SamplePeakDb,
    ulong MeasuredTicks,
    string AnalyzedAt,
    string CoresJson = "");

public sealed record ChipMixerControlOverride(
    double Gain = 1.0,
    bool Mute = false,
    bool Solo = false);

public sealed class TrackOverrideRecord
{
    public long TrackId { get; set; }
    public LoopModeSetting? LoopMode { get; set; }
    public ulong? Repeats { get; set; }
    public double? FadeSeconds { get; set; }
    public double? DurationSeconds { get; set; }
    public double? TargetLufs { get; set; }
    public VgmParseMode? ParseMode { get; set; }
    public Dictionary<string, string>? CoreChoices { get; set; }
    public Dictionary<string, ChipMixerControlOverride>? ChipControls { get; set; }
    public string? OpnaRhythmPath { get; set; }
    public bool? CheckOpnaCrc { get; set; }
    public uint? OpnaCrc32 { get; set; }
    public string? Opl4RomPath { get; set; }
    public bool? CheckOpl4Crc { get; set; }
    public uint? Opl4Crc32 { get; set; }
    public string? OpllMelodyPath { get; set; }
    public string? OpllRhythmPath { get; set; }
    public string? OpllBankPath { get; set; }
    public string? Vrc7MelodyPath { get; set; }
    public uint? MelodyMode { get; set; }
}

public sealed class TrackRecord
{
    public long Id { get; set; }
    public long? PlaylistItemId { get; set; }
    public required string Path { get; set; }
    public long FileSize { get; set; }
    public string MtimeUtc { get; set; } = string.Empty;
    public VgmPlayerFormat Format { get; set; } = VgmPlayerFormat.Vgm;
    public int Subsong { get; set; } = -1;
    public uint SongCount { get; set; } = 1;
    public uint DefaultSong { get; set; }
    public uint FirstSong { get; set; }
    public uint LastSong { get; set; }
    public ulong DurationMs { get; set; }
    public ulong FadeMs { get; set; }
    public uint VgmVersion { get; set; }
    public ulong Ticks { get; set; }
    public ulong LoopTicks { get; set; }
    public string TitleEn { get; set; } = string.Empty;
    public string TitleJp { get; set; } = string.Empty;
    public string GameEn { get; set; } = string.Empty;
    public string GameJp { get; set; } = string.Empty;
    public string SystemEn { get; set; } = string.Empty;
    public string SystemJp { get; set; } = string.Empty;
    public string AuthorEn { get; set; } = string.Empty;
    public string AuthorJp { get; set; } = string.Empty;
    public string ReleaseDate { get; set; } = string.Empty;
    public string Creator { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public int WarningCount { get; set; }
    public string Status { get; set; } = "Ok";
    public string AddedAt { get; set; } = string.Empty;

    public List<TrackChipRecord> Chips { get; set; } = [];
    public TrackAnalysisRecord? Analysis { get; set; }
    public bool AnalysisStale { get; set; }
    public TrackOverrideRecord? Override { get; set; }

    public bool IsMissing => !File.Exists(Path);
    public bool HasOpna => Chips.Any(c => c.ChipId == (uint)VgmChipId.Ym2608);
    public bool HasLoop => LoopTicks > 0;
    public bool HasDualChip => Chips.Any(c => c.Instance >= 1);
    public bool IsProgramFormat => Format.IsProgramFormat();
    public bool HasMultipleSongs => IsProgramFormat && (LastSong > FirstSong || SongCount > 1);
    public string FormatShortName => Format.GetShortName();

    public string FormatText
    {
        get
        {
            string label = new VgmFormatInfo(Format, VgmVersion).FormatLabel;
            if (Subsong >= 0)
                return $"{label} #{Subsong + 1}";
            if (IsProgramFormat && SongCount > 1)
                return $"{label} ({SongCount} songs)";
            if (IsProgramFormat && SongCount == 0 && LastSong > FirstSong)
                return $"{label} ({FirstSong + 1}-{LastSong + 1})";
            return label;
        }
    }

    public string DisplayTitle
    {
        get
        {
            string fallback = System.IO.Path.GetFileNameWithoutExtension(Path);
            string baseTitle = AppLanguage.IsJapanese
                ? FirstNonEmpty(TitleJp, TitleEn, GameJp, GameEn, fallback)
                : FirstNonEmpty(TitleEn, TitleJp, GameEn, GameJp, fallback);
            bool hasOwnTitle = !string.IsNullOrWhiteSpace(TitleJp) || !string.IsNullOrWhiteSpace(TitleEn);
            if (Subsong >= 0 && !hasOwnTitle)
                return $"{baseTitle} #{Subsong + 1}";
            return baseTitle;
        }
    }
    public string DisplayGame => AppLanguage.IsJapanese
        ? FirstNonEmpty(GameJp, GameEn)
        : FirstNonEmpty(GameEn, GameJp);
    public string DisplayAuthor => AppLanguage.IsJapanese
        ? FirstNonEmpty(AuthorJp, AuthorEn)
        : FirstNonEmpty(AuthorEn, AuthorJp);
    public string DisplaySystem => AppLanguage.IsJapanese
        ? FirstNonEmpty(SystemJp, SystemEn)
        : FirstNonEmpty(SystemEn, SystemJp);
    public string VgmVersionText => new VgmFormatInfo(Format, VgmVersion).FormatLabel;

    public string DurationText
    {
        get
        {
            double sec = Ticks / 44100.0;
            var ts = TimeSpan.FromSeconds(sec);
            string baseStr = ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"m\:ss");
            return HasLoop ? $"{baseStr} ↻" : baseStr;
        }
    }

    public string ChipsSummary
    {
        get
        {
            if (Chips.Count == 0)
                return "-";
            var grouped = Chips
                .GroupBy(c => (c.ChipId, c.Variant))
                .Select(g => g.Count() > 1 ? $"{VgmChipNames.GetDisplayName(g.Key.ChipId, g.Key.Variant)}×{g.Count()}" : VgmChipNames.GetDisplayName(g.Key.ChipId, g.Key.Variant));
            return string.Join(", ", grouped);
        }
    }

    public string LufsText => Analysis is not null && double.IsFinite(Analysis.IntegratedLufs)
        ? (AnalysisStale ? $"{Analysis.IntegratedLufs:F1}*" : $"{Analysis.IntegratedLufs:F1}")
        : AppLanguage.T("未解析", "Pending");

    public string AnalyzedCoresSummary
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Analysis?.CoresJson))
                return string.Empty;

            try
            {
                var cores = System.Text.Json.JsonSerializer.Deserialize<List<ResolvedChipCoreVersion>>(
                    Analysis.CoresJson,
                    new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
                if (cores is null || cores.Count == 0)
                    return string.Empty;
                return string.Join(", ", cores
                    .Select(c => $"{c.CoreId} v{c.Version}")
                    .Distinct(StringComparer.Ordinal));
            }
            catch
            {
                return string.Empty;
            }
        }
    }

    public string StatusBadge
    {
        get
        {
            if (IsMissing) return AppLanguage.T("欠損", "Missing");
            if (Status == "欠損") return AppLanguage.T("欠損", "Missing");
            if (Status == "エラー") return AppLanguage.T("エラー", "Error");
            if (Status != "Ok") return Status;
            if (WarningCount > 0) return AppLanguage.T($"警告({WarningCount})", $"Warn({WarningCount})");
            if (HasOpna) return "OPNA";
            return "OK";
        }
    }

    private static string FirstNonEmpty(params string[] values)
        => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? string.Empty;
}

public sealed record PlaylistRecord(long Id, string Name, int SortOrder, int ItemCount);

public sealed record ChipFilterCondition(uint ChipId, uint Variant);

public sealed class TrackSearchQuery
{
    public string? Text { get; set; }
    public List<ChipFilterCondition> ChipFilters { get; set; } = [];
    public bool MatchAllChips { get; set; } = true; // true = AND, false = OR
    public bool DualChipOnly { get; set; }
    public bool WarningsOnly { get; set; }
    public bool OpnaOnly { get; set; }
    public bool UnanalyzedOnly { get; set; }
    public bool MissingOnly { get; set; }
    public long? PlaylistId { get; set; }
}
