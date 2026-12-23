using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace VGMPlayer.Native;

/// <summary>
/// Safe managed wrapper over a single libvgmplay vgm_player handle.
/// Must be accessed sequentially from a single owner thread.
/// </summary>
public sealed unsafe class VgmPlayerHandle : IDisposable
{
    private readonly VgmPlayLibrary _lib;
    private IntPtr _handle;
    private bool _disposed;

    public VgmPlayerHandle(VgmPlayLibrary? library = null)
    {
        _lib = library ?? VgmPlayLibrary.Load();
        IntPtr ptr = IntPtr.Zero;
        var status = (VgmStatus)_lib.Api->Create(&ptr);
        if (status != VgmStatus.Ok || ptr == IntPtr.Zero)
            throw new VgmPlayerException("create", status);
        _handle = ptr;
    }

    public static (VgmLimitsConfig Limits, VgmOpenConfig Options) GetDefaults(VgmPlayLibrary? library = null)
    {
        var lib = library ?? VgmPlayLibrary.Load();
        var limits = new VgmPlayerLimits { StructSize = (uint)sizeof(VgmPlayerLimits) };
        var opts = new VgmPlayerOptions { StructSize = (uint)sizeof(VgmPlayerOptions) };
        var status = (VgmStatus)lib.Api->Defaults(&limits, &opts);
        if (status != VgmStatus.Ok)
            throw new VgmPlayerException("defaults", status);

        return (
            new VgmLimitsConfig
            {
                Input = limits.Input,
                Decoded = limits.Decoded,
                Gd3 = limits.Gd3,
                Banks = limits.Banks,
                Memory = limits.Memory,
                Commands = limits.Commands,
                SameTick = limits.SameTick,
                StreamWrites = limits.StreamWrites,
            },
            new VgmOpenConfig
            {
                Rate = opts.Rate,
                LoopMode = (VgmLoopMode)opts.LoopMode,
                Quality = (VgmQuality)opts.Quality,
                Repeats = opts.Repeats,
                LimitTicks = opts.LimitTicks,
                FadeSeconds = opts.FadeSeconds,
                MasterGain = opts.MasterGain,
                MelodyMode = opts.MelodyMode,
                CheckCrc = opts.CheckCrc != 0,
                OpnaCrc32 = opts.OpnaCrc32,
            });
    }

    public void AddStandard()
    {
        ThrowIfDisposed();
        Check((VgmStatus)_lib.Api->AddStandard(_handle), "add_standard");
    }

    public ulong CoreCount()
    {
        ThrowIfDisposed();
        return _lib.Api->CoreCount(_handle);
    }

    public VgmCoreInfo GetCore(ulong index)
    {
        ThrowIfDisposed();
        var raw = new VgmPlayerCore { StructSize = (uint)sizeof(VgmPlayerCore) };
        Check((VgmStatus)_lib.Api->Core(_handle, index, &raw), "core");
        return ConvertCore(raw);
    }

    public IReadOnlyList<VgmCoreInfo> GetCores()
    {
        ulong count = CoreCount();
        var list = new List<VgmCoreInfo>((int)Math.Min(count, 256));
        for (ulong i = 0; i < count; i++)
            list.Add(GetCore(i));
        return list;
    }

    public void Probe(ReadOnlySpan<byte> data, VgmParseMode mode = VgmParseMode.Compat, VgmLimitsConfig? limits = null)
    {
        ThrowIfDisposed();
        if (data.IsEmpty)
            throw new ArgumentException("Input VGM/VGZ data cannot be empty.", nameof(data));

        fixed (byte* pData = data)
        {
            var bytes = new VgmPlayerBytes { Data = pData, Size = (ulong)data.Length };
            if (limits is null)
            {
                Check((VgmStatus)_lib.Api->Probe(_handle, bytes, (uint)mode, null), "probe");
            }
            else
            {
                var rawLimits = new VgmPlayerLimits
                {
                    StructSize = (uint)sizeof(VgmPlayerLimits),
                    Input = limits.Input,
                    Decoded = limits.Decoded,
                    Gd3 = limits.Gd3,
                    Banks = limits.Banks,
                    Memory = limits.Memory,
                    Commands = limits.Commands,
                    SameTick = limits.SameTick,
                    StreamWrites = limits.StreamWrites,
                };
                Check((VgmStatus)_lib.Api->Probe(_handle, bytes, (uint)mode, &rawLimits), "probe");
            }
        }
    }

