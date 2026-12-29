namespace VGMPlayer.Native;

public sealed record VgmInfo(
    uint Version,
    uint DeclaredTicks,
    uint DeclaredLoop,
    ulong Ticks,
    ulong LoopTicks,
    ulong ChipCount,
    string[] Gd3)
{
    public string TitleEn => Gd3.Length > 0 ? Gd3[0] : string.Empty;
    public string TitleJp => Gd3.Length > 1 ? Gd3[1] : string.Empty;
    public string GameEn => Gd3.Length > 2 ? Gd3[2] : string.Empty;
    public string GameJp => Gd3.Length > 3 ? Gd3[3] : string.Empty;
    public string SystemEn => Gd3.Length > 4 ? Gd3[4] : string.Empty;
    public string SystemJp => Gd3.Length > 5 ? Gd3[5] : string.Empty;
    public string AuthorEn => Gd3.Length > 6 ? Gd3[6] : string.Empty;
    public string AuthorJp => Gd3.Length > 7 ? Gd3[7] : string.Empty;
    public string ReleaseDate => Gd3.Length > 8 ? Gd3[8] : string.Empty;
    public string Creator => Gd3.Length > 9 ? Gd3[9] : string.Empty;
    public string Notes => Gd3.Length > 10 ? Gd3[10] : string.Empty;

    public string VersionString => $"{(Version >> 8) & 0xFF:X}.{Version & 0xFF:X2}";
}

public sealed record VgmChipInfo(
    VgmChipKey Key,
    uint Variant,
    ulong ClockHz,
    ulong RequiredCaps)
{
    public string DisplayName => VgmChipNames.GetDisplayName(Key.Chip, Variant);
}

public sealed record VgmCoreInfo(
    uint Chip,
    uint Variant,
    bool External,
    ulong Capabilities,
    string Id,
    string Version,
    string Revision,
    string License)
{
    public string DisplayName => VgmChipNames.GetDisplayName(Chip, Variant);
}

public sealed record VgmTrackInfo(
    VgmSelection Selection,
    uint Channels,
    VgmChipKey Key,
    VgmCoreInfo Core,
    ulong ClockHz,
    ulong RequiredCaps,
    ulong RateNum,
    ulong RateDen,
    double Gain,
    bool Mute,
    bool Solo)
{
    public string DisplayName => VgmChipNames.GetDisplayName(Key.Chip, Core.Variant);
}

public sealed record VgmFormatInfo(
    VgmPlayerFormat Format,
    uint FormatVersion)
{
    public string FormatLabel => Format switch
    {
        VgmPlayerFormat.Vgm when FormatVersion != 0 => $"VGM {(FormatVersion >> 8) & 0xFF:X}.{FormatVersion & 0xFF:X2}",
        VgmPlayerFormat.S98 when FormatVersion != 0 => $"S98 v{FormatVersion}",
        VgmPlayerFormat.Nsf when FormatVersion != 0 => $"NSF v{FormatVersion}",
        VgmPlayerFormat.Spc when FormatVersion != 0 => $"SPC v0.{FormatVersion:D2}",
        VgmPlayerFormat.Psf1 => "PSF1",
        _ => Format.GetShortName(),
    };
}

public sealed record VgmProgramInfo(
    uint First,
    uint Last,
    uint Initial,
    uint Selected,
    bool HasCount,
    uint Count,
    uint Resources,
    uint Missing,
    VgmTimeSource DurationSource,
    VgmTimeSource FadeSource,
    bool Unbounded,
    ulong DurationMs,
    ulong FadeMs);

public sealed record VgmResourceInfo(string Name, bool Supplied);

public sealed class VgmProgramOpenConfig
{
    public uint? SongId { get; set; }
    public ulong? DurationMs { get; set; }
    public ulong? FadeMs { get; set; }
}

public sealed record VgmNsfMixInfo(
    uint DeclaredMask,
    uint SynchronousMask,
    double ApuGain,
    double[] ExpansionGains)
{
    private static readonly string[] ExpansionNames = ["VRC6", "VRC7", "FDS", "MMC5", "N163", "Sunsoft 5B"];

    public IReadOnlyList<string> GetDeclaredExpansionNames()
    {
        var list = new List<string>();
        for (int i = 0; i < ExpansionNames.Length; i++)
        {
            if ((DeclaredMask & (1u << i)) != 0)
                list.Add(ExpansionNames[i]);
        }
        return list;
    }
}

public sealed record VgmCatalogInfo(
    uint First,
    uint Last,
    uint Initial,
    bool HasCount,
    uint Count,
    uint ListCount);

public sealed record VgmSongInfo(
    uint SongId,
    VgmSongValidFields ValidFields,
    string Title,
    string Artist,
    ulong DurationMs,
    ulong FadeMs,
    ulong IntroMs,
    ulong LoopMs,
    uint RepeatCount,
    uint RawType,
    VgmTimeSource TitleSource,
    VgmTimeSource ArtistSource,
    VgmTimeSource DurationSource,
    VgmTimeSource FadeSource);

public sealed record VgmPlaylistEntryInfo(
    bool HasSong,
    string File,
    string Format,
    string Number,
    VgmSongInfo Song);

