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
    private GCHandle _observerHandle;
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

    public VgmFormatInfo GetFormatInfo()
    {
        ThrowIfDisposed();
        var raw = new VgmPlayerFormatInfo { StructSize = (uint)sizeof(VgmPlayerFormatInfo) };
        Check((VgmStatus)_lib.Api->FormatInfo(_handle, &raw), "format_info");
        return new VgmFormatInfo((VgmPlayerFormat)raw.Format, raw.FormatVersion);
    }

    public bool TryGetProgramInfo(out VgmProgramInfo info)
    {
        ThrowIfDisposed();
        var raw = new VgmPlayerProgramInfo { StructSize = (uint)sizeof(VgmPlayerProgramInfo) };
        var status = (VgmStatus)_lib.Api->ProgramInfo(_handle, &raw);
        if (status != VgmStatus.Ok)
        {
            info = default!;
            return false;
        }

        info = new VgmProgramInfo(
            raw.First,
            raw.Last,
            raw.Initial,
            raw.Selected,
            raw.HasCount != 0,
            raw.Count,
            raw.Resources,
            raw.Missing,
            (VgmTimeSource)raw.DurationSource,
            (VgmTimeSource)raw.FadeSource,
            raw.Unbounded != 0,
            raw.DurationMs,
            raw.FadeMs);
        return true;
    }

    public VgmProgramInfo GetProgramInfo()
    {
        ThrowIfDisposed();
        var raw = new VgmPlayerProgramInfo { StructSize = (uint)sizeof(VgmPlayerProgramInfo) };
        Check((VgmStatus)_lib.Api->ProgramInfo(_handle, &raw), "program_info");
        return new VgmProgramInfo(
            raw.First,
            raw.Last,
            raw.Initial,
            raw.Selected,
            raw.HasCount != 0,
            raw.Count,
            raw.Resources,
            raw.Missing,
            (VgmTimeSource)raw.DurationSource,
            (VgmTimeSource)raw.FadeSource,
            raw.Unbounded != 0,
            raw.DurationMs,
            raw.FadeMs);
    }

    public IReadOnlyList<VgmResourceInfo> GetResources()
    {
        ThrowIfDisposed();
        if (!TryGetProgramInfo(out var prog) || prog.Resources == 0)
            return [];

        var list = new List<VgmResourceInfo>((int)Math.Min(prog.Resources, 256));
        for (uint i = 0; i < prog.Resources; i++)
        {
            var raw = new VgmPlayerResource { StructSize = (uint)sizeof(VgmPlayerResource) };
            Check((VgmStatus)_lib.Api->ResourceName(_handle, i, &raw), "resource_name");
            list.Add(new VgmResourceInfo(Marshal.PtrToStringUTF8(raw.Name) ?? string.Empty, raw.Supplied != 0));
        }
        return list;
    }

    public void AddResource(string name, ReadOnlySpan<byte> data)
    {
        ThrowIfDisposed();
        if (string.IsNullOrEmpty(name))
            throw new ArgumentException("Resource name cannot be empty.", nameof(name));

        byte[] nameUtf8 = Encoding.UTF8.GetBytes(name);
        fixed (byte* pName = nameUtf8)
        fixed (byte* pData = data)
        {
            var rawName = new VgmPlayerBytes { Data = pName, Size = (ulong)nameUtf8.Length };
            var rawData = new VgmPlayerBytes { Data = pData, Size = (ulong)data.Length };
            Check((VgmStatus)_lib.Api->AddResource(_handle, rawName, rawData), "add_resource");
        }
    }

    public void OpenProgram(VgmOpenConfig? config, VgmProgramOpenConfig? programConfig)
    {
        ThrowIfDisposed();
        VgmPlayerProgramOptions rawProg = BuildProgramOptions(programConfig);
        VgmPlayerProgramOptions* pProg = programConfig is null ? null : &rawProg;

        if (config is null)
        {
            Check((VgmStatus)_lib.Api->OpenProgram(_handle, null, pProg), "open_program");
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
                FadeSeconds = 0.0, // open_program uses VgmPlayerProgramOptions.FadeMs exclusively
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
            Check((VgmStatus)_lib.Api->OpenProgram(_handle, &raw, pProg), "open_program");
        }
    }

    public bool TryGetNsfMix(out VgmNsfMixInfo mix)
    {
        ThrowIfDisposed();
        var raw = new VgmPlayerNsfMix { StructSize = (uint)sizeof(VgmPlayerNsfMix) };
        if ((VgmStatus)_lib.Api->NsfMix(_handle, &raw) != VgmStatus.Ok)
        {
            mix = default!;
            return false;
        }
        var gains = new double[6];
        for (int i = 0; i < 6; i++)
            gains[i] = raw.ExpansionGain[i];
        mix = new VgmNsfMixInfo(raw.DeclaredMask, raw.SynchronousMask, raw.ApuGain, gains);
        return true;
    }

    public bool TryGetCatalog(out VgmCatalogInfo catalog)
    {
        ThrowIfDisposed();
        var raw = new VgmPlayerCatalog { StructSize = (uint)sizeof(VgmPlayerCatalog) };
        if ((VgmStatus)_lib.SongApi->Catalog(_handle, &raw) != VgmStatus.Ok)
        {
            catalog = default!;
            return false;
        }
        catalog = new VgmCatalogInfo(raw.First, raw.Last, raw.Initial, raw.HasCount != 0, raw.Count, raw.ListCount);
        return true;
    }

    public bool TryGetSongAt(uint index, out VgmSongInfo song)
    {
        ThrowIfDisposed();
        var raw = new VgmPlayerSong { StructSize = (uint)sizeof(VgmPlayerSong) };
        if ((VgmStatus)_lib.SongApi->SongAt(_handle, index, &raw) != VgmStatus.Ok)
        {
            song = default!;
            return false;
        }
        song = ConvertSong(raw);
        return true;
    }

    public bool TryGetSongInfo(uint songId, out VgmSongInfo song)
    {
        ThrowIfDisposed();
        var raw = new VgmPlayerSong { StructSize = (uint)sizeof(VgmPlayerSong) };
        if ((VgmStatus)_lib.SongApi->SongInfo(_handle, songId, &raw) != VgmStatus.Ok)
        {
            song = default!;
            return false;
        }
        song = ConvertSong(raw);
        return true;
    }

    public static IReadOnlyList<VgmPlaylistEntryInfo> ParseNativePlaylist(
        ReadOnlySpan<byte> bytes,
        VgmPlaylistEncoding encoding,
        VgmPlayLibrary? library = null)
    {
        var lib = library ?? VgmPlayLibrary.Load();
        IntPtr playlist = IntPtr.Zero;
        var diag = new VgmPlaylistDiagnosticRaw { StructSize = (uint)sizeof(VgmPlaylistDiagnosticRaw) };
        fixed (byte* pBytes = bytes)
        {
            var rawBytes = new VgmPlayerBytes { Data = pBytes, Size = (ulong)bytes.Length };
            var status = (VgmStatus)lib.SongApi->ParsePlaylist(rawBytes, (uint)encoding, &playlist, &diag);
            if (status != VgmStatus.Ok || playlist == IntPtr.Zero)
            {
                string msg = diag.Message != IntPtr.Zero ? (Marshal.PtrToStringUTF8(diag.Message) ?? string.Empty) : string.Empty;
                string loc = diag.Line > 0 ? $" (line {diag.Line})" : string.Empty;
                throw new InvalidDataException($"Playlist parse failed ({status}){loc}: {msg}");
            }
        }

        try
        {
            uint count = 0;
            var countStatus = (VgmStatus)lib.SongApi->PlaylistCount(playlist, &count);
            if (countStatus != VgmStatus.Ok)
                throw new InvalidOperationException($"playlist_count failed ({countStatus}).");

            var list = new List<VgmPlaylistEntryInfo>((int)Math.Min(count, 65536));
            for (uint i = 0; i < count; i++)
            {
                var rawEntry = new VgmPlaylistEntryRaw
                {
                    StructSize = (uint)sizeof(VgmPlaylistEntryRaw),
                    Song = new VgmPlayerSong { StructSize = (uint)sizeof(VgmPlayerSong) },
                };
                var entryStatus = (VgmStatus)lib.SongApi->PlaylistEntry(playlist, i, &rawEntry);
                if (entryStatus != VgmStatus.Ok)
                    throw new InvalidOperationException($"playlist_entry({i}) failed ({entryStatus}).");

                list.Add(new VgmPlaylistEntryInfo(
                    rawEntry.HasSong != 0,
                    BytesToString(rawEntry.File),
                    BytesToString(rawEntry.Format),
                    BytesToString(rawEntry.Number),
                    ConvertSong(rawEntry.Song)));
            }
            return list;
        }
        finally
        {
            lib.SongApi->DestroyPlaylist(playlist);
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

    public bool TryGetRequiredBank(out VgmBankKind bank)
    {
        ThrowIfDisposed();
        uint rawBank = 0;
        var status = (VgmStatus)_lib.Api->RequiredBank(_handle, &rawBank);
        if (status is VgmStatus.Unsupported or VgmStatus.InvalidArgument)
        {
            bank = VgmBankKind.None;
            return false;
        }
        Check(status, "required_bank");
        bank = (VgmBankKind)rawBank;
        return true;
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

    public void OpenWithOpl4Rom(VgmOpenConfig? config, ReadOnlySpan<byte> opl4Rom, uint? expectedCrc32 = null)
    {
        ThrowIfDisposed();
        if (opl4Rom.IsEmpty)
            throw new ArgumentException("OPL4 ROM data cannot be empty.", nameof(opl4Rom));

        fixed (byte* pRom = opl4Rom)
        {
            var romBytes = new VgmPlayerBytes { Data = pRom, Size = (ulong)opl4Rom.Length };
            uint crcVal = expectedCrc32 ?? 0;
            uint* pCrc = expectedCrc32.HasValue ? &crcVal : null;

            if (config is null)
            {
                Check((VgmStatus)_lib.Api->OpenWithOpl4Rom(_handle, null, romBytes, pCrc), "open_with_opl4_rom");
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
                Check((VgmStatus)_lib.Api->OpenWithOpl4Rom(_handle, &raw, romBytes, pCrc), "open_with_opl4_rom");
            }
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

    public bool TryGetVoiceCount(VgmChipKey key, out uint count)
    {
        ThrowIfDisposed();
        uint rawCount = 0;
        var rawKey = new VgmPlayerKeyRaw { Chip = key.Chip, Instance = key.Instance };
        var status = (VgmStatus)_lib.Api->VoiceCount(_handle, rawKey, &rawCount);
        if (status is VgmStatus.Unsupported or VgmStatus.InvalidArgument)
        {
            count = 0;
            return false;
        }
        Check(status, "voice_count");
        count = rawCount;
        return true;
    }

    public IReadOnlyList<VgmVoiceInfo> GetVoices(VgmChipKey key)
    {
        ThrowIfDisposed();
        if (!TryGetVoiceCount(key, out uint count) || count == 0)
            return [];

        var list = new List<VgmVoiceInfo>((int)Math.Min(count, 64));
        var rawKey = new VgmPlayerKeyRaw { Chip = key.Chip, Instance = key.Instance };
        for (uint i = 0; i < count; i++)
        {
            var raw = new VgmPlayerVoice { StructSize = (uint)sizeof(VgmPlayerVoice) };
            Check((VgmStatus)_lib.Api->Voice(_handle, rawKey, i, &raw), "voice");
            list.Add(new VgmVoiceInfo(
                raw.Id,
                (VgmVoiceKind)raw.Kind,
                raw.Group,
                (VgmVoiceCaps)raw.Capabilities,
                raw.Mute != 0,
                raw.Solo != 0,
                Marshal.PtrToStringUTF8(raw.Name) ?? $"Voice {raw.Id}"));
        }
        return list;
    }

    public bool TryGetVoiceState(VgmChipKey key, uint voiceId, out VgmVoiceState state)
    {
        ThrowIfDisposed();
        var rawKey = new VgmPlayerKeyRaw { Chip = key.Chip, Instance = key.Instance };
        var raw = new VgmVoiceStateV1 { StructSize = (uint)sizeof(VgmVoiceStateV1) };
        var status = (VgmStatus)_lib.Api->VoiceState(_handle, rawKey, voiceId, &raw);
        if (status != VgmStatus.Ok)
        {
            state = new VgmVoiceState(VgmVoiceValidFields.None, 0, 0, VgmVoiceKind.Tone, false, false, 0, 0, 0, 0, 0);
            return false;
        }

        state = new VgmVoiceState(
            (VgmVoiceValidFields)raw.ValidFields,
            raw.Time.Tick,
            raw.Time.Frac,
            (VgmVoiceKind)raw.Kind,
            raw.Active != 0,
            raw.KeyOn != 0,
            raw.Instrument,
            raw.FrequencyHz,
            raw.SamplePosition,
            raw.PanMask,
            raw.Level);
        return true;
    }

    public bool TryGetVoiceStateWithPitch(
        VgmChipKey key,
        uint voiceId,
        double a4Hz,
        out VgmVoiceState state,
        out VgmPitchInfo? pitch)
    {
        ThrowIfDisposed();
        var rawKey = new VgmPlayerKeyRaw { Chip = key.Chip, Instance = key.Instance };
        var raw = new VgmVoiceStateV1 { StructSize = (uint)sizeof(VgmVoiceStateV1) };
        var status = (VgmStatus)_lib.Api->VoiceState(_handle, rawKey, voiceId, &raw);
        if (status != VgmStatus.Ok)
        {
            state = new VgmVoiceState(VgmVoiceValidFields.None, 0, 0, VgmVoiceKind.Tone, false, false, 0, 0, 0, 0, 0);
            pitch = null;
            return false;
        }

        state = new VgmVoiceState(
            (VgmVoiceValidFields)raw.ValidFields,
            raw.Time.Tick,
            raw.Time.Frac,
            (VgmVoiceKind)raw.Kind,
            raw.Active != 0,
            raw.KeyOn != 0,
            raw.Instrument,
            raw.FrequencyHz,
            raw.SamplePosition,
            raw.PanMask,
            raw.Level);

        pitch = null;
        if (state.ValidFields.HasFlag(VgmVoiceValidFields.Frequency) &&
            double.IsFinite(state.FrequencyHz) &&
            state.FrequencyHz > 0.0)
        {
            var rawPitch = new VgmPlayerPitch { StructSize = (uint)sizeof(VgmPlayerPitch) };
            if ((VgmStatus)_lib.Api->Pitch(_handle, &raw, a4Hz, &rawPitch) == VgmStatus.Ok)
                pitch = VgmPcmApi.ConvertPitch(rawPitch);
        }

        return true;
    }

    public bool TryComputePitch(VgmVoiceState state, double a4Hz, out VgmPitchInfo pitch)
    {
        ThrowIfDisposed();
        var raw = new VgmVoiceStateV1
        {
            StructSize = (uint)sizeof(VgmVoiceStateV1),
            ValidFields = (uint)state.ValidFields,
            Time = new VgmTimeV1 { Tick = state.TimeTick, Frac = state.TimeFrac },
            Kind = (uint)state.Kind,
            Active = state.Active ? 1u : 0u,
            KeyOn = state.KeyOn ? 1u : 0u,
            Instrument = state.Instrument,
            FrequencyHz = state.FrequencyHz,
            SamplePosition = state.SamplePosition,
            PanMask = state.PanMask,
            Level = state.Level,
        };
        var rawPitch = new VgmPlayerPitch { StructSize = (uint)sizeof(VgmPlayerPitch) };
        if ((VgmStatus)_lib.Api->Pitch(_handle, &raw, a4Hz, &rawPitch) == VgmStatus.Ok)
        {
            pitch = VgmPcmApi.ConvertPitch(rawPitch);
            return true;
        }
        pitch = new VgmPitchInfo(0, 0, string.Empty, 0.0);
        return false;
    }

    public VgmVolumeInfo GetVolume(ulong chipIndex)
    {
        ThrowIfDisposed();
        var raw = new VgmPlayerVolume { StructSize = (uint)sizeof(VgmPlayerVolume) };
        Check((VgmStatus)_lib.Api->Volume(_handle, chipIndex, &raw), "volume");
        return new VgmVolumeInfo(
            raw.RawModifier,
            raw.Modifier,
            (VgmVolumeMode)raw.MainMode,
            (VgmVolumeMode)raw.SsgMode,
            raw.HasSsg != 0,
            raw.Master,
            raw.Main,
            raw.Ssg,
            raw.BuiltinSsg,
            raw.EffectiveMain,
            raw.EffectiveSsg);
    }

    public bool TryGetPcmState(VgmChipKey key, uint voiceId, out VgmPlayerPcmState ticket)
    {
        ThrowIfDisposed();
        var rawKey = new VgmPlayerKeyRaw { Chip = key.Chip, Instance = key.Instance };
        var raw = new VgmPlayerPcmState
        {
            StructSize = (uint)sizeof(VgmPlayerPcmState),
            State = new VgmPcmVoiceStateV1
            {
                StructSize = (uint)sizeof(VgmPcmVoiceStateV1),
                Voice = new VgmVoiceStateV1 { StructSize = (uint)sizeof(VgmVoiceStateV1) },
            },
        };
        var status = (VgmStatus)_lib.PcmApi->State(_handle, rawKey, voiceId, &raw);
        if (status != VgmStatus.Ok)
        {
            ticket = default;
            return false;
        }
        ticket = raw;
        return true;
    }

    public bool TryIdentifyPcm(in VgmPlayerPcmState ticket, out VgmSampleKey key)
    {
        ThrowIfDisposed();
        var rawKey = new VgmPlayerSampleKey { StructSize = (uint)sizeof(VgmPlayerSampleKey) };
        fixed (VgmPlayerPcmState* pTicket = &ticket)
        {
            var status = (VgmStatus)_lib.PcmApi->Identify(_handle, pTicket, &rawKey);
            if (status != VgmStatus.Ok)
            {
                key = new VgmSampleKey(0, VgmPcmFormat.Signed8, 0, 0, string.Empty);
                return false;
            }
        }
        key = VgmPcmApi.ConvertSampleKey(rawKey);
        return true;
    }

    public bool TryCopyPcmSamples(in VgmPlayerPcmState ticket, ulong offset, Span<short> dst, out ulong needed)
    {
        ThrowIfDisposed();
        ulong req = 0;
        fixed (VgmPlayerPcmState* pTicket = &ticket)
        fixed (short* pDst = dst)
        {
            var status = (VgmStatus)_lib.PcmApi->Copy(_handle, pTicket, offset, (ulong)dst.Length, pDst, (ulong)dst.Length, &req);
            needed = req;
            return status == VgmStatus.Ok;
        }
    }

    public void SetVoiceControl(VgmChipKey key, uint voiceId, VgmControlField field, bool enabled)
    {
        ThrowIfDisposed();
        var rawKey = new VgmPlayerKeyRaw { Chip = key.Chip, Instance = key.Instance };
        Check((VgmStatus)_lib.Api->VoiceControl(_handle, rawKey, voiceId, (uint)field, enabled ? 1u : 0u), "voice_control");
    }

    public bool TryGetPeakCount(VgmChipKey key, out uint count)
    {
        ThrowIfDisposed();
        uint c = 0;
        var rawKey = new VgmPlayerKeyRaw { Chip = key.Chip, Instance = key.Instance };
        var status = (VgmStatus)_lib.PeakApi->Count(_handle, rawKey, &c);
        if (status != VgmStatus.Ok)
        {
            count = 0;
            return false;
        }
        count = c;
        return true;
    }

    public IReadOnlyList<VgmPeakInfo> GetPeakInfos(VgmChipKey key)
    {
        ThrowIfDisposed();
        if (!TryGetPeakCount(key, out uint count) || count == 0)
            return [];

        var rawKey = new VgmPlayerKeyRaw { Chip = key.Chip, Instance = key.Instance };
        var list = new List<VgmPeakInfo>((int)Math.Min(count, 128));
        for (uint i = 0; i < count; i++)
        {
            var raw = new VgmPeakInfoV1 { StructSize = (uint)sizeof(VgmPeakInfoV1) };
            if ((VgmStatus)_lib.PeakApi->Info(_handle, rawKey, i, &raw) != VgmStatus.Ok)
                continue;

            var roles = new VgmOutputRole[VgmConstants.MaxChannels];
            for (int ch = 0; ch < VgmConstants.MaxChannels; ch++)
                roles[ch] = (VgmOutputRole)raw.ChannelRoles[ch];

            string name = Marshal.PtrToStringUTF8(raw.Name) ?? $"Channel {raw.VoiceId + 1}";
            list.Add(new VgmPeakInfo(raw.VoiceId, (VgmPeakPath)raw.Path, raw.BusMask, roles, name));
        }
        return list;
    }

    public bool TrySetPeaksEnabled(VgmChipKey key, bool enabled)
    {
        ThrowIfDisposed();
        var rawKey = new VgmPlayerKeyRaw { Chip = key.Chip, Instance = key.Instance };
        return (VgmStatus)_lib.PeakApi->Enable(_handle, rawKey, enabled ? 1u : 0u) == VgmStatus.Ok;
    }

    public bool TryReadVoicePeak(VgmChipKey key, uint voiceId, ReadOnlySpan<VgmOutputRole> channelRoles, out VgmVoicePeakSummary summary)
    {
        ThrowIfDisposed();
        var rawKey = new VgmPlayerKeyRaw { Chip = key.Chip, Instance = key.Instance };
        var raw = new VgmVoicePeakV1 { StructSize = (uint)sizeof(VgmVoicePeakV1) };
        var status = (VgmStatus)_lib.PeakApi->Read(_handle, rawKey, voiceId, &raw);
        if (status != VgmStatus.Ok)
        {
            summary = default;
            return false;
        }

        float maxPeak = 0f;
        float leftPeak = 0f;
        float rightPeak = 0f;
        bool hasLeft = false;
        bool hasRight = false;

        if ((VgmPeakState)raw.State == VgmPeakState.Valid && raw.ValidMask != 0)
        {
            for (int ch = 0; ch < VgmConstants.MaxChannels; ch++)
            {
                if ((raw.ValidMask & (1u << ch)) == 0)
                    continue;
                float val = raw.Peak[ch];
                if (!float.IsFinite(val) || val < 0f)
                    continue;

                if (val > maxPeak)
                    maxPeak = val;

                var role = ch < channelRoles.Length ? channelRoles[ch] : VgmOutputRole.Unused;
                if (role == VgmOutputRole.Left)
                {
                    hasLeft = true;
                    if (val > leftPeak)
                        leftPeak = val;
                }
                else if (role == VgmOutputRole.Right)
                {
                    hasRight = true;
                    if (val > rightPeak)
                        rightPeak = val;
                }
                else if (role == VgmOutputRole.Mono)
                {
                    if (val > leftPeak)
                        leftPeak = val;
                    if (val > rightPeak)
                        rightPeak = val;
                }
            }
        }

        bool hasStereo = hasLeft && hasRight;
        if (!hasStereo)
        {
            leftPeak = maxPeak;
            rightPeak = maxPeak;
        }

        summary = new VgmVoicePeakSummary(
            (VgmPeakState)raw.State,
            (VgmPeakFlags)raw.Flags,
            raw.ValidMask,
            raw.Begin,
            raw.End,
            maxPeak,
            leftPeak,
            rightPeak,
            hasStereo);
        return true;
    }

    public bool TryClearPeaks(VgmChipKey key)
    {
        ThrowIfDisposed();
        var rawKey = new VgmPlayerKeyRaw { Chip = key.Chip, Instance = key.Instance };
        return (VgmStatus)_lib.PeakApi->Clear(_handle, rawKey) == VgmStatus.Ok;
    }

    public bool TrySetObserver(Action<VgmObservedEvent>? callback)
    {
        ThrowIfDisposed();
        if (callback is null)
        {
            var st = (VgmStatus)_lib.Api->Observe(_handle, null, IntPtr.Zero);
            if (_observerHandle.IsAllocated)
                _observerHandle.Free();
            return st == VgmStatus.Ok;
        }

        var newHandle = GCHandle.Alloc(callback);
        try
        {
            var status = (VgmStatus)_lib.Api->Observe(_handle, &ObserverCallback, GCHandle.ToIntPtr(newHandle));
            if (status is VgmStatus.Unsupported or VgmStatus.InvalidArgument)
            {
                newHandle.Free();
                return false;
            }
            Check(status, "observe");
            var oldHandle = _observerHandle;
            _observerHandle = newHandle;
            if (oldHandle.IsAllocated)
                oldHandle.Free();
            return true;
        }
        catch
        {
            if (newHandle.IsAllocated)
                newHandle.Free();
            throw;
        }
    }

    public void SetObserver(Action<VgmObservedEvent>? callback)
    {
        ThrowIfDisposed();
        if (callback is null)
        {
            Check((VgmStatus)_lib.Api->Observe(_handle, null, IntPtr.Zero), "observe");
            if (_observerHandle.IsAllocated)
                _observerHandle.Free();
            return;
        }

        var newHandle = GCHandle.Alloc(callback);
        try
        {
            Check((VgmStatus)_lib.Api->Observe(_handle, &ObserverCallback, GCHandle.ToIntPtr(newHandle)), "observe");
            var oldHandle = _observerHandle;
            _observerHandle = newHandle;
            if (oldHandle.IsAllocated)
                oldHandle.Free();
        }
        catch
        {
            if (newHandle.IsAllocated)
                newHandle.Free();
            throw;
        }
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
        if (_observerHandle.IsAllocated)
            _observerHandle.Free();
    }

    private void Check(VgmStatus status, string operation)
    {
        if (status != VgmStatus.Ok)
            throw new VgmPlayerException(operation, status, GetLastError());
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private static VgmPlayerBytes MakeBytes(byte* ptr, byte[]? arr)
        => arr is null || arr.Length == 0 ? default : new VgmPlayerBytes { Data = ptr, Size = (ulong)arr.Length };

    private static VgmPlayerProgramOptions BuildProgramOptions(VgmProgramOpenConfig? programConfig)
    {
        var raw = new VgmPlayerProgramOptions { StructSize = (uint)sizeof(VgmPlayerProgramOptions) };
        if (programConfig is null)
            return raw;

        uint fields = 0;
        if (programConfig.SongId.HasValue)
        {
            fields |= (uint)VgmProgramOptionFields.Song;
            raw.Song = programConfig.SongId.Value;
        }
        if (programConfig.DurationMs.HasValue)
        {
            fields |= (uint)VgmProgramOptionFields.Duration;
            raw.DurationMs = programConfig.DurationMs.Value;
        }
        if (programConfig.FadeMs.HasValue)
        {
            fields |= (uint)VgmProgramOptionFields.Fade;
            raw.FadeMs = programConfig.FadeMs.Value;
        }
        raw.Fields = fields;
        return raw;
    }

    private static string BytesToString(VgmPlayerBytes b)
    {
        if (b.Data == null || b.Size == 0)
            return string.Empty;
        int len = (int)Math.Min(b.Size, int.MaxValue);
        return Encoding.UTF8.GetString(new ReadOnlySpan<byte>(b.Data, len));
    }

    private static VgmSongInfo ConvertSong(VgmPlayerSong raw) => new(
        raw.SongId,
        (VgmSongValidFields)raw.ValidFields,
        BytesToString(raw.Title),
        BytesToString(raw.Artist),
        raw.DurationMs,
        raw.FadeMs,
        raw.IntroMs,
        raw.LoopMs,
        raw.RepeatCount,
        raw.RawType,
        (VgmTimeSource)raw.TitleSource,
        (VgmTimeSource)raw.ArtistSource,
        (VgmTimeSource)raw.DurationSource,
        (VgmTimeSource)raw.FadeSource);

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
    private static void ObserverCallback(IntPtr user, VgmPlayerEvent* ev)
    {
        try
        {
            if (ev == null || user == IntPtr.Zero)
                return;

            var handle = GCHandle.FromIntPtr(user);
            if (handle.Target is not Action<VgmObservedEvent> callback)
                return;

            bool isWrite = ev->Write != IntPtr.Zero;
            bool isMemory = ev->Memory != IntPtr.Zero;
            callback(new VgmObservedEvent(
                ev->Replay != 0,
                ev->Stream != 0,
                ev->Variant,
                new VgmChipKey(ev->Key.Chip, ev->Key.Instance),
                isWrite,
                isMemory,
                !isWrite && !isMemory));
        }
        catch
        {
            // Never allow exceptions to escape across native ABI boundary.
        }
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