    public VgmInfo GetInfo()
    {
        ThrowIfDisposed();
        var raw = new VgmPlayerInfo { StructSize = (uint)sizeof(VgmPlayerInfo) };
        Check((VgmStatus)_lib.Api->Info(_handle, &raw), "info");
        var gd3 = new string[11];
        for (int i = 0; i < 11; i++)
            gd3[i] = Marshal.PtrToStringUTF8(raw.Gd3[i]) ?? string.Empty;

        return new VgmInfo(raw.Version, raw.DeclaredTicks, raw.DeclaredLoop, raw.Ticks, raw.LoopTicks, raw.ChipCount, gd3);
    }

    public VgmChipInfo GetChip(ulong index)
    {
        ThrowIfDisposed();
        var raw = new VgmPlayerChip { StructSize = (uint)sizeof(VgmPlayerChip) };
        Check((VgmStatus)_lib.Api->Chip(_handle, index, &raw), "chip");
        return new VgmChipInfo(new VgmChipKey(raw.Key.Chip, raw.Key.Instance), raw.Variant, raw.ClockHz, raw.RequiredCaps);
    }

    public IReadOnlyList<VgmChipInfo> GetChips()
    {
        var info = GetInfo();
        var list = new List<VgmChipInfo>((int)Math.Min(info.ChipCount, 128));
        for (ulong i = 0; i < info.ChipCount; i++)
            list.Add(GetChip(i));
        return list;
    }

    public void Choose(VgmChipKey key, string coreId, bool fromConfig = false)
    {
        ThrowIfDisposed();
        if (string.IsNullOrEmpty(coreId))
            throw new ArgumentException("Core ID cannot be empty.", nameof(coreId));

        byte[] utf8 = Encoding.UTF8.GetBytes(coreId + '\0');
        fixed (byte* pId = utf8)
        {
            var rawKey = new VgmPlayerKeyRaw { Chip = key.Chip, Instance = key.Instance };
            Check((VgmStatus)_lib.Api->Choose(_handle, rawKey, pId, fromConfig ? 1u : 0u), "choose");
        }
    }

    public void SetInitialGain(VgmChipKey key, double gain)
    {
        ThrowIfDisposed();
        var rawKey = new VgmPlayerKeyRaw { Chip = key.Chip, Instance = key.Instance };
        Check((VgmStatus)_lib.Api->InitialGain(_handle, rawKey, gain), "initial_gain");
    }

    public VgmBankKind GetRequiredBank()
    {
        ThrowIfDisposed();
        uint bank = 0;
        Check((VgmStatus)_lib.Api->RequiredBank(_handle, &bank), "required_bank");
        return (VgmBankKind)bank;
    }

    public void Open(VgmOpenConfig? config = null)
    {
        ThrowIfDisposed();
        if (config is null)
        {
            Check((VgmStatus)_lib.Api->Open(_handle, null), "open");
            return;
        }

        fixed (byte* pOpllMelody = config.OpllMelody)
        fixed (byte* pVrc7Melody = config.Vrc7Melody)
        fixed (byte* pOpnaRhythm = config.OpnaRhythm)
        fixed (byte* pOpllRhythm = config.OpllRhythm)
        fixed (byte* pOpllBank = config.OpllBank)
        {
            var raw = new VgmPlayerOptions
            {
                StructSize = (uint)sizeof(VgmPlayerOptions),
                Rate = config.Rate,
                LoopMode = (uint)config.LoopMode,
                Quality = (uint)config.Quality,
                Repeats = config.Repeats,
                LimitTicks = config.LimitTicks,
                FadeSeconds = config.FadeSeconds,
                MasterGain = config.MasterGain,
                OpllMelody = MakeBytes(pOpllMelody, config.OpllMelody),
                Vrc7Melody = MakeBytes(pVrc7Melody, config.Vrc7Melody),
                OpnaRhythm = MakeBytes(pOpnaRhythm, config.OpnaRhythm),
                OpllRhythm = MakeBytes(pOpllRhythm, config.OpllRhythm),
                OpllBank = MakeBytes(pOpllBank, config.OpllBank),
                MelodyMode = config.MelodyMode,
                CheckCrc = config.CheckCrc ? 1u : 0u,
                OpnaCrc32 = config.OpnaCrc32,
            };
            Check((VgmStatus)_lib.Api->Open(_handle, &raw), "open");
        }
    }

