using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using VGMPlayer.Core;

namespace VGMPlayer.App.Audio;

public sealed class WasapiAudioOutput : IAudioOutput
{
    private readonly object _sync = new();
    private WasapiOut? _wasapiOut;
    private MMDevice? _device;
    private int _latencyMs = 100;

    public int LatencyMs => _latencyMs;
    public int EstimatedOutputDelayMs => _latencyMs;

    public static IReadOnlyList<AudioDeviceInfo> EnumerateDevices()
    {
        var list = new List<AudioDeviceInfo>
        {
            new(string.Empty, AppLanguage.T("既定の再生デバイス", "Default Playback Device"), true)
        };

        try
        {
            using var enumerator = new MMDeviceEnumerator();
            string? defaultId = null;
            try
            {
                using var def = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                defaultId = def.ID;
            }
            catch
            {
                // No default device available
            }

            foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                using (dev)
                {
                    bool isDef = string.Equals(dev.ID, defaultId, StringComparison.Ordinal);
                    list.Add(new AudioDeviceInfo(dev.ID, isDef ? $"{dev.FriendlyName} {AppLanguage.T("(既定)", "(Default)")}" : dev.FriendlyName, false));
                }
            }
        }
        catch
        {
            // Keep default entry only
        }

        return list;
    }

    public void Start(PcmRingBuffer buffer, uint sampleRate, string? deviceId, int latencyMs)
    {
        lock (_sync)
        {
            StopInternal();
            _latencyMs = Math.Clamp(latencyMs, 20, 500);

            using var enumerator = new MMDeviceEnumerator();
            _device = !string.IsNullOrWhiteSpace(deviceId)
                ? TryGetDevice(enumerator, deviceId) ?? enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)
                : enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);

            int generation = buffer.Generation;
            var provider = new RingBufferWaveProvider(buffer, (int)sampleRate, generation);
            int mixRate = _device.AudioClient.MixFormat.SampleRate;

            IWaveProvider outputProvider = provider;
            if (mixRate != (int)sampleRate)
            {
                var resampled = new WdlResamplingSampleProvider(provider.ToSampleProvider(), mixRate);
                outputProvider = resampled.ToWaveProvider();
            }

            _wasapiOut = new WasapiOut(_device, AudioClientShareMode.Shared, useEventSync: true, latency: _latencyMs);
            _wasapiOut.Init(outputProvider);
            _wasapiOut.Play();
        }
    }

    public void Pause()
    {
        lock (_sync)
        {
            _wasapiOut?.Pause();
        }
    }

    public void Resume()
    {
        lock (_sync)
        {
            _wasapiOut?.Play();
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            StopInternal();
        }
    }

    public void Dispose()
    {
        Stop();
    }

    private void StopInternal()
    {
        var wasapi = _wasapiOut;
        _wasapiOut = null;
        if (wasapi is not null)
        {
            try { wasapi.Stop(); } catch { }
            try { wasapi.Dispose(); } catch { }
        }

        var dev = _device;
        _device = null;
        if (dev is not null)
        {
            try { dev.Dispose(); } catch { }
        }
    }

    private static MMDevice? TryGetDevice(MMDeviceEnumerator enumerator, string id)
    {
        try
        {
            var dev = enumerator.GetDevice(id);
            if (dev.State == DeviceState.Active)
                return dev;
            dev.Dispose();
        }
        catch
        {
            // Fall back to default endpoint
        }
        return null;
    }

    private sealed class RingBufferWaveProvider : IWaveProvider
    {
        private readonly PcmRingBuffer _ring;
        private readonly int _generation;

        public WaveFormat WaveFormat { get; }

        public RingBufferWaveProvider(PcmRingBuffer ring, int sampleRate, int generation)
        {
            _ring = ring;
            _generation = generation;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 2);
        }

        public int Read(byte[] buffer, int offset, int count)
        {
            int frameBytes = 8; // 2 channels * 4 bytes float32
            int frames = count / frameBytes;
            if (frames <= 0)
                return 0;

            Span<float> floats = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(offset, frames * frameBytes));
            _ring.Read(floats, frames, _generation);
            return frames * frameBytes;
        }
    }
}