public sealed record VgmPositionInfo(
    uint Rate,
    bool Fading,
    bool Ended,
    ulong Frame,
    ulong PlayTick,
    ulong FileTick,
    ulong CompletedLoops,
    ulong TotalFrames,
    ulong TrackCount,
    double Peak,
    bool HasTotal);

public sealed record VgmDiagnosticInfo(
    VgmStatus Status,
    string Message,
    bool HasSource,
    bool HasChip,
    bool HasOpcode,
    uint Opcode,
    ulong Offset,
    ulong Tick,
    ulong Order,
    VgmChipKey Key);

public sealed record VgmVoiceInfo(
    uint Id,
    VgmVoiceKind Kind,
    uint Group,
    VgmVoiceCaps Capabilities,
    bool Mute,
    bool Solo,
    string Name);

public sealed record VgmVoiceState(
    VgmVoiceValidFields ValidFields,
    ulong TimeTick,
    uint TimeFrac,
    VgmVoiceKind Kind,
    bool Active,
    bool KeyOn,
    uint Instrument,
    double FrequencyHz,
    ulong SamplePosition,
    uint PanMask,
    uint Level);

public readonly record struct VgmObservedEvent(
    bool Replay,
    bool Stream,
    uint Variant,
    VgmChipKey Key,
    bool IsWrite,
    bool IsMemory,
    bool IsReset);

public sealed record VgmVolumeInfo(
    uint RawModifier,
    int Modifier,
    VgmVolumeMode MainMode,
    VgmVolumeMode SsgMode,
    bool HasSsg,
    double Master,
    double Main,
    double Ssg,
    double BuiltinSsg,
    double EffectiveMain,
    double EffectiveSsg);

public sealed record VgmPitchInfo(
    uint Midi,
    int Octave,
    string Name,
    double Cents);

public sealed record VgmSampleKey(
    uint Schema,
    VgmPcmFormat Format,
    uint DecoderVersion,
    ulong SampleCount,
    string Sha256Hex);

public sealed record VgmPcmDefinitionInfo(
    VgmPcmSource Source,
    VgmSampleKey Key,
    ulong Start,
    ulong Loop,
    bool HasLoop,
    double CyclesPerSample,
    bool HasPitch,
    uint AnalysisVersion,
    ulong AnalysisOffset,
    ulong AnalysisCount,
    bool HasPeriodicity,
    double Periodicity,
    bool HasConfidence,
    double Confidence);

public sealed record VgmPcmPitchInfo(
    VgmPcmSource Source,
    bool HasNote,
    bool HasFrequency,
    double FrequencyHz,
    VgmPitchInfo? Note);

public sealed record VgmPeakInfo(
    uint VoiceId,
    VgmPeakPath Path,
    uint BusMask,
    VgmOutputRole[] ChannelRoles,
    string Name);

public readonly record struct VgmVoicePeakSummary(
    VgmPeakState State,
    VgmPeakFlags Flags,
    uint ValidMask,
    ulong Begin,
    ulong End,
    float MaxPeak,
    float LeftPeak,
    float RightPeak,
    bool HasStereo);

public sealed class VgmLimitsConfig
{
    public ulong Input { get; set; }
    public ulong Decoded { get; set; }
    public ulong Gd3 { get; set; }
    public ulong Banks { get; set; }
    public ulong Memory { get; set; }
    public ulong Commands { get; set; }
    public ulong SameTick { get; set; }
    public ulong StreamWrites { get; set; }
}

public sealed class VgmOpenConfig
{
    public uint Rate { get; set; } = 48000;
    public VgmLoopMode LoopMode { get; set; } = VgmLoopMode.Auto;
    public VgmQuality Quality { get; set; } = VgmQuality.Sinc;
    public ulong Repeats { get; set; }
    public ulong LimitTicks { get; set; }
    public double FadeSeconds { get; set; }
    public double MasterGain { get; set; } = 1.0;
    public byte[]? OpllMelody { get; set; }
    public byte[]? Vrc7Melody { get; set; }
    public byte[]? OpnaRhythm { get; set; }
    public byte[]? OpllRhythm { get; set; }
    public byte[]? OpllBank { get; set; }
    public uint MelodyMode { get; set; }
    public bool CheckCrc { get; set; }
    public uint OpnaCrc32 { get; set; }
}

public readonly record struct VgmTapRequest(
    VgmChipKey Key,
    VgmTapPoint Point,
    float[] Samples,
    ulong CapacityFrames);

public sealed class VgmPlayerException : Exception
{
    public VgmStatus Status { get; }
    public VgmDiagnosticInfo? Diagnostic { get; }

    public VgmPlayerException(string operation, VgmStatus status, VgmDiagnosticInfo? diagnostic = null)
        : base(FormatMessage(operation, status, diagnostic))
    {
        Status = status;
        Diagnostic = diagnostic;
    }

    private static string FormatMessage(string operation, VgmStatus status, VgmDiagnosticInfo? diag)
    {
        if (diag is null || string.IsNullOrWhiteSpace(diag.Message))
            return $"{operation} failed ({status}).";

        string loc = diag.HasSource ? $" [offset=0x{diag.Offset:X}, tick={diag.Tick}]" : string.Empty;
        string chip = diag.HasChip ? $" [chip={VgmChipNames.GetDisplayName(diag.Key.Chip, 0)}#{diag.Key.Instance}]" : string.Empty;
        return $"{operation} failed ({status}): {diag.Message}{chip}{loc}";
    }
}
