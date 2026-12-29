using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace VGMPlayer.Native;

[StructLayout(LayoutKind.Sequential)]
public struct VgmPlayerKeyRaw
{
    public uint Chip;
    public uint Instance;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VgmPlayerBytes
{
    public byte* Data;
    public ulong Size;
}

[StructLayout(LayoutKind.Sequential)]
public struct VgmPlayerLimits
{
    public uint StructSize;
    public ulong Input;
    public ulong Decoded;
    public ulong Gd3;
    public ulong Banks;
    public ulong Memory;
    public ulong Commands;
    public ulong SameTick;
    public ulong StreamWrites;
}

[StructLayout(LayoutKind.Sequential)]
public struct VgmPlayerOptions
{
    public uint StructSize;
    public uint Rate;
    public uint LoopMode;
    public uint Quality;
    public ulong Repeats;
    public ulong LimitTicks;
    public double FadeSeconds;
    public double MasterGain;
    public VgmPlayerBytes OpllMelody;
    public VgmPlayerBytes Vrc7Melody;
    public VgmPlayerBytes OpnaRhythm;
    public VgmPlayerBytes OpllRhythm;
    public VgmPlayerBytes OpllBank;
    public uint MelodyMode;
    public uint CheckCrc;
    public uint OpnaCrc32;
}

[StructLayout(LayoutKind.Sequential)]
public struct VgmPlayerInfo
{
    public uint StructSize;
    public uint Version;
    public uint DeclaredTicks;
    public uint DeclaredLoop;
    public ulong Ticks;
    public ulong LoopTicks;
    public ulong ChipCount;
    public Gd3Array Gd3;

