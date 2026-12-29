using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using VGMPlayer.Native;

namespace VGMPlayer.Core;

public sealed record PcmPitchCacheEntry(
    string CacheKey,
    VgmSampleKey SampleKey,
    ulong RelStart,
    bool HasLoop,
    ulong RelLoop,
    VgmPcmSource Source,
    uint AnalysisVersion,
    ulong AnalysisOffset,
    ulong AnalysisCount,
    bool HasPitch,
    double CyclesPerSample,
    bool HasPeriodicity,
    double Periodicity,
    double? ManualCyclesPerSample,
    double? ManualRefHz,
    double? ManualRefSpeed,
    string UpdatedAt);

public interface IPcmPitchCacheStore
{
    IReadOnlyList<PcmPitchCacheEntry> LoadAllPcmPitchEntries();
    void SavePcmPitchEntry(PcmPitchCacheEntry entry);
    void SavePcmPitchEntries(IReadOnlyList<PcmPitchCacheEntry> entries)
    {
        foreach (var entry in entries)
            SavePcmPitchEntry(entry);
    }
}

/// <summary>
/// Manages persistent PCM sample pitch cache, manual overrides, and background autocorrelation analysis.
/// </summary>
public sealed class PcmPitchService : IDisposable
{
    private readonly record struct WorkItem(string CacheKey, VgmSampleKey SampleKey, VgmPcmVoiceStateV1 State, short[] Samples);

    private static readonly Regex NoteRegex = new(@"^\s*([A-Ga-g])([#b♯♭]?)(-?\d)\s*$", RegexOptions.Compiled);

    private readonly IPcmPitchCacheStore? _store;
    private readonly ConcurrentDictionary<string, PcmPitchCacheEntry> _cache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _inFlight = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<WorkItem> _queue = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _worker;
    private volatile bool _disposed;

    public PcmPitchService(IPcmPitchCacheStore? store = null)
    {
        _store = store;
        if (_store is not null)
        {
            foreach (var entry in _store.LoadAllPcmPitchEntries())
                _cache[entry.CacheKey] = entry;
        }

        _worker = new Thread(RunLoop)
        {
            Name = "VGMPlayer.PcmPitchWorker",
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
        };
        _worker.Start();
    }

    public bool TryGetEntry(string cacheKey, out PcmPitchCacheEntry entry)
        => _cache.TryGetValue(cacheKey, out entry!);

    public bool TryResolveCached(
        VgmSampleKey sampleKey,
        in VgmPcmVoiceStateV1 state,
        double a4Hz,
        out VgmPcmPitchInfo pitch,
        out bool isManual,
        out double? periodicity,
        out bool hasEntry,
        out string cacheKey)
    {
        ulong relStart = state.Start >= state.Origin ? state.Start - state.Origin : 0;
        bool hasLoop = ((VgmPcmValidFields)state.ValidFields).HasFlag(VgmPcmValidFields.Loop);
        ulong relLoop = hasLoop && state.Loop >= state.Origin ? state.Loop - state.Origin : 0;
        cacheKey = VgmPcmApi.BuildCacheKey(sampleKey, relStart, hasLoop, relLoop);

        pitch = new VgmPcmPitchInfo(VgmPcmSource.Autocorrelation, false, false, 0.0, null);
        isManual = false;
        periodicity = null;

        if (!_cache.TryGetValue(cacheKey, out var entry))
        {
            hasEntry = false;
            return false;
        }

        hasEntry = true;
        periodicity = entry.HasPeriodicity ? entry.Periodicity : null;

        // Priority 1: Manual user override (never overwritten by automatic analysis)
        if (entry.ManualCyclesPerSample.HasValue && entry.ManualCyclesPerSample.Value > 0.0)
        {
            var manualDef = new VgmPcmDefinitionInfo(
                VgmPcmSource.ExternalAnalysis,
                entry.SampleKey,
                entry.RelStart,
                entry.RelLoop,
                entry.HasLoop,
                entry.ManualCyclesPerSample.Value,
                HasPitch: true,
                AnalysisVersion: 0,
                AnalysisOffset: 0,
                AnalysisCount: 0,
                HasPeriodicity: false,
                Periodicity: 0.0,
                HasConfidence: true,
                Confidence: 1.0);

            if (VgmPcmApi.TryResolve(sampleKey, state, manualDef, a4Hz, out pitch))
            {
                isManual = true;
                return true;
            }
        }

        // Priority 2: Cached automatic autocorrelation analysis
        if (entry.HasPitch && entry.AnalysisVersion == 1 && entry.CyclesPerSample > 0.0)
        {
            var autoDef = new VgmPcmDefinitionInfo(
                VgmPcmSource.Autocorrelation,
                entry.SampleKey,
                entry.RelStart,
                entry.RelLoop,
                entry.HasLoop,
                entry.CyclesPerSample,
                HasPitch: true,
                AnalysisVersion: entry.AnalysisVersion,
                AnalysisOffset: entry.AnalysisOffset,
                AnalysisCount: entry.AnalysisCount,
                HasPeriodicity: entry.HasPeriodicity,
                Periodicity: entry.Periodicity,
                HasConfidence: false,
                Confidence: 0.0);

            return VgmPcmApi.TryResolve(sampleKey, state, autoDef, a4Hz, out pitch);
        }

        return false;
    }

