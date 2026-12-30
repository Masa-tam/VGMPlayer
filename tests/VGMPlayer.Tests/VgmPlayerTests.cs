using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using VGMPlayer.Core;
using VGMPlayer.Data;
using VGMPlayer.Native;
using Xunit;

namespace VGMPlayer.Tests;

public sealed class VgmPlayerTests : IDisposable
{
    private readonly string _tempDir;

    public VgmPlayerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"vgmplayer_tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore cleanup failures
        }
    }

    [Fact]
    public unsafe void NativeLibrary_AbiAndStructSizes_MatchSpec()
    {
        var lib = VgmPlayLibrary.Load();
        Assert.NotEqual(IntPtr.Zero, lib.Handle);
        Assert.Equal(344, sizeof(VgmPlayerApiV1));
        Assert.Equal(88, sizeof(VgmPeakInfoV1));
        Assert.Equal(96, sizeof(VgmVoicePeakV1));
        Assert.Equal(56, sizeof(VgmPlayerPeakApiV1));
        Assert.Equal(72, sizeof(VgmPlayerLimits));
        Assert.Equal(144, sizeof(VgmPlayerOptions));
        Assert.Equal(128, sizeof(VgmPlayerInfo));
        Assert.Equal(32, sizeof(VgmPlayerChip));
        Assert.Equal(72, sizeof(VgmPlayerVolume));
        Assert.Equal(24, sizeof(VgmPlayerPitch));
        Assert.Equal(56, sizeof(VgmPlayerSampleKey));
        Assert.Equal(144, sizeof(VgmPcmVoiceStateV1));
        Assert.Equal(176, sizeof(VgmPlayerPcmState));
        Assert.Equal(144, sizeof(VgmPlayerPcmDefinition));
        Assert.Equal(48, sizeof(VgmPlayerPcmPitch));
        Assert.Equal(96, sizeof(VgmPlayerPcmApiV1));
        Assert.Equal(56, sizeof(VgmPlayerCore));
        Assert.Equal(128, sizeof(VgmPlayerTrack));
        Assert.Equal(80, sizeof(VgmPlayerPosition));
        Assert.Equal(64, sizeof(VgmPlayerDiagnostic));
        Assert.Equal(40, sizeof(VgmPlayerVoice));
        Assert.Equal(64, sizeof(VgmVoiceStateV1));
        Assert.Equal(32, sizeof(VgmPlayerTap));
        Assert.Equal(88, sizeof(VgmPlayerEvent));

        using var player = new VgmPlayerHandle(lib);
        player.AddStandard();
        Assert.True(player.CoreCount() >= 50);
    }

    [Fact]
    public void VgmHeaderReader_ReadsLoopBaseAndModifier_ForVgmAndVgz()
    {
        byte[] vgm = BuildTestLoopedVgm(loopBase: 0, loopModifier: 0x20); // 2 passes -> 1 repeat
        var info = VgmHeaderReader.ReadLoopInfo(vgm);
        Assert.Equal(0x160u, info.Version);
        Assert.Equal(0x20, info.LoopModifier);
        Assert.Equal(1, info.AutoRepeats);

        // Compress to VGZ
        byte[] vgz;
        using (var ms = new MemoryStream())
        {
            using (var gz = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                gz.Write(vgm);
            vgz = ms.ToArray();
        }
        var gzInfo = VgmHeaderReader.ReadLoopInfo(vgz);
        Assert.Equal(1, gzInfo.AutoRepeats);

        // Zero modifier -> default 1 pass -> 0 extra repeats
        byte[] defVgm = BuildTestLoopedVgm(loopBase: 0, loopModifier: 0);
        Assert.Equal(0, VgmHeaderReader.ReadLoopInfo(defVgm).AutoRepeats);
    }

    [Fact]
    public void LoopOptionsBuilder_MapsWrapAroundFadeCorrectly()
    {
        var (limits, defaults) = VgmPlayerHandle.GetDefaults();
        var loopedInfo = new VgmInfo(0x160, 44100, 22050, 44100, 22050, 1, new string[11]);
        var headerLoop = new VgmHeaderLoopInfo(0x160, 0, 0, 0);

        // Repeats=0, Fade=3s -> UNBOUNDED with limit_ticks = 44100 + 3*44100
        var plan0 = LoopOptionsBuilder.Build(
            loopedInfo, headerLoop,
            new TrackPlaybackSettings { FilePath = "dummy.vgm", LoopMode = LoopModeSetting.Auto, FadeSeconds = 3.0 },
            limits, defaults);
        Assert.False(plan0.IsUnbounded);
        Assert.Equal(VgmLoopMode.Unbounded, plan0.OpenConfig.LoopMode);
        Assert.Equal(44100UL + 3UL * 44100UL, plan0.OpenConfig.LimitTicks);
        Assert.Equal(3.0, plan0.OpenConfig.FadeSeconds);

        // Repeats=2, Fade=5s -> 44100 + 2*22050 + 5*44100
        var plan2 = LoopOptionsBuilder.Build(
            loopedInfo, headerLoop,
            new TrackPlaybackSettings { FilePath = "dummy.vgm", LoopMode = LoopModeSetting.Repeats, Repeats = 2, FadeSeconds = 5.0 },
            limits, defaults);
        Assert.Equal(44100UL + 2UL * 22050UL + 5UL * 44100UL, plan2.OpenConfig.LimitTicks);

        // Unbounded
        var planInf = LoopOptionsBuilder.Build(
            loopedInfo, headerLoop,
            new TrackPlaybackSettings { FilePath = "dummy.vgm", LoopMode = LoopModeSetting.Unbounded, FadeSeconds = 3.0 },
            limits, defaults);
        Assert.True(planInf.IsUnbounded);
        Assert.Equal(0UL, planInf.OpenConfig.LimitTicks);
        Assert.Equal(ulong.MaxValue, planInf.LimitsConfig.StreamWrites);

        // Non-looped
        var noLoopInfo = new VgmInfo(0x150, 44100, 0, 44100, 0, 1, new string[11]);
        var planNoLoop = LoopOptionsBuilder.Build(
            noLoopInfo, headerLoop,
            new TrackPlaybackSettings { FilePath = "dummy.vgm", LoopMode = LoopModeSetting.Auto, FadeSeconds = 3.0 },
            limits, defaults);
        Assert.Equal(VgmLoopMode.Repeat, planNoLoop.OpenConfig.LoopMode);
        Assert.Equal(0.0, planNoLoop.OpenConfig.FadeSeconds);
    }

    [Fact]
    public void BiquadEq15_FlatAndBoostAndAutoPreamp_WorkAsExpected()
    {
        var eq = new BiquadEq15(48000);
        eq.Configure(new EqConfiguration(true, 0.0, true, new double[15]));
        Assert.InRange(eq.EvaluateMagnitudeDb(1000.0), -0.05, 0.05);

        var bands = new double[15];
        bands[8] = 6.0; // 1 kHz
        eq.Configure(new EqConfiguration(true, 0.0, false, bands));
        Assert.InRange(eq.EvaluateMagnitudeDb(1000.0), 5.5, 6.5);

        eq.Configure(new EqConfiguration(true, 0.0, true, bands));
        Assert.Equal(-6.0, eq.EffectivePreampDb, precision: 3);
        Assert.InRange(eq.EvaluateMagnitudeDb(1000.0), -0.5, 0.5);
    }

    [Fact]
    public void TruePeakLimiter_ClampsOvershootBelowCeiling()
    {
        var limiter = new TruePeakLimiter(48000, -1.0);
        double ceiling = Math.Pow(10.0, -1.0 / 20.0);
        const int frames = 4096;
        float[] pcm = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            float v = 3.0f * MathF.Sin(2f * MathF.PI * 1000f * i / 48000f);
            pcm[i * 2] = v;
            pcm[i * 2 + 1] = -v;
        }

        limiter.ProcessInPlace(pcm, frames);
        float maxAbs = 0f;
        foreach (float s in pcm)
            maxAbs = Math.Max(maxAbs, Math.Abs(s));

        Assert.True(maxAbs <= ceiling + 1e-4, $"Expected <= {ceiling}, got {maxAbs}");
    }

    [Fact]
    public void LoudnessMeter_ComputesReasonableLufsAndCapsBoost()
    {
        var meter = new LoudnessMeter(48000);
        const int totalFrames = 48000;
        float[] buf = new float[totalFrames * 2];
        for (int i = 0; i < totalFrames; i++)
        {
            float s = 0.1f * MathF.Sin(2f * MathF.PI * 1000f * i / 48000f); // ~ -20 dBFS
            buf[i * 2] = s;
            buf[i * 2 + 1] = s;
        }
        meter.Process(buf, totalFrames, trackIntegrated: true);
        double lufs = meter.FinalizeIntegrated();
        Assert.InRange(lufs, -22.0, -18.0);

        Assert.Equal(12.0, LoudnessMeter.ComputeGainDb(-40.0, -18.0, 12.0));
        Assert.Equal(-6.0, LoudnessMeter.ComputeGainDb(-12.0, -18.0, 12.0));
        Assert.Equal(0.0, LoudnessMeter.ComputeGainDb(double.NegativeInfinity, -18.0, 12.0));
    }

    [Fact]
    public void FftAnalyzer_Detects1kHzPeak()
    {
        var fft = new FftAnalyzer();
        float[] pcm = new float[FftAnalyzer.FftSize * 2];
        for (int i = 0; i < FftAnalyzer.FftSize; i++)
        {
            float s = 0.5f * MathF.Sin(2f * MathF.PI * 1000f * i / 48000f);
            pcm[i * 2] = s;
            pcm[i * 2 + 1] = s;
        }
        fft.PushInterleaved(pcm, FftAnalyzer.FftSize);
        float[] db = new float[FftAnalyzer.DisplayBins];
        float[] hold = new float[FftAnalyzer.DisplayBins];
        fft.ComputeDisplayBins(48000, db, hold);

        int maxBin = 0;
        for (int i = 1; i < db.Length; i++)
            if (db[i] > db[maxBin]) maxBin = i;

        // 1 kHz on log scale 20..20000 across 64 bins -> bin ~36
        Assert.InRange(maxBin, 32, 40);
        Assert.True(db[maxBin] > -12f);
    }

    [Fact]
    public void PcmRingBuffer_HandlesWrapAndGenerationReset()
    {
        var ring = new PcmRingBuffer(1024);
        int gen1 = ring.Reset(0);

        float[] src = new float[600 * 2];
        for (int i = 0; i < src.Length; i++) src[i] = 0.25f;
        Assert.Equal(600, ring.Write(src, 600));

        float[] dst = new float[600 * 2];
        Assert.Equal(600, ring.Read(dst, 600, gen1));
        Assert.Equal(0.25f, dst[0]);

        // Wrap around
        Assert.Equal(600, ring.Write(src, 600));
        int gen2 = ring.Reset(100);
        Assert.NotEqual(gen1, gen2);
        Assert.Equal(0, ring.Read(dst, 100, gen1)); // stale generation returns silence
        Assert.Equal(0f, dst[0]);
    }

    [Fact]
    public void M3uPlaylistCodec_RoundTripsRelativeUtf8Paths()
    {
        string trackDir = Path.Combine(_tempDir, "songs");
        Directory.CreateDirectory(trackDir);
        string songPath = Path.Combine(trackDir, "テスト曲.vgm");
        File.WriteAllText(songPath, "dummy");

        string plPath = Path.Combine(_tempDir, "mix.m3u8");
        M3uPlaylistCodec.Export(plPath, [new M3uEntry(songPath, 42, "テスト曲")]);

        string raw = File.ReadAllText(plPath, Encoding.UTF8);
        Assert.Contains(@"songs\テスト曲.vgm", raw);

        var imported = M3uPlaylistCodec.Import(plPath);
        Assert.Single(imported);
        Assert.Equal(Path.GetFullPath(songPath), imported[0].FilePath);
        Assert.Equal("テスト曲", imported[0].Title);
        Assert.Equal(42, imported[0].DurationSeconds);
    }

    [Fact]
    public void ParseMode_ConstantsAndOverride_MatchPlayerHeader()
    {
        Assert.Equal(0u, (uint)VgmParseMode.Strict);
        Assert.Equal(1u, (uint)VgmParseMode.Compat);

        var app = new AppSettings { DefaultParseMode = VgmParseMode.Strict };
        var track = new TrackRecord { Id = 1, Path = "dummy.vgm" };
        Assert.Equal(VgmParseMode.Strict, VgmDatabase.ResolvePlaybackSettings(track, app).ParseMode);

        track.Override = new TrackOverrideRecord { TrackId = 1, ParseMode = VgmParseMode.Compat };
        Assert.Equal(VgmParseMode.Compat, VgmDatabase.ResolvePlaybackSettings(track, app).ParseMode);
    }

    [Fact]
    public void AnalysisConfigHash_OnlyIncludesSettingsForUsedChips()
    {
        var baseBanks = new BankSettings { MelodyMode = 0, OpllMelodyPath = null };
        var changedBanks = new BankSettings { MelodyMode = 1, OpllMelodyPath = "ym2413.bin", OpnaRhythmPath = "rhythm.bin" };

        // SN76489-only track should NOT be invalidated by OPLL / OPNA bank changes
        var psgBase = new TrackPlaybackSettings { FilePath = "psg.vgm", Banks = baseBanks, UsedChips = [(0x00, 0, 0)] };
        var psgChanged = new TrackPlaybackSettings { FilePath = "psg.vgm", Banks = changedBanks, UsedChips = [(0x00, 0, 0)] };
        Assert.Equal(psgBase.ComputeAnalysisConfigHash(), psgChanged.ComputeAnalysisConfigHash());

        // YM2413 track SHOULD be invalidated when OPLL melody settings change
        var opllBase = new TrackPlaybackSettings { FilePath = "opll.vgm", Banks = baseBanks, UsedChips = [(0x01, 0, 0)] };
        var opllChanged = new TrackPlaybackSettings { FilePath = "opll.vgm", Banks = changedBanks, UsedChips = [(0x01, 0, 0)] };
        Assert.NotEqual(opllBase.ComputeAnalysisConfigHash(), opllChanged.ComputeAnalysisConfigHash());
    }

    [Fact]
    public void ShuffleQueue_PlaysAllTracksOncePerCycle_AndAvoidsBoundaryRepeat()
    {
        var rng = new Random(12345);
        var q = new ShuffleQueue();
        const int count = 10;

        q.Reset(count, currentIndex: 3, rng);
        var firstCycle = new List<int> { 3 };
        for (int i = 0; i < count - 1; i++)
        {
            int? next = q.Next(count, firstCycle[^1], allowWrap: false, rng);
            Assert.NotNull(next);
            firstCycle.Add(next.Value);
        }

        // Exact permutation with no duplicates
        Assert.Equal(count, firstCycle.Distinct().Count());
        // No more items in cycle when wrap is disallowed
        Assert.Null(q.Next(count, firstCycle[^1], allowWrap: false, rng));

        // Previous walks back in exact reverse order
        int prev = q.Previous(count, firstCycle[^1], rng);
        Assert.Equal(firstCycle[^2], prev);

        // Advance back to end and verify wrapped cycle avoids immediate repeat
        q.Next(count, prev, allowWrap: false, rng);
        int lastOfFirst = firstCycle[^1];
        int? firstOfSecond = q.Next(count, lastOfFirst, allowWrap: true, rng);
        Assert.NotNull(firstOfSecond);
        Assert.NotEqual(lastOfFirst, firstOfSecond.Value);

        // Single-track queue stays safe
        var q1 = new ShuffleQueue();
        q1.Reset(1, 0, rng);
        Assert.Equal(0, q1.Next(1, 0, allowWrap: true, rng));
        Assert.Equal(0, q1.Previous(1, 0, rng));
    }

    [Fact]
    public void EndToEnd_ScanDatabaseAnalyzeExportAndPlay()
    {
        string vgmPath = Path.Combine(_tempDir, "tone_loop.vgm");
        File.WriteAllBytes(vgmPath, BuildTestLoopedVgm(loopBase: 0, loopModifier: 0));

        string dbPath = Path.Combine(_tempDir, "lib.db");
        using var db = new VgmDatabase(dbPath);
        var settings = new AppSettings { DefaultLoopMode = LoopModeSetting.Auto, DefaultFadeSeconds = 0.5 };
        db.SaveSettings(settings);
        var loadedSettings = db.LoadSettings();
        Assert.Equal(0.5, loadedSettings.DefaultFadeSeconds);

        var scanned = LibraryScanner.ScanFile(vgmPath, VgmParseMode.Compat);
        long trackId = db.UpsertTrack(scanned);
        Assert.True(trackId > 0);

        // Chip search AND/OR
        var found = db.SearchTracks(new TrackSearchQuery
        {
            ChipFilters = [new ChipFilterCondition((uint)VgmChipId.Sn76489, 0)],
            MatchAllChips = true,
        });
        Assert.Single(found);

        var notFound = db.SearchTracks(new TrackSearchQuery
        {
            ChipFilters = [
                new ChipFilterCondition((uint)VgmChipId.Sn76489, 0),
                new ChipFilterCondition((uint)VgmChipId.Ym2612, 0),
            ],
            MatchAllChips = true,
        });
        Assert.Empty(notFound);

        // Playlist duplicate entries & reorder
        long plId = db.CreatePlaylist("Favorites");
        db.AddPlaylistItems(plId, [trackId, trackId]);
        var plTracks = db.SearchTracks(new TrackSearchQuery { PlaylistId = plId });
        Assert.Equal(2, plTracks.Count);

        // Offline loudness analysis
        var eff = VgmDatabase.ResolvePlaybackSettings(found[0], loadedSettings);
        var analysis = LoudnessAnalyzer.AnalyzeFile(eff);
        Assert.True(double.IsFinite(analysis.IntegratedLufs));
        db.SaveAnalysis(new TrackAnalysisRecord(trackId, analysis.ConfigHash, analysis.IntegratedLufs, analysis.TruePeakDb, analysis.SamplePeakDb, analysis.MeasuredTicks, DateTime.UtcNow.ToString("O")));

        // WAV export with DSP OFF and DSP ON (1.0s loop + 0.5s fade = 1.5s = 72000 frames @ 48 kHz)
        string wavRaw = Path.Combine(_tempDir, "out_raw.wav");
        WavExporter.Export(eff, new WavExportOptions(wavRaw, VgmWavFormat.S16, 48000, false, false, true, -18.0, analysis.IntegratedLufs, 12.0, EqConfiguration.Flat, 1.0f));
        Assert.Equal(44 + 72000 * 4, new FileInfo(wavRaw).Length);

        string wavDsp = Path.Combine(_tempDir, "out_dsp.wav");
        WavExporter.Export(eff, new WavExportOptions(wavDsp, VgmWavFormat.F32, 48000, true, true, true, -18.0, analysis.IntegratedLufs, 12.0, EqConfiguration.Flat, 1.0f));
        Assert.Equal(44 + 72000 * 8, new FileInfo(wavDsp).Length);

        // PlaybackEngine smoke test with null audio output
        using var mockAudio = new NullAudioOutput();
        using var engine = new PlaybackEngine(mockAudio);
        engine.Play(eff);
        Thread.Sleep(150);
        var snap = engine.GetSnapshot();
        Assert.Equal(PlaybackStatus.Playing, snap.Status);
        Assert.Single(snap.Chips);
        engine.SeekSeconds(0.2);
        Thread.Sleep(100);
        engine.SetChipMute(snap.Chips[0].Key, true);
        Thread.Sleep(50);
        engine.Stop();
    }

    [Fact]
    public void ImportIntoDatabase_OnTrackImported_AutomaticallyTriggersAnalysisWorker()
    {
        string vgmPath = Path.Combine(_tempDir, "auto_analyze.vgm");
        File.WriteAllBytes(vgmPath, BuildTestLoopedVgm(loopBase: 0, loopModifier: 0));

        using var db = new VgmDatabase(Path.Combine(_tempDir, "auto.db"));
        var settings = new AppSettings();
        using var worker = new AnalysisWorker(db);
        using var done = new ManualResetEventSlim(false);
        TrackAnalysisRecord? completed = null;
        worker.AnalysisCompleted += rec =>
        {
            completed = rec;
            done.Set();
        };

        var ids = LibraryScanner.ImportIntoDatabase(
            db,
            [vgmPath],
            settings.DefaultParseMode,
            onTrackImported: (id, fileChanged) =>
            {
                if (fileChanged)
                    worker.InvalidateTrack(id);
                var tr = db.GetTrackById(id);
                if (tr is not null)
                    worker.EnqueueIfNeeded(tr, settings);
            });

        Assert.Single(ids);
        Assert.True(done.Wait(TimeSpan.FromSeconds(5)));
        Assert.NotNull(completed);
        Assert.Equal(ids[0], completed!.TrackId);
        Assert.True(double.IsFinite(completed.IntegratedLufs));

        var reloaded = db.GetTrackById(ids[0]);
        Assert.NotNull(reloaded?.Analysis);
        Assert.Equal(completed.IntegratedLufs, reloaded!.Analysis!.IntegratedLufs);
        Assert.False(worker.EnqueueIfNeeded(reloaded, settings));
    }

    [Fact]
    public void Database_UpsertTrack_InvalidatesAnalysisOnFileChange_AndGetTracksByIds()
    {
        string vgmPath = Path.Combine(_tempDir, "replace.vgm");
        File.WriteAllBytes(vgmPath, BuildTestLoopedVgm(loopBase: 0, loopModifier: 0));

        using var db = new VgmDatabase(Path.Combine(_tempDir, "replace.db"));
        var scanned1 = LibraryScanner.ScanFile(vgmPath, VgmParseMode.Compat);
        long id = db.UpsertTrack(scanned1, out bool changed1);
        Assert.False(changed1);

        var settings = new AppSettings();
        var rec1 = db.GetTrackById(id)!;
        var hash = VgmDatabase.ResolvePlaybackSettings(rec1, settings).ComputeAnalysisConfigHash();
        db.SaveAnalysis(new TrackAnalysisRecord(id, hash, -16.5, -1.0, -2.0, rec1.Ticks, DateTime.UtcNow.ToString("O")));
        db.SaveOverride(new TrackOverrideRecord { TrackId = id, TargetLufs = -14.0 });

        var batch = db.GetTracksByIds([id, id]);
        Assert.Single(batch);
        Assert.Single(batch[0].Chips);
        Assert.NotNull(batch[0].Analysis);
        Assert.NotNull(batch[0].Override);
        Assert.Equal(-14.0, batch[0].Override!.TargetLufs);

        // Modify file content/length/mtime and re-import
        File.WriteAllBytes(vgmPath, BuildTestSilentVgm());
        File.SetLastWriteTimeUtc(vgmPath, DateTime.UtcNow.AddSeconds(5));

        var scanned2 = LibraryScanner.ScanFile(vgmPath, VgmParseMode.Compat);
        long id2 = db.UpsertTrack(scanned2, out bool changed2);
        Assert.Equal(id, id2);
        Assert.True(changed2);

        var afterReplace = db.GetTrackById(id);
        Assert.NotNull(afterReplace);
        Assert.Null(afterReplace!.Analysis);
    }

    [Fact]
    public void AnalysisWorker_NormalizesSilentTrackLufs_AndSupportsForceReanalyze()
    {
        string vgmPath = Path.Combine(_tempDir, "silent.vgm");
        File.WriteAllBytes(vgmPath, BuildTestSilentVgm());

        using var db = new VgmDatabase(Path.Combine(_tempDir, "silent.db"));
        var settings = new AppSettings();
        long id = db.UpsertTrack(LibraryScanner.ScanFile(vgmPath, settings.DefaultParseMode));
        var track = db.GetTrackById(id)!;

        using var worker = new AnalysisWorker(db);
        int completedCount = 0;
        TrackAnalysisRecord? lastRec = null;
        var firstDone = new ManualResetEventSlim(false);
        var secondDone = new ManualResetEventSlim(false);
        worker.AnalysisCompleted += rec =>
        {
            lastRec = rec;
            if (Interlocked.Increment(ref completedCount) == 1)
                firstDone.Set();
            else
                secondDone.Set();
        };

        Assert.True(worker.EnqueueIfNeeded(track, settings));
        Assert.True(firstDone.Wait(TimeSpan.FromSeconds(5)));
        Assert.NotNull(lastRec);
        Assert.Equal(-99.0, lastRec!.IntegratedLufs);
        Assert.Equal(-180.0, lastRec.TruePeakDb);
        Assert.Equal(-180.0, lastRec.SamplePeakDb);

        var reloaded = db.GetTrackById(id)!;
        Assert.NotNull(reloaded.Analysis);
        Assert.Equal(-99.0, reloaded.Analysis!.IntegratedLufs);
        Assert.NotEqual("未解析", reloaded.LufsText);

        // Normal Enqueue without force is skipped as already completed for this hash
        var eff = VgmDatabase.ResolvePlaybackSettings(reloaded, settings);
        Assert.False(worker.Enqueue(id, eff));

        // Force reanalyze runs again in the same session
        Assert.True(worker.Enqueue(id, eff, force: true));
        Assert.True(secondDone.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(2, completedCount);
    }

    [Fact]
    public void AnalysisWorker_EnqueuesUnanalyzedTracksOnStartup()
    {
        string vgm1 = Path.Combine(_tempDir, "startup1.vgm");
        string vgm2 = Path.Combine(_tempDir, "startup2.vgm");
        File.WriteAllBytes(vgm1, BuildTestLoopedVgm(loopBase: 0, loopModifier: 0));
        File.WriteAllBytes(vgm2, BuildTestLoopedVgm(loopBase: 0, loopModifier: 0x20));

        using var db = new VgmDatabase(Path.Combine(_tempDir, "startup.db"));
        var settings = new AppSettings();
        long id1 = db.UpsertTrack(LibraryScanner.ScanFile(vgm1, settings.DefaultParseMode));
        long id2 = db.UpsertTrack(LibraryScanner.ScanFile(vgm2, settings.DefaultParseMode));

        // Simulate restarting app with unanalyzed tracks in DB
        using var worker = new AnalysisWorker(db);
        int doneCount = 0;
        using var allDone = new ManualResetEventSlim(false);
        worker.AnalysisCompleted += _ =>
        {
            if (Interlocked.Increment(ref doneCount) == 2)
                allDone.Set();
        };

        int queued = 0;
        foreach (var tr in db.SearchTracks(new TrackSearchQuery()))
        {
            if (worker.EnqueueIfNeeded(tr, settings))
                queued++;
        }

        Assert.Equal(2, queued);
        Assert.True(allDone.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(2, queued);
        Assert.True(allDone.Wait(TimeSpan.FromSeconds(5)));
        Assert.NotNull(db.GetTrackById(id1)?.Analysis);
        Assert.NotNull(db.GetTrackById(id2)?.Analysis);
    }

    [Fact]
    public void NativeLibrary_101_CoreCatalogAndVersions_MatchSpec()
    {
        var opn = VgmStandardCoreCatalog.ResolveEffectiveCore((uint)VgmChipId.Ym2203, 0, 0, null);
        var opna = VgmStandardCoreCatalog.ResolveEffectiveCore((uint)VgmChipId.Ym2608, 0, 0, null);
        var psg = VgmStandardCoreCatalog.ResolveEffectiveCore((uint)VgmChipId.Sn76489, 0, 0, null);

        Assert.NotNull(opn);
        Assert.NotNull(opna);
        Assert.NotNull(psg);
        Assert.Equal("ymfm.opn", opn!.Id);
        Assert.Equal("1.2.0", opn.Version);
        Assert.Equal("ymfm.opna", opna!.Id);
        Assert.Equal("1.2.1", opna.Version);
        Assert.Equal("emu76489", psg!.Id);
        Assert.Equal("1.2.0", psg.Version);

        var nes = VgmStandardCoreCatalog.ResolveEffectiveCore((uint)VgmChipId.NesApu, 0, 0, null);
        var pwm = VgmStandardCoreCatalog.ResolveEffectiveCore((uint)VgmChipId.Pwm, 0, 0, null);
        var oki = VgmStandardCoreCatalog.ResolveEffectiveCore((uint)VgmChipId.Okim6258, 0, 0, null);
        var opl4 = VgmStandardCoreCatalog.ResolveEffectiveCore((uint)VgmChipId.Ymf278b, 0, 0, null);
        Assert.NotNull(nes);
        Assert.NotNull(pwm);
        Assert.NotNull(oki);
        Assert.NotNull(opl4);
        Assert.Equal("tetorica.nes", nes!.Id);
        Assert.Equal("1.1.0", nes.Version);
        Assert.Equal("tetorica.pwm", pwm!.Id);
        Assert.Equal("1.0.0", pwm.Version);
        Assert.Equal("mame.okim6258", oki!.Id);
        Assert.Equal("1.2.1", oki.Version);
        Assert.Equal("ymfm.opl4", opl4!.Id);
        Assert.Equal("1.2.0", opl4.Version);

        var baseSettings = new TrackPlaybackSettings
        {
            FilePath = "test.vgm",
            UsedChips = [(0x07, 0, 0)],
            ResolvedCoreVersions = [new ResolvedChipCoreVersion(0x07, 0, 0, "ymfm.opna", "1.0.0", "rev1")],
        };
        var upgradedSettings = baseSettings with
        {
            ResolvedCoreVersions = [new ResolvedChipCoreVersion(0x07, 0, 0, "ymfm.opna", "1.0.1", "rev1")],
        };
        Assert.NotEqual(baseSettings.ComputeAnalysisConfigHash(), upgradedSettings.ComputeAnalysisConfigHash());

        var sameSettings = baseSettings with
        {
            ResolvedCoreVersions = [new ResolvedChipCoreVersion(0x07, 0, 0, "ymfm.opna", "1.0.0", "rev1")],
        };
        Assert.Equal(baseSettings.ComputeAnalysisConfigHash(), sameSettings.ComputeAnalysisConfigHash());
    }

    [Fact]
    public void Database_SchemaMigrationV1ToV2_AddsCoresJsonAndTracksSchemaVersion()
    {
        string dbPath = Path.Combine(_tempDir, "legacy_v1.db");
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE tracks (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    path TEXT NOT NULL UNIQUE,
                    file_size INTEGER NOT NULL DEFAULT 0,
                    mtime_utc TEXT NOT NULL DEFAULT '',
                    vgm_version INTEGER NOT NULL DEFAULT 0,
                    ticks INTEGER NOT NULL DEFAULT 0,
                    loop_ticks INTEGER NOT NULL DEFAULT 0,
                    title_en TEXT NOT NULL DEFAULT '',
                    title_jp TEXT NOT NULL DEFAULT '',
                    game_en TEXT NOT NULL DEFAULT '',
                    game_jp TEXT NOT NULL DEFAULT '',
                    system_en TEXT NOT NULL DEFAULT '',
                    system_jp TEXT NOT NULL DEFAULT '',
                    author_en TEXT NOT NULL DEFAULT '',
                    author_jp TEXT NOT NULL DEFAULT '',
                    release_date TEXT NOT NULL DEFAULT '',
                    creator TEXT NOT NULL DEFAULT '',
                    notes TEXT NOT NULL DEFAULT '',
                    warning_count INTEGER NOT NULL DEFAULT 0,
                    status TEXT NOT NULL DEFAULT 'Ok',
                    added_at TEXT NOT NULL
                );
                CREATE TABLE track_analysis (
                    track_id INTEGER PRIMARY KEY,
                    config_hash TEXT NOT NULL,
                    integrated_lufs REAL NOT NULL,
                    true_peak_db REAL NOT NULL,
                    sample_peak_db REAL NOT NULL,
                    measured_ticks INTEGER NOT NULL,
                    analyzed_at TEXT NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();
        }

        using (var db = new VgmDatabase(dbPath))
        {
            string vgmPath = Path.Combine(_tempDir, "mig.vgm");
            File.WriteAllBytes(vgmPath, BuildTestLoopedVgm(loopBase: 0, loopModifier: 0));
            long id = db.UpsertTrack(LibraryScanner.ScanFile(vgmPath));
            string coresJson = """[{"chipId":0,"variant":0,"instance":0,"coreId":"emu76489","version":"1.0.0","revision":"abc"}]""";
            db.SaveAnalysis(new TrackAnalysisRecord(id, "h", -18.0, -1.0, -2.0, 44100, DateTime.UtcNow.ToString("O"), coresJson));

            var loaded = db.GetTrackById(id);
            Assert.NotNull(loaded?.Analysis);
            Assert.Equal(coresJson, loaded!.Analysis!.CoresJson);
            Assert.Equal("emu76489 v1.0.0", loaded.AnalyzedCoresSummary);
        }

        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA user_version;";
            Assert.Equal(5L, Convert.ToInt64(cmd.ExecuteScalar()));

            using var tbl = conn.CreateCommand();
            tbl.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name='pcm_pitch_cache';";
            Assert.Equal("pcm_pitch_cache", Convert.ToString(tbl.ExecuteScalar()));
        }
    }

    [Fact]
    public void NativeLibrary_110_VolumePitchAndExpandedVoices_Work()
    {
        byte[] ym2203Vgm = BuildTestYm2203Vgm();
        using var player = new VgmPlayerHandle();
        player.AddStandard();
        player.Probe(ym2203Vgm, VgmParseMode.Compat);

        var vol = player.GetVolume(0);
        Assert.True(vol.HasSsg);
        Assert.Equal(1.0, vol.EffectiveMain, precision: 6);
        Assert.Equal(0.5, vol.EffectiveSsg, precision: 6); // Compat adjusts YM2203 SSG to 50% of main

        var testState = new VgmVoiceState(
            VgmVoiceValidFields.Frequency, 0, 0, VgmVoiceKind.Tone, true, true, 0, 440.0, 0, 0, 0);
        Assert.True(player.TryComputePitch(testState, 440.0, out var a4));
        Assert.Equal(69u, a4.Midi);
        Assert.Equal(4, a4.Octave);
        Assert.Equal("A", a4.Name);
        Assert.InRange(a4.Cents, -0.01, 0.01);

        var c4State = testState with { FrequencyHz = 261.6255653005986 };
        Assert.True(player.TryComputePitch(c4State, 440.0, out var c4));
        Assert.Equal(60u, c4.Midi);
        Assert.Equal(4, c4.Octave);
        Assert.Equal("C", c4.Name);

        player.Open();
        var tracks = player.GetTracks();
        Assert.Single(tracks);
        var voices = player.GetVoices(tracks[0].Key);
        Assert.Equal(6, voices.Count); // FM 1..3 + SSG A..C
        Assert.All(voices, v => Assert.False(v.Capabilities.HasFlag(VgmVoiceCaps.Mute)));
        Assert.All(voices, v => Assert.True(v.Capabilities.HasFlag(VgmVoiceCaps.State)));
    }

    [Fact]
    public void PcmPitchService_AnalyzesCachesPersistsAndPrioritizesManualOverride()
    {
        string dbPath = Path.Combine(_tempDir, "pcm_cache.db");
        using var db = new VgmDatabase(dbPath);
        using var service = new PcmPitchService(db);

        // Synthetic 16 kHz sawtooth at 400 Hz (period = 40 samples)
        short[] tone = new short[320];
        for (int i = 0; i < tone.Length; i++)
            tone[i] = (short)(256 * (i % 40));
        short[] silent = new short[320];

        var state = new VgmPcmVoiceStateV1
        {
            ValidFields = (uint)(VgmPcmValidFields.Start | VgmPcmValidFields.End | VgmPcmValidFields.Complete | VgmPcmValidFields.Range | VgmPcmValidFields.Speed),
            Format = (uint)VgmPcmFormat.Signed8,
            Length = 320,
            End = 320,
            Speed = 16000.0,
        };

        var toneKey = VgmPcmApi.IdentifyCopy(VgmPcmFormat.Signed8, tone);
        var silentKey = VgmPcmApi.IdentifyCopy(VgmPcmFormat.Signed8, silent);

        string toneCacheKey = VgmPcmApi.BuildCacheKey(toneKey, 0, false, 0);
        string silentCacheKey = VgmPcmApi.BuildCacheKey(silentKey, 0, false, 0);

        Assert.True(service.EnqueueAnalysis(toneCacheKey, toneKey, state, tone));
        Assert.True(service.EnqueueAnalysis(silentCacheKey, silentKey, state, silent));

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline &&
               (!service.TryGetEntry(toneCacheKey, out _) || !service.TryGetEntry(silentCacheKey, out _)))
        {
            Thread.Sleep(25);
        }

        Assert.True(service.TryResolveCached(toneKey, state, 440.0, out var resolved, out bool isManual, out var periodicity, out bool hasEntry, out _));
        Assert.True(hasEntry);
        Assert.False(isManual);
        Assert.True(resolved.HasFrequency);
        Assert.InRange(resolved.FrequencyHz, 390.0, 410.0);
        Assert.NotNull(periodicity);

        // Silent sample is cached with HasPitch = false (no repeated re-analysis)
        Assert.False(service.TryResolveCached(silentKey, state, 440.0, out _, out _, out _, out bool silentHasEntry, out _));
        Assert.True(silentHasEntry);

        // Manual override takes priority and persists across restart
        Assert.True(PcmPitchService.TryParseNoteOrHz("A4", 440.0, out double a4Hz));
        Assert.Equal(440.0, a4Hz, precision: 4);
        Assert.True(PcmPitchService.TryParseNoteOrHz("C#4", 440.0, out double cs4Hz));
        Assert.InRange(cs4Hz, 276.0, 278.0);
        service.SetManualPitch(toneCacheKey, toneKey, 0, false, 0, 440.0, 16000.0);

        using var service2 = new PcmPitchService(db);
        Assert.True(service2.TryResolveCached(toneKey, state, 440.0, out var manualPitch, out bool isManual2, out _, out _, out _));
        Assert.True(isManual2);
        Assert.Equal(440.0, manualPitch.FrequencyHz, precision: 4);
        Assert.Equal("A", manualPitch.Note!.Name);
        Assert.Equal(4, manualPitch.Note.Octave);

        // Clearing manual override falls back to cached automatic estimate
        service2.ClearManualPitch(toneCacheKey);
        Assert.True(service2.TryResolveCached(toneKey, state, 440.0, out var fallbackPitch, out bool isManual3, out _, out _, out _));
        Assert.False(isManual3);
        Assert.InRange(fallbackPitch.FrequencyHz, 390.0, 410.0);
    }

    [Fact]
    public void NativeLibrary_VoiceAndObserveApi_WorkForSn76489()
    {
        byte[] vgm = BuildTestLoopedVgm(loopBase: 0, loopModifier: 0);
        using var player = new VgmPlayerHandle();
        player.AddStandard();
        player.Probe(vgm, VgmParseMode.Compat);
        player.Open();

        int writeEvents = 0;
        int resetEvents = 0;
        player.SetObserver(ev =>
        {
            if (ev.IsReset) resetEvents++;
            else if (ev.IsWrite) writeEvents++;
        });

        var tracks = player.GetTracks();
        Assert.Single(tracks);
        var key = tracks[0].Key;

        var voices = player.GetVoices(key);
        Assert.Equal(4, voices.Count);

        float[] pcm = new float[512 * 2];
        ulong frames = player.Pull(pcm, 512);
        Assert.True(frames > 0);
        Assert.True(writeEvents > 0);

        Assert.True(player.TryGetVoiceState(key, voices[0].Id, out var state));
        Assert.True(state.ValidFields != VgmVoiceValidFields.None);

        player.SetVoiceControl(key, voices[0].Id, VgmControlField.Mute, true);
        player.SetVoiceControl(key, voices[0].Id, VgmControlField.Solo, true);
        var afterVoices = player.GetVoices(key);
        Assert.True(afterVoices[0].Mute);
        Assert.True(afterVoices[0].Solo);

        player.Seek(0);
        Assert.True(resetEvents > 0);
        player.SetObserver(null);
    }

    [Fact]
    public void PlaybackEngine_ChipMixerControls_TapsWaveformsVoicesAndSavedOverrides_Work()
    {
        string vgmPath = Path.Combine(_tempDir, "mixer_test.vgm");
        File.WriteAllBytes(vgmPath, BuildTestLoopedVgm(loopBase: 0, loopModifier: 0));

        using var db = new VgmDatabase(Path.Combine(_tempDir, "mixer.db"));
        var app = new AppSettings();
        long id = db.UpsertTrack(LibraryScanner.ScanFile(vgmPath, app.DefaultParseMode));
        var track = db.GetTrackById(id)!;

        // Save chip mixer balance override and verify ResolvePlaybackSettings restores it
        var key = new VgmChipKey((uint)VgmChipId.Sn76489, 0);
        db.SaveOverride(new TrackOverrideRecord
        {
            TrackId = id,
            ChipControls = new Dictionary<string, ChipMixerControlOverride>
            {
                [AppSettings.FormatChipKey(key)] = new(Gain: 0.75, Mute: false, Solo: true),
            },
        });

        track = db.GetTrackById(id)!;
        var eff = VgmDatabase.ResolvePlaybackSettings(track, app);
        Assert.NotNull(eff.InitialChipControls);
        Assert.Equal(0.75, eff.InitialChipControls![key].Gain, precision: 3);
        Assert.True(eff.InitialChipControls[key].Solo);

        using var mockAudio = new NullAudioOutput();
        using var engine = new PlaybackEngine(mockAudio);
        engine.Play(eff);
        Thread.Sleep(150);

        var snap = engine.GetSnapshot();
        Assert.Equal(PlaybackStatus.Playing, snap.Status);
        Assert.Equal(VgmTapPoint.After, snap.ChipTapPoint);
        Assert.Single(snap.Chips);
        var chip = snap.Chips[0];
        Assert.Equal(0.75, chip.Gain, precision: 3);
        Assert.True(chip.Solo);
        Assert.NotNull(chip.WaveformLeft);
        Assert.NotNull(chip.WaveformRight);
        Assert.Equal(PlaybackEngine.ChipWaveformLength, chip.WaveformLeft!.Length);
        Assert.True(chip.SupportsVoices);
        Assert.Equal(4, chip.Voices!.Count);

        // Tap point switch
        engine.SetChipTapPoint(VgmTapPoint.Before);
        Thread.Sleep(60);
        Assert.Equal(VgmTapPoint.Before, engine.GetSnapshot().ChipTapPoint);

        // Voice mute/solo
        uint v0 = chip.Voices[0].Id;
        engine.SetVoiceMute(key, v0, true);
        engine.SetVoiceSolo(key, v0, true);
        Thread.Sleep(60);
        var voiceAfter = engine.GetSnapshot().Chips[0].Voices![0];
        Assert.True(voiceAfter.Mute);
        Assert.True(voiceAfter.Solo);

        // Clear all M/S preserves gain
        engine.ClearAllChipMuteSolo();
        Thread.Sleep(60);
        var afterClear = engine.GetSnapshot().Chips[0];
        Assert.False(afterClear.Mute);
        Assert.False(afterClear.Solo);
        Assert.False(afterClear.Voices![0].Mute);
        Assert.False(afterClear.Voices[0].Solo);
        Assert.Equal(0.75, afterClear.Gain, precision: 3);

        // Full reset restores gain to 1.0
        engine.ResetAllChipControls();
        Thread.Sleep(60);
        Assert.Equal(1.0, engine.GetSnapshot().Chips[0].Gain, precision: 3);
        engine.Stop();
    }

    [Fact]
    public void LibraryScanner_RefreshLibrary_DetectsModifiedMissingRecoveredAndUnanalyzedTracks()
    {
        string modifiedPath = Path.Combine(_tempDir, "modified.vgm");
        string missingPath = Path.Combine(_tempDir, "missing.vgm");
        string unanalyzedPath = Path.Combine(_tempDir, "unanalyzed.vgm");

        File.WriteAllBytes(modifiedPath, BuildTestLoopedVgm(loopBase: 0, loopModifier: 0));
        File.WriteAllBytes(missingPath, BuildTestLoopedVgm(loopBase: 0, loopModifier: 0));
        File.WriteAllBytes(unanalyzedPath, BuildTestLoopedVgm(loopBase: 0, loopModifier: 0));

        using var db = new VgmDatabase(Path.Combine(_tempDir, "refresh.db"));
        var settings = new AppSettings();
        long modId = db.UpsertTrack(LibraryScanner.ScanFile(modifiedPath, settings.DefaultParseMode));
        long missId = db.UpsertTrack(LibraryScanner.ScanFile(missingPath, settings.DefaultParseMode));
        long unanId = db.UpsertTrack(LibraryScanner.ScanFile(unanalyzedPath, settings.DefaultParseMode));

        // Seed stale/old analysis on the track that will be modified
        var modRec = db.GetTrackById(modId)!;
        var modHash = VgmDatabase.ResolvePlaybackSettings(modRec, settings).ComputeAnalysisConfigHash();
        db.SaveAnalysis(new TrackAnalysisRecord(modId, modHash, -15.0, -1.0, -2.0, modRec.Ticks, DateTime.UtcNow.ToString("O")));

        // Modify file and delete missing file
        File.WriteAllBytes(modifiedPath, BuildTestSilentVgm());
        File.SetLastWriteTimeUtc(modifiedPath, DateTime.UtcNow.AddSeconds(5));
        File.Delete(missingPath);

        using var worker = new AnalysisWorker(db);
        int done1 = 0;
        var firstBatchDone = new ManualResetEventSlim(false);
        worker.AnalysisCompleted += rec =>
        {
            if (rec.TrackId == modId || rec.TrackId == unanId)
            {
                if (Interlocked.Increment(ref done1) == 2)
                    firstBatchDone.Set();
            }
        };

        var res1 = LibraryScanner.RefreshLibrary(
            db,
            settings,
            onTrackNeedsAnalysis: (id, invalidate) =>
            {
                if (invalidate)
                    worker.InvalidateTrack(id);
                var tr = db.GetTrackById(id);
                if (tr is not null)
                    worker.EnqueueIfNeeded(tr, settings);
            });

        Assert.Equal(3, res1.CheckedCount);
        Assert.Equal(1, res1.UpdatedCount);
        Assert.Equal(0, res1.RecoveredCount);
        Assert.Equal(1, res1.MissingCount);
        Assert.Equal(0, res1.ErrorCount);
        Assert.Equal("欠損", db.GetTrackById(missId)!.Status);
        Assert.Equal(45328UL, db.GetTrackById(modId)!.Ticks);
        Assert.True(firstBatchDone.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(-99.0, db.GetTrackById(modId)!.Analysis!.IntegratedLufs);
        Assert.NotNull(db.GetTrackById(unanId)!.Analysis);

        // Restore missing file and refresh again
        File.WriteAllBytes(missingPath, BuildTestLoopedVgm(loopBase: 0, loopModifier: 0));
        var recoveredDone = new ManualResetEventSlim(false);
        worker.AnalysisCompleted += rec =>
        {
            if (rec.TrackId == missId)
                recoveredDone.Set();
        };

        var res2 = LibraryScanner.RefreshLibrary(
            db,
            settings,
            onTrackNeedsAnalysis: (id, invalidate) =>
            {
                if (invalidate)
                    worker.InvalidateTrack(id);
                var tr = db.GetTrackById(id);
                if (tr is not null)
                    worker.EnqueueIfNeeded(tr, settings);
            });

        Assert.Equal(3, res2.CheckedCount);
        Assert.Equal(0, res2.UpdatedCount);
        Assert.Equal(1, res2.RecoveredCount);
        Assert.Equal(0, res2.MissingCount);
        Assert.Equal("Ok", db.GetTrackById(missId)!.Status);
        Assert.True(recoveredDone.Wait(TimeSpan.FromSeconds(5)));
        Assert.NotNull(db.GetTrackById(missId)!.Analysis);
    }

    [Fact]
    public void AnalysisWorker_ReanalyzesInvalidCorruptOrStaleCache_EvenWithinSameSession()
    {
        string vgmPath = Path.Combine(_tempDir, "repair.vgm");
        File.WriteAllBytes(vgmPath, BuildTestLoopedVgm(loopBase: 0, loopModifier: 0));

        using var db = new VgmDatabase(Path.Combine(_tempDir, "repair.db"));
        var settings = new AppSettings();
        long id = db.UpsertTrack(LibraryScanner.ScanFile(vgmPath, settings.DefaultParseMode));

        using var worker = new AnalysisWorker(db);
        int completedCount = 0;
        var waitFor = new ManualResetEventSlim(false);
        int targetCount = 1;
        worker.AnalysisCompleted += _ =>
        {
            if (Interlocked.Increment(ref completedCount) >= targetCount)
                waitFor.Set();
        };

        // 1. Initial valid analysis populates _completedHashes
        Assert.True(worker.EnqueueIfNeeded(db.GetTrackById(id)!, settings));
        Assert.True(waitFor.Wait(TimeSpan.FromSeconds(5)));
        var validTrack = db.GetTrackById(id)!;
        string validHash = validTrack.Analysis!.ConfigHash;
        Assert.True(VgmDatabase.IsAnalysisValid(validTrack, settings));
        Assert.False(worker.EnqueueIfNeeded(validTrack, settings));

        // 2. Stale hash in DB must re-analyze even in the same session (_completedHashes already has validHash)
        db.SaveAnalysis(validTrack.Analysis with { ConfigHash = "stale-hash" });
        var staleTrack = db.GetTrackById(id)!;
        Assert.False(VgmDatabase.IsAnalysisValid(staleTrack, settings));
        targetCount = 2;
        waitFor.Reset();
        Assert.True(worker.EnqueueIfNeeded(staleTrack, settings));
        Assert.True(waitFor.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(VgmDatabase.IsAnalysisValid(db.GetTrackById(id)!, settings));

        // 3. Matching hash with MeasuredTicks == 0 must be detected as invalid and repaired
        var zeroTickRec = db.GetTrackById(id)!.Analysis! with { ConfigHash = validHash, MeasuredTicks = 0 };
        db.SaveAnalysis(zeroTickRec);
        var zeroTickTrack = db.GetTrackById(id)!;
        Assert.False(VgmDatabase.IsAnalysisValid(zeroTickTrack, settings));
        targetCount = 3;
        waitFor.Reset();
        Assert.True(worker.EnqueueIfNeeded(zeroTickTrack, settings));
        Assert.True(waitFor.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(db.GetTrackById(id)!.Analysis!.MeasuredTicks > 0);

        // 4. Matching hash with non-finite / out-of-range LUFS must be detected as invalid and repaired
        var corruptInMem = db.GetTrackById(id)!;
        corruptInMem.Analysis = corruptInMem.Analysis! with { IntegratedLufs = double.NaN };
        Assert.False(VgmDatabase.IsAnalysisValid(corruptInMem, settings));

        db.SaveAnalysis(db.GetTrackById(id)!.Analysis! with { IntegratedLufs = -999.0 });
        var outOfRangeTrack = db.GetTrackById(id)!;
        Assert.False(VgmDatabase.IsAnalysisValid(outOfRangeTrack, settings));
        targetCount = 4;
        waitFor.Reset();
        Assert.True(worker.EnqueueIfNeeded(outOfRangeTrack, settings));
        Assert.True(waitFor.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(VgmDatabase.IsAnalysisValid(db.GetTrackById(id)!, settings));
    }

    [Fact]
    public void AnalysisWorker_DiscardsOutdatedQueuedWork_WhenSettingsRevert()
    {
        string vgmPath = Path.Combine(_tempDir, "revert.vgm");
        File.WriteAllBytes(vgmPath, BuildTestLoopedVgm(loopBase: 0, loopModifier: 0));

        using var db = new VgmDatabase(Path.Combine(_tempDir, "revert.db"));
        var compat = new AppSettings { DefaultParseMode = VgmParseMode.Compat };
        var strict = new AppSettings { DefaultParseMode = VgmParseMode.Strict };
        long id = db.UpsertTrack(LibraryScanner.ScanFile(vgmPath, compat.DefaultParseMode));

        using var worker = new AnalysisWorker(db);
        var firstDone = new ManualResetEventSlim(false);
        worker.AnalysisCompleted += _ => firstDone.Set();

        Assert.True(worker.EnqueueIfNeeded(db.GetTrackById(id)!, compat));
        Assert.True(firstDone.Wait(TimeSpan.FromSeconds(5)));
        string compatHash = db.GetTrackById(id)!.Analysis!.ConfigHash;

        // Flip to Strict then immediately revert to Compat
        var tr = db.GetTrackById(id)!;
        Assert.True(worker.EnqueueIfNeeded(tr, strict));
        Assert.False(worker.EnqueueIfNeeded(tr, compat));

        Thread.Sleep(250);
        Assert.Equal(compatHash, db.GetTrackById(id)!.Analysis!.ConfigHash);
        Assert.True(VgmDatabase.IsAnalysisValid(db.GetTrackById(id)!, compat));
    }

    [Fact]
    public void AnalysisWorker_ResumesRemainingStaleTracks_AfterMidUpdateShutdown()
    {
        string dbPath = Path.Combine(_tempDir, "resume.db");
        var paths = new string[4];
        var ids = new long[4];
        var settings = new AppSettings();

        using (var db1 = new VgmDatabase(dbPath))
        {
            for (int i = 0; i < 4; i++)
            {
                paths[i] = Path.Combine(_tempDir, $"resume_{i}.vgm");
                File.WriteAllBytes(paths[i], BuildTestLoopedVgm(loopBase: 0, loopModifier: (byte)(i == 0 ? 0 : 0x20)));
                ids[i] = db1.UpsertTrack(LibraryScanner.ScanFile(paths[i], settings.DefaultParseMode));
                // Seed stale cache simulating pre-upgrade / inconsistent entries
                db1.SaveAnalysis(new TrackAnalysisRecord(ids[i], "old-stale-hash", -15.0, -1.0, -2.0, 44100, DateTime.UtcNow.ToString("O")));
            }

            // Simulate only first 2 tracks finishing before app exits
            using var worker1 = new AnalysisWorker(db1);
            int done1 = 0;
            var twoDone = new ManualResetEventSlim(false);
            worker1.AnalysisCompleted += _ =>
            {
                if (Interlocked.Increment(ref done1) == 2)
                    twoDone.Set();
            };
            Assert.True(worker1.EnqueueIfNeeded(db1.GetTrackById(ids[0])!, settings));
            Assert.True(worker1.EnqueueIfNeeded(db1.GetTrackById(ids[1])!, settings));
            Assert.True(twoDone.Wait(TimeSpan.FromSeconds(5)));
            Assert.True(worker1.Shutdown(TimeSpan.FromSeconds(2)));
        }

        // Simulate restarting app: only the remaining 2 stale tracks should be enqueued and repaired
        using (var db2 = new VgmDatabase(dbPath))
        using (var worker2 = new AnalysisWorker(db2))
        {
            int done2 = 0;
            var remainingDone = new ManualResetEventSlim(false);
            worker2.AnalysisCompleted += _ =>
            {
                if (Interlocked.Increment(ref done2) == 2)
                    remainingDone.Set();
            };

            int queued = 0;
            foreach (var tr in db2.SearchTracks(new TrackSearchQuery()))
            {
                if (worker2.EnqueueIfNeeded(tr, settings))
                    queued++;
            }
            Assert.Equal(2, queued);
            Assert.True(remainingDone.Wait(TimeSpan.FromSeconds(5)));

            foreach (long id in ids)
                Assert.True(VgmDatabase.IsAnalysisValid(db2.GetTrackById(id)!, settings));

            // Also verify canceled RefreshLibrary can be cleanly re-run to completion
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.Throws<OperationCanceledException>(() =>
                LibraryScanner.RefreshLibrary(db2, settings, cancellationToken: cts.Token));

            var fullRefresh = LibraryScanner.RefreshLibrary(db2, settings);
            Assert.Equal(4, fullRefresh.CheckedCount);
            Assert.Equal(0, fullRefresh.ErrorCount);
        }
    }

    [Fact]
    public void PlaybackEngine_110_ReportsOfficialVoicePitchAndYm2203ReadOnlyVoices()
    {
        // SN76489 ~440 Hz tone
        string psgPath = Path.Combine(_tempDir, "pitch_psg.vgm");
        File.WriteAllBytes(psgPath, BuildTestLoopedVgm(loopBase: 0, loopModifier: 0));

        using (var mockAudio = new NullAudioOutput())
        using (var engine = new PlaybackEngine(mockAudio))
        {
            engine.Play(new TrackPlaybackSettings { FilePath = psgPath });
            Thread.Sleep(120);
            var snap = engine.GetSnapshot();
            Assert.Single(snap.Chips);
            var v0 = snap.Chips[0].Voices![0];
            Assert.True(v0.HasNote);
            Assert.Equal("A", v0.NoteName);
            Assert.Equal(4, v0.Octave);
            Assert.Equal(69u, v0.MidiNote);
            engine.Stop();
        }

        // YM2203 read-only 6 voices (FM 3 + SSG 3)
        string opnPath = Path.Combine(_tempDir, "voices_opn.vgm");
        File.WriteAllBytes(opnPath, BuildTestYm2203Vgm());
        using (var mockAudio = new NullAudioOutput())
        using (var engine = new PlaybackEngine(mockAudio))
        {
            engine.Play(new TrackPlaybackSettings { FilePath = opnPath });
            Thread.Sleep(120);
            var snap = engine.GetSnapshot();
            Assert.Single(snap.Chips);
            var chip = snap.Chips[0];
            Assert.True(chip.SupportsVoices);
            Assert.False(chip.CanVoiceSolo);
            Assert.Equal(6, chip.Voices!.Count);
            Assert.All(chip.Voices, v => Assert.False(v.CanMute));
            engine.Stop();
        }
    }

    [Fact]
    public void LoudnessMeter_ComputePlaylistLufs_UsesDurationWeightedEnergyAverage()
    {
        // Empty or silent-only -> null
        Assert.Null(LoudnessMeter.ComputePlaylistLufs([]));
        Assert.Null(LoudnessMeter.ComputePlaylistLufs([(-99.0, 44100), (double.NegativeInfinity, 44100)]));

        // Single track matches its own LUFS
        double? single = LoudnessMeter.ComputePlaylistLufs([(-20.5, 44100)]);
        Assert.NotNull(single);
        Assert.Equal(-20.5, single!.Value, precision: 6);

        // Equal-weight energy average of -12 dB and -24 dB
        double expectedEqual = LoudnessMeter.EnergyToLufs(
            0.5 * (Math.Pow(10.0, (-12.0 + 0.691) / 10.0) + Math.Pow(10.0, (-24.0 + 0.691) / 10.0)));
        double? equalAvg = LoudnessMeter.ComputePlaylistLufs([(-12.0, 1000), (-24.0, 1000)]);
        Assert.NotNull(equalAvg);
        Assert.Equal(expectedEqual, equalAvg!.Value, precision: 6);

        // Weighted average pulls toward the longer track; silent track is excluded
        double expectedWeighted = LoudnessMeter.EnergyToLufs(
            (1.0 * Math.Pow(10.0, (-12.0 + 0.691) / 10.0) + 3.0 * Math.Pow(10.0, (-24.0 + 0.691) / 10.0)) / 4.0);
        double? weightedAvg = LoudnessMeter.ComputePlaylistLufs([(-12.0, 1000), (-24.0, 3000), (-99.0, 99999)]);
        Assert.NotNull(weightedAvg);
        Assert.Equal(expectedWeighted, weightedAvg!.Value, precision: 6);
    }

    [Fact]
    public void PlaylistLoudness_PreservesRelativeDynamicsInPlaybackSettingsAndWavExport()
    {
        string loudPath = Path.Combine(_tempDir, "loud.vgm");
        string quietPath = Path.Combine(_tempDir, "quiet.vgm");
        File.WriteAllBytes(loudPath, BuildTestToneVgmWithAttenuation(attenuation: 0));   // louder
        File.WriteAllBytes(quietPath, BuildTestToneVgmWithAttenuation(attenuation: 8)); // ~16 dB quieter

        using var db = new VgmDatabase(Path.Combine(_tempDir, "pl_lufs.db"));
        var app = new AppSettings
        {
            LoudnessEnabled = true,
            LoudnessMode = LoudnessNormalizationMode.Playlist,
            TargetLufs = -20.0,
            MaxBoostDb = 20.0,
            DefaultFadeSeconds = 0.0,
        };
        db.SaveSettings(app);
        var loaded = db.LoadSettings();
        Assert.Equal(LoudnessNormalizationMode.Playlist, loaded.LoudnessMode);
        Assert.Equal(LoudnessNormalizationMode.Playlist, loaded.Clone().LoudnessMode);

        long loudId = db.UpsertTrack(LibraryScanner.ScanFile(loudPath, loaded.DefaultParseMode));
        long quietId = db.UpsertTrack(LibraryScanner.ScanFile(quietPath, loaded.DefaultParseMode));
        var loudTrack = db.GetTrackById(loudId)!;
        var quietTrack = db.GetTrackById(quietId)!;

        var loudAnalysis = LoudnessAnalyzer.AnalyzeFile(VgmDatabase.ResolvePlaybackSettings(loudTrack, loaded));
        var quietAnalysis = LoudnessAnalyzer.AnalyzeFile(VgmDatabase.ResolvePlaybackSettings(quietTrack, loaded));
        db.SaveAnalysis(new TrackAnalysisRecord(loudId, loudAnalysis.ConfigHash, loudAnalysis.IntegratedLufs, loudAnalysis.TruePeakDb, loudAnalysis.SamplePeakDb, loudAnalysis.MeasuredTicks, DateTime.UtcNow.ToString("O")));
        db.SaveAnalysis(new TrackAnalysisRecord(quietId, quietAnalysis.ConfigHash, quietAnalysis.IntegratedLufs, quietAnalysis.TruePeakDb, quietAnalysis.SamplePeakDb, quietAnalysis.MeasuredTicks, DateTime.UtcNow.ToString("O")));

        double originalDiff = loudAnalysis.IntegratedLufs - quietAnalysis.IntegratedLufs;
        Assert.True(originalDiff > 8.0, $"Expected noticeable difference, got {originalDiff:F2} dB");

        long plId = db.CreatePlaylist("Album");
        db.AddPlaylistItems(plId, [loudId, quietId]);

        var stats = db.GetPlaylistLufsStats(plId, loaded);
        Assert.Equal(2, stats.TotalCount);
        Assert.Equal(2, stats.AnalyzedCount);
        Assert.NotNull(stats.PlaylistLufs);
        Assert.InRange(stats.PlaylistLufs!.Value, quietAnalysis.IntegratedLufs, loudAnalysis.IntegratedLufs);

        // Stale track is excluded from playlist LUFS stats
        db.SaveOverride(new TrackOverrideRecord { TrackId = quietId, ParseMode = VgmParseMode.Strict });
        var staleStats = db.GetPlaylistLufsStats(plId, loaded);
        Assert.Equal(2, staleStats.TotalCount);
        Assert.Equal(1, staleStats.AnalyzedCount);
        Assert.Equal(loudAnalysis.IntegratedLufs, staleStats.PlaylistLufs!.Value, precision: 6);
        db.DeleteOverride(quietId);

        // Export WAV in Track mode vs Playlist mode
        loudTrack = db.GetTrackById(loudId)!;
        quietTrack = db.GetTrackById(quietId)!;
        double plLufs = db.GetPlaylistLufs(plId, loaded)!.Value;

        string loudTrackWav = Path.Combine(_tempDir, "loud_track.wav");
        string quietTrackWav = Path.Combine(_tempDir, "quiet_track.wav");
        string loudPlWav = Path.Combine(_tempDir, "loud_pl.wav");
        string quietPlWav = Path.Combine(_tempDir, "quiet_pl.wav");

        var effLoudTrack = VgmDatabase.ResolvePlaybackSettings(loudTrack, loaded);
        var effQuietTrack = VgmDatabase.ResolvePlaybackSettings(quietTrack, loaded);
        WavExporter.Export(effLoudTrack, new WavExportOptions(loudTrackWav, VgmWavFormat.F32, 48000, true, false, true, loaded.TargetLufs, effLoudTrack.MeasuredLufs, loaded.MaxBoostDb, EqConfiguration.Flat, 1.0f));
        WavExporter.Export(effQuietTrack, new WavExportOptions(quietTrackWav, VgmWavFormat.F32, 48000, true, false, true, loaded.TargetLufs, effQuietTrack.MeasuredLufs, loaded.MaxBoostDb, EqConfiguration.Flat, 1.0f));

        var effLoudPl = VgmDatabase.ResolvePlaybackSettings(loudTrack, loaded, plLufs);
        var effQuietPl = VgmDatabase.ResolvePlaybackSettings(quietTrack, loaded, plLufs);
        Assert.Equal(plLufs, effLoudPl.MeasuredLufs!.Value, precision: 6);
        Assert.Equal(plLufs, effQuietPl.MeasuredLufs!.Value, precision: 6);
        WavExporter.Export(effLoudPl, new WavExportOptions(loudPlWav, VgmWavFormat.F32, 48000, true, false, true, loaded.TargetLufs, effLoudPl.MeasuredLufs, loaded.MaxBoostDb, EqConfiguration.Flat, 1.0f));
        WavExporter.Export(effQuietPl, new WavExportOptions(quietPlWav, VgmWavFormat.F32, 48000, true, false, true, loaded.TargetLufs, effQuietPl.MeasuredLufs, loaded.MaxBoostDb, EqConfiguration.Flat, 1.0f));

        double trackModeDiff = MeasureF32WavLufs(loudTrackWav) - MeasureF32WavLufs(quietTrackWav);
        double playlistModeDiff = MeasureF32WavLufs(loudPlWav) - MeasureF32WavLufs(quietPlWav);

        Assert.True(Math.Abs(trackModeDiff) < 1.0, $"Track mode should equalize tracks, diff={trackModeDiff:F2} dB");
        Assert.True(Math.Abs(playlistModeDiff - originalDiff) < 1.0, $"Playlist mode should preserve diff={originalDiff:F2} dB, got {playlistModeDiff:F2} dB");
    }

    private sealed class NullAudioOutput : IAudioOutput
    {
        private PcmRingBuffer? _buffer;
        public int LatencyMs { get; private set; } = 100;
        public int EstimatedOutputDelayMs { get; set; }
        public int StartCount { get; private set; }
        public int StopCount { get; private set; }
        public int PauseCount { get; private set; }
        public int ResumeCount { get; private set; }
        public bool IsRunning { get; private set; }
        public void Start(PcmRingBuffer buffer, uint sampleRate, string? deviceId, int latencyMs)
        {
            _buffer = buffer;
            LatencyMs = latencyMs;
            StartCount++;
            IsRunning = true;
        }
        public void Drain(int frames)
        {
            if (_buffer is null || frames <= 0)
                return;
            var scratch = new float[frames * 2];
            _buffer.Read(scratch, frames, _buffer.Generation);
        }
        public void Stop()
        {
            _buffer = null;
            StopCount++;
            IsRunning = false;
        }
        public void Pause()
        {
            PauseCount++;
            IsRunning = false;
        }
        public void Resume()
        {
            ResumeCount++;
            IsRunning = true;
        }
        public void Dispose()
        {
            _buffer = null;
            IsRunning = false;
        }
    }

    private static byte[] BuildTestLoopedVgm(byte loopBase, byte loopModifier)
    {
        // 0x80-byte VGM 1.60 header with loop_base (0x7E) and loop_modifier (0x7F)
        byte[] data = [
            0x50, 0x9F, 0x50, 0xBF, 0x50, 0xDF, 0x50, 0xFF,
            0x50, 0x8E, 0x50, 0x0F, 0x50, 0x92, // tone 0 ~440Hz
            0x61, 0x44, 0xAC,                   // wait 44100 samples (1.0s)
            0x66                                // end
        ];

        byte[] vgm = new byte[0x80 + data.Length];
        "Vgm "u8.CopyTo(vgm.AsSpan(0x00, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x04, 4), (uint)(vgm.Length - 4));
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x08, 4), 0x00000160u); // v1.60
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x0C, 4), 3579545u);    // SN76489 clock
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x18, 4), 44100u);      // total samples
        // Loop offset relative to 0x1C -> target 0x80 (start of data)
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x1C, 4), 0x80u - 0x1Cu);
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x20, 4), 44100u);      // loop samples
        BinaryPrimitives.WriteUInt16LittleEndian(vgm.AsSpan(0x28, 2), 0x0009);      // feedback
        vgm[0x2A] = 16;                                                             // shift width
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x34, 4), 0x80u - 0x34u); // data offset = 0x80
        vgm[0x7E] = loopBase;
        vgm[0x7F] = loopModifier;
        data.CopyTo(vgm, 0x80);
        return vgm;
    }

    private static byte[] BuildTestSilentVgm()
    {
        // 0x80-byte VGM 1.60 with SN76489 fully attenuated and slightly longer wait
        byte[] data = [
            0x50, 0x9F, 0x50, 0xBF, 0x50, 0xDF, 0x50, 0xFF,
            0x61, 0x88, 0x58, // wait 22664 samples (~0.51s)
            0x61, 0x88, 0x58, // wait 22664 samples (~0.51s)
            0x66              // end
        ];

        byte[] vgm = new byte[0x80 + data.Length];
        "Vgm "u8.CopyTo(vgm.AsSpan(0x00, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x04, 4), (uint)(vgm.Length - 4));
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x08, 4), 0x00000160u);
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x0C, 4), 3579545u);
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x18, 4), 45328u);
        BinaryPrimitives.WriteUInt16LittleEndian(vgm.AsSpan(0x28, 2), 0x0009);
        vgm[0x2A] = 16;
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x34, 4), 0x80u - 0x34u);
        data.CopyTo(vgm, 0x80);
        return vgm;
    }

    private static byte[] BuildTestToneVgmWithAttenuation(byte attenuation)
    {
        byte attenCmd = (byte)(0x90 | (attenuation & 0x0F));
        byte[] data = [
            0x50, 0x9F, 0x50, 0xBF, 0x50, 0xDF, 0x50, 0xFF,
            0x50, 0x8E, 0x50, 0x0F, 0x50, attenCmd,
            0x61, 0x44, 0xAC, // wait 44100 samples (1.0s)
            0x66
        ];

        byte[] vgm = new byte[0x80 + data.Length];
        "Vgm "u8.CopyTo(vgm.AsSpan(0x00, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x04, 4), (uint)(vgm.Length - 4));
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x08, 4), 0x00000160u);
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x0C, 4), 3579545u);
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x18, 4), 44100u);
        BinaryPrimitives.WriteUInt16LittleEndian(vgm.AsSpan(0x28, 2), 0x0009);
        vgm[0x2A] = 16;
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x34, 4), 0x80u - 0x34u);
        data.CopyTo(vgm, 0x80);
        return vgm;
    }

    private static double MeasureF32WavLufs(string wavPath)
    {
        byte[] bytes = File.ReadAllBytes(wavPath);
        uint sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(24, 4));
        int dataBytes = bytes.Length - 44;
        int floatCount = dataBytes / 4;
        float[] samples = new float[floatCount];
        for (int i = 0; i < floatCount; i++)
            samples[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(44 + i * 4, 4));

        var meter = new LoudnessMeter(sampleRate);
        meter.Process(samples, floatCount / 2, trackIntegrated: true);
        return meter.FinalizeIntegrated();
    }

    private static byte[] BuildTestYm2203Vgm()
    {
        byte[] data = [
            0x55, 0x07, 0x38, // SSG enable tones A/B/C
            0x55, 0x00, 0x80, // SSG tone A period
            0x55, 0x01, 0x00,
            0x55, 0x08, 0x0F, // SSG vol A max
            0x61, 0x44, 0xAC, // wait 44100 samples
            0x66
        ];

        byte[] vgm = new byte[0x80 + data.Length];
        "Vgm "u8.CopyTo(vgm.AsSpan(0x00, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x04, 4), (uint)(vgm.Length - 4));
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x08, 4), 0x00000160u);
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x18, 4), 44100u);
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x34, 4), 0x80u - 0x34u);
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x44, 4), 3993600u); // YM2203 clock
        data.CopyTo(vgm, 0x80);
        return vgm;
    }

    [Fact]
    public void AnalysisWorker_TracksBatchProgressAndCurrentTrackLabel()
    {
        using var db = new VgmDatabase(Path.Combine(_tempDir, "progress.db"));
        var settings = new AppSettings();
        var ids = new long[3];
        var tracks = new TrackRecord[3];
        for (int i = 0; i < 3; i++)
        {
            string p = Path.Combine(_tempDir, $"prog_{i}.vgm");
            File.WriteAllBytes(p, BuildTestLoopedVgm(loopBase: 0, loopModifier: 0));
            ids[i] = db.UpsertTrack(LibraryScanner.ScanFile(p, settings.DefaultParseMode));
            tracks[i] = db.GetTrackById(ids[i])!;
        }

        using var worker = new AnalysisWorker(db);
        var midPause = new ManualResetEventSlim(false);
        var midGate = new ManualResetEventSlim(false);
        int doneCount = 0;
        var allDone = new ManualResetEventSlim(false);
        var failedEvent = new ManualResetEventSlim(false);

        worker.AnalysisCompleted += rec =>
        {
            if (rec.TrackId == ids[0] && doneCount == 0)
            {
                midPause.Set();
                midGate.Wait(TimeSpan.FromSeconds(5));
            }
            if (Interlocked.Increment(ref doneCount) >= 3)
                allDone.Set();
        };
        worker.AnalysisFailed += (_, _) => failedEvent.Set();

        Assert.True(worker.Enqueue(ids[0], VgmDatabase.ResolvePlaybackSettings(tracks[0], settings), displayLabel: "Track Zero"));
        Assert.True(midPause.Wait(TimeSpan.FromSeconds(5)));

        // While worker is paused inside ids[0]'s AnalysisCompleted callback, enqueue ids[1] and ids[2]
        Assert.True(worker.EnqueueIfNeeded(tracks[1], settings));
        Assert.True(worker.EnqueueIfNeeded(tracks[2], settings));

        var mid = worker.GetProgressSnapshot();
        Assert.Equal(3, mid.TotalCount);
        Assert.Equal(1, mid.CompletedCount);
        Assert.Equal(0, mid.FailedCount);
        Assert.Equal(2, mid.PendingCount);
        Assert.True(mid.IsAnalyzing);
        Assert.Equal("Track Zero", mid.CurrentTrackLabel);

        midGate.Set();
        Assert.True(allDone.Wait(TimeSpan.FromSeconds(5)));

        var deadline = DateTime.UtcNow.AddSeconds(2);
        AnalysisProgressSnapshot finalSnap;
        do
        {
            finalSnap = worker.GetProgressSnapshot();
            if (finalSnap.PendingCount == 0 && !finalSnap.IsAnalyzing)
                break;
            Thread.Sleep(10);
        } while (DateTime.UtcNow < deadline);

        Assert.Equal(3, finalSnap.TotalCount);
        Assert.Equal(3, finalSnap.CompletedCount);
        Assert.Equal(0, finalSnap.FailedCount);
        Assert.Equal(0, finalSnap.PendingCount);
        Assert.False(finalSnap.IsAnalyzing);
        Assert.Null(finalSnap.CurrentTrackLabel);

        // Fresh batch after idle: forced re-analysis of 1 track resets batch counters
        var singleDone = new ManualResetEventSlim(false);
        worker.AnalysisCompleted += rec =>
        {
            if (rec.TrackId == ids[1])
                singleDone.Set();
        };
        Assert.True(worker.Enqueue(ids[1], VgmDatabase.ResolvePlaybackSettings(tracks[1], settings), force: true, displayLabel: "Single Refresh"));
        Assert.True(singleDone.Wait(TimeSpan.FromSeconds(5)));

        deadline = DateTime.UtcNow.AddSeconds(2);
        do
        {
            finalSnap = worker.GetProgressSnapshot();
            if (finalSnap.PendingCount == 0 && !finalSnap.IsAnalyzing)
                break;
            Thread.Sleep(10);
        } while (DateTime.UtcNow < deadline);

        Assert.Equal(1, finalSnap.TotalCount);
        Assert.Equal(1, finalSnap.CompletedCount);
        Assert.Equal(0, finalSnap.FailedCount);
        Assert.Equal(0, finalSnap.PendingCount);

        // Failing item counts in FailedCount and clears PendingCount
        var missingSettings = VgmDatabase.ResolvePlaybackSettings(tracks[2], settings) with
        {
            FilePath = Path.Combine(_tempDir, "does_not_exist.vgm")
        };
        Assert.True(worker.Enqueue(ids[2], missingSettings, force: true, displayLabel: "Broken Track"));
        Assert.True(failedEvent.Wait(TimeSpan.FromSeconds(5)));

        deadline = DateTime.UtcNow.AddSeconds(2);
        do
        {
            finalSnap = worker.GetProgressSnapshot();
            if (finalSnap.PendingCount == 0 && !finalSnap.IsAnalyzing)
                break;
            Thread.Sleep(10);
        } while (DateTime.UtcNow < deadline);

        Assert.Equal(1, finalSnap.TotalCount);
        Assert.Equal(0, finalSnap.CompletedCount);
        Assert.Equal(1, finalSnap.FailedCount);
        Assert.Equal(0, finalSnap.PendingCount);
    }

    [Fact]
    public void AnalysisWorker_PriorityForceReanalyze_RunsAheadOfRegularQueue()
    {
        using var db = new VgmDatabase(Path.Combine(_tempDir, "priority.db"));
        var settings = new AppSettings();
        var ids = new long[5];
        var tracks = new TrackRecord[5];
        for (int i = 0; i < 5; i++)
        {
            string p = Path.Combine(_tempDir, $"prio_{i}.vgm");
            File.WriteAllBytes(p, BuildTestLoopedVgm(loopBase: 0, loopModifier: 0));
            ids[i] = db.UpsertTrack(LibraryScanner.ScanFile(p, settings.DefaultParseMode));
            tracks[i] = db.GetTrackById(ids[i])!;
        }

        using var worker = new AnalysisWorker(db);
        var pausedAtFirst = new ManualResetEventSlim(false);
        var resumeGate = new ManualResetEventSlim(false);
        var allDone = new ManualResetEventSlim(false);
        var completedOrder = new List<long>();
        object orderLock = new();

        worker.AnalysisCompleted += rec =>
        {
            int count;
            lock (orderLock)
            {
                completedOrder.Add(rec.TrackId);
                count = completedOrder.Count;
            }
            if (rec.TrackId == ids[0] && count == 1)
            {
                pausedAtFirst.Set();
                resumeGate.Wait(TimeSpan.FromSeconds(5));
            }
            if (count >= 5)
                allDone.Set();
        };

        Assert.True(worker.EnqueueIfNeeded(tracks[0], settings));
        Assert.True(pausedAtFirst.Wait(TimeSpan.FromSeconds(5)));

        // Queue ids[1..4] normally, then promote ids[4] with priority: true, force: true
        for (int i = 1; i <= 4; i++)
            Assert.True(worker.EnqueueIfNeeded(tracks[i], settings, priority: false));

        Assert.True(worker.Enqueue(ids[4], VgmDatabase.ResolvePlaybackSettings(tracks[4], settings), priority: true, force: true, displayLabel: "PriorityTrack"));
        Assert.Equal(5, worker.GetProgressSnapshot().TotalCount);

        resumeGate.Set();
        Assert.True(allDone.Wait(TimeSpan.FromSeconds(5)));

        // Give worker a moment to dequeue & skip the stale regular-queue duplicate for ids[4]
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (DateTime.UtcNow < deadline)
        {
            var snap = worker.GetProgressSnapshot();
            if (snap.PendingCount == 0 && !snap.IsAnalyzing)
                break;
            Thread.Sleep(10);
        }

        lock (orderLock)
        {
            Assert.Equal(5, completedOrder.Count);
            Assert.Equal(ids[0], completedOrder[0]);
            Assert.Equal(ids[4], completedOrder[1]);
        }

        var finalSnap = worker.GetProgressSnapshot();
        Assert.Equal(5, finalSnap.TotalCount);
        Assert.Equal(5, finalSnap.CompletedCount);
        Assert.Equal(0, finalSnap.PendingCount);
    }

    [Fact]
    public void NativeLibrary_110Rc2_VoicePeakApi_ReportsValidPeaksAndRespectsEnableToggle()
    {
        // SN76489: supports 4 Voice Peak channels
        byte[] psgData = BuildTestLoopedVgm(loopBase: 0, loopModifier: 0);
        using (var player = new VgmPlayerHandle())
        {
            player.AddStandard();
            player.Probe(psgData, VgmParseMode.Compat);
            var (limits, opts) = VgmPlayerHandle.GetDefaults();
            _ = limits;
            player.Open(opts);

            var track = player.GetTracks()[0];
            Assert.True(player.TryGetPeakCount(track.Key, out uint peakCount));
            Assert.Equal(4u, peakCount);

            var infos = player.GetPeakInfos(track.Key);
            Assert.Equal(4, infos.Count);

            // Disabled by default
            Assert.True(player.TryReadVoicePeak(track.Key, infos[0].VoiceId, infos[0].ChannelRoles, out var disabledSnap));
            Assert.Equal(VgmPeakState.Disabled, disabledSnap.State);

            // Enable and pull samples
            Assert.True(player.TrySetPeaksEnabled(track.Key, true));
            float[] stereo = new float[2048 * 2];
            ulong pulled = player.Pull(stereo, 2048);
            Assert.True(pulled > 0);

            Assert.True(player.TryReadVoicePeak(track.Key, infos[0].VoiceId, infos[0].ChannelRoles, out var ch0));
            Assert.Equal(VgmPeakState.Valid, ch0.State);
            Assert.True(ch0.MaxPeak > 0.01f, $"Expected active tone peak > 0.01, got {ch0.MaxPeak}");

            Assert.True(player.TryReadVoicePeak(track.Key, infos[1].VoiceId, infos[1].ChannelRoles, out var ch1));
            Assert.Equal(VgmPeakState.Valid, ch1.State);
            Assert.True(ch1.MaxPeak < 0.001f, $"Expected silent ch1 peak < 0.001, got {ch1.MaxPeak}");

            // Clear resets interval to Empty
            Assert.True(player.TryClearPeaks(track.Key));
            Assert.True(player.TryReadVoicePeak(track.Key, infos[0].VoiceId, infos[0].ChannelRoles, out var afterClear));
            Assert.Equal(VgmPeakState.Empty, afterClear.State);

            // Disable returns to Disabled
            Assert.True(player.TrySetPeaksEnabled(track.Key, false));
            Assert.True(player.TryReadVoicePeak(track.Key, infos[0].VoiceId, infos[0].ChannelRoles, out var afterDisable));
            Assert.Equal(VgmPeakState.Disabled, afterDisable.State);
        }

        // NES APU: supported for Voice Peak since libvgmplay 1.2.0 (tetorica.nes 1.1.0)
        byte[] nesData = BuildTestNesVgm();
        using (var player = new VgmPlayerHandle())
        {
            player.AddStandard();
            player.Probe(nesData, VgmParseMode.Compat);
            var (_, opts) = VgmPlayerHandle.GetDefaults();
            player.Open(opts);

            var track = player.GetTracks()[0];
            Assert.True(player.TryGetPeakCount(track.Key, out uint count));
            Assert.Equal(5u, count);
            Assert.Equal(5, player.GetPeakInfos(track.Key).Count);
        }
    }

    [Fact]
    public void PlaybackEngine_110Rc2_LazyVoicePeaks_AndPeakOnlyCore()
    {
        // SN76489: lazy Voice Peak enable/disable
        string psgPath = Path.Combine(_tempDir, "lazy_peak_psg.vgm");
        File.WriteAllBytes(psgPath, BuildTestLoopedVgm(loopBase: 0, loopModifier: 0));
        using (var mockAudio = new NullAudioOutput())
        using (var engine = new PlaybackEngine(mockAudio))
        {
            engine.Play(new TrackPlaybackSettings { FilePath = psgPath });
            Thread.Sleep(120);
            var snapOff = engine.GetSnapshot();
            Assert.Single(snapOff.Chips);
            var chipOff = snapOff.Chips[0];
            Assert.True(chipOff.SupportsPeaks);
            Assert.False(chipOff.PeaksEnabled);
            Assert.Equal(VgmPeakState.Disabled, chipOff.Voices![0].PeakState);

            engine.SetEnabledPeakChips([chipOff.Key]);
            for (int i = 0; i < 6; i++)
            {
                mockAudio.Drain(1024);
                Thread.Sleep(25);
            }
            var snapOn = engine.GetSnapshot();
            var chipOn = snapOn.Chips[0];
            Assert.True(chipOn.PeaksEnabled);
            Assert.Equal(VgmPeakState.Valid, chipOn.Voices![0].PeakState);
            Assert.True(chipOn.Voices[0].PeakDisplayLinear > 0.01f);

            engine.SetEnabledPeakChips([]);
            Thread.Sleep(80);
            var snapDisabled = engine.GetSnapshot();
            var chipDisabled = snapDisabled.Chips[0];
            Assert.False(chipDisabled.PeaksEnabled);
            Assert.Equal(0f, chipDisabled.Voices![0].PeakDisplayLinear);
            engine.Stop();
        }

        // Game Boy DMG: Peak-only core (no regular Voices, 4 Peak slots)
        string dmgPath = Path.Combine(_tempDir, "peak_only_dmg.vgm");
        File.WriteAllBytes(dmgPath, BuildTestDmgVgm());
        using (var mockAudio = new NullAudioOutput())
        using (var engine = new PlaybackEngine(mockAudio))
        {
            engine.Play(new TrackPlaybackSettings { FilePath = dmgPath });
            Thread.Sleep(120);
            var snapOff = engine.GetSnapshot();
            Assert.Single(snapOff.Chips);
            var chipOff = snapOff.Chips[0];
            Assert.False(chipOff.SupportsVoices);
            Assert.True(chipOff.SupportsPeaks);
            Assert.True(chipOff.IsPeakOnlyVoices);
            Assert.False(chipOff.PeaksEnabled);
            Assert.NotNull(chipOff.Voices);
            Assert.Equal(4, chipOff.Voices!.Count);
            Assert.All(chipOff.Voices, v => Assert.True(v.IsPeakOnly));

            engine.SetEnabledPeakChips([chipOff.Key]);
            for (int i = 0; i < 6; i++)
            {
                mockAudio.Drain(1024);
                Thread.Sleep(25);
            }
            var snapOn = engine.GetSnapshot();
            var chipOn = snapOn.Chips[0];
            Assert.True(chipOn.PeaksEnabled);
            Assert.Equal(VgmPeakState.Valid, chipOn.Voices![0].PeakState);
            Assert.True(chipOn.Voices[0].PeakDisplayLinear > 0.01f);
            engine.Stop();
        }
    }

    [Fact]
    public void PlaybackEngine_PauseSeekResume_RestartsAudioOutputAndContinuesPlayback()
    {
        string psgPath = Path.Combine(_tempDir, "pause_seek_resume.vgm");
        File.WriteAllBytes(psgPath, BuildTestLoopedVgm(loopBase: 0, loopModifier: 0));

        using var mockAudio = new NullAudioOutput();
        using var engine = new PlaybackEngine(mockAudio);

        engine.Play(new TrackPlaybackSettings { FilePath = psgPath });
        Thread.Sleep(100);
        Assert.Equal(PlaybackStatus.Playing, engine.GetSnapshot().Status);
        Assert.True(mockAudio.IsRunning);
        Assert.Equal(1, mockAudio.StartCount);

        engine.Pause();
        Thread.Sleep(80);
        Assert.Equal(PlaybackStatus.Paused, engine.GetSnapshot().Status);
        Assert.False(mockAudio.IsRunning);
        Assert.Equal(1, mockAudio.PauseCount);

        engine.SeekSeconds(0.2);
        Thread.Sleep(100);
        Assert.Equal(PlaybackStatus.Paused, engine.GetSnapshot().Status);
        Assert.False(mockAudio.IsRunning);
        Assert.True(mockAudio.StopCount >= 1);

        engine.TogglePause();
        Thread.Sleep(100);
        Assert.Equal(PlaybackStatus.Playing, engine.GetSnapshot().Status);
        Assert.True(mockAudio.IsRunning);
        Assert.Equal(2, mockAudio.StartCount);

        for (int i = 0; i < 8; i++)
        {
            mockAudio.Drain(2048);
            Thread.Sleep(25);
        }

        var finalSnap = engine.GetSnapshot();
        Assert.Equal(PlaybackStatus.Playing, finalSnap.Status);
        Assert.True(finalSnap.PositionSeconds > 0.30, $"Expected position > 0.30s after draining, got {finalSnap.PositionSeconds:F3}s");
        engine.Stop();
    }

    [Fact]
    public void NativeLibrary_110Rc3_Opl4ExternalRom_AndEmbeddedFallback()
    {
        byte[] rom = new byte[ExternalBankLoader.Opl4RomBytes];
        for (int i = 0; i < 64; i++)
            rom[i] = (byte)(i + 1);
        uint validCrc = ExternalBankLoader.ComputeCrc32(rom);
        string romPath = Path.Combine(_tempDir, "yrw801.rom");
        File.WriteAllBytes(romPath, rom);

        byte[] opl4NoRom = BuildTestYmf278bVgm(includeEmbedded0x84: false);
        byte[] opl4WithEmbedded = BuildTestYmf278bVgm(includeEmbedded0x84: true);

        // 1. Direct OpenWithOpl4Rom succeeds with valid CRC32
        using (var player = new VgmPlayerHandle())
        {
            player.AddStandard();
            player.Probe(opl4NoRom, VgmParseMode.Compat);
            var (_, opts) = VgmPlayerHandle.GetDefaults();
            player.OpenWithOpl4Rom(opts, rom, validCrc);
            float[] stereo = new float[1024 * 2];
            Assert.True(player.Pull(stereo, 1024) > 0);
        }

        // 2. Direct OpenWithOpl4Rom rejects wrong CRC32
        using (var player = new VgmPlayerHandle())
        {
            player.AddStandard();
            player.Probe(opl4NoRom, VgmParseMode.Compat);
            var (_, opts) = VgmPlayerHandle.GetDefaults();
            var ex = Assert.Throws<VgmPlayerException>(() => player.OpenWithOpl4Rom(opts, rom, validCrc ^ 1u));
            Assert.Equal(VgmStatus.InvalidArgument, ex.Status);
        }

        // 3. ExternalBankLoader.OpenWithBanks succeeds with valid CRC and rejects mismatch
        using (var player = new VgmPlayerHandle())
        {
            player.AddStandard();
            player.Probe(opl4NoRom, VgmParseMode.Compat);
            var (_, opts) = VgmPlayerHandle.GetDefaults();
            ExternalBankLoader.OpenWithBanks(player, opts, new BankSettings
            {
                Opl4RomPath = romPath,
                CheckOpl4Crc = true,
                Opl4Crc32 = validCrc,
            });
            float[] stereo = new float[1024 * 2];
            Assert.True(player.Pull(stereo, 1024) > 0);
        }

        using (var player = new VgmPlayerHandle())
        {
            player.AddStandard();
            player.Probe(opl4NoRom, VgmParseMode.Compat);
            var (_, opts) = VgmPlayerHandle.GetDefaults();
            Assert.Throws<InvalidDataException>(() => ExternalBankLoader.OpenWithBanks(player, opts, new BankSettings
            {
                Opl4RomPath = romPath,
                CheckOpl4Crc = true,
                Opl4Crc32 = validCrc ^ 1u,
            }));
        }

        // 4. Embedded 0x84 block: direct OpenWithOpl4Rom rejects, OpenWithBanks falls back cleanly
        using (var player = new VgmPlayerHandle())
        {
            player.AddStandard();
            player.Probe(opl4WithEmbedded, VgmParseMode.Compat);
            var (_, opts) = VgmPlayerHandle.GetDefaults();
            var ex = Assert.Throws<VgmPlayerException>(() => player.OpenWithOpl4Rom(opts, rom, null));
            Assert.Equal(VgmStatus.InvalidArgument, ex.Status);
        }

        using (var player = new VgmPlayerHandle())
        {
            player.AddStandard();
            player.Probe(opl4WithEmbedded, VgmParseMode.Compat);
            var (_, opts) = VgmPlayerHandle.GetDefaults();
            ExternalBankLoader.OpenWithBanks(player, opts, new BankSettings
            {
                Opl4RomPath = romPath,
            });
            float[] stereo = new float[1024 * 2];
            Assert.True(player.Pull(stereo, 1024) > 0);
        }

        // 5. Config hash changes for YMF278B tracks when Opl4RomPath changes, but not for SN76489 tracks
        var opl4Base = new TrackPlaybackSettings
        {
            FilePath = "opl4.vgm",
            UsedChips = [((uint)VgmChipId.Ymf278b, 0, 0)],
            Banks = new BankSettings(),
        };
        var opl4WithRom = opl4Base with { Banks = new BankSettings { Opl4RomPath = romPath } };
        Assert.NotEqual(opl4Base.ComputeAnalysisConfigHash(), opl4WithRom.ComputeAnalysisConfigHash());

        var psgBase = new TrackPlaybackSettings
        {
            FilePath = "psg.vgm",
            UsedChips = [((uint)VgmChipId.Sn76489, 0, 0)],
            Banks = new BankSettings(),
        };
        var psgWithRom = psgBase with { Banks = new BankSettings { Opl4RomPath = romPath } };
        Assert.Equal(psgBase.ComputeAnalysisConfigHash(), psgWithRom.ComputeAnalysisConfigHash());
    }

    private static byte[] BuildTestYmf278bVgm(bool includeEmbedded0x84)
    {
        var data = new List<byte>();
        if (includeEmbedded0x84)
        {
            data.Add(0x67);
            data.Add(0x66);
            data.Add(0x84); // YMF278B ROM data block
            Span<byte> hdr = stackalloc byte[12];
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.Slice(0, 4), 24u); // block size = 8 + 16
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.Slice(4, 4), 16u); // total ROM size
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.Slice(8, 4), 0u);  // start address
            data.AddRange(hdr.ToArray());
            data.AddRange(new byte[16]);
        }

        data.AddRange([
            0xD0, 0x01, 0x05, 0x03, // enable OPL3 + OPL4 (NEW + NEW2)
            0x61, 0x44, 0xAC,       // wait 44100 samples (1.0s)
            0x66                    // end
        ]);

        byte[] vgm = new byte[0x80 + data.Count];
        "Vgm "u8.CopyTo(vgm.AsSpan(0x00, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x04, 4), (uint)(vgm.Length - 4));
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x08, 4), 0x00000160u);
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x18, 4), 44100u);
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x34, 4), 0x80u - 0x34u);
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x60, 4), 33868800u); // YMF278B clock
        data.CopyTo(vgm, 0x80);
        return vgm;
    }

    private static byte[] BuildTestDmgVgm()
    {
        // 0xC0-byte VGM 1.61 with Game Boy DMG clock (4194304 Hz) at 0x80
        byte[] data = [
            0xB3, 0x16, 0x80, // NR52 power on
            0xB3, 0x15, 0xFF, // NR51 L/R enable all
            0xB3, 0x14, 0x77, // NR50 master volume max
            0xB3, 0x01, 0x80, // NR11 50% duty
            0xB3, 0x02, 0xF0, // NR12 vol 15
            0xB3, 0x03, 0x80, // NR13 freq lo
            0xB3, 0x04, 0x86, // NR14 trigger
            0x61, 0x44, 0xAC, // wait 44100 samples (1.0s)
            0x66
        ];

        byte[] vgm = new byte[0xC0 + data.Length];
        "Vgm "u8.CopyTo(vgm.AsSpan(0x00, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x04, 4), (uint)(vgm.Length - 4));
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x08, 4), 0x00000161u);
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x18, 4), 44100u);
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x34, 4), 0xC0u - 0x34u);
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x80, 4), 4194304u); // Game Boy DMG clock
        data.CopyTo(vgm, 0xC0);
        return vgm;
    }

    private static byte[] BuildTestNesVgm()
    {
        // 0xC0-byte VGM 1.61 with NES APU clock (1789773 Hz) at 0x84
        byte[] data = [
            0xB4, 0x15, 0x01, // enable Pulse 1
            0xB4, 0x00, 0xBF, // 50% duty, constant vol 15
            0xB4, 0x02, 0xFD, // timer lo
            0xB4, 0x03, 0x08, // timer hi / length load
            0x61, 0x44, 0xAC, // wait 44100 samples (1.0s)
            0x66
        ];

        byte[] vgm = new byte[0xC0 + data.Length];
        "Vgm "u8.CopyTo(vgm.AsSpan(0x00, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x04, 4), (uint)(vgm.Length - 4));
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x08, 4), 0x00000161u);
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x18, 4), 44100u);
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x34, 4), 0xC0u - 0x34u);
        BinaryPrimitives.WriteUInt32LittleEndian(vgm.AsSpan(0x84, 4), 1789773u); // NES APU clock
        data.CopyTo(vgm, 0xC0);
        return vgm;
    }

    [Fact]
    public void AppLanguage_ResolvesAutoOverrideAndLocalizesModels()
    {
        var jaCulture = System.Globalization.CultureInfo.GetCultureInfo("ja-JP");
        var enCulture = System.Globalization.CultureInfo.GetCultureInfo("en-US");
        var frCulture = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");

        Assert.Equal("ja", AppLanguage.ResolveLanguageCode("Auto", null, jaCulture));
        Assert.Equal("en", AppLanguage.ResolveLanguageCode("Auto", null, enCulture));
        Assert.Equal("en", AppLanguage.ResolveLanguageCode("Auto", null, frCulture));
        Assert.Equal("en", AppLanguage.ResolveLanguageCode("en", null, jaCulture));
        Assert.Equal("ja", AppLanguage.ResolveLanguageCode("ja", null, enCulture));
        Assert.Equal("en", AppLanguage.ResolveLanguageCode("ja", "en", jaCulture));
        Assert.Equal("ja", AppLanguage.ResolveLanguageCode("en", "ja", enCulture));

        string prev = AppLanguage.CurrentCode;
        try
        {
            var track = new TrackRecord
            {
                Path = @"C:\nonexistent\test_missing_track.vgm",
                TitleJp = "日本語タイトル",
                TitleEn = "English Title",
                GameJp = "日本語ゲーム",
                GameEn = "English Game",
                AuthorJp = "作曲者",
                AuthorEn = "Composer",
                WarningCount = 2,
                Status = "Ok",
            };

            AppLanguage.SetLanguage("ja");
            Assert.Equal("日本語タイトル", track.DisplayTitle);
            Assert.Equal("日本語ゲーム", track.DisplayGame);
            Assert.Equal("作曲者", track.DisplayAuthor);
            Assert.Equal("未解析", track.LufsText);
            Assert.Equal("欠損", track.StatusBadge);

            AppLanguage.SetLanguage("en");
            Assert.Equal("English Title", track.DisplayTitle);
            Assert.Equal("English Game", track.DisplayGame);
            Assert.Equal("Composer", track.DisplayAuthor);
            Assert.Equal("Pending", track.LufsText);
            Assert.Equal("Missing", track.StatusBadge);

            string existingFile = Path.Combine(_tempDir, "lang_ok.vgm");
            File.WriteAllBytes(existingFile, [0]);
            var warnTrack = new TrackRecord { Path = existingFile, WarningCount = 3, Status = "Ok" };
            Assert.Equal("Warn(3)", warnTrack.StatusBadge);
            AppLanguage.SetLanguage("ja");
            Assert.Equal("警告(3)", warnTrack.StatusBadge);

            var opnaTrack = new TrackRecord
            {
                Path = existingFile,
                Status = "Ok",
                WarningCount = 0,
                Chips = [new TrackChipRecord((uint)VgmChipId.Ym2608, 0, 0, 7987200, 0)],
            };
            Assert.Equal("OK", opnaTrack.StatusBadge);
        }
        finally
        {
            AppLanguage.SetLanguage(prev);
        }

        // Settings persistence
        using var db = new VgmDatabase(Path.Combine(_tempDir, "lang_settings.db"));
        var defaults = db.LoadSettings();
        Assert.Equal("Auto", defaults.UiLanguage);
        defaults.UiLanguage = "en";
        Assert.Equal("en", defaults.Clone().UiLanguage);
        db.SaveSettings(defaults);
        Assert.Equal("en", db.LoadSettings().UiLanguage);
    }

    [Fact]
    public void Database_MigratesV4ToV5_CreatesBackupAndClearsAutoPcmPitchOnly()
    {
        string dbPath = Path.Combine(_tempDir, "migrate_v4_v5.db");
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE tracks (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    path TEXT NOT NULL,
                    file_size INTEGER NOT NULL DEFAULT 0,
                    mtime_utc TEXT NOT NULL DEFAULT '',
                    vgm_version INTEGER NOT NULL DEFAULT 0,
                    ticks INTEGER NOT NULL DEFAULT 0,
                    loop_ticks INTEGER NOT NULL DEFAULT 0,
                    title_en TEXT NOT NULL DEFAULT '',
                    title_jp TEXT NOT NULL DEFAULT '',
                    game_en TEXT NOT NULL DEFAULT '',
                    game_jp TEXT NOT NULL DEFAULT '',
                    system_en TEXT NOT NULL DEFAULT '',
                    system_jp TEXT NOT NULL DEFAULT '',
                    author_en TEXT NOT NULL DEFAULT '',
                    author_jp TEXT NOT NULL DEFAULT '',
                    release_date TEXT NOT NULL DEFAULT '',
                    creator TEXT NOT NULL DEFAULT '',
                    notes TEXT NOT NULL DEFAULT '',
                    warning_count INTEGER NOT NULL DEFAULT 0,
                    status TEXT NOT NULL DEFAULT 'Ok',
                    added_at TEXT NOT NULL,
                    format_id INTEGER NOT NULL DEFAULT 1,
                    subsong INTEGER NOT NULL DEFAULT -1,
                    song_count INTEGER NOT NULL DEFAULT 1,
                    default_song INTEGER NOT NULL DEFAULT 0,
                    first_song INTEGER NOT NULL DEFAULT 0,
                    last_song INTEGER NOT NULL DEFAULT 0,
                    duration_ms INTEGER NOT NULL DEFAULT 0,
                    fade_ms INTEGER NOT NULL DEFAULT 0,
                    UNIQUE(path, subsong)
                );
                CREATE TABLE pcm_pitch_cache (
                    cache_key TEXT PRIMARY KEY,
                    schema_ver INTEGER NOT NULL,
                    format INTEGER NOT NULL,
                    decoder_ver INTEGER NOT NULL,
                    sample_count INTEGER NOT NULL,
                    sha256_hex TEXT NOT NULL,
                    rel_start INTEGER NOT NULL,
                    has_loop INTEGER NOT NULL,
                    rel_loop INTEGER NOT NULL,
                    source INTEGER NOT NULL,
                    analysis_ver INTEGER NOT NULL,
                    analysis_offset INTEGER NOT NULL,
                    analysis_count INTEGER NOT NULL,
                    has_pitch INTEGER NOT NULL,
                    cycles_per_sample REAL NOT NULL,
                    has_periodicity INTEGER NOT NULL,
                    periodicity REAL NOT NULL,
                    manual_cycles REAL,
                    manual_ref_hz REAL,
                    manual_ref_speed REAL,
                    updated_at TEXT NOT NULL
                );
                INSERT INTO pcm_pitch_cache VALUES ('auto1', 1, 2, 1, 100, 'aa', 0, 0, 0, 3, 1, 0, 100, 1, 0.02, 1, 0.9, NULL, NULL, NULL, '2026-01-01');
                INSERT INTO pcm_pitch_cache VALUES ('auto2', 1, 2, 1, 200, 'bb', 0, 0, 0, 3, 1, 0, 200, 1, 0.03, 1, 0.8, NULL, NULL, NULL, '2026-01-01');
                INSERT INTO pcm_pitch_cache VALUES ('man1',  1, 2, 1, 300, 'cc', 0, 0, 0, 3, 1, 0, 300, 1, 0.04, 1, 0.7, 0.0275, 440.0, 16000.0, '2026-01-01');
                PRAGMA user_version = 4;
                """;
            cmd.ExecuteNonQuery();
        }

        using (var db = new VgmDatabase(dbPath))
        {
            Assert.NotNull(db.LastMigration);
            Assert.Equal(4, db.LastMigration!.FromVersion);
            Assert.Equal(5, db.LastMigration.ToVersion);
            Assert.Equal(2, db.LastMigration.ClearedAutoPcmPitchCount);
            Assert.NotNull(db.LastMigration.BackupPath);
            Assert.True(File.Exists(db.LastMigration.BackupPath));

            // Backup must retain all 3 original v4 rows untouched
            using (var bConn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db.LastMigration.BackupPath}"))
            {
                bConn.Open();
                using var bCnt = bConn.CreateCommand();
                bCnt.CommandText = "SELECT COUNT(*) FROM pcm_pitch_cache;";
                Assert.Equal(3L, Convert.ToInt64(bCnt.ExecuteScalar()));
                using var bVer = bConn.CreateCommand();
                bVer.CommandText = "PRAGMA user_version;";
                Assert.Equal(4L, Convert.ToInt64(bVer.ExecuteScalar()));
            }

            // Upgraded v5 DB keeps only manual row, with auto-estimation columns cleared
            var entries = db.LoadAllPcmPitchEntries();
            Assert.Single(entries);
            Assert.Equal("man1", entries[0].CacheKey);
            Assert.Equal(0.0275, entries[0].ManualCyclesPerSample!.Value, 6);
            Assert.False(entries[0].HasPitch);
            Assert.Equal(0.0, entries[0].CyclesPerSample);
            Assert.Equal(0u, entries[0].AnalysisVersion);
            Assert.False(entries[0].HasPeriodicity);
        }

        // Reopening v5 DB produces no migration notice
        using (var reopened = new VgmDatabase(dbPath))
        {
            Assert.Null(reopened.LastMigration);
        }
    }

    [Fact]
    public void Database_RejectsNewerSchemaVersion_AndSupportsBackupAndBatchUpsert()
    {
        string futureDbPath = Path.Combine(_tempDir, "future.db");
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={futureDbPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA user_version = 999;";
            cmd.ExecuteNonQuery();
        }
        Assert.Throws<InvalidOperationException>(() => new VgmDatabase(futureDbPath));

        string dbPath = Path.Combine(_tempDir, "batch.db");
        using var db = new VgmDatabase(dbPath);
        var settings = db.LoadSettings();
        Assert.False(settings.PcmPitchEstimationEnabled);
        settings.PcmPitchEstimationEnabled = true;
        Assert.True(settings.Clone().PcmPitchEstimationEnabled);
        db.SaveSettings(settings);
        Assert.True(db.LoadSettings().PcmPitchEstimationEnabled);

        var res = db.UpsertTracksBatch([
            new TrackRecord { Path = Path.Combine(_tempDir, "b1.vgm"), TitleEn = "Batch 1" },
            new TrackRecord { Path = Path.Combine(_tempDir, "b2.vgm"), TitleEn = "Batch 2" },
        ]);
        Assert.Equal(2, res.Count);
        Assert.Equal(2, db.SearchTracks(new TrackSearchQuery()).Count);

        string manualBackup = Path.Combine(_tempDir, "manual-backup.db");
        string savedPath = db.CreateBackup(manualBackup);
        Assert.Equal(Path.GetFullPath(manualBackup), savedPath);
        Assert.True(File.Exists(savedPath));
        using var backupDb = new VgmDatabase(savedPath);
        Assert.Equal(2, backupDb.SearchTracks(new TrackSearchQuery()).Count);
    }

    [Fact]
    public unsafe void LibVgmPlay_Abi16_LoadsAndMatchesStructSizes()
    {
        var lib = VgmPlayLibrary.Load();
        IntPtr exportPtr = System.Runtime.InteropServices.NativeLibrary.GetExport(lib.Handle, "vgm_get_player_api");
        var getApi = (delegate* unmanaged[Cdecl]<uint, uint, VgmPlayerApiV1*>)exportPtr;
        VgmPlayerApiV1* api = getApi(VgmConstants.PlayerMajor, VgmConstants.PlayerMinor);
        Assert.True(api != null);
        Assert.Equal(VgmConstants.PlayerMajor, api->Major);
        Assert.Equal(VgmConstants.PlayerMinor, api->Minor);
        Assert.Equal(344, sizeof(VgmPlayerApiV1));
        Assert.Equal(88, sizeof(VgmPlayerSongApiV1));
        Assert.Equal(16, sizeof(VgmPlayerFormatInfo));
        Assert.Equal(32, sizeof(VgmPlayerProgramOptions));
        Assert.Equal(72, sizeof(VgmPlayerNsfMix));
        Assert.Equal(64, sizeof(VgmPlayerProgramInfo));
        Assert.Equal(16, sizeof(VgmPlayerResource));
        Assert.Equal(28, sizeof(VgmPlayerCatalog));
        Assert.Equal(120, sizeof(VgmPlayerSong));
        Assert.Equal(176, sizeof(VgmPlaylistEntryRaw));
        Assert.Equal(24, sizeof(VgmPlaylistDiagnosticRaw));

        Assert.Equal("S-DSP", VgmChipNames.GetDisplayName((uint)VgmChipId.S_Dsp, 0));
        Assert.Equal("PlayStation SPU", VgmChipNames.GetDisplayName((uint)VgmChipId.Ps1Spu, 0));
        Assert.Equal((VgmPcmFormat)6, VgmPcmFormat.SpcBrr);
        Assert.Equal((VgmPcmFormat)7, VgmPcmFormat.PsxAdpcm);
    }

    [Fact]
    public void S98V3_ScanPlayAndWavExport_Works()
    {
        string s98Path = Path.Combine(_tempDir, "test_ay.s98");
        File.WriteAllBytes(s98Path, BuildTestS98V3());

        Assert.True(LibraryScanner.IsSupportedExtension(s98Path));
        var rec = LibraryScanner.ScanFile(s98Path);
        Assert.Equal(VgmPlayerFormat.S98, rec.Format);
        Assert.Equal(3u, rec.VgmVersion);
        Assert.Equal("S98", rec.FormatShortName);
        Assert.True(rec.Ticks > 0);
        Assert.Single(rec.Chips);
        Assert.Equal((uint)VgmChipId.Ay8910, rec.Chips[0].ChipId);

        byte[] data = File.ReadAllBytes(s98Path);
        var (limits, defaults) = VgmPlayerHandle.GetDefaults();
        using var player = new VgmPlayerHandle();
        player.AddStandard();
        player.Probe(data, VgmParseMode.Compat, limits);
        var settings = new TrackPlaybackSettings { FilePath = s98Path, Format = VgmPlayerFormat.S98, SampleRate = 48000 };
        var opened = ChiptuneTrackOpener.OpenForPlayback(player, data, settings, limits, defaults);
        Assert.Equal(VgmPlayerFormat.S98, opened.FormatInfo.Format);

        float[] pcm = new float[2048 * 2];
        float maxAbs = 0f;
        for (int i = 0; i < 4; i++)
        {
            ulong frames = player.Pull(pcm, 2048);
            if (frames == 0) break;
            for (int s = 0; s < (int)frames * 2; s++)
                maxAbs = Math.Max(maxAbs, Math.Abs(pcm[s]));
        }
        Assert.True(maxAbs > 0.01f, $"Expected non-silent S98 PCM, got maxAbs={maxAbs}");

        string wavPath = Path.Combine(_tempDir, "test_ay.wav");
        WavExporter.Export(settings, new WavExportOptions(
            wavPath, VgmWavFormat.S16, 48000, ApplyDsp: false, ApplyChipControls: false,
            LoudnessEnabled: false, TargetLufs: -18.0, MeasuredLufs: null, MaxBoostDb: 12.0,
            Eq: EqConfiguration.Flat, MasterVolume: 1.0f));
        Assert.True(File.Exists(wavPath));
        Assert.True(new FileInfo(wavPath).Length > 44);
    }

    [Fact]
    public void NsfV1_MultiSong_ScanPlayMixAndLufs_Works()
    {
        string nsfPath = Path.Combine(_tempDir, "test_multi.nsf");
        File.WriteAllBytes(nsfPath, BuildTestNsfV1(totalSongs: 2, expansionMask: 0x01)); // VRC6

        var rec = LibraryScanner.ScanFile(nsfPath);
        Assert.Equal(VgmPlayerFormat.Nsf, rec.Format);
        Assert.Equal(1u, rec.VgmVersion);
        Assert.True(rec.HasMultipleSongs);
        Assert.Equal(2u, rec.SongCount);
        Assert.Equal(0u, rec.FirstSong);
        Assert.Equal(1u, rec.LastSong);
        Assert.Equal("Test NSF", rec.GameEn);
        Assert.Equal("Test NSF", rec.DisplayTitle);
        Assert.Equal("Test Artist", rec.AuthorEn);

        byte[] data = File.ReadAllBytes(nsfPath);
        var (limits, defaults) = VgmPlayerHandle.GetDefaults();
        using var player = new VgmPlayerHandle();
        player.AddStandard();
        player.Probe(data, VgmParseMode.Compat, limits);
        Assert.True(player.TryGetNsfMix(out var mix));
        Assert.Contains("VRC6", mix.GetDeclaredExpansionNames());
        Assert.True(player.TryGetCatalog(out var catalog));
        Assert.Equal(2u, catalog.Count);

        var settings = new TrackPlaybackSettings
        {
            FilePath = nsfPath,
            Format = VgmPlayerFormat.Nsf,
            Subsong = 1,
            ProgramDurationMs = 500,
            SampleRate = 48000,
        };
        var opened = ChiptuneTrackOpener.OpenForPlayback(player, data, settings, limits, defaults);
        Assert.Equal(1u, opened.ActiveSongId);
        Assert.False(player.TrySetObserver(_ => { })); // NSF APU does not emit register observer events

        var tracks = player.GetTracks();
        Assert.NotEmpty(tracks);
        Assert.Equal("NES APU", tracks[0].DisplayName);

        float[] pcm = new float[2048 * 2];
        float maxAbs = 0f;
        for (int i = 0; i < 6; i++)
        {
            ulong frames = player.Pull(pcm, 2048);
            if (frames == 0) break;
            for (int s = 0; s < (int)frames * 2; s++)
                maxAbs = Math.Max(maxAbs, Math.Abs(pcm[s]));
        }
        Assert.True(maxAbs > 0.01f, $"Expected non-silent NSF PCM, got maxAbs={maxAbs}");

        var lufs = LoudnessAnalyzer.AnalyzeFile(settings);
        Assert.True(lufs.MeasuredTicks > 0);
        Assert.True(double.IsFinite(lufs.IntegratedLufs));
    }

    [Fact]
    public void ImportIntoDatabase_MultiSongNsf_AutoExpandsSubsongsInOrder()
    {
        string dbPath = Path.Combine(_tempDir, "autosub.db");
        string nsfPath = Path.Combine(_tempDir, "album.nsf");
        string vgmPath = Path.Combine(_tempDir, "newer.vgm");
        File.WriteAllBytes(nsfPath, BuildTestNsfV1(totalSongs: 2, expansionMask: 0x00));
        File.WriteAllBytes(vgmPath, BuildTestLoopedVgm(loopBase: 0, loopModifier: 0));

        using var db = new VgmDatabase(dbPath);
        // Simulate a stale unreferenced container row (subsong = -1) from an earlier import
        db.UpsertTrack(new TrackRecord { Path = nsfPath, Format = VgmPlayerFormat.Nsf, Subsong = -1, SongCount = 2, GameEn = "Test NSF" });
        Assert.Single(db.SearchTracks(new TrackSearchQuery()));

        var importedIds = LibraryScanner.ImportIntoDatabase(db, [nsfPath], VgmParseMode.Compat);
        Assert.Equal(2, importedIds.Count);

        var afterNsf = db.SearchTracks(new TrackSearchQuery());
        Assert.Equal(2, afterNsf.Count);
        Assert.Equal(0, afterNsf[0].Subsong);
        Assert.Equal(1, afterNsf[1].Subsong);
        Assert.Equal("Test NSF #1", afterNsf[0].DisplayTitle);
        Assert.Equal("Test NSF #2", afterNsf[1].DisplayTitle);
        Assert.Equal("Test NSF", afterNsf[0].DisplayGame);

        // Adding a newer single-track file afterwards places it above the NSF group, keeping NSF subsongs in order
        LibraryScanner.ImportIntoDatabase(db, [vgmPath], VgmParseMode.Compat);
        var afterVgm = db.SearchTracks(new TrackSearchQuery());
        Assert.Equal(3, afterVgm.Count);
        Assert.Equal(vgmPath, afterVgm[0].Path);
        Assert.Equal(0, afterVgm[1].Subsong);
        Assert.Equal(1, afterVgm[2].Subsong);
    }

    [Fact]
    public void SpcV030_ScanAndOpenProgram_ReportsSdspTrack()
    {
        string spcPath = Path.Combine(_tempDir, "test_spc.spc");
        File.WriteAllBytes(spcPath, BuildTestSpcV030());

        var rec = LibraryScanner.ScanFile(spcPath);
        Assert.Equal(VgmPlayerFormat.Spc, rec.Format);
        Assert.Equal(30u, rec.VgmVersion);
        Assert.Equal("SPC", rec.FormatShortName);
        Assert.Equal("Test SPC", rec.TitleEn);
        Assert.Single(rec.Chips);
        Assert.Equal((uint)VgmChipId.S_Dsp, rec.Chips[0].ChipId);

        byte[] data = File.ReadAllBytes(spcPath);
        var (limits, defaults) = VgmPlayerHandle.GetDefaults();
        using var player = new VgmPlayerHandle();
        player.AddStandard();
        player.Probe(data, VgmParseMode.Compat, limits);
        var settings = new TrackPlaybackSettings
        {
            FilePath = spcPath,
            Format = VgmPlayerFormat.Spc,
            ProgramDurationMs = 500,
            SampleRate = 48000,
        };
        var opened = ChiptuneTrackOpener.OpenForPlayback(player, data, settings, limits, defaults);
        Assert.Equal(VgmPlayerFormat.Spc, opened.FormatInfo.Format);
        var tracks = player.GetTracks();
        Assert.Single(tracks);
        Assert.Equal("S-DSP", tracks[0].DisplayName);
        var voices = player.GetVoices(tracks[0].Key);
        Assert.Equal(8, voices.Count);
        Assert.All(voices, v =>
        {
            Assert.True(v.Capabilities.HasFlag(VgmVoiceCaps.Mute));
            Assert.True(v.Capabilities.HasFlag(VgmVoiceCaps.State));
        });
        var peakInfos = player.GetPeakInfos(tracks[0].Key);
        Assert.Equal(8, peakInfos.Count);
        Assert.All(peakInfos, p => Assert.Equal(VgmPeakPath.DryOnly, p.Path));

        player.SetVoiceControl(tracks[0].Key, 0, VgmControlField.Mute, true);
        Assert.True(player.TrySetPeaksEnabled(tracks[0].Key, true));

        float[] pcm = new float[512 * 2];
        ulong got = player.Pull(pcm, 512);
        Assert.True(got > 0);
        Assert.True(player.TryReadVoicePeak(tracks[0].Key, peakInfos[0].VoiceId, peakInfos[0].ChannelRoles, out var spcPeak));
        Assert.Equal(VgmPeakState.Valid, spcPeak.State);
        Assert.True(player.TryGetPcmState(tracks[0].Key, 0, out _));

        // Verify PlaybackEngine opens and plays SPC without voice_count/observe/peak errors
        using var mockAudio = new NullAudioOutput();
        using var engine = new PlaybackEngine(mockAudio);
        engine.Play(settings);
        VisualizerSnapshot? snap = null;
        for (int i = 0; i < 40; i++)
        {
            Thread.Sleep(50);
            snap = engine.GetSnapshot();
            if (snap.Status is PlaybackStatus.Playing or PlaybackStatus.Error)
                break;
        }
        Assert.NotNull(snap);
        Assert.Null(snap!.LastErrorMessage);
        Assert.Equal(PlaybackStatus.Playing, snap.Status);
        Assert.Equal(VgmPlayerFormat.Spc, snap.Format);
        Assert.Single(snap.Chips);
        Assert.Equal("S-DSP", snap.Chips[0].DisplayName);
        Assert.True(snap.Chips[0].SupportsVoices);
        Assert.True(snap.Chips[0].SupportsPeaks);
        Assert.Equal(8, snap.Chips[0].Voices!.Count);
    }

    [Fact]
    public void PlaybackEngine_VisualsAndVoiceNotes_SyncToAudiblePosition()
    {
        string vgmPath = Path.Combine(_tempDir, "two_tone_sync.vgm");
        File.WriteAllBytes(vgmPath, BuildTestTwoToneSn76489Vgm());

        using var mockAudio = new NullAudioOutput { EstimatedOutputDelayMs = 80 };
        using var engine = new PlaybackEngine(mockAudio);

        engine.Play(new TrackPlaybackSettings { FilePath = vgmPath, LoopMode = LoopModeSetting.Repeats, Repeats = 0 });
        Thread.Sleep(150);

        // Pre-fill renders ahead of audible position (80ms device delay + ring buffer),
        // yet displayed voice note MUST remain on Tone 1 until audio drains past transition + delay.
        var initialSnap = engine.GetSnapshot();
        Assert.Null(initialSnap.LastErrorMessage);
        Assert.Equal(PlaybackStatus.Playing, initialSnap.Status);
        var initialVoice = initialSnap.Chips[0].Voices![0];
        Assert.True(initialVoice.HasNote);
        uint tone1Midi = initialVoice.MidiNote;

        // Drain slightly more than Tone 1's 0.16s alone (without crossing the 80ms device delay + lookahead)
        // Wait: 0.16s = 7680 frames; draining 6000 frames leaves audible position firmly in Tone 1!
        mockAudio.Drain(6000);
        Thread.Sleep(50);
        var midSnap = engine.GetSnapshot();
        Assert.Equal(tone1Midi, midSnap.Chips[0].Voices![0].MidiNote);

        // Drain past Tone 1 (~0.16s) + 80ms device delay (~3840) + limiter lookahead (~240)
        // Total drained = 6000 + 12000 = 18000 frames (~0.375s) -> audible is ~0.29s (firmly inside Tone 2)
        for (int i = 0; i < 6; i++)
        {
            mockAudio.Drain(2000);
            Thread.Sleep(30);
        }
        var lateSnap = engine.GetSnapshot();
        var lateVoice = lateSnap.Chips[0].Voices![0];
        Assert.True(lateVoice.HasNote);
        Assert.True(lateVoice.MidiNote >= tone1Midi + 10,
            $"Expected Tone 2 to be ~1 octave above Tone 1 (tone1={tone1Midi}, got={lateVoice.MidiNote})");
    }

    private static byte[] BuildTestTwoToneSn76489Vgm()
    {
        // VGM 1.50 header (0x40 bytes) with SN76489 clock = 3579545 Hz
        var header = new byte[0x40];
        "Vgm "u8.CopyTo(header);
        BitConverter.TryWriteBytes(header.AsSpan(0x08), 0x00000150u); // version 1.50
        BitConverter.TryWriteBytes(header.AsSpan(0x0C), 3579545u);    // SN76489 clock
        BitConverter.TryWriteBytes(header.AsSpan(0x28), (ushort)0x0009); // feedback
        header[0x2A] = 16;                                            // shift width
        BitConverter.TryWriteBytes(header.AsSpan(0x34), 0x0Cu);       // data offset = 0x40

        // Tone 1: period 0x0FE (~440 Hz, A4), wait ~0.16s (7056 samples @ 44.1 kHz)
        // Tone 2: period 0x07F (~880 Hz, A5, +12 semitones), wait ~0.60s (26460 samples)
        var cmds = new List<byte>
        {
            0x50, 0x8E, 0x50, 0x0F, // ch0 period low=0xE, high=0x0F -> 0x0FE
            0x50, 0x90,             // ch0 volume = 0 (max)
            0x61, 0x90, 0x1B,       // wait 7056 ticks (~160 ms)
            0x50, 0x8F, 0x50, 0x07, // ch0 period low=0xF, high=0x07 -> 0x07F (+1 octave)
            0x61, 0x5C, 0x67,       // wait 26460 ticks (~600 ms)
            0x66,                   // end of sound data
        };

        var data = new byte[header.Length + cmds.Count];
        header.CopyTo(data, 0);
        cmds.CopyTo(data, header.Length);
        BitConverter.TryWriteBytes(data.AsSpan(0x04), (uint)(data.Length - 4));
        BitConverter.TryWriteBytes(data.AsSpan(0x18), 7056u + 26460u);
        return data;
    }

    [Fact]
    public void ExtendedM3u8_ParseAndImport_ExtractsSubsongsAndDurations()
    {
        string plPath = Path.Combine(_tempDir, "songs.m3u8");
        File.WriteAllText(plPath, "# comment\nstage.nsf::NSF,2,Boss Theme,0:45,,5\nalt.kss::KSS,$03,Track 4,1:00\n", System.Text.Encoding.UTF8);

        var entries = M3uPlaylistCodec.Import(plPath);
        Assert.Equal(2, entries.Count);

        Assert.Equal(1, entries[0].Subsong); // decimal 2 in NSF -> 0-based driver ID 1
        Assert.Equal("Boss Theme", entries[0].Title);
        Assert.Equal(45000UL, entries[0].DurationMs);
        Assert.Equal(5000UL, entries[0].FadeMs);
        Assert.Equal("NSF", entries[0].FormatHint);

        Assert.Equal(3, entries[1].Subsong); // hex $03 -> driver ID 3
        Assert.Equal("Track 4", entries[1].Title);
        Assert.Equal(60000UL, entries[1].DurationMs);
        Assert.Equal("KSS", entries[1].FormatHint);
    }

    [Fact]
    public void Database_MigratesV3ToV4_AndSupportsMultipleSubsongsPerPath()
    {
        string dbPath = Path.Combine(_tempDir, "migrate_v3_v4.db");
        string vgmPath = Path.Combine(_tempDir, "legacy.vgm");
        string nsfPath = Path.Combine(_tempDir, "multi.nsf");
        File.WriteAllBytes(vgmPath, [0]);
        File.WriteAllBytes(nsfPath, [0]);

        // Create a real v3 SQLite schema with existing track, chip, analysis, override, and playlist item
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                PRAGMA foreign_keys = ON;
                CREATE TABLE tracks (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    path TEXT NOT NULL UNIQUE,
                    file_size INTEGER NOT NULL DEFAULT 0,
                    mtime_utc TEXT NOT NULL DEFAULT '',
                    vgm_version INTEGER NOT NULL DEFAULT 0,
                    ticks INTEGER NOT NULL DEFAULT 0,
                    loop_ticks INTEGER NOT NULL DEFAULT 0,
                    title_en TEXT NOT NULL DEFAULT '',
                    title_jp TEXT NOT NULL DEFAULT '',
                    game_en TEXT NOT NULL DEFAULT '',
                    game_jp TEXT NOT NULL DEFAULT '',
                    system_en TEXT NOT NULL DEFAULT '',
                    system_jp TEXT NOT NULL DEFAULT '',
                    author_en TEXT NOT NULL DEFAULT '',
                    author_jp TEXT NOT NULL DEFAULT '',
                    release_date TEXT NOT NULL DEFAULT '',
                    creator TEXT NOT NULL DEFAULT '',
                    notes TEXT NOT NULL DEFAULT '',
                    warning_count INTEGER NOT NULL DEFAULT 0,
                    status TEXT NOT NULL DEFAULT 'Ok',
                    added_at TEXT NOT NULL
                );
                CREATE TABLE track_chips (
                    track_id INTEGER NOT NULL,
                    chip_id INTEGER NOT NULL,
                    variant INTEGER NOT NULL,
                    instance INTEGER NOT NULL,
                    clock_hz INTEGER NOT NULL,
                    required_caps INTEGER NOT NULL,
                    PRIMARY KEY (track_id, chip_id, variant, instance),
                    FOREIGN KEY (track_id) REFERENCES tracks(id) ON DELETE CASCADE
                );
                CREATE TABLE track_analysis (
                    track_id INTEGER PRIMARY KEY,
                    config_hash TEXT NOT NULL,
                    integrated_lufs REAL NOT NULL,
                    true_peak_db REAL NOT NULL,
                    sample_peak_db REAL NOT NULL,
                    measured_ticks INTEGER NOT NULL,
                    analyzed_at TEXT NOT NULL,
                    cores_json TEXT NOT NULL DEFAULT '',
                    FOREIGN KEY (track_id) REFERENCES tracks(id) ON DELETE CASCADE
                );
                CREATE TABLE track_overrides (
                    track_id INTEGER PRIMARY KEY,
                    json_data TEXT NOT NULL,
                    FOREIGN KEY (track_id) REFERENCES tracks(id) ON DELETE CASCADE
                );
                CREATE TABLE playlists (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    name TEXT NOT NULL,
                    sort_order INTEGER NOT NULL DEFAULT 0,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );
                CREATE TABLE playlist_items (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    playlist_id INTEGER NOT NULL,
                    track_id INTEGER NOT NULL,
                    position INTEGER NOT NULL,
                    FOREIGN KEY (playlist_id) REFERENCES playlists(id) ON DELETE CASCADE,
                    FOREIGN KEY (track_id) REFERENCES tracks(id) ON DELETE CASCADE
                );
                INSERT INTO tracks (id, path, file_size, vgm_version, ticks, title_en, added_at)
                VALUES (1, '{vgmPath.Replace("'", "''")}', 123, 369, 44100, 'Legacy VGM', '2026-01-01T00:00:00Z');
                INSERT INTO track_chips VALUES (1, 0, 0, 0, 3579545, 0);
                INSERT INTO track_analysis VALUES (1, 'oldhash', -18.5, -1.2, -1.3, 44100, '2026-01-01T00:00:00Z', '');
                INSERT INTO playlists VALUES (1, 'Favs', 0, '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z');
                INSERT INTO playlist_items VALUES (1, 1, 1, 0);
                PRAGMA user_version = 3;
                """;
            cmd.ExecuteNonQuery();
        }

        // Open via VgmDatabase -> triggers v3 -> v4 migration
        using var db = new VgmDatabase(dbPath);
        var migrated = db.GetTrackById(1);
        Assert.NotNull(migrated);
        Assert.Equal("Legacy VGM", migrated!.TitleEn);
        Assert.Equal(VgmPlayerFormat.Vgm, migrated.Format);
        Assert.Equal(-1, migrated.Subsong);
        Assert.Single(migrated.Chips);
        Assert.NotNull(migrated.Analysis);
        Assert.Equal(-18.5, migrated.Analysis!.IntegratedLufs, 3);
        Assert.Single(db.SearchTracks(new TrackSearchQuery { PlaylistId = 1 }));

        // Verify multiple subsongs share the same path with distinct IDs and analyses
        long id0 = db.UpsertTrack(new TrackRecord { Path = nsfPath, Format = VgmPlayerFormat.Nsf, Subsong = 0, TitleEn = "Song 1" });
        long id1 = db.UpsertTrack(new TrackRecord { Path = nsfPath, Format = VgmPlayerFormat.Nsf, Subsong = 1, TitleEn = "Song 2" });
        Assert.NotEqual(id0, id1);

        db.SaveAnalysis(new TrackAnalysisRecord(id0, "h0", -16.0, -1.0, -1.0, 44100, "2026-12-29T00:00:00Z"));
        db.SaveAnalysis(new TrackAnalysisRecord(id1, "h1", -20.0, -1.0, -1.0, 44100, "2026-12-29T00:00:00Z"));

        Assert.Equal(-16.0, db.GetTrackByPath(nsfPath, subsong: 0)!.Analysis!.IntegratedLufs, 3);
        Assert.Equal(-20.0, db.GetTrackByPath(nsfPath, subsong: 1)!.Analysis!.IntegratedLufs, 3);

        using var checkConn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath}");
        checkConn.Open();
        using var fkCheck = checkConn.CreateCommand();
        fkCheck.CommandText = "PRAGMA foreign_key_check;";
        Assert.Null(fkCheck.ExecuteScalar());
    }

    private static byte[] BuildTestS98V3()
    {
        var buf = new byte[0x46];
        buf[0] = (byte)'S'; buf[1] = (byte)'9'; buf[2] = (byte)'8'; buf[3] = (byte)'3';
        BitConverter.TryWriteBytes(buf.AsSpan(0x04), 10u);        // timer_info
        BitConverter.TryWriteBytes(buf.AsSpan(0x08), 1000u);      // timer_info2
        BitConverter.TryWriteBytes(buf.AsSpan(0x0C), 0u);         // compressing
        BitConverter.TryWriteBytes(buf.AsSpan(0x10), 0u);         // offset_title
        BitConverter.TryWriteBytes(buf.AsSpan(0x14), 0x30u);      // offset_data
        BitConverter.TryWriteBytes(buf.AsSpan(0x18), 0u);         // offset_loop
        BitConverter.TryWriteBytes(buf.AsSpan(0x1C), 1u);         // device_count = 1
        // Device 0: AY-3-8910 (15), 1789773 Hz
        BitConverter.TryWriteBytes(buf.AsSpan(0x20), 15u);
        BitConverter.TryWriteBytes(buf.AsSpan(0x24), 1789773u);
        // Commands at 0x30: Tone A period 0x0FE, enable tone A, volume 15, wait 16 ticks, end
        int p = 0x30;
        buf[p++] = 0x00; buf[p++] = 0x00; buf[p++] = 0xFE;
        buf[p++] = 0x00; buf[p++] = 0x01; buf[p++] = 0x00;
        buf[p++] = 0x00; buf[p++] = 0x07; buf[p++] = 0x3E;
        buf[p++] = 0x00; buf[p++] = 0x08; buf[p++] = 0x0F;
        buf[p++] = 0xFE; buf[p++] = 0x0E; // wait 16 ticks (160ms)
        buf[p++] = 0xFD;
        return buf;
    }

    private static byte[] BuildTestNsfV1(byte totalSongs, byte expansionMask)
    {
        var buf = new byte[0x80 + 0x40];
        "NESM\x1A"u8.CopyTo(buf.AsSpan(0));
        buf[0x05] = 1;                 // version
        buf[0x06] = totalSongs;
        buf[0x07] = 1;                 // starting song (1-based)
        BitConverter.TryWriteBytes(buf.AsSpan(0x08), (ushort)0x8000); // load
        BitConverter.TryWriteBytes(buf.AsSpan(0x0A), (ushort)0x8000); // init
        BitConverter.TryWriteBytes(buf.AsSpan(0x0C), (ushort)0x8020); // play
        System.Text.Encoding.ASCII.GetBytes("Test NSF").CopyTo(buf, 0x0E);
        System.Text.Encoding.ASCII.GetBytes("Test Artist").CopyTo(buf, 0x2E);
        System.Text.Encoding.ASCII.GetBytes("2026").CopyTo(buf, 0x4E);
        BitConverter.TryWriteBytes(buf.AsSpan(0x6E), (ushort)16666);  // NTSC speed
        BitConverter.TryWriteBytes(buf.AsSpan(0x78), (ushort)20000);  // PAL speed
        buf[0x7A] = 0;                 // NTSC
        buf[0x7B] = expansionMask;

        // $8000 INIT: enable Pulse 1 and emit steady A3/A4 tone
        byte[] init =
        [
            0xA9, 0x01, 0x8D, 0x15, 0x40, // LDA #$01; STA $4015
            0xA9, 0x9F, 0x8D, 0x00, 0x40, // LDA #$9F; STA $4000
            0xA9, 0xFD, 0x8D, 0x02, 0x40, // LDA #$FD; STA $4002
            0xA9, 0x00, 0x8D, 0x03, 0x40, // LDA #$00; STA $4003
            0x60,                         // RTS
        ];
        init.CopyTo(buf, 0x80);
        // $8020 PLAY: RTS
        buf[0xA0] = 0x60;
        return buf;
    }

    private static byte[] BuildTestSpcV030()
    {
        var buf = new byte[0x10200];
        System.Text.Encoding.ASCII.GetBytes("SNES-SPC700 Sound File Data v0.30").CopyTo(buf, 0x00);
        buf[0x21] = 0x1A; buf[0x22] = 0x1A;
        buf[0x23] = 0x1A; // ID666 present
        buf[0x24] = 30;   // v0.30
        BitConverter.TryWriteBytes(buf.AsSpan(0x25), (ushort)0x0200); // PC
        buf[0x2A] = 0xEF; // SP
        System.Text.Encoding.ASCII.GetBytes("Test SPC").CopyTo(buf, 0x2E);
        System.Text.Encoding.ASCII.GetBytes("Test Game").CopyTo(buf, 0x4E);
        System.Text.Encoding.ASCII.GetBytes("005").CopyTo(buf, 0xA9);  // 5s
        System.Text.Encoding.ASCII.GetBytes("1000").CopyTo(buf, 0xAC); // 1s fade
        // RAM at 0x100: BRA -2 loop at PC 0x0200
        buf[0x100 + 0x0200] = 0x2F;
        buf[0x100 + 0x0201] = 0xFE;
        // DSP regs at 0x10100: FLG = 0x20 (echo disabled)
        buf[0x10100 + 0x6C] = 0x20;
        return buf;
    }
}
