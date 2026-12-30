namespace VGMPlayer.Native;

public enum VgmStatus : int
{
    Ok = 0,
    InvalidArgument = 1,
    Unsupported = 2,
    Overflow = 3,
    OutOfMemory = 4,
    CoreError = 5,
    SinkError = 6,
    FailedInstance = 7,
}

public enum VgmParseMode : uint
{
    Strict = 0,
    Compat = 1,
}

public enum VgmLoopMode : uint
{
    Auto = 0,
    Repeat = 1,
    Unbounded = 2,
}

public enum VgmQuality : uint
{
    Sinc = 0,
    Linear = 1,
}

public enum VgmWavFormat : uint
{
    S16 = 0,
    F32 = 1,
}

public enum VgmBankKind : uint
{
    None = 0,
    Ym2413 = 1,
    Vrc7 = 2,
}

public enum VgmTapPoint : uint
{
    Before = 0,
    After = 1,
}

public enum VgmControlField : uint
{
    Gain = 0,
    Mute = 1,
    Solo = 2,
}

public enum VgmSelection : uint
{
    Default = 0,
    CliInstance = 1,
    ConfigInstance = 2,
    CliChip = 3,
    ConfigChip = 4,
}

[Flags]
public enum VgmVoiceCaps : uint
{
    None = 0,
    Mute = 1,
    State = 2,
}

public enum VgmVoiceKind : uint
{
    Tone = 1,
    Noise = 2,
    Fm = 3,
    Rhythm = 4,
    Pulse = 5,
    Triangle = 6,
    Dmc = 7,
    Wave = 8,
    Pcm = 9,
}

[Flags]
public enum VgmVolumeMode : uint
{
    Default = 0,
    Absolute = 1,
    Relative = 2,
}

public enum VgmPcmFormat : uint
{
    Signed8 = 1,
    C140Compressed = 2,
    Asic219MuLaw = 3,
    MultiPcm12 = 4,
    RfSignMagnitude = 5,
    SpcBrr = 6,
    PsxAdpcm = 7,
}

[Flags]
public enum VgmPcmValidFields : uint
{
    None = 0,
    Speed = 1,
    Start = 2,
    End = 4,
    Loop = 8,
    Range = 16,
    Complete = 32,
}

public enum VgmPcmSource : uint
{
    Reference = 1,
    ExternalAnalysis = 2,
    Autocorrelation = 3,
}

[Flags]
public enum VgmVoiceValidFields : uint
{
    None = 0,
    Active = 1,
    KeyOn = 2,
    Frequency = 4,
    Pan = 8,
    Instrument = 16,
    Position = 32,
    Level = 64,
}

public enum VgmOutputRole : uint
{
    Unused = 0,
    Mono = 1,
    Left = 2,
    Right = 3,
    Fm = 4,
    Ssg = 5,
    AdpcmA = 6,
    AdpcmB = 7,
    Aux = 8,
}

public enum VgmPeakPath : uint
{
    Direct = 0,
    DryOnly = 1,
}

public enum VgmPeakState : uint
{
    Disabled = 0,
    Empty = 1,
    Valid = 2,
    Unavailable = 3,
}

[Flags]
public enum VgmPeakFlags : uint
{
    None = 0,
    SkippedFirst = 1,
}

public enum VgmChipId : uint
{
    Sn76489 = 0x00,
    Ym2413 = 0x01,
    Ym2612 = 0x02,
    Ym2151 = 0x03,
    SegaPcm = 0x04,
    Rf5c68 = 0x05,
    Ym2203 = 0x06,
    Ym2608 = 0x07,
    Ym2610 = 0x08,
    Ym3812 = 0x09,
    Ym3526 = 0x0A,
    Y8950 = 0x0B,
    Ymf262 = 0x0C,
    Ymf278b = 0x0D,
    Ymf271 = 0x0E,
    Ymz280b = 0x0F,
    Rf5c164 = 0x10,
    Pwm = 0x11,
    Ay8910 = 0x12,
    GameBoy = 0x13,
    NesApu = 0x14,
    MultiPcm = 0x15,
    Upd7759 = 0x16,
    Okim6258 = 0x17,
    Okim6295 = 0x18,
    Scc = 0x19,
    K054539 = 0x1A,
    Huc6280 = 0x1B,
    C140 = 0x1C,
    K053260 = 0x1D,
    Pokey = 0x1E,
    QSound = 0x1F,
    Scsp = 0x20,
    WonderSwan = 0x21,
    Vsu = 0x22,
    Saa1099 = 0x23,
    Es5503 = 0x24,
    Es5505 = 0x25,
    X1_010 = 0x26,
    C352 = 0x27,
    Ga20 = 0x28,
    Mikey = 0x29,
    K007232 = 0x2A,
    K005289 = 0x2B,
    Msm5205 = 0x2C,
    Msm5232 = 0x2D,
    Bsmt2000 = 0x2E,
    Ics2115 = 0x2F,
    // Player 1.6 pseudo track IDs (SPC / PSF1), not plugin chip IDs.
    S_Dsp = 0xF0,
    Ps1Spu = 0xF1,
}

