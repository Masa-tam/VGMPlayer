using System.Buffers.Binary;
using System.IO.Compression;

namespace VGMPlayer.Core;

public readonly record struct VgmHeaderLoopInfo(
    uint Version,
    byte LoopBase,
    byte LoopModifier,
    int AutoRepeats);

public static class VgmHeaderReader
{
    private const int MaxHeaderBytes = 256;

    public static VgmHeaderLoopInfo ReadLoopInfo(ReadOnlySpan<byte> fileBytes)
    {
        Span<byte> header = stackalloc byte[MaxHeaderBytes];
        int read = ExtractHeaderBytes(fileBytes, header);
        if (read < 0x40 ||
            header[0] != (byte)'V' ||
            header[1] != (byte)'g' ||
            header[2] != (byte)'m' ||
            header[3] != (byte)' ')
        {
            return new VgmHeaderLoopInfo(0, 0, 0, 0);
        }

        uint version = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(0x08, 4));
        ulong start = version < 0x150
            ? 64UL
            : 0x34UL + BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(0x34, 4));

        ulong ext = 0;
        if (version >= 0x170 && start >= 192 && read >= 0xC0)
        {
            uint extRel = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(0xBC, 4));
            if (extRel != 0)
                ext = 0xBCUL + extRel;
        }

        ulong validLimit = ext != 0 ? ext : start;
        int effectiveLen = (int)Math.Min((ulong)read, Math.Min((ulong)MaxHeaderBytes, validLimit));

        Span<byte> fields = stackalloc byte[MaxHeaderBytes];
        fields.Clear();
        header.Slice(0, effectiveLen).CopyTo(fields);

        byte loopModifier = version >= 0x151 ? fields[0x7F] : (byte)0;
        byte loopBase = version >= 0x160 ? fields[0x7E] : (byte)0;

        int autoRepeats = ComputeAutoRepeats(loopBase, loopModifier);
        return new VgmHeaderLoopInfo(version, loopBase, loopModifier, autoRepeats);
    }

    public static int ComputeAutoRepeats(byte loopBase, byte loopModifier)
    {
        int baseVal = loopBase < 128 ? loopBase : loopBase - 256;
        int passes = (loopModifier != 0 ? loopModifier : 16) / 16;
        return Math.Max(0, passes - baseVal - 1);
    }

    private static int ExtractHeaderBytes(ReadOnlySpan<byte> fileBytes, Span<byte> destination)
    {
        if (fileBytes.Length >= 2 && fileBytes[0] == 0x1F && fileBytes[1] == 0x8B)
        {
            using var ms = new MemoryStream(fileBytes.ToArray(), writable: false);
            using var gz = new GZipStream(ms, CompressionMode.Decompress);
            int total = 0;
            while (total < destination.Length)
            {
                int n = gz.Read(destination.Slice(total));
                if (n <= 0)
                    break;
                total += n;
            }
            return total;
        }

        int count = Math.Min(fileBytes.Length, destination.Length);
        fileBytes.Slice(0, count).CopyTo(destination);
        return count;
    }
}
