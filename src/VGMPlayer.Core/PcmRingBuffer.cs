namespace VGMPlayer.Core;

/// <summary>
/// Lock-free single-producer/single-consumer ring buffer for interleaved stereo float32 PCM.
/// Generation guards prevent stale audio from leaking across seeks or track switches.
/// </summary>
public sealed class PcmRingBuffer
{
    private readonly float[] _buffer;
    private readonly int _capacityFrames;
    private long _writePos;
    private long _readPos;
    private long _underruns;
    private int _generation;
    private int _ended;

    public int CapacityFrames => _capacityFrames;
    public int Generation => Volatile.Read(ref _generation);
    public long ReadFrames => Volatile.Read(ref _readPos);
    public long WriteFrames => Volatile.Read(ref _writePos);
    public long BufferedFrames => Math.Max(0, WriteFrames - ReadFrames);
    public long Underruns => Volatile.Read(ref _underruns);
    public bool Ended
    {
        get => Volatile.Read(ref _ended) != 0;
        set => Volatile.Write(ref _ended, value ? 1 : 0);
    }

    public PcmRingBuffer(int capacityFrames = 32768)
    {
        if (capacityFrames < 1024)
            throw new ArgumentOutOfRangeException(nameof(capacityFrames));
        _capacityFrames = capacityFrames;
        _buffer = new float[capacityFrames * 2];
    }

    /// <summary>
    /// Must be called only while the audio consumer is stopped/paused (no concurrent Read).
    /// </summary>
    public int Reset(long startFrame)
    {
        Volatile.Write(ref _writePos, startFrame);
        Volatile.Write(ref _readPos, startFrame);
        Volatile.Write(ref _ended, 0);
        return Interlocked.Increment(ref _generation);
    }

    public int AvailableToWrite()
        => Math.Max(0, _capacityFrames - (int)(Volatile.Read(ref _writePos) - Volatile.Read(ref _readPos)));

    public int Write(ReadOnlySpan<float> interleavedStereo, int frames)
    {
        if (frames <= 0)
            return 0;

        long write = Volatile.Read(ref _writePos);
        long read = Volatile.Read(ref _readPos);
        int free = Math.Max(0, _capacityFrames - (int)(write - read));
        int toWrite = Math.Min(frames, free);
        int written = 0;

        while (written < toWrite)
        {
            int idx = (int)(write % _capacityFrames);
            int chunk = Math.Min(toWrite - written, _capacityFrames - idx);
            interleavedStereo.Slice(written * 2, chunk * 2).CopyTo(_buffer.AsSpan(idx * 2, chunk * 2));
            write += chunk;
            written += chunk;
        }

        Volatile.Write(ref _writePos, write);
        return written;
    }

    /// <summary>
    /// Allocation-free, lock-free read called from the audio device callback thread.
    /// </summary>
    public int Read(Span<float> interleavedStereo, int frames, int expectedGeneration)
    {
        if (frames <= 0)
            return 0;

        if (expectedGeneration != Volatile.Read(ref _generation))
        {
            interleavedStereo.Slice(0, frames * 2).Clear();
            return 0;
        }

        long read = Volatile.Read(ref _readPos);
        long write = Volatile.Read(ref _writePos);
        int avail = (int)Math.Max(0, Math.Min(frames, write - read));
        int copied = 0;

        while (copied < avail)
        {
            int idx = (int)(read % _capacityFrames);
            int chunk = Math.Min(avail - copied, _capacityFrames - idx);
            _buffer.AsSpan(idx * 2, chunk * 2).CopyTo(interleavedStereo.Slice(copied * 2, chunk * 2));
            read += chunk;
            copied += chunk;
        }

        Volatile.Write(ref _readPos, read);

        if (copied < frames)
        {
            interleavedStereo.Slice(copied * 2, (frames - copied) * 2).Clear();
            if (!Ended)
                Interlocked.Increment(ref _underruns);
        }

        return copied;
    }
}