    public VgmPositionInfo GetPosition()
    {
        ThrowIfDisposed();
        var raw = new VgmPlayerPosition { StructSize = (uint)sizeof(VgmPlayerPosition) };
        Check((VgmStatus)_lib.Api->Position(_handle, &raw), "position");
        return new VgmPositionInfo(
            raw.Rate,
            raw.Fading != 0,
            raw.Ended != 0,
            raw.Frame,
            raw.PlayTick,
            raw.FileTick,
            raw.CompletedLoops,
            raw.TotalFrames,
            raw.TrackCount,
            raw.Peak,
            raw.HasTotal != 0);
    }

    public ulong Pull(Span<float> interleavedStereo, ulong capacityFrames)
    {
        ThrowIfDisposed();
        if ((ulong)interleavedStereo.Length < capacityFrames * 2)
            throw new ArgumentException("Buffer is smaller than capacityFrames * 2.", nameof(interleavedStereo));

        ulong frames = 0;
        fixed (float* pOut = interleavedStereo)
        {
            Check((VgmStatus)_lib.Api->Pull(_handle, pOut, capacityFrames, &frames, null, 0), "pull");
        }
        return frames;
    }

    public ulong PullWithTaps(Span<float> interleavedStereo, ulong capacityFrames, IReadOnlyList<VgmTapRequest> taps)
    {
        ThrowIfDisposed();
        if ((ulong)interleavedStereo.Length < capacityFrames * 2)
            throw new ArgumentException("Buffer is smaller than capacityFrames * 2.", nameof(interleavedStereo));

        if (taps.Count == 0)
            return Pull(interleavedStereo, capacityFrames);

        var pins = new GCHandle[taps.Count];
        var rawTaps = stackalloc VgmPlayerTap[taps.Count];
        try
        {
            for (int i = 0; i < taps.Count; i++)
            {
                var req = taps[i];
                if ((ulong)req.Samples.Length < req.CapacityFrames * 2)
                    throw new ArgumentException($"Tap buffer {i} is smaller than capacityFrames * 2.", nameof(taps));

                pins[i] = GCHandle.Alloc(req.Samples, GCHandleType.Pinned);
                rawTaps[i] = new VgmPlayerTap
                {
                    Key = new VgmPlayerKeyRaw { Chip = req.Key.Chip, Instance = req.Key.Instance },
                    Point = (uint)req.Point,
                    Samples = (float*)pins[i].AddrOfPinnedObject(),
                    CapacityFrames = req.CapacityFrames,
                };
            }

            ulong frames = 0;
            fixed (float* pOut = interleavedStereo)
            {
                Check((VgmStatus)_lib.Api->Pull(_handle, pOut, capacityFrames, &frames, rawTaps, (uint)taps.Count), "pull");
            }
            return frames;
        }
        finally
        {
            for (int i = 0; i < pins.Length; i++)
            {
                if (pins[i].IsAllocated)
                    pins[i].Free();
            }
        }
    }

    public void Seek(ulong frame)
    {
        ThrowIfDisposed();
        Check((VgmStatus)_lib.Api->Seek(_handle, frame), "seek");
    }

    public void SeekSeconds(double seconds)
    {
        ThrowIfDisposed();
        Check((VgmStatus)_lib.Api->SeekSeconds(_handle, seconds), "seek_seconds");
    }

    public VgmTrackInfo GetTrack(ulong index)
    {
        ThrowIfDisposed();
        var raw = new VgmPlayerTrack { StructSize = (uint)sizeof(VgmPlayerTrack) };
        Check((VgmStatus)_lib.Api->Track(_handle, index, &raw), "track");
        return new VgmTrackInfo(
            (VgmSelection)raw.Selection,
            raw.Channels,
            new VgmChipKey(raw.Key.Chip, raw.Key.Instance),
            ConvertCore(raw.Core),
            raw.ClockHz,
            raw.RequiredCaps,
            raw.RateNum,
            raw.RateDen,
            raw.Gain,
            raw.Mute != 0,
            raw.Solo != 0);
    }

    public IReadOnlyList<VgmTrackInfo> GetTracks()
    {
        var pos = GetPosition();
        var list = new List<VgmTrackInfo>((int)Math.Min(pos.TrackCount, 128));
        for (ulong i = 0; i < pos.TrackCount; i++)
            list.Add(GetTrack(i));
        return list;
    }

    public void SetTrackControl(VgmChipKey key, VgmControlField field, double value)
    {
        ThrowIfDisposed();
        var rawKey = new VgmPlayerKeyRaw { Chip = key.Chip, Instance = key.Instance };
        Check((VgmStatus)_lib.Api->Control(_handle, rawKey, (uint)field, value), "control");
    }

