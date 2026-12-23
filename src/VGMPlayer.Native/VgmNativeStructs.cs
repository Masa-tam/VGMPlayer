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
}