public enum VgmPlayerFormat : uint
{
    Vgm = 1,
    S98 = 2,
    Kss = 3,
    Hes = 4,
    Nsf = 5,
    Spc = 6,
    Psf1 = 7,
}

[Flags]
public enum VgmProgramOptionFields : uint
{
    None = 0,
    Song = 1,
    Duration = 2,
    Fade = 4,
}

public enum VgmTimeSource : uint
{
    Absent = 0,
    Default = 1,
    Tag = 2,
    Explicit = 3,
    Playlist = 4,
}

[Flags]
public enum VgmSongValidFields : ulong
{
    None = 0,
    Title = 1,
    Artist = 2,
    Duration = 4,
    Fade = 8,
    Intro = 16,
    Loop = 32,
    Repeat = 64,
    Type = 128,
}

public enum VgmPlaylistEncoding : uint
{
    M3u = 1,
    M3u8 = 2,
}

public static class VgmPlayerFormatExtensions
{
    public static bool IsProgramFormat(this VgmPlayerFormat format) => format switch
    {
        VgmPlayerFormat.Kss => true,
        VgmPlayerFormat.Hes => true,
        VgmPlayerFormat.Nsf => true,
        VgmPlayerFormat.Spc => true,
        VgmPlayerFormat.Psf1 => true,
        _ => false,
    };

    public static string GetShortName(this VgmPlayerFormat format) => format switch
    {
        VgmPlayerFormat.Vgm => "VGM",
        VgmPlayerFormat.S98 => "S98",
        VgmPlayerFormat.Kss => "KSS",
        VgmPlayerFormat.Hes => "HES",
        VgmPlayerFormat.Nsf => "NSF",
        VgmPlayerFormat.Spc => "SPC",
        VgmPlayerFormat.Psf1 => "PSF1",
        _ => format.ToString().ToUpperInvariant(),
    };
}

public static class VgmConstants
{
    public const uint PlayerMajor = 1;
    public const uint PlayerMinor = 6;
    public const uint PcmApiMajor = 1;
    public const uint PcmApiMinor = 0;
    public const uint PeakApiMajor = 1;
    public const uint PeakApiMinor = 0;
    public const uint SongApiMajor = 1;
    public const uint SongApiMinor = 0;
    public const int MaxChannels = 16;
    public const uint AllInstances = uint.MaxValue;
    public const uint MaxChipId = (uint)VgmChipId.Ics2115;
}

public readonly record struct VgmChipKey(uint Chip, uint Instance)
{
    public VgmChipId ChipId => (VgmChipId)Chip;
    public static VgmChipKey ForAllInstances(VgmChipId chip) => new((uint)chip, VgmConstants.AllInstances);
}

public static class VgmChipNames
{
    public static string GetDisplayName(uint chipId, uint variant) => (chipId, variant) switch
    {
        (0x00, 0) => "SN76489",
        (0x00, 1) => "SN76496",
        (0x00, 2) => "T6W28",
        (0x01, 0) => "YM2413",
        (0x01, 1) => "VRC7",
        (0x02, 0) => "YM2612",
        (0x02, 1) => "YM3438",
        (0x03, 0) => "YM2151",
        (0x04, 0) => "SegaPCM",
        (0x05, 0) => "RF5C68",
        (0x06, 0) => "YM2203",
        (0x07, 0) => "YM2608",
        (0x08, 0) => "YM2610",
        (0x08, 1) => "YM2610B",
        (0x09, 0) => "YM3812",
        (0x0A, 0) => "YM3526",
        (0x0B, 0) => "Y8950",
        (0x0C, 0) => "YMF262",
        (0x0D, 0) => "YMF278B",
        (0x0E, 0) => "YMF271",
        (0x0F, 0) => "YMZ280B",
        (0x10, 0) => "RF5C164",
        (0x11, 0) => "PWM",
        (0x12, 0) => "AY8910",
        (0x12, 1) => "YM2149",
        (0x12, 0x101) => "AY8912",
        (0x12, 0x102) => "AY8913",
        (0x12, 0x103) => "AY8930",
        (0x12, 0x104) => "AY8914",
        (0x12, 0x111) => "YM3439",
        (0x12, 0x112) => "YMZ284",
        (0x12, 0x113) => "YMZ294",
        (0x13, 0) => "Game Boy",
        (0x14, 0) => "NES APU",
        (0x14, 1) => "NES APU + FDS",
        (0x15, 0) => "MultiPCM",
        (0x16, 0) => "uPD7759 (Master)",
        (0x16, 1) => "uPD7759 (Slave)",
        (0x17, 0) => "OKIM6258",
        (0x18, 0) => "OKIM6295",
        (0x19, 0) => "SCC",
        (0x19, 1) => "SCC+",
        (0x1A, 0) => "K054539",
        (0x1B, 0) => "HuC6280",
        (0x1C, 0) => "C140 System 2",
        (0x1C, 1) => "C140 System 21",
        (0x1C, 2) => "ASIC219",
        (0x1D, 0) => "K053260",
        (0x1E, 0) => "POKEY",
        (0x1F, 0) => "QSound",
        (0x20, 0) => "SCSP",
        (0x21, 0) => "WonderSwan",
        (0x22, 0) => "VSU",
        (0x23, 0) => "SAA1099",
        (0x24, 0) => "ES5503",
        (0x25, 0) => "ES5505",
        (0x25, 1) => "ES5506",
        (0x26, 0) => "X1-010",
        (0x27, 0) => "C352",
        (0x28, 0) => "GA20",
        (0x29, 0) => "Mikey",
        (0x2A, 0) => "K007232",
        (0x2B, 0) => "K005289",
        (0x2C, 0) => "MSM5205",
        (0x2C, 1) => "MSM6585",
        (0x2D, 0) => "MSM5232",
        (0x2E, 0) => "BSMT2000",
        (0x2F, 0) => "ICS2115",
        (0xF0, 0) => "S-DSP",
        (0xF1, 0) => "PlayStation SPU",
        _ => $"Unknown (0x{chipId:X2}/{variant})",
    };

