using System.Collections.Concurrent;
using System.Text.Json;
using VGMPlayer.Core;

namespace VGMPlayer.Data;

public readonly record struct AnalysisProgressSnapshot(
    bool IsAnalyzing,
    int PendingCount,
    int CompletedCount,
    int FailedCount,
    int TotalCount,
    string? CurrentTrackLabel);

public sealed class AnalysisWorker : IDisposable
{
    private readonly record struct QueueItem(
        long TrackId,
        TrackPlaybackSettings Settings,
        string ConfigHash,
        bool Force,
        string DisplayLabel,
        long Sequence);

    private readonly VgmDatabase _db;
    private readonly ConcurrentQueue<QueueItem> _priorityQueue = new();
    private readonly ConcurrentQueue<QueueItem> _queue = new();
    private readonly ConcurrentDictionary<long, string> _enqueuedHashes = new();
    private readonly ConcurrentDictionary<long, string> _completedHashes = new();
    private readonly ConcurrentDictionary<long, string> _desiredHashes = new();
    private readonly object _progressLock = new();
    private readonly HashSet<long> _batchAllIds = [];
    private readonly HashSet<long> _batchCompletedIds = [];
    private readonly HashSet<long> _batchFailedIds = [];
    private readonly Dictionary<long, int> _queuedCounts = [];
    private readonly Dictionary<long, long> _latestSeqByTrack = [];
    private long _nextSequence;
    private long? _activeTrackId;
    private string? _currentTrackLabel;
    private readonly AutoResetEvent _signal = new(false);
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _workerThread;
    private int _activeCount;
    private volatile bool _disposed;

    public bool IsAnalyzing => Volatile.Read(ref _activeCount) > 0;
    public int PendingCount => GetProgressSnapshot().PendingCount;

    public AnalysisProgressSnapshot GetProgressSnapshot()
    {
        lock (_progressLock)
        {
            int total = _batchAllIds.Count;
            int completed = _batchCompletedIds.Count;
            int failed = _batchFailedIds.Count;
            int pending = Math.Max(0, total - completed - failed);
            bool isAnalyzing = Volatile.Read(ref _activeCount) > 0;
            return new AnalysisProgressSnapshot(isAnalyzing, pending, completed, failed, total, _currentTrackLabel);
        }
    }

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

    public bool Enqueue(long trackId, TrackPlaybackSettings settings, bool priority = false, bool force = false, string? displayLabel = null)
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

        string label = !string.IsNullOrWhiteSpace(displayLabel)
            ? displayLabel.Trim()
            : Path.GetFileNameWithoutExtension(settings.FilePath);
        long seq = Interlocked.Increment(ref _nextSequence);
        var item = new QueueItem(trackId, settings, hash, force, label, seq);
        if (priority || force)
        {
            _enqueuedHashes[trackId] = hash;
            RegisterEnqueuedForProgress(trackId, seq);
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
        RegisterEnqueuedForProgress(trackId, seq);
        _queue.Enqueue(item);
        _signal.Set();
        return true;
    }

    private void RegisterEnqueuedForProgress(long trackId, long seq)
    {
        lock (_progressLock)
        {
            int currentPending = Math.Max(0, _batchAllIds.Count - _batchCompletedIds.Count - _batchFailedIds.Count);
            if (currentPending == 0 && !_activeTrackId.HasValue)
            {
                _batchAllIds.Clear();
                _batchCompletedIds.Clear();
                _batchFailedIds.Clear();
            }

            _batchAllIds.Add(trackId);
            _batchCompletedIds.Remove(trackId);
            _batchFailedIds.Remove(trackId);
            _queuedCounts[trackId] = _queuedCounts.TryGetValue(trackId, out int c) ? c + 1 : 1;
            _latestSeqByTrack[trackId] = seq;
        }
    }

    private void MarkFinishedForProgress(long trackId, long seq, bool succeeded)
    {
        lock (_progressLock)
        {
            bool newerStillQueued = _latestSeqByTrack.TryGetValue(trackId, out long latest)
                                    && latest > seq
                                    && _queuedCounts.TryGetValue(trackId, out int queued)
                                    && queued > 1;
            if (newerStillQueued)
                return;

            if (succeeded)
            {
                _batchCompletedIds.Add(trackId);
                _batchFailedIds.Remove(trackId);
            }
            else
            {
                _batchFailedIds.Add(trackId);
                _batchCompletedIds.Remove(trackId);
            }
        }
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
        return Enqueue(track.Id, settings, priority, force: false, displayLabel: track.DisplayTitle);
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
                lock (_progressLock)
                {
                    _activeTrackId = item.TrackId;
                    _currentTrackLabel = item.DisplayLabel;
                }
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
                MarkFinishedForProgress(item.TrackId, item.Sequence, succeeded: true);
                AnalysisCompleted?.Invoke(rec);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                MarkFinishedForProgress(item.TrackId, item.Sequence, succeeded: false);
                AnalysisFailed?.Invoke(item.TrackId, ex.Message);
            }
            finally
            {
                Volatile.Write(ref _activeCount, 0);
                bool stillQueuedForTrack = false;
                lock (_progressLock)
                {
                    if (_activeTrackId == item.TrackId)
                    {
                        _activeTrackId = null;
                        _currentTrackLabel = null;
                    }
                    if (_queuedCounts.TryGetValue(item.TrackId, out int remaining))
                    {
                        if (remaining <= 1)
                            _queuedCounts.Remove(item.TrackId);
                        else
                        {
                            _queuedCounts[item.TrackId] = remaining - 1;
                            stillQueuedForTrack = true;
                        }
                    }
                    if (!stillQueuedForTrack &&
                        !_batchCompletedIds.Contains(item.TrackId) &&
                        !_batchFailedIds.Contains(item.TrackId))
                    {
                        _batchAllIds.Remove(item.TrackId);
                    }
                }
                if (!stillQueuedForTrack)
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
