using VGMPlayer.Native;

namespace VGMPlayer.Data;

public sealed record LibraryRefreshResult(
    int CheckedCount,
    int UpdatedCount,
    int RecoveredCount,
    int MissingCount,
    int ErrorCount,
    List<long> TouchedTrackIds,
    List<string> Errors);

public static class LibraryScanner
{
    public static readonly string[] SupportedExtensions =
        [".vgm", ".vgz", ".s98", ".kss", ".hes", ".nsf", ".spc", ".psf", ".minipsf"];

    public static List<string> ExpandPaths(IEnumerable<string> inputPaths)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string raw in inputPaths)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            string full = Path.GetFullPath(raw);
            if (Directory.Exists(full))
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                };
                foreach (string file in Directory.EnumerateFiles(full, "*", options))
                {
                    if (IsSupportedExtension(file) && seen.Add(file))
                        result.Add(file);
                }
            }
            else if (File.Exists(full) && IsSupportedExtension(full) && seen.Add(full))
            {
                result.Add(full);
            }
        }

        return result;
    }

    public static bool IsSupportedExtension(string path)
    {
        string ext = Path.GetExtension(path);
        return SupportedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<TrackRecord> ScanFileTracks(string filePath, VgmParseMode parseMode = VgmParseMode.Compat)
    {
        string fullPath = Path.GetFullPath(filePath);
        var fi = new FileInfo(fullPath);
        if (!fi.Exists)
            throw new FileNotFoundException("Chiptune file not found.", fullPath);

        byte[] data = File.ReadAllBytes(fullPath);
        var (limits, _) = VgmPlayerHandle.GetDefaults();

        using var player = new VgmPlayerHandle();
        player.Probe(data, parseMode, limits);
        var formatInfo = player.GetFormatInfo();
        var info = player.GetInfo();
        var chips = player.GetChips().Select(c => new TrackChipRecord(c.Key.Chip, c.Variant, c.Key.Instance, c.ClockHz, c.RequiredCaps)).ToList();
        int warningCount = player.GetWarnings().Count;

        if (formatInfo.Format.IsProgramFormat())
        {
            VgmProgramInfo? prog = player.TryGetProgramInfo(out var p) ? p : null;
            VgmCatalogInfo? catalog = player.TryGetCatalog(out var c) ? c : null;

            bool hasCount = catalog?.HasCount ?? prog?.HasCount ?? false;
            uint count = catalog is { HasCount: true } ? catalog.Count : (prog is { HasCount: true } ? prog.Count : 0u);
            uint firstSong = catalog?.First ?? prog?.First ?? 0u;
            uint lastSong = catalog?.Last ?? prog?.Last ?? 0u;

            if (hasCount && count > 1 && lastSong >= firstSong)
            {
                var list = new List<TrackRecord>((int)Math.Min(count, 1024));
                for (uint s = firstSong; s <= lastSong; s++)
                {
                    list.Add(BuildTrackRecord(
                        fullPath, fi, data, player, formatInfo, info, chips, warningCount,
                        prog, catalog, subsong: (int)s, titleOverride: null, durationMsOverride: null, fadeMsOverride: null));
                    if (s == uint.MaxValue)
                        break;
                }
                return list;
            }

            return [BuildTrackRecord(
                fullPath, fi, data, player, formatInfo, info, chips, warningCount,
                prog, catalog, subsong: -1, titleOverride: null, durationMsOverride: null, fadeMsOverride: null)];
        }

        return [BuildTrackRecord(
            fullPath, fi, data, player, formatInfo, info, chips, warningCount,
            prog: null, catalog: null, subsong: -1, titleOverride: null, durationMsOverride: null, fadeMsOverride: null)];
    }

    public static TrackRecord ScanFile(
        string filePath,
        VgmParseMode parseMode = VgmParseMode.Compat,
        int subsong = -1,
        string? titleOverride = null,
        ulong? durationMsOverride = null,
        ulong? fadeMsOverride = null)
    {
        string fullPath = Path.GetFullPath(filePath);
        var fi = new FileInfo(fullPath);
        if (!fi.Exists)
            throw new FileNotFoundException("Chiptune file not found.", fullPath);

        byte[] data = File.ReadAllBytes(fullPath);
        var (limits, _) = VgmPlayerHandle.GetDefaults();

        using var player = new VgmPlayerHandle();
        player.Probe(data, parseMode, limits);
        var formatInfo = player.GetFormatInfo();
        var info = player.GetInfo();
        var chips = player.GetChips().Select(c => new TrackChipRecord(c.Key.Chip, c.Variant, c.Key.Instance, c.ClockHz, c.RequiredCaps)).ToList();
        int warningCount = player.GetWarnings().Count;

        VgmProgramInfo? prog = formatInfo.Format.IsProgramFormat() && player.TryGetProgramInfo(out var p) ? p : null;
        VgmCatalogInfo? catalog = formatInfo.Format.IsProgramFormat() && player.TryGetCatalog(out var c) ? c : null;

        return BuildTrackRecord(
            fullPath, fi, data, player, formatInfo, info, chips, warningCount,
            prog, catalog, subsong, titleOverride, durationMsOverride, fadeMsOverride);
    }

    private static TrackRecord BuildTrackRecord(
        string fullPath,
        FileInfo fi,
        byte[] data,
        VgmPlayerHandle player,
        VgmFormatInfo formatInfo,
        VgmInfo info,
        List<TrackChipRecord> chips,
        int warningCount,
        VgmProgramInfo? prog,
        VgmCatalogInfo? catalog,
        int subsong,
        string? titleOverride,
        ulong? durationMsOverride,
        ulong? fadeMsOverride)
    {
        string titleEn = info.TitleEn;
        string titleJp = info.TitleJp;
        string gameEn = info.GameEn;
        string gameJp = info.GameJp;
        string authorEn = info.AuthorEn;
        string authorJp = info.AuthorJp;
        ulong ticks = info.Ticks;
        uint songCount = 1;
        uint defaultSong = 0;
        uint firstSong = 0;
        uint lastSong = 0;
        ulong durationMs = 0;
        ulong fadeMs = 0;

        if (formatInfo.Format.IsProgramFormat())
        {
            if (prog is not null)
            {
                defaultSong = prog.Initial;
                firstSong = prog.First;
                lastSong = prog.Last;
                songCount = prog.HasCount ? prog.Count : 0u;
                durationMs = prog.DurationMs;
                fadeMs = prog.FadeMs;
            }
            if (catalog is not null)
            {
                firstSong = catalog.First;
                lastSong = catalog.Last;
                defaultSong = catalog.Initial;
                songCount = catalog.HasCount ? catalog.Count : songCount;
            }

            uint targetSong = subsong >= 0 ? (uint)subsong : defaultSong;
            if (player.TryGetSongInfo(targetSong, out var song))
            {
                if (song.ValidFields.HasFlag(VgmSongValidFields.Duration) && song.DurationMs > 0)
                    durationMs = song.DurationMs;
                if (song.ValidFields.HasFlag(VgmSongValidFields.Fade))
                    fadeMs = song.FadeMs;

                if (song.ValidFields.HasFlag(VgmSongValidFields.Title) && !string.IsNullOrWhiteSpace(song.Title))
                {
                    if (string.IsNullOrWhiteSpace(gameEn) && !string.IsNullOrWhiteSpace(titleEn))
                        gameEn = titleEn;
                    if (string.IsNullOrWhiteSpace(gameJp) && !string.IsNullOrWhiteSpace(titleJp))
                        gameJp = titleJp;
                    titleEn = song.Title;
                    titleJp = song.Title;
                }
                if (song.ValidFields.HasFlag(VgmSongValidFields.Artist) && !string.IsNullOrWhiteSpace(song.Artist))
                {
                    if (string.IsNullOrWhiteSpace(authorEn))
                        authorEn = song.Artist;
                    if (string.IsNullOrWhiteSpace(authorJp))
                        authorJp = song.Artist;
                }
            }

            if (durationMsOverride.HasValue && durationMsOverride.Value > 0)
                durationMs = durationMsOverride.Value;
            if (fadeMsOverride.HasValue)
                fadeMs = fadeMsOverride.Value;

            if (!string.IsNullOrWhiteSpace(titleOverride))
            {
                if (string.IsNullOrWhiteSpace(gameEn) && !string.IsNullOrWhiteSpace(titleEn))
                    gameEn = titleEn;
                if (string.IsNullOrWhiteSpace(gameJp) && !string.IsNullOrWhiteSpace(titleJp))
                    gameJp = titleJp;
                titleEn = titleOverride;
                titleJp = titleOverride;
            }

            if (durationMs == 0)
                durationMs = 180_000;

            if (ticks == 0)
                ticks = (ulong)Math.Round(durationMs * 44.1);

            // libvgmplay 1.2.0-rc.1 does not populate gd3/song metadata from NSF v1 header fields yet.
            if (formatInfo.Format == VgmPlayerFormat.Nsf && data.Length >= 0x80 &&
                data[0] == 'N' && data[1] == 'E' && data[2] == 'S' && data[3] == 'M' && data[4] == 0x1A)
            {
                if (string.IsNullOrWhiteSpace(titleEn) && string.IsNullOrWhiteSpace(gameEn))
                    gameEn = ReadNullTerminatedAscii(data.AsSpan(0x0E, 32));
                if (string.IsNullOrWhiteSpace(authorEn))
                    authorEn = ReadNullTerminatedAscii(data.AsSpan(0x2E, 32));
            }
        }
        else if (!string.IsNullOrWhiteSpace(titleOverride))
        {
            titleEn = titleOverride;
            titleJp = titleOverride;
        }

        return new TrackRecord
        {
            Path = fullPath,
            FileSize = fi.Length,
            MtimeUtc = fi.LastWriteTimeUtc.ToString("O"),
            Format = formatInfo.Format,
            Subsong = formatInfo.Format.IsProgramFormat() ? subsong : -1,
            SongCount = songCount,
            DefaultSong = defaultSong,
            FirstSong = firstSong,
            LastSong = lastSong,
            DurationMs = durationMs,
            FadeMs = fadeMs,
            VgmVersion = formatInfo.FormatVersion,
            Ticks = ticks,
            LoopTicks = info.LoopTicks,
            TitleEn = titleEn,
            TitleJp = titleJp,
            GameEn = gameEn,
            GameJp = gameJp,
            SystemEn = info.SystemEn,
            SystemJp = info.SystemJp,
            AuthorEn = authorEn,
            AuthorJp = authorJp,
            ReleaseDate = info.ReleaseDate,
            Creator = info.Creator,
            Notes = info.Notes,
            WarningCount = warningCount,
            Status = "Ok",
            Chips = chips.ToList(),
        };
    }

    public static List<long> ExpandSubsongsIntoDatabase(
        VgmDatabase db,
        string filePath,
        VgmParseMode parseMode,
        uint startSong,
        uint endSong,
        Action<long, bool>? onTrackImported = null)
    {
        var ids = new List<long>();
        if (endSong < startSong)
            return ids;

        string fullPath = Path.GetFullPath(filePath);
        var fi = new FileInfo(fullPath);
        if (!fi.Exists)
            throw new FileNotFoundException("Chiptune file not found.", fullPath);

        byte[] data = File.ReadAllBytes(fullPath);
        var (limits, _) = VgmPlayerHandle.GetDefaults();

        using var player = new VgmPlayerHandle();
        player.Probe(data, parseMode, limits);
        var formatInfo = player.GetFormatInfo();
        var info = player.GetInfo();
        var chips = player.GetChips().Select(c => new TrackChipRecord(c.Key.Chip, c.Variant, c.Key.Instance, c.ClockHz, c.RequiredCaps)).ToList();
        int warningCount = player.GetWarnings().Count;
        VgmProgramInfo? prog = formatInfo.Format.IsProgramFormat() && player.TryGetProgramInfo(out var p) ? p : null;
        VgmCatalogInfo? catalog = formatInfo.Format.IsProgramFormat() && player.TryGetCatalog(out var c) ? c : null;

        var batch = new List<TrackRecord>();
        for (uint s = startSong; s <= endSong; s++)
        {
            batch.Add(BuildTrackRecord(
                fullPath, fi, data, player, formatInfo, info, chips, warningCount,
                prog, catalog, subsong: (int)s, titleOverride: null, durationMsOverride: null, fadeMsOverride: null));
            if (s == uint.MaxValue)
                break;
        }
        var upserted = db.UpsertTracksBatch(batch);
        foreach (var (id, fileChanged) in upserted)
        {
            ids.Add(id);
            onTrackImported?.Invoke(id, fileChanged);
        }
        return ids;
    }

    public static List<long> ImportIntoDatabase(
        VgmDatabase db,
        IEnumerable<string> inputPaths,
        VgmParseMode parseMode,
        IProgress<(int Done, int Total, string File)>? progress = null,
        CancellationToken cancellationToken = default,
        List<string>? errors = null,
        Action<long, bool>? onTrackImported = null)
    {
        var files = ExpandPaths(inputPaths);
        var trackIds = new List<long>(files.Count);
        var pendingBatch = new List<TrackRecord>(64);
        const int MaxBatchSize = 50;

        void FlushBatch()
        {
            if (pendingBatch.Count == 0)
                return;
            var upserted = db.UpsertTracksBatch(pendingBatch);
            pendingBatch.Clear();
            foreach (var (id, fileChanged) in upserted)
            {
                trackIds.Add(id);
                onTrackImported?.Invoke(id, fileChanged);
            }
        }

        for (int i = 0; i < files.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string file = files[i];
            try
            {
                var records = ScanFileTracks(file, parseMode);
                if (records.Count > 1)
                {
                    FlushBatch();
                    db.RemoveUnreferencedContainerTrack(file);
                }

                pendingBatch.AddRange(records);
                if (pendingBatch.Count >= MaxBatchSize)
                    FlushBatch();
            }
            catch (Exception ex)
            {
                errors?.Add($"{Path.GetFileName(file)}: {ex.Message}");
            }
            progress?.Report((i + 1, files.Count, Path.GetFileName(file)));
        }

        FlushBatch();
        return trackIds;
    }

    public static LibraryRefreshResult RefreshLibrary(
        VgmDatabase db,
        AppSettings settings,
        IProgress<(int Done, int Total, string File)>? progress = null,
        CancellationToken cancellationToken = default,
        Action<long, bool>? onTrackNeedsAnalysis = null)
    {
        var tracks = db.SearchTracks(new TrackSearchQuery());
        var touchedIds = new List<long>();
        var errors = new List<string>();
        int updatedCount = 0;
        int recoveredCount = 0;
        int missingCount = 0;
        int errorCount = 0;

        for (int i = 0; i < tracks.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tr = tracks[i];
            var fi = new FileInfo(tr.Path);

            if (!fi.Exists)
            {
                missingCount++;
                if (!string.Equals(tr.Status, "欠損", StringComparison.Ordinal))
                {
                    db.UpdateTrackStatus(tr.Id, "欠損");
                    touchedIds.Add(tr.Id);
                }
            }
            else
            {
                bool wasBad = !string.Equals(tr.Status, "Ok", StringComparison.Ordinal);
                string diskMtime = fi.LastWriteTimeUtc.ToString("O");
                bool metadataChanged = wasBad ||
                                       fi.Length != tr.FileSize ||
                                       !string.Equals(diskMtime, tr.MtimeUtc, StringComparison.Ordinal);

                if (metadataChanged)
                {
                    try
                    {
                        var parseMode = tr.Override?.ParseMode ?? settings.DefaultParseMode;
                        ulong? durOv = tr.Override?.DurationSeconds is { } d && d > 0 ? (ulong)Math.Round(d * 1000.0) : null;
                        ulong? fadeOv = tr.Override?.FadeSeconds is { } f && f >= 0 ? (ulong)Math.Round(f * 1000.0) : null;
                        var scanned = ScanFile(tr.Path, parseMode, tr.Subsong, durationMsOverride: durOv, fadeMsOverride: fadeOv);
                        long id = db.UpsertTrack(scanned, out bool fileChanged);
                        touchedIds.Add(id);
                        if (wasBad)
                            recoveredCount++;
                        else
                            updatedCount++;

                        onTrackNeedsAnalysis?.Invoke(id, fileChanged || wasBad);
                    }
                    catch (Exception ex)
                    {
                        errorCount++;
                        errors.Add($"{Path.GetFileName(tr.Path)}: {ex.Message}");
                        if (!string.Equals(tr.Status, "エラー", StringComparison.Ordinal))
                        {
                            db.UpdateTrackStatus(tr.Id, "エラー");
                            touchedIds.Add(tr.Id);
                        }
                    }
                }
                else
                {
                    onTrackNeedsAnalysis?.Invoke(tr.Id, false);
                }
            }

            progress?.Report((i + 1, tracks.Count, Path.GetFileName(tr.Path)));
        }

        return new LibraryRefreshResult(
            tracks.Count,
            updatedCount,
            recoveredCount,
            missingCount,
            errorCount,
            touchedIds,
            errors);
    }

    private static string ReadNullTerminatedAscii(ReadOnlySpan<byte> span)
    {
        int nul = span.IndexOf((byte)0);
        var slice = nul >= 0 ? span[..nul] : span;
        return System.Text.Encoding.UTF8.GetString(slice).Trim();
    }
}