    public bool EnqueueAnalysis(string cacheKey, VgmSampleKey sampleKey, VgmPcmVoiceStateV1 state, short[] samples)
    {
        if (_disposed || samples.Length == 0)
            return false;

        if (!_inFlight.TryAdd(cacheKey, 0))
            return false;

        _queue.Enqueue(new WorkItem(cacheKey, sampleKey, state, samples));
        _signal.Set();
        return true;
    }

    public void SetManualPitch(
        string cacheKey,
        VgmSampleKey sampleKey,
        ulong relStart,
        bool hasLoop,
        ulong relLoop,
        double refHz,
        double refSpeed)
    {
        if (!double.IsFinite(refHz) || refHz <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(refHz));
        if (!double.IsFinite(refSpeed) || refSpeed <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(refSpeed));

        double cycles = refHz / refSpeed;
        var now = DateTime.UtcNow.ToString("O");
        PcmPitchCacheEntry updated;

        if (_cache.TryGetValue(cacheKey, out var existing))
        {
            updated = existing with
            {
                ManualCyclesPerSample = cycles,
                ManualRefHz = refHz,
                ManualRefSpeed = refSpeed,
                UpdatedAt = now,
            };
        }
        else
        {
            updated = new PcmPitchCacheEntry(
                cacheKey,
                sampleKey,
                relStart,
                hasLoop,
                relLoop,
                VgmPcmSource.Reference,
                AnalysisVersion: 0,
                AnalysisOffset: 0,
                AnalysisCount: 0,
                HasPitch: false,
                CyclesPerSample: 0.0,
                HasPeriodicity: false,
                Periodicity: 0.0,
                ManualCyclesPerSample: cycles,
                ManualRefHz: refHz,
                ManualRefSpeed: refSpeed,
                UpdatedAt: now);
        }

        _cache[cacheKey] = updated;
        _store?.SavePcmPitchEntry(updated);
    }

    public void ClearManualPitch(string cacheKey)
    {
        if (!_cache.TryGetValue(cacheKey, out var existing))
            return;

        var updated = existing with
        {
            ManualCyclesPerSample = null,
            ManualRefHz = null,
            ManualRefSpeed = null,
            UpdatedAt = DateTime.UtcNow.ToString("O"),
        };

        _cache[cacheKey] = updated;
        _store?.SavePcmPitchEntry(updated);
    }

