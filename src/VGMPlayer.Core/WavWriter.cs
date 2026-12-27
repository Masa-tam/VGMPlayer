using System.Buffers.Binary;
using VGMPlayer.Native;

namespace VGMPlayer.Core;

public sealed record WavExportOptions(
    string OutputPath,
    VgmWavFormat Format,
    uint SampleRate,
    bool ApplyDsp,
    bool ApplyChipControls,
    bool LoudnessEnabled,
    double TargetLufs,
    double? MeasuredLufs,
    double MaxBoostDb,
    EqConfiguration Eq,
    float MasterVolume,
    IReadOnlyDictionary<VgmChipKey, (double Gain, bool Mute, bool Solo)>? ChipControls = null);

public static class WavExporter
{
    private const uint MaxRiffDataBytes = uint.MaxValue - 36;

    public static void Export(
        TrackPlaybackSettings settings,
        WavExportOptions export,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (settings.LoopMode == LoopModeSetting.Unbounded)
            throw new InvalidOperationException(AppLanguage.T("無期限ループ設定の曲は WAV 出力できません。", "Cannot export a track configured for unbounded looping to WAV."));

        byte[] data = File.ReadAllBytes(settings.FilePath);
        var headerLoop = VgmHeaderReader.ReadLoopInfo(data);
        var (limits, defaults) = VgmPlayerHandle.GetDefaults();

        using var player = new VgmPlayerHandle();
        player.AddStandard();
        player.Probe(data, settings.ParseMode, limits);
        var info = player.GetInfo();

        if (info.LoopTicks > 0 && settings.LoopMode == LoopModeSetting.Unbounded)
            throw new InvalidOperationException(AppLanguage.T("無期限ループ設定の曲は WAV 出力できません。", "Cannot export a track configured for unbounded looping to WAV."));

        var adjustedSettings = settings with { SampleRate = export.SampleRate };
        var plan = LoopOptionsBuilder.Build(info, headerLoop, adjustedSettings, limits, defaults);
        if (plan.IsUnbounded)
            throw new InvalidOperationException(AppLanguage.T("無期限ループ設定の曲は WAV 出力できません。", "Cannot export a track configured for unbounded looping to WAV."));

        ExternalBankLoader.ApplyCoreChoices(player, settings.CoreChoices);
        ExternalBankLoader.OpenWithBanks(player, plan.OpenConfig, settings.Banks);

        if (export.ApplyDsp && export.ApplyChipControls && export.ChipControls is not null)
        {
            var tracks = player.GetTracks();
            foreach (var tr in tracks)
            {
                if (export.ChipControls.TryGetValue(tr.Key, out var ctrl))
                {
                    player.SetTrackControl(tr.Key, VgmControlField.Gain, ctrl.Gain);
                    player.SetTrackControl(tr.Key, VgmControlField.Mute, ctrl.Mute ? 1.0 : 0.0);
                    player.SetTrackControl(tr.Key, VgmControlField.Solo, ctrl.Solo ? 1.0 : 0.0);
                }
            }
        }

        string tempPath = export.OutputPath + $".{Guid.NewGuid():N}.tmp";
        string? outDir = Path.GetDirectoryName(Path.GetFullPath(export.OutputPath));
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);

