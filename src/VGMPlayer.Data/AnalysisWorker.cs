using System.Collections.Concurrent;
using VGMPlayer.Core;

namespace VGMPlayer.Data;

public sealed class AnalysisWorker : IDisposable
{
    private readonly VgmDatabase _db;
    private readonly ConcurrentQueue<(long TrackId, TrackPlaybackSettings Settings)> _priorityQueue = new();
    private readonly ConcurrentQueue<(long TrackId, TrackPlaybackSettings Settings)> _queue = new();
    private readonly ConcurrentDictionary<long, byte> _enqueuedIds = new();
    private readonly ConcurrentDictionary<long, string> _completedHashes = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _workerThread;
    private volatile bool _disposed;

    public int PendingCount => _priorityQueue.Count + _queue.Count;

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

    public void Enqueue(long trackId, TrackPlaybackSettings settings, bool priority = false)
    {
        if (_disposed)
            return;

        if (priority)
        {
            _enqueuedIds.TryAdd(trackId, 0);
            _priorityQueue.Enqueue((trackId, settings));
            _signal.Set();
            return;
        }

        if (!_enqueuedIds.TryAdd(trackId, 0))
            return;

        _queue.Enqueue((trackId, settings));
        _signal.Set();
    }

    public void EnqueueIfNeeded(TrackRecord track, AppSettings appSettings, bool priority = false)
    {
        if (track.IsMissing)
            return;

        var settings = VgmDatabase.ResolvePlaybackSettings(track, appSettings);
        string desiredHash = settings.ComputeAnalysisConfigHash();
        if (track.Analysis is not null && string.Equals(track.Analysis.ConfigHash, desiredHash, StringComparison.Ordinal))
            return;

        Enqueue(track.Id, settings, priority);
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
                string desiredHash = item.Settings.ComputeAnalysisConfigHash();
                if (_completedHashes.TryGetValue(item.TrackId, out string? doneHash) &&
                    string.Equals(doneHash, desiredHash, StringComparison.Ordinal))
                    continue;

                var result = LoudnessAnalyzer.AnalyzeFile(item.Settings, token);
                var rec = new TrackAnalysisRecord(
                    item.TrackId,
                    result.ConfigHash,
                    result.IntegratedLufs,
                    result.TruePeakDb,
                    result.SamplePeakDb,
                    result.MeasuredTicks,
                    DateTime.UtcNow.ToString("O"));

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
                _enqueuedIds.TryRemove(item.TrackId, out _);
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