    public static bool TryParseNoteOrHz(string text, double a4Hz, out double hz)
    {
        hz = 0.0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        string trimmed = text.Trim();
        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double directHz) &&
            double.IsFinite(directHz) && directHz is >= 16.0 and <= 24000.0)
        {
            hz = directHz;
            return true;
        }

        var m = NoteRegex.Match(trimmed);
        if (!m.Success)
            return false;

        int semitone = char.ToUpperInvariant(m.Groups[1].Value[0]) switch
        {
            'C' => 0,
            'D' => 2,
            'E' => 4,
            'F' => 5,
            'G' => 7,
            'A' => 9,
            'B' => 11,
            _ => -1,
        };
        if (semitone < 0)
            return false;

        string acc = m.Groups[2].Value;
        if (acc is "#" or "♯") semitone++;
        else if (acc is "b" or "♭") semitone--;

        if (!int.TryParse(m.Groups[3].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int octave))
            return false;

        int midi = (octave + 1) * 12 + semitone;
        if (midi is < 0 or > 127)
            return false;

        hz = a4Hz * Math.Pow(2.0, (midi - 69) / 12.0);
        return double.IsFinite(hz) && hz > 0.0;
    }

    private void RunLoop()
    {
        var token = _cts.Token;
        var pendingWrites = new List<PcmPitchCacheEntry>(16);
        long firstPendingTick = 0;
        const int MaxBatchSize = 16;
        const long MaxBatchDelayMs = 250;

        while (!token.IsCancellationRequested)
        {
            if (!_queue.TryDequeue(out var item))
            {
                if (pendingWrites.Count > 0)
                {
                    long elapsed = Environment.TickCount64 - firstPendingTick;
                    if (elapsed >= MaxBatchDelayMs)
                    {
                        FlushPendingWrites(pendingWrites);
                        continue;
                    }
                    int waitMs = (int)Math.Clamp(MaxBatchDelayMs - elapsed, 10, 250);
                    _signal.WaitOne(waitMs);
                }
                else
                {
                    _signal.WaitOne(250);
                }
                continue;
            }

            try
            {
                var def = VgmPcmApi.Analyze(item.State, item.Samples);
                var now = DateTime.UtcNow.ToString("O");
                var entry = _cache.AddOrUpdate(
                    item.CacheKey,
                    _ => new PcmPitchCacheEntry(
                        item.CacheKey,
                        def.Key,
                        def.Start,
                        def.HasLoop,
                        def.Loop,
                        def.Source,
                        def.AnalysisVersion,
                        def.AnalysisOffset,
                        def.AnalysisCount,
                        def.HasPitch,
                        def.CyclesPerSample,
                        def.HasPeriodicity,
                        def.Periodicity,
                        ManualCyclesPerSample: null,
                        ManualRefHz: null,
                        ManualRefSpeed: null,
                        UpdatedAt: now),
                    (_, existing) => existing with
                    {
                        SampleKey = def.Key,
                        RelStart = def.Start,
                        HasLoop = def.HasLoop,
                        RelLoop = def.Loop,
                        Source = def.Source,
                        AnalysisVersion = def.AnalysisVersion,
                        AnalysisOffset = def.AnalysisOffset,
                        AnalysisCount = def.AnalysisCount,
                        HasPitch = def.HasPitch,
                        CyclesPerSample = def.CyclesPerSample,
                        HasPeriodicity = def.HasPeriodicity,
                        Periodicity = def.Periodicity,
                        UpdatedAt = now,
                    });

                if (pendingWrites.Count == 0)
                    firstPendingTick = Environment.TickCount64;
                pendingWrites.Add(entry);
                if (pendingWrites.Count >= MaxBatchSize)
                    FlushPendingWrites(pendingWrites);
            }
            catch
            {
                // Ignore analysis failures on malformed/transient samples
            }
            finally
            {
                _inFlight.TryRemove(item.CacheKey, out _);
            }
        }

        if (pendingWrites.Count > 0)
            FlushPendingWrites(pendingWrites);
    }

    private void FlushPendingWrites(List<PcmPitchCacheEntry> pendingWrites)
    {
        if (pendingWrites.Count == 0)
            return;
        try
        {
            _store?.SavePcmPitchEntries(pendingWrites);
        }
        catch
        {
            // Ignore persistence failures during shutdown
        }
        finally
        {
            pendingWrites.Clear();
        }
    }

    public bool Shutdown(TimeSpan timeout)
    {
        if (_disposed)
            return true;
        _disposed = true;
        _cts.Cancel();
        _signal.Set();
        bool exited = _worker.Join(timeout);
        if (exited)
        {
            _signal.Dispose();
            _cts.Dispose();
        }
        return exited;
    }

    public void Dispose()
    {
        Shutdown(TimeSpan.FromSeconds(1.5));
    }
}