        try
        {
            if (!export.ApplyDsp)
            {
                using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
                {
                    player.WriteWav(export.Format, fs);
                    fs.Flush();
                }
                progress?.Report(1.0);
            }
            else
            {
                ExportWithDsp(player, export, tempPath, progress, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(tempPath, export.OutputPath, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    private static void ExportWithDsp(
        VgmPlayerHandle player,
        WavExportOptions export,
        string tempPath,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var pos = player.GetPosition();
        ulong totalFrames = pos.HasTotal ? pos.TotalFrames : 0;

        var dsp = new AudioDspPipeline(export.SampleRate);
        dsp.ConfigureLoudness(export.LoudnessEnabled, export.TargetLufs, export.MeasuredLufs, export.MaxBoostDb);
        dsp.ConfigureEq(export.Eq);
        dsp.SetMasterVolume(export.MasterVolume, immediate: true);
        dsp.SetLimiter(true, -1.0);

        int lookaheadToDiscard = dsp.LimiterLookaheadSamples;

        using var writer = new RiffWavWriter(tempPath, export.SampleRate, 2, export.Format);
        const ulong chunkFrames = 2048;
        float[] pcm = new float[chunkFrames * 2];
        ulong processed = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ulong got = player.Pull(pcm, chunkFrames);
            if (got == 0)
                break;

            int n = (int)got;
            dsp.Process(pcm, n, updateMeters: false);

            int writeStart = 0;
            int writeCount = n;
            if (lookaheadToDiscard > 0)
            {
                int skip = Math.Min(lookaheadToDiscard, n);
                lookaheadToDiscard -= skip;
                writeStart = skip;
                writeCount = n - skip;
            }

            if (writeCount > 0)
                writer.WriteFrames(pcm.AsSpan(writeStart * 2, writeCount * 2), writeCount);

            processed += got;
            if (totalFrames > 0)
                progress?.Report(Math.Clamp((double)processed / totalFrames, 0.0, 0.99));
        }

        // Flush limiter lookahead tail with silence so total output duration matches exactly
        int tailFrames = dsp.LimiterLookaheadSamples - lookaheadToDiscard;
        if (tailFrames > 0)
        {
            int remaining = tailFrames;
            while (remaining > 0)
            {
                int n = Math.Min(remaining, (int)chunkFrames);
                pcm.AsSpan(0, n * 2).Clear();
                dsp.Process(pcm, n, updateMeters: false);
                writer.WriteFrames(pcm.AsSpan(0, n * 2), n);
                remaining -= n;
            }
        }

        writer.FinalizeHeader();
        progress?.Report(1.0);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Ignore cleanup failure
        }
    }
}

public sealed class RiffWavWriter : IDisposable
{
    private readonly FileStream _stream;
    private readonly uint _sampleRate;
    private readonly ushort _channels;
    private readonly VgmWavFormat _format;
    private readonly ushort _bytesPerSample;
    private readonly byte[] _scratch;
    private long _dataBytesWritten;
    private bool _finalized;

    public RiffWavWriter(string path, uint sampleRate, ushort channels, VgmWavFormat format)
    {
        _sampleRate = sampleRate;
        _channels = channels;
        _format = format;
        _bytesPerSample = format == VgmWavFormat.S16 ? (ushort)2 : (ushort)4;
        _scratch = new byte[4096 * channels * _bytesPerSample];
        _stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 65536);

        // Placeholder 44-byte RIFF header
        Span<byte> header = stackalloc byte[44];
        header.Clear();
        _stream.Write(header);
    }

    public void WriteFrames(ReadOnlySpan<float> interleavedSamples, int frames)
    {
        if (frames <= 0)
            return;

        int totalSamples = frames * _channels;
        long bytesToAdd = (long)totalSamples * _bytesPerSample;
        if (_dataBytesWritten + bytesToAdd > uint.MaxValue - 36L)
            throw new InvalidOperationException(AppLanguage.T("WAV データサイズが RIFF 形式の上限（約 4 GiB）を超過しました。", "WAV data size exceeded the RIFF format limit (~4 GiB)."));

        int sampleOffset = 0;
        while (sampleOffset < totalSamples)
        {
            int maxSamples = _scratch.Length / _bytesPerSample;
            int batch = Math.Min(totalSamples - sampleOffset, maxSamples);

            if (_format == VgmWavFormat.S16)
            {
                for (int i = 0; i < batch; i++)
                {
                    float s = interleavedSamples[sampleOffset + i];
                    if (!float.IsFinite(s)) s = 0f;
                    s = Math.Clamp(s, -1.0f, 1.0f);
                    short v = (short)Math.Clamp(Math.Round(s * 32767.0f), short.MinValue, short.MaxValue);
                    BinaryPrimitives.WriteInt16LittleEndian(_scratch.AsSpan(i * 2, 2), v);
                }
                _stream.Write(_scratch, 0, batch * 2);
            }
            else
            {
                for (int i = 0; i < batch; i++)
                {
                    float s = interleavedSamples[sampleOffset + i];
                    if (!float.IsFinite(s)) s = 0f;
                    BinaryPrimitives.WriteSingleLittleEndian(_scratch.AsSpan(i * 4, 4), s);
                }
                _stream.Write(_scratch, 0, batch * 4);
            }

            sampleOffset += batch;
        }

        _dataBytesWritten += bytesToAdd;
    }

    public void FinalizeHeader()
    {
        if (_finalized)
            return;

        Span<byte> header = stackalloc byte[44];
        "RIFF"u8.CopyTo(header[0..4]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..8], (uint)(36 + _dataBytesWritten));
        "WAVE"u8.CopyTo(header[8..12]);
        "fmt "u8.CopyTo(header[12..16]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..20], 16u);
        ushort audioFormat = _format == VgmWavFormat.S16 ? (ushort)1 : (ushort)3;
        BinaryPrimitives.WriteUInt16LittleEndian(header[20..22], audioFormat);
        BinaryPrimitives.WriteUInt16LittleEndian(header[22..24], _channels);
        BinaryPrimitives.WriteUInt32LittleEndian(header[24..28], _sampleRate);
        ushort blockAlign = (ushort)(_channels * _bytesPerSample);
        BinaryPrimitives.WriteUInt32LittleEndian(header[28..32], _sampleRate * blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(header[32..34], blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(header[34..36], (ushort)(_bytesPerSample * 8));
        "data"u8.CopyTo(header[36..40]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[40..44], (uint)_dataBytesWritten);

        _stream.Seek(0, SeekOrigin.Begin);
        _stream.Write(header);
        _stream.Flush();
        _finalized = true;
    }

    public void Dispose()
    {
        if (!_finalized)
        {
            try { FinalizeHeader(); } catch { }
        }
        _stream.Dispose();
    }
}