    public void WriteWav(VgmWavFormat format, Stream destination)
    {
        ThrowIfDisposed();
        var context = new SinkContext(destination);
        var gcHandle = GCHandle.Alloc(context);
        try
        {
            var status = (VgmStatus)_lib.Api->WriteWav(_handle, (uint)format, &WavSinkCallback, GCHandle.ToIntPtr(gcHandle));
            if (context.Exception is not null)
                throw new IOException("Failed while writing WAV stream.", context.Exception);
            Check(status, "write_wav");
        }
        finally
        {
            gcHandle.Free();
        }
    }

    public IReadOnlyList<VgmDiagnosticInfo> GetWarnings()
    {
        ThrowIfDisposed();
        ulong count = _lib.Api->WarningCount(_handle);
        var list = new List<VgmDiagnosticInfo>((int)Math.Min(count, 1024));
        for (ulong i = 0; i < count; i++)
        {
            var raw = new VgmPlayerDiagnostic { StructSize = (uint)sizeof(VgmPlayerDiagnostic) };
            if ((VgmStatus)_lib.Api->Warning(_handle, i, &raw) == VgmStatus.Ok)
                list.Add(ConvertDiagnostic(raw));
        }
        return list;
    }

    public VgmDiagnosticInfo? GetLastError()
    {
        if (_disposed || _handle == IntPtr.Zero)
            return null;

        var raw = new VgmPlayerDiagnostic { StructSize = (uint)sizeof(VgmPlayerDiagnostic) };
        if ((VgmStatus)_lib.Api->LastError(_handle, &raw) != VgmStatus.Ok)
            return null;

        return ConvertDiagnostic(raw);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_handle != IntPtr.Zero)
        {
            _lib.Api->Destroy(_handle);
            _handle = IntPtr.Zero;
        }
    }

    private void Check(VgmStatus status, string operation)
    {
        if (status != VgmStatus.Ok)
            throw new VgmPlayerException(operation, status, GetLastError());
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private static VgmPlayerBytes MakeBytes(byte* ptr, byte[]? arr)
        => arr is null || arr.Length == 0 ? default : new VgmPlayerBytes { Data = ptr, Size = (ulong)arr.Length };

    private static VgmCoreInfo ConvertCore(VgmPlayerCore raw) => new(
        raw.Chip,
        raw.Variant,
        raw.External != 0,
        raw.Capabilities,
        Marshal.PtrToStringUTF8(raw.Id) ?? string.Empty,
        Marshal.PtrToStringUTF8(raw.Version) ?? string.Empty,
        Marshal.PtrToStringUTF8(raw.Revision) ?? string.Empty,
        Marshal.PtrToStringUTF8(raw.License) ?? string.Empty);

    private static VgmDiagnosticInfo ConvertDiagnostic(VgmPlayerDiagnostic raw) => new(
        (VgmStatus)raw.Status,
        Marshal.PtrToStringUTF8(raw.Message) ?? string.Empty,
        raw.HasSource != 0,
        raw.HasChip != 0,
        raw.HasOpcode != 0,
        raw.Opcode,
        raw.Offset,
        raw.Tick,
        raw.Order,
        new VgmChipKey(raw.Key.Chip, raw.Key.Instance));

    private sealed class SinkContext(Stream stream)
    {
        public Stream Stream { get; } = stream;
        public Exception? Exception { get; set; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int WavSinkCallback(IntPtr user, byte* data, ulong size)
    {
        try
        {
            var handle = GCHandle.FromIntPtr(user);
            if (handle.Target is not SinkContext ctx)
                return (int)VgmStatus.SinkError;

            if (size == 0)
                return (int)VgmStatus.Ok;

            ulong remaining = size;
            byte* ptr = data;
            while (remaining > 0)
            {
                int chunk = (int)Math.Min(remaining, int.MaxValue);
                ctx.Stream.Write(new ReadOnlySpan<byte>(ptr, chunk));
                ptr += chunk;
                remaining -= (ulong)chunk;
            }
            return (int)VgmStatus.Ok;
        }
        catch (Exception ex)
        {
            try
            {
                var handle = GCHandle.FromIntPtr(user);
                if (handle.Target is SinkContext ctx)
                    ctx.Exception = ex;
            }
            catch
            {
                // Never allow exceptions to escape across native ABI boundary.
            }
            return (int)VgmStatus.SinkError;
        }
    }
}
