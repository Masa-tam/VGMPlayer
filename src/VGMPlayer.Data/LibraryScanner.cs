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
    public static readonly string[] SupportedExtensions = [".vgm", ".vgz"];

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
        return ext.Equals(".vgm", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".vgz", StringComparison.OrdinalIgnoreCase);
    }

    public static TrackRecord ScanFile(string filePath, VgmParseMode parseMode = VgmParseMode.Compat)
    {
        string fullPath = Path.GetFullPath(filePath);
        var fi = new FileInfo(fullPath);
        if (!fi.Exists)
            throw new FileNotFoundException("VGM file not found.", fullPath);

        byte[] data = File.ReadAllBytes(fullPath);
        var (limits, _) = VgmPlayerHandle.GetDefaults();

        using var player = new VgmPlayerHandle();
        player.Probe(data, parseMode, limits);
        var info = player.GetInfo();
        var chips = player.GetChips();
        var warnings = player.GetWarnings();

        return new TrackRecord
        {
            Path = fullPath,
            FileSize = fi.Length,
            MtimeUtc = fi.LastWriteTimeUtc.ToString("O"),
            VgmVersion = info.Version,
            Ticks = info.Ticks,
            LoopTicks = info.LoopTicks,
            TitleEn = info.TitleEn,
            TitleJp = info.TitleJp,
            GameEn = info.GameEn,
            GameJp = info.GameJp,
            SystemEn = info.SystemEn,
            SystemJp = info.SystemJp,
            AuthorEn = info.AuthorEn,
            AuthorJp = info.AuthorJp,
            ReleaseDate = info.ReleaseDate,
            Creator = info.Creator,
            Notes = info.Notes,
            WarningCount = warnings.Count,
            Status = "Ok",
            Chips = chips.Select(c => new TrackChipRecord(c.Key.Chip, c.Variant, c.Key.Instance, c.ClockHz, c.RequiredCaps)).ToList(),
        };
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

        for (int i = 0; i < files.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string file = files[i];
            try
            {
                var record = ScanFile(file, parseMode);
                long id = db.UpsertTrack(record, out bool fileChanged);
                trackIds.Add(id);
                onTrackImported?.Invoke(id, fileChanged);
            }
            catch (Exception ex)
            {
                errors?.Add($"{Path.GetFileName(file)}: {ex.Message}");
            }
            progress?.Report((i + 1, files.Count, Path.GetFileName(file)));
        }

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
                        var scanned = ScanFile(tr.Path, parseMode);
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
}