    [InlineArray(11)]
    public struct Gd3Array
    {
        private IntPtr _element0;
    }
}

[StructLayout(LayoutKind.Sequential)]
public struct VgmPlayerChip
{
    public uint StructSize;
    public uint Variant;
    public VgmPlayerKeyRaw Key;
    public ulong ClockHz;
    public ulong RequiredCaps;
}

[StructLayout(LayoutKind.Sequential)]
public struct VgmPlayerCore
{
    public uint StructSize;
    public uint Chip;
    public uint Variant;
    public uint External;
    public ulong Capabilities;
    public IntPtr Id;
    public IntPtr Version;
    public IntPtr Revision;
    public IntPtr License;
}

[StructLayout(LayoutKind.Sequential)]
public struct VgmPlayerTrack
{
    public uint StructSize;
    public uint Selection;
    public uint Channels;
    public VgmPlayerKeyRaw Key;
    public VgmPlayerCore Core;
    public ulong ClockHz;
    public ulong RequiredCaps;
    public ulong RateNum;
    public ulong RateDen;
    public double Gain;
    public uint Mute;
    public uint Solo;
}

[StructLayout(LayoutKind.Sequential)]
public struct VgmPlayerPosition
{
    public uint StructSize;
    public uint Rate;
    public uint Fading;
    public uint Ended;
    public ulong Frame;
    public ulong PlayTick;
    public ulong FileTick;
    public ulong CompletedLoops;
    public ulong TotalFrames;
    public ulong TrackCount;
    public double Peak;
    public uint HasTotal;
}

[StructLayout(LayoutKind.Sequential)]
public struct VgmPlayerDiagnostic
{
    public uint StructSize;
    public int Status;
    public IntPtr Message;
    public uint HasSource;
    public uint HasChip;
    public uint HasOpcode;
    public uint Opcode;
    public ulong Offset;
    public ulong Tick;
    public ulong Order;
    public VgmPlayerKeyRaw Key;
}

[StructLayout(LayoutKind.Sequential)]
public struct VgmPlayerVoice
{
    public uint StructSize;
    public uint Id;
    public uint Kind;
    public uint Group;
    public uint Capabilities;
    public uint Mute;
    public uint Solo;
    public IntPtr Name;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VgmPlayerTap
{
    public VgmPlayerKeyRaw Key;
    public uint Point;
    public float* Samples;
    public ulong CapacityFrames;
}

[StructLayout(LayoutKind.Sequential)]
public struct VgmTimeV1
{
    public ulong Tick;
    public uint Frac;
    public uint Reserved;
}

[StructLayout(LayoutKind.Sequential)]
public struct VgmVoiceStateV1
{
    public uint StructSize;
    public uint ValidFields;
    public VgmTimeV1 Time;
    public uint Kind;
    public uint Active;
    public uint KeyOn;
    public uint Instrument;
    public double FrequencyHz;
    public ulong SamplePosition;
    public uint PanMask;
    public uint Level;
}

[StructLayout(LayoutKind.Sequential)]
public struct VgmPlayerEvent
{
    public uint StructSize;
    public uint Replay;
    public uint Stream;
    public uint Variant;
    public ulong FileTick;
    public ulong Offset;
    public ulong SourceTick;
    public ulong Order;
    public VgmTimeV1 Time;
    public VgmPlayerKeyRaw Key;
    public IntPtr Write;
    public IntPtr Memory;
}

[StructLayout(LayoutKind.Sequential)]
public struct VgmPlayerVolume
{
    public uint StructSize;
    public uint RawModifier;
    public int Modifier;
    public uint MainMode;
    public uint SsgMode;
    public uint HasSsg;
    public double Master;
    public double Main;
    public double Ssg;
    public double BuiltinSsg;
    public double EffectiveMain;
    public double EffectiveSsg;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VgmPlayerPitch
{
    public uint StructSize;
    public uint Midi;
    public int Octave;
    public fixed byte Name[4];
    public double Cents;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VgmPlayerSampleKey
{
    public uint StructSize;
    public uint Schema;
    public uint Format;
    public uint DecoderVersion;
    public ulong SampleCount;
    public fixed byte Sha256[32];
}

[StructLayout(LayoutKind.Sequential)]
public struct VgmPcmVoiceStateV1
{
    public uint StructSize;
    public uint ValidFields;
    public uint VoiceId;
    public uint Format;
    public VgmVoiceStateV1 Voice;
    public ulong Trigger;
    public ulong Material;
    public double Speed;
    public ulong Start;
    public ulong End;
    public ulong Loop;
    public ulong Origin;
    public ulong Length;
}

[StructLayout(LayoutKind.Sequential)]
public struct VgmPlayerPcmState
{
    public uint StructSize;
    public uint Reserved;
    public VgmPlayerKeyRaw Key;
    public IntPtr Owner;
    public ulong Playback;
    public VgmPcmVoiceStateV1 State;
}

[StructLayout(LayoutKind.Sequential)]
public struct VgmPlayerPcmDefinition
{
    public uint StructSize;
    public uint Source;
    public VgmPlayerSampleKey Key;
    public ulong Start;
    public ulong Loop;
    public uint HasLoop;
    public uint Reserved;
    public double CyclesPerSample;
    public uint HasPitch;
    public uint AnalysisVersion;
    public ulong AnalysisOffset;
    public ulong AnalysisCount;
    public uint HasPeriodicity;
    public uint HasConfidence;
    public double Periodicity;
    public double Confidence;
}

[StructLayout(LayoutKind.Sequential)]
public struct VgmPlayerPcmPitch
{
    public uint StructSize;
    public uint Source;
    public uint HasNote;
    public uint HasFrequency;
    public double FrequencyHz;
    public VgmPlayerPitch Note;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VgmPlayerPcmApiV1
{
    public uint StructSize;
    public uint Major;
    public uint Minor;
    public uint Reserved;
    public delegate* unmanaged[Cdecl]<uint, short*, ulong, VgmPlayerSampleKey*, int> IdentifyCopy;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerKeyRaw, uint, VgmPlayerPcmState*, int> State;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerPcmState*, ulong, ulong, short*, ulong, ulong*, int> Copy;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerPcmState*, VgmPlayerSampleKey*, int> Identify;
    public delegate* unmanaged[Cdecl]<IntPtr, delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerPcmState*, IntPtr, void>, IntPtr, int> Observe;
    public delegate* unmanaged[Cdecl]<VgmPlayerSampleKey*, double, VgmPlayerSampleKey*, double, double*, int> Relative;
    public delegate* unmanaged[Cdecl]<VgmPlayerSampleKey*, VgmPcmVoiceStateV1*, double, double, VgmPlayerPcmDefinition*, int> DefineReference;
    public delegate* unmanaged[Cdecl]<VgmPlayerSampleKey*, VgmPcmVoiceStateV1*, double, VgmPlayerPcmDefinition*, int> DefineCycles;
    public delegate* unmanaged[Cdecl]<VgmPlayerSampleKey*, VgmPcmVoiceStateV1*, VgmPlayerPcmDefinition*, double, VgmPlayerPcmPitch*, int> Resolve;
    public delegate* unmanaged[Cdecl]<VgmPcmVoiceStateV1*, short*, ulong, VgmPlayerPcmDefinition*, int> Analyze;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VgmPeakInfoV1
{
    public uint StructSize;
    public uint VoiceId;
    public uint Path;
    public uint BusMask;
    public fixed uint ChannelRoles[16];
    public IntPtr Name;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VgmVoicePeakV1
{
    public uint StructSize;
    public uint State;
    public uint Flags;
    public uint ValidMask;
    public ulong Begin;
    public ulong End;
    public fixed float Peak[16];
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VgmPlayerPeakApiV1
{
    public uint StructSize;
    public uint Major;
    public uint Minor;
    public uint Reserved;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerKeyRaw, uint*, int> Count;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerKeyRaw, uint, VgmPeakInfoV1*, int> Info;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerKeyRaw, uint, int> Enable;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerKeyRaw, uint, VgmVoicePeakV1*, int> Read;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerKeyRaw, int> Clear;
}

[StructLayout(LayoutKind.Sequential)]
public struct VgmPlayerFormatInfo
{
    public uint StructSize;
    public uint Format;
    public uint FormatVersion;
    public uint Reserved;
}

[StructLayout(LayoutKind.Sequential)]
public struct VgmPlayerProgramOptions
{
    public uint StructSize;
    public uint Fields;
    public uint Song;
    public uint Reserved;
    public ulong DurationMs;
    public ulong FadeMs;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VgmPlayerNsfMix
{
    public uint StructSize;
    public uint DeclaredMask;
    public uint SynchronousMask;
    public uint Reserved;
    public double ApuGain;
    public fixed double ExpansionGain[6];
}

[StructLayout(LayoutKind.Sequential)]
public struct VgmPlayerProgramInfo
{
    public uint StructSize;
    public uint First;
    public uint Last;
    public uint Initial;
    public uint Selected;
    public uint HasCount;
    public uint Count;
    public uint Resources;
    public uint Missing;
    public uint DurationSource;
    public uint FadeSource;
    public uint Unbounded;
    public ulong DurationMs;
    public ulong FadeMs;
}

[StructLayout(LayoutKind.Sequential)]
public struct VgmPlayerResource
{
    public uint StructSize;
    public uint Supplied;
    public IntPtr Name;
}

[StructLayout(LayoutKind.Sequential)]
public struct VgmPlayerCatalog
{
    public uint StructSize;
    public uint First;
    public uint Last;
    public uint Initial;
    public uint HasCount;
    public uint Count;
    public uint ListCount;
}

[StructLayout(LayoutKind.Sequential)]
public struct VgmPlayerSong
{
    public uint StructSize;
    public uint SongId;
    public ulong ValidFields;
    public VgmPlayerBytes Title;
    public VgmPlayerBytes Artist;
    public ulong DurationMs;
    public ulong FadeMs;
    public ulong IntroMs;
    public ulong LoopMs;
    public uint RepeatCount;
    public uint RawType;
    public uint TitleSource;
    public uint ArtistSource;
    public uint DurationSource;
    public uint FadeSource;
    public uint IntroSource;
    public uint LoopSource;
    public uint RepeatSource;
    public uint TypeSource;
}

[StructLayout(LayoutKind.Sequential)]
public struct VgmPlaylistEntryRaw
{
    public uint StructSize;
    public uint HasSong;
    public VgmPlayerBytes File;
    public VgmPlayerBytes Format;
    public VgmPlayerBytes Number;
    public VgmPlayerSong Song;
}

[StructLayout(LayoutKind.Sequential)]
public struct VgmPlaylistDiagnosticRaw
{
    public uint StructSize;
    public uint Line;
    public ulong Offset;
    public IntPtr Message;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VgmPlayerSongApiV1
{
    public uint StructSize;
    public uint Major;
    public uint Minor;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerCatalog*, int> Catalog;
    public delegate* unmanaged[Cdecl]<IntPtr, uint, VgmPlayerSong*, int> SongAt;
    public delegate* unmanaged[Cdecl]<IntPtr, uint, VgmPlayerSong*, int> SongInfo;
    public delegate* unmanaged[Cdecl]<VgmPlayerBytes, uint, IntPtr*, VgmPlaylistDiagnosticRaw*, int> ParsePlaylist;
    public delegate* unmanaged[Cdecl]<IntPtr, void> DestroyPlaylist;
    public delegate* unmanaged[Cdecl]<IntPtr, uint*, int> PlaylistCount;
    public delegate* unmanaged[Cdecl]<IntPtr, uint, VgmPlaylistEntryRaw*, int> PlaylistEntry;
    public delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, VgmPlayerProgramOptions*, VgmPlayerSong*, int> Resolve;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerOptions*, VgmPlayerProgramOptions*, IntPtr, uint, int> OpenEntry;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VgmPlayerApiV1
{
    public uint StructSize;
    public uint Major;
    public uint Minor;
    public delegate* unmanaged[Cdecl]<IntPtr*, int> Create;
    public delegate* unmanaged[Cdecl]<IntPtr, void> Destroy;
    public delegate* unmanaged[Cdecl]<VgmPlayerLimits*, VgmPlayerOptions*, int> Defaults;
    public delegate* unmanaged[Cdecl]<IntPtr, int> AddStandard;
    public delegate* unmanaged[Cdecl]<IntPtr, byte*, int> Load;
    public delegate* unmanaged[Cdecl]<IntPtr, ulong> CoreCount;
    public delegate* unmanaged[Cdecl]<IntPtr, ulong, VgmPlayerCore*, int> Core;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerBytes, uint, VgmPlayerLimits*, int> Probe;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerInfo*, int> Info;
    public delegate* unmanaged[Cdecl]<IntPtr, ulong, VgmPlayerChip*, int> Chip;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerKeyRaw, byte*, uint, int> Choose;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerKeyRaw, double, int> InitialGain;
    public delegate* unmanaged[Cdecl]<IntPtr, uint*, int> RequiredBank;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerOptions*, int> Open;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerPosition*, int> Position;
    public delegate* unmanaged[Cdecl]<IntPtr, float*, ulong, ulong*, VgmPlayerTap*, uint, int> Pull;
    public delegate* unmanaged[Cdecl]<IntPtr, ulong, int> Seek;
    public delegate* unmanaged[Cdecl]<IntPtr, double, int> SeekSeconds;
    public delegate* unmanaged[Cdecl]<IntPtr, ulong, VgmPlayerTrack*, int> Track;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerKeyRaw, uint, double, int> Control;
    public delegate* unmanaged[Cdecl]<IntPtr, delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerEvent*, void>, IntPtr, int> Observe;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerKeyRaw, uint*, int> VoiceCount;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerKeyRaw, uint, VgmPlayerVoice*, int> Voice;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerKeyRaw, uint, VgmVoiceStateV1*, int> VoiceState;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerKeyRaw, uint, uint, uint, int> VoiceControl;
    public delegate* unmanaged[Cdecl]<IntPtr, uint, delegate* unmanaged[Cdecl]<IntPtr, byte*, ulong, int>, IntPtr, int> WriteWav;
    public delegate* unmanaged[Cdecl]<IntPtr, ulong> WarningCount;
    public delegate* unmanaged[Cdecl]<IntPtr, ulong, VgmPlayerDiagnostic*, int> Warning;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerDiagnostic*, int> LastError;
    public delegate* unmanaged[Cdecl]<IntPtr, ulong, VgmPlayerVolume*, int> Volume;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmVoiceStateV1*, double, VgmPlayerPitch*, int> Pitch;
    public delegate* unmanaged[Cdecl]<uint, uint, VgmPlayerPcmApiV1*> Pcm;
    public delegate* unmanaged[Cdecl]<uint, uint, VgmPlayerPeakApiV1*> Peaks;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerOptions*, VgmPlayerBytes, uint*, int> OpenWithOpl4Rom;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerFormatInfo*, int> FormatInfo;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerProgramInfo*, int> ProgramInfo;
    public delegate* unmanaged[Cdecl]<IntPtr, uint, VgmPlayerResource*, int> ResourceName;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerBytes, VgmPlayerBytes, int> AddResource;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerOptions*, VgmPlayerProgramOptions*, int> OpenProgram;
    public delegate* unmanaged[Cdecl]<uint, uint, VgmPlayerSongApiV1*> Songs;
    public delegate* unmanaged[Cdecl]<IntPtr, VgmPlayerNsfMix*, int> NsfMix;
}