    public static IReadOnlyList<(uint ChipId, uint Variant, string Name)> GetAllKnownChips() =>
    [
        (0x00, 0, "SN76489"),
        (0x00, 1, "SN76496"),
        (0x00, 2, "T6W28"),
        (0x01, 0, "YM2413"),
        (0x01, 1, "VRC7"),
        (0x02, 0, "YM2612"),
        (0x02, 1, "YM3438"),
        (0x03, 0, "YM2151"),
        (0x04, 0, "SegaPCM"),
        (0x05, 0, "RF5C68"),
        (0x06, 0, "YM2203"),
        (0x07, 0, "YM2608"),
        (0x08, 0, "YM2610"),
        (0x08, 1, "YM2610B"),
        (0x09, 0, "YM3812"),
        (0x0A, 0, "YM3526"),
        (0x0B, 0, "Y8950"),
        (0x0C, 0, "YMF262"),
        (0x0D, 0, "YMF278B"),
        (0x0E, 0, "YMF271"),
        (0x0F, 0, "YMZ280B"),
        (0x10, 0, "RF5C164"),
        (0x11, 0, "PWM"),
        (0x12, 0, "AY8910"),
        (0x12, 1, "YM2149"),
        (0x12, 0x101, "AY8912"),
        (0x12, 0x102, "AY8913"),
        (0x12, 0x103, "AY8930"),
        (0x12, 0x104, "AY8914"),
        (0x12, 0x111, "YM3439"),
        (0x12, 0x112, "YMZ284"),
        (0x12, 0x113, "YMZ294"),
        (0x13, 0, "Game Boy"),
        (0x14, 0, "NES APU"),
        (0x14, 1, "NES APU + FDS"),
        (0x15, 0, "MultiPCM"),
        (0x16, 0, "uPD7759 (Master)"),
        (0x16, 1, "uPD7759 (Slave)"),
        (0x17, 0, "OKIM6258"),
        (0x18, 0, "OKIM6295"),
        (0x19, 0, "SCC"),
        (0x19, 1, "SCC+"),
        (0x1A, 0, "K054539"),
        (0x1B, 0, "HuC6280"),
        (0x1C, 0, "C140 System 2"),
        (0x1C, 1, "C140 System 21"),
        (0x1C, 2, "ASIC219"),
        (0x1D, 0, "K053260"),
        (0x1E, 0, "POKEY"),
        (0x1F, 0, "QSound"),
        (0x20, 0, "SCSP"),
        (0x21, 0, "WonderSwan"),
        (0x22, 0, "VSU"),
        (0x23, 0, "SAA1099"),
        (0x24, 0, "ES5503"),
        (0x25, 0, "ES5505"),
        (0x25, 1, "ES5506"),
        (0x26, 0, "X1-010"),
        (0x27, 0, "C352"),
        (0x28, 0, "GA20"),
        (0x29, 0, "Mikey"),
        (0x2A, 0, "K007232"),
        (0x2B, 0, "K005289"),
        (0x2C, 0, "MSM5205"),
        (0x2C, 1, "MSM6585"),
        (0x2D, 0, "MSM5232"),
        (0x2E, 0, "BSMT2000"),
        (0x2F, 0, "ICS2115"),
        (0xF0, 0, "S-DSP"),
        (0xF1, 0, "PlayStation SPU"),
    ];
}
