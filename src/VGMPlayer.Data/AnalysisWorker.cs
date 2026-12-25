using System.Collections.Concurrent;
using System.Text.Json;
using VGMPlayer.Core;

namespace VGMPlayer.Data;

public sealed class AnalysisWorker : IDisposable
{
    private readonly record struct QueueItem(long TrackId, TrackPlaybackSettings Settings, string ConfigHash, bool Force);

    private readonly VgmDatabase _db;
    private readonly ConcurrentQueue<QueueItem> _priorityQueue = new();
    private readonly ConcurrentQueue<QueueItem> _queue = new();
    private readonly ConcurrentDictionary<long, string> _enqueuedHashes = new();
    private readonly ConcurrentDictionary<long, string> _completedHashes = new();
    private readonly ConcurrentDictionary<long, string> _desiredHashes = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _workerThread;
    private int _activeCount;
    private volatile bool _disposed;

    public bool IsAnalyzing => Volatile.Read(ref _activeCount) > 0;
    public int PendingCount => _priorityQueue.Count + _queue.Count + Volatile.Read(ref _activeCount);

    public event Action<TrackAnalysisRecord>? AnalysisCompleted;
    public event Action<long, string>? AnalysisFailed;

    public AnalysisWorker(VgmDatabase db)
    {
        _db = db;
        _workerThread = new Thread(RunLoop)
        {
            Name = "VGMPlayer.AnalysisWorker",
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
        };
        _workerThread.Start();
    }

    public void InvalidateTrack(long trackId)
    {
        _completedHashes.TryRemove(trackId, out _);
        _enqueuedHashes.TryRemove(trackId, out _);
        _desiredHashes.TryRemove(trackId, out _);
    }

    public bool Enqueue(long trackId, TrackPlaybackSettings settings, bool priority = false, bool force = false)
    {
        if (_disposed)
            return false;

        string hash = settings.ComputeAnalysisConfigHash();
        _desiredHashes[trackId] = hash;
        if (force)
            _completedHashes.TryRemove(trackId, out _);
        else if (_completedHashes.TryGetValue(trackId, out string? doneHash) &&
                 string.Equals(doneHash, hash, StringComparison.Ordinal))
            return false;

        var item = new QueueItem(trackId, settings, hash, force);
        if (priority || force)
        {
            _enqueuedHashes[trackId] = hash;
            if (priority)
                _priorityQueue.Enqueue(item);
            else
                _queue.Enqueue(item);
            _signal.Set();
            return true;
        }

        if (_enqueuedHashes.TryGetValue(trackId, out string? queuedHash) &&
            string.Equals(queuedHash, hash, StringComparison.Ordinal))
            return false;

        _enqueuedHashes[trackId] = hash;
        _queue.Enqueue(item);
        _signal.Set();
        return true;
    }

    public bool EnqueueIfNeeded(TrackRecord track, AppSettings appSettings, bool priority = false)
    {
        if (track.IsMissing || track.Status is "エラー" or "欠損")
            return false;

        var settings = VgmDatabase.ResolvePlaybackSettings(track, appSettings);
        string desiredHash = settings.ComputeAnalysisConfigHash();
        _desiredHashes[track.Id] = desiredHash;

        if (VgmDatabase.IsAnalysisValid(track, appSettings, desiredHash))
            return false;

        // DB cache is missing, stale, or corrupt — do not let stale in-memory completion block re-analysis.
        if (!priority &&
            _enqueuedHashes.TryGetValue(track.Id, out string? queuedHash) &&
            string.Equals(queuedHash, desiredHash, StringComparison.Ordinal))
            return false;

        _completedHashes.TryRemove(track.Id, out _);
        return Enqueue(track.Id, settings, priority, force: false);
    }

    private void RunLoop()
    {
        var token = _cts.Token;
        while (!token.IsCancellationRequested)
        {
            if (!_priorityQueue.TryDequeue(out var item) && !_queue.TryDequeue(out item))
            {
                _signal.WaitOne(250);
                continue;
            }

            try
            {
                if (!item.Force &&
                    _desiredHashes.TryGetValue(item.TrackId, out string? latestBefore) &&
                    !string.Equals(latestBefore, item.ConfigHash, StringComparison.Ordinal))
                    continue;

                if (!item.Force &&
                    _completedHashes.TryGetValue(item.TrackId, out string? doneHash) &&
                    string.Equals(doneHash, item.ConfigHash, StringComparison.Ordinal))
                    continue;

                Volatile.Write(ref _activeCount, 1);
                var result = LoudnessAnalyzer.AnalyzeFile(item.Settings, token);
                if (!item.Force &&
                    _desiredHashes.TryGetValue(item.TrackId, out string? latestAfter) &&
                    !string.Equals(latestAfter, item.ConfigHash, StringComparison.Ordinal))
                    continue;

                double integratedLufs = double.IsFinite(result.IntegratedLufs) ? result.IntegratedLufs : -99.0;
                double truePeakDb = double.IsFinite(result.TruePeakDb) ? result.TruePeakDb : -180.0;
                double samplePeakDb = double.IsFinite(result.SamplePeakDb) ? result.SamplePeakDb : -180.0;

                string coresJson = result.AnalyzedCores is not null && result.AnalyzedCores.Count > 0
                    ? JsonSerializer.Serialize(result.AnalyzedCores, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })
                    : string.Empty;

                var rec = new TrackAnalysisRecord(
                    item.TrackId,
                    result.ConfigHash,
                    integratedLufs,
                    truePeakDb,
                    samplePeakDb,
                    result.MeasuredTicks,
                    DateTime.UtcNow.ToString("O"),
                    coresJson);

                _db.SaveAnalysis(rec);
                _completedHashes[item.TrackId] = result.ConfigHash;
                AnalysisCompleted?.Invoke(rec);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                AnalysisFailed?.Invoke(item.TrackId, ex.Message);
            }
            finally
            {
                Volatile.Write(ref _activeCount, 0);
                _enqueuedHashes.TryRemove(new KeyValuePair<long, string>(item.TrackId, item.ConfigHash));
            }
        }
    }

    public bool Shutdown(TimeSpan timeout)
    {
        if (_disposed)
            return true;
        _disposed = true;
        _cts.Cancel();
        _signal.Set();
        bool exited = _workerThread.Join(timeout);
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
