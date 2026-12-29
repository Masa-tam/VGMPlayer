using System.Text.Json;
using Microsoft.Data.Sqlite;
using VGMPlayer.Core;
using VGMPlayer.Native;

namespace VGMPlayer.Data;

public sealed record DatabaseMigrationReport(
    int FromVersion,
    int ToVersion,
    string? BackupPath,
    int ClearedAutoPcmPitchCount);

public sealed class VgmDatabase : IDisposable, IPcmPitchCacheStore
{
    private const int CurrentSchemaVersion = 5;
    private readonly string _connectionString;
    private readonly object _sync = new();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public string DatabasePath { get; }
    public DatabaseMigrationReport? LastMigration { get; private set; }

    public VgmDatabase(string databasePath)
    {
        DatabasePath = Path.GetFullPath(databasePath);
        string? dir = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
        }.ToString();

        InitializeSchema();
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON; PRAGMA synchronous = NORMAL;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    public string CreateBackup(string? destinationPath = null)
    {
        lock (_sync)
        {
            string target = destinationPath ?? BuildDefaultBackupPath(null);
            target = Path.GetFullPath(target);
            if (string.Equals(target, DatabasePath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(AppLanguage.T(
                    "バックアップ先に現在のデータベースファイル自身は指定できません。",
                    "Backup destination cannot be the active database file itself."));

            using var conn = OpenConnection();
            BackupConnectionToPath(conn, target);
            return target;
        }
    }

    private string BuildDefaultBackupPath(int? fromVersion)
    {
        string dir = Path.GetDirectoryName(DatabasePath) ?? Environment.CurrentDirectory;
        string name = Path.GetFileNameWithoutExtension(DatabasePath);
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        string verTag = fromVersion.HasValue ? $"-v{fromVersion.Value}" : string.Empty;
        string candidate = Path.Combine(dir, $"{name}.backup{verTag}-{stamp}.db");
        int seq = 1;
        while (File.Exists(candidate))
            candidate = Path.Combine(dir, $"{name}.backup{verTag}-{stamp}-{seq++}.db");
        return candidate;
    }

    private static void BackupConnectionToPath(SqliteConnection sourceConn, string destinationPath)
    {
        string? dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        if (File.Exists(destinationPath))
            File.Delete(destinationPath);

        var destBuilder = new SqliteConnectionStringBuilder
        {
            DataSource = destinationPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
        };
        using var destConn = new SqliteConnection(destBuilder.ToString());
        destConn.Open();
        sourceConn.BackupDatabase(destConn);
        destConn.Close();
        SqliteConnection.ClearPool(destConn);
    }

    private void InitializeSchema()
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using (var wal = conn.CreateCommand())
            {
                wal.CommandText = "PRAGMA journal_mode = WAL;";
                wal.ExecuteNonQuery();
            }

            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS tracks (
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

                CREATE TABLE IF NOT EXISTS track_chips (
                    track_id INTEGER NOT NULL,
                    chip_id INTEGER NOT NULL,
                    variant INTEGER NOT NULL,
                    instance INTEGER NOT NULL,
                    clock_hz INTEGER NOT NULL,
                    required_caps INTEGER NOT NULL,
                    PRIMARY KEY (track_id, chip_id, variant, instance),
                    FOREIGN KEY (track_id) REFERENCES tracks(id) ON DELETE CASCADE
                );
                CREATE INDEX IF NOT EXISTS idx_track_chips_lookup ON track_chips (chip_id, variant, instance);

                CREATE TABLE IF NOT EXISTS track_analysis (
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

                CREATE TABLE IF NOT EXISTS track_overrides (
                    track_id INTEGER PRIMARY KEY,
                    json_data TEXT NOT NULL,
                    FOREIGN KEY (track_id) REFERENCES tracks(id) ON DELETE CASCADE
                );

                CREATE TABLE IF NOT EXISTS playlists (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    name TEXT NOT NULL,
                    sort_order INTEGER NOT NULL DEFAULT 0,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS playlist_items (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    playlist_id INTEGER NOT NULL,
                    track_id INTEGER NOT NULL,
                    position INTEGER NOT NULL,
                    FOREIGN KEY (playlist_id) REFERENCES playlists(id) ON DELETE CASCADE,
                    FOREIGN KEY (track_id) REFERENCES tracks(id) ON DELETE CASCADE
                );
                CREATE INDEX IF NOT EXISTS idx_playlist_items_order ON playlist_items (playlist_id, position);

                CREATE TABLE IF NOT EXISTS eq_presets (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    name TEXT NOT NULL UNIQUE,
                    is_builtin INTEGER NOT NULL DEFAULT 0,
                    preamp_db REAL NOT NULL DEFAULT 0,
                    auto_preamp INTEGER NOT NULL DEFAULT 1,
                    bands_json TEXT NOT NULL,
                    sort_order INTEGER NOT NULL DEFAULT 0
                );

                CREATE TABLE IF NOT EXISTS settings (
                    key TEXT PRIMARY KEY,
                    value_json TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS pcm_pitch_cache (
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
                """;
            cmd.ExecuteNonQuery();

            MigrateSchema(conn);
            SeedBuiltinEqPresets(conn);
        }
    }

    private void MigrateSchema(SqliteConnection conn)
    {
        int schemaVersion;
        using (var verCmd = conn.CreateCommand())
        {
            verCmd.CommandText = "PRAGMA user_version;";
            schemaVersion = Convert.ToInt32(verCmd.ExecuteScalar() ?? 0);
        }

        if (schemaVersion > CurrentSchemaVersion)
        {
            throw new InvalidOperationException(AppLanguage.T(
                $"このデータベースは新しいバージョンの VGMPlayer（スキーマ v{schemaVersion}）で作成されています（現在の対応バージョン: v{CurrentSchemaVersion}）。データ破損を防ぐため起動を中止しました。最新版へアップデートするか、バックアップから復元してください。",
                $"This database was created by a newer version of VGMPlayer (schema v{schemaVersion}; current supported version: v{CurrentSchemaVersion}). Startup aborted to prevent data loss. Update VGMPlayer or restore a backup."));
        }

        string? backupPath = null;
        int clearedAutoPcmPitchCount = 0;
        if (schemaVersion > 0 && schemaVersion < CurrentSchemaVersion)
        {
            // Flush WAL and take a consistent snapshot before any schema/data migration.
            using (var ckpt = conn.CreateCommand())
            {
                ckpt.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                ckpt.ExecuteNonQuery();
            }
            backupPath = BuildDefaultBackupPath(schemaVersion);
            BackupConnectionToPath(conn, backupPath);
        }

        if (schemaVersion < 2)
        {
            bool hasCoresJson = false;
            using (var infoCmd = conn.CreateCommand())
            {
                infoCmd.CommandText = "PRAGMA table_info(track_analysis);";
                using var r = infoCmd.ExecuteReader();
                while (r.Read())
                {
                    if (string.Equals(r.GetString(1), "cores_json", StringComparison.OrdinalIgnoreCase))
                    {
                        hasCoresJson = true;
                        break;
                    }
                }
            }

            if (!hasCoresJson)
            {
                using var alter = conn.CreateCommand();
                alter.CommandText = "ALTER TABLE track_analysis ADD COLUMN cores_json TEXT NOT NULL DEFAULT '';";
                alter.ExecuteNonQuery();
            }
        }

        if (schemaVersion < 4)
        {
            var existingCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var infoCmd = conn.CreateCommand())
            {
                infoCmd.CommandText = "PRAGMA table_info(tracks);";
                using var r = infoCmd.ExecuteReader();
                while (r.Read())
                    existingCols.Add(r.GetString(1));
            }

            if (!existingCols.Contains("format_id") || !existingCols.Contains("subsong"))
            {
                using (var fkOff = conn.CreateCommand())
                {
                    fkOff.CommandText = "PRAGMA foreign_keys = OFF;";
                    fkOff.ExecuteNonQuery();
                }

                try
                {
                    using var tx = conn.BeginTransaction();
                    using (var migCmd = conn.CreateCommand())
                    {
                        migCmd.Transaction = tx;
                        migCmd.CommandText = """
                            CREATE TABLE tracks_v4 (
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

                            INSERT INTO tracks_v4 (
                                id, path, file_size, mtime_utc, vgm_version, ticks, loop_ticks,
                                title_en, title_jp, game_en, game_jp, system_en, system_jp,
                                author_en, author_jp, release_date, creator, notes,
                                warning_count, status, added_at,
                                format_id, subsong, song_count, default_song, first_song, last_song, duration_ms, fade_ms
                            )
                            SELECT
                                id, path, file_size, mtime_utc, vgm_version, ticks, loop_ticks,
                                title_en, title_jp, game_en, game_jp, system_en, system_jp,
                                author_en, author_jp, release_date, creator, notes,
                                warning_count, status, added_at,
                                1, -1, 1, 0, 0, 0, 0, 0
                            FROM tracks;

                            DROP TABLE tracks;
                            ALTER TABLE tracks_v4 RENAME TO tracks;
                            """;
                        migCmd.ExecuteNonQuery();
                    }
                    tx.Commit();
                }
                finally
                {
                    using var fkOn = conn.CreateCommand();
                    fkOn.CommandText = "PRAGMA foreign_keys = ON;";
                    fkOn.ExecuteNonQuery();
                }
            }
        }

        if (schemaVersion < 5)
        {
            using var tx = conn.BeginTransaction();
            using (var delCmd = conn.CreateCommand())
            {
                delCmd.Transaction = tx;
                delCmd.CommandText = "DELETE FROM pcm_pitch_cache WHERE manual_cycles IS NULL;";
                clearedAutoPcmPitchCount = delCmd.ExecuteNonQuery();
            }
            using (var clearAutoCmd = conn.CreateCommand())
            {
                clearAutoCmd.Transaction = tx;
                clearAutoCmd.CommandText = """
                    UPDATE pcm_pitch_cache
                    SET has_pitch = 0,
                        cycles_per_sample = 0.0,
                        analysis_ver = 0,
                        analysis_offset = 0,
                        analysis_count = 0,
                        has_periodicity = 0,
                        periodicity = 0.0
                    WHERE manual_cycles IS NOT NULL;
                    """;
                clearAutoCmd.ExecuteNonQuery();
            }
            tx.Commit();
        }

        if (schemaVersion < CurrentSchemaVersion)
        {
            using var setVer = conn.CreateCommand();
            setVer.CommandText = $"PRAGMA user_version = {CurrentSchemaVersion};";
            setVer.ExecuteNonQuery();

            if (schemaVersion > 0)
            {
                LastMigration = new DatabaseMigrationReport(
                    schemaVersion,
                    CurrentSchemaVersion,
                    backupPath,
                    clearedAutoPcmPitchCount);
            }
        }
    }

    private static void SeedBuiltinEqPresets(SqliteConnection conn)
    {
        using var check = conn.CreateCommand();
        check.CommandText = "SELECT COUNT(*) FROM eq_presets WHERE is_builtin = 1;";
        long count = (long)(check.ExecuteScalar() ?? 0L);
        if (count > 0)
            return;

        int order = 0;
        foreach (var preset in EqPreset.CreateBuiltins())
        {
            using var ins = conn.CreateCommand();
            ins.CommandText = """
                INSERT OR IGNORE INTO eq_presets (name, is_builtin, preamp_db, auto_preamp, bands_json, sort_order)
                VALUES ($name, 1, $preamp, $auto, $bands, $order);
                """;
            ins.Parameters.AddWithValue("$name", preset.Name);
            ins.Parameters.AddWithValue("$preamp", preset.PreampDb);
            ins.Parameters.AddWithValue("$auto", preset.AutoPreamp ? 1 : 0);
            ins.Parameters.AddWithValue("$bands", JsonSerializer.Serialize(preset.BandsDb, JsonOpts));
            ins.Parameters.AddWithValue("$order", order++);
            ins.ExecuteNonQuery();
        }
    }

    private const string TrackSelectColumns = """
        t.id, t.path, t.file_size, t.mtime_utc, t.vgm_version, t.ticks, t.loop_ticks,
        t.title_en, t.title_jp, t.game_en, t.game_jp, t.system_en, t.system_jp,
        t.author_en, t.author_jp, t.release_date, t.creator, t.notes,
        t.warning_count, t.status, t.added_at,
        t.format_id, t.subsong, t.song_count, t.default_song, t.first_song, t.last_song, t.duration_ms, t.fade_ms,
        a.config_hash, a.integrated_lufs, a.true_peak_db, a.sample_peak_db, a.measured_ticks, a.analyzed_at, a.cores_json,
        o.json_data
        """;

    public long UpsertTrack(TrackRecord track) => UpsertTrack(track, out _);

    public List<(long Id, bool FileChanged)> UpsertTracksBatch(IReadOnlyList<TrackRecord> tracks)
    {
        var results = new List<(long Id, bool FileChanged)>(tracks.Count);
        if (tracks.Count == 0)
            return results;

        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            string now = DateTime.UtcNow.ToString("O");

            foreach (var track in tracks)
                results.Add(UpsertTrackCore(conn, tx, track, now));

            tx.Commit();
            return results;
        }
    }

    public long UpsertTrack(TrackRecord track, out bool fileChanged)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            string now = DateTime.UtcNow.ToString("O");
            var (id, changed) = UpsertTrackCore(conn, tx, track, now);
            tx.Commit();
            fileChanged = changed;
            return id;
        }
    }

    private static (long Id, bool FileChanged) UpsertTrackCore(
        SqliteConnection conn,
        SqliteTransaction tx,
        TrackRecord track,
        string now)
    {
            string fullPath = Path.GetFullPath(track.Path);
            bool fileChanged = false;

            using (var existingCmd = conn.CreateCommand())
            {
                existingCmd.Transaction = tx;
                existingCmd.CommandText = """
                    SELECT id, file_size, mtime_utc, ticks, loop_ticks
                    FROM tracks
                    WHERE path = $path AND subsong = $subsong;
                    """;
                existingCmd.Parameters.AddWithValue("$path", fullPath);
                existingCmd.Parameters.AddWithValue("$subsong", track.Subsong);
                using var reader = existingCmd.ExecuteReader();
                if (reader.Read())
                {
                    long oldSize = reader.GetInt64(1);
                    string oldMtime = reader.GetString(2);
                    ulong oldTicks = (ulong)reader.GetInt64(3);
                    ulong oldLoopTicks = (ulong)reader.GetInt64(4);
                    fileChanged = oldSize != track.FileSize ||
                                  !string.Equals(oldMtime, track.MtimeUtc, StringComparison.Ordinal) ||
                                  oldTicks != track.Ticks ||
                                  oldLoopTicks != track.LoopTicks;
                }
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO tracks (
                        path, file_size, mtime_utc, vgm_version, ticks, loop_ticks,
                        title_en, title_jp, game_en, game_jp, system_en, system_jp,
                        author_en, author_jp, release_date, creator, notes,
                        warning_count, status, added_at,
                        format_id, subsong, song_count, default_song, first_song, last_song, duration_ms, fade_ms
                    ) VALUES (
                        $path, $size, $mtime, $ver, $ticks, $loop,
                        $te, $tj, $ge, $gj, $se, $sj,
                        $ae, $aj, $date, $creator, $notes,
                        $warn, $status, $added,
                        $fmt, $subsong, $scnt, $dsong, $fsong, $lsong, $durms, $fadems
                    )
                    ON CONFLICT(path, subsong) DO UPDATE SET
                        file_size = excluded.file_size,
                        mtime_utc = excluded.mtime_utc,
                        vgm_version = excluded.vgm_version,
                        ticks = excluded.ticks,
                        loop_ticks = excluded.loop_ticks,
                        title_en = excluded.title_en,
                        title_jp = excluded.title_jp,
                        game_en = excluded.game_en,
                        game_jp = excluded.game_jp,
                        system_en = excluded.system_en,
                        system_jp = excluded.system_jp,
                        author_en = excluded.author_en,
                        author_jp = excluded.author_jp,
                        release_date = excluded.release_date,
                        creator = excluded.creator,
                        notes = excluded.notes,
                        warning_count = excluded.warning_count,
                        status = excluded.status,
                        format_id = excluded.format_id,
                        song_count = excluded.song_count,
                        default_song = excluded.default_song,
                        first_song = excluded.first_song,
                        last_song = excluded.last_song,
                        duration_ms = excluded.duration_ms,
                        fade_ms = excluded.fade_ms
                    RETURNING id;
                    """;
                cmd.Parameters.AddWithValue("$path", fullPath);
                cmd.Parameters.AddWithValue("$size", track.FileSize);
                cmd.Parameters.AddWithValue("$mtime", track.MtimeUtc);
                cmd.Parameters.AddWithValue("$ver", (long)track.VgmVersion);
                cmd.Parameters.AddWithValue("$ticks", (long)track.Ticks);
                cmd.Parameters.AddWithValue("$loop", (long)track.LoopTicks);
                cmd.Parameters.AddWithValue("$te", track.TitleEn);
                cmd.Parameters.AddWithValue("$tj", track.TitleJp);
                cmd.Parameters.AddWithValue("$ge", track.GameEn);
                cmd.Parameters.AddWithValue("$gj", track.GameJp);
                cmd.Parameters.AddWithValue("$se", track.SystemEn);
                cmd.Parameters.AddWithValue("$sj", track.SystemJp);
                cmd.Parameters.AddWithValue("$ae", track.AuthorEn);
                cmd.Parameters.AddWithValue("$aj", track.AuthorJp);
                cmd.Parameters.AddWithValue("$date", track.ReleaseDate);
                cmd.Parameters.AddWithValue("$creator", track.Creator);
                cmd.Parameters.AddWithValue("$notes", track.Notes);
                cmd.Parameters.AddWithValue("$warn", track.WarningCount);
                cmd.Parameters.AddWithValue("$status", track.Status);
                cmd.Parameters.AddWithValue("$added", string.IsNullOrEmpty(track.AddedAt) ? now : track.AddedAt);
                cmd.Parameters.AddWithValue("$fmt", (long)track.Format);
                cmd.Parameters.AddWithValue("$subsong", track.Subsong);
                cmd.Parameters.AddWithValue("$scnt", (long)track.SongCount);
                cmd.Parameters.AddWithValue("$dsong", (long)track.DefaultSong);
                cmd.Parameters.AddWithValue("$fsong", (long)track.FirstSong);
                cmd.Parameters.AddWithValue("$lsong", (long)track.LastSong);
                cmd.Parameters.AddWithValue("$durms", (long)track.DurationMs);
                cmd.Parameters.AddWithValue("$fadems", (long)track.FadeMs);

                track.Id = Convert.ToInt64(cmd.ExecuteScalar());
            }

            using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = "DELETE FROM track_chips WHERE track_id = $id;";
                del.Parameters.AddWithValue("$id", track.Id);
                del.ExecuteNonQuery();
            }

            foreach (var chip in track.Chips)
            {
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT OR REPLACE INTO track_chips (track_id, chip_id, variant, instance, clock_hz, required_caps)
                    VALUES ($tid, $cid, $var, $inst, $clk, $caps);
                    """;
                ins.Parameters.AddWithValue("$tid", track.Id);
                ins.Parameters.AddWithValue("$cid", (long)chip.ChipId);
                ins.Parameters.AddWithValue("$var", (long)chip.Variant);
                ins.Parameters.AddWithValue("$inst", (long)chip.Instance);
                ins.Parameters.AddWithValue("$clk", (long)chip.ClockHz);
                ins.Parameters.AddWithValue("$caps", (long)chip.RequiredCaps);
                ins.ExecuteNonQuery();
            }

            if (fileChanged)
            {
                using var delAnalysis = conn.CreateCommand();
                delAnalysis.Transaction = tx;
                delAnalysis.CommandText = "DELETE FROM track_analysis WHERE track_id = $id;";
                delAnalysis.Parameters.AddWithValue("$id", track.Id);
                delAnalysis.ExecuteNonQuery();
            }

            return (track.Id, fileChanged);
    }

    public TrackRecord? GetTrackById(long trackId)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT {TrackSelectColumns}
                FROM tracks t
                LEFT JOIN track_analysis a ON a.track_id = t.id
                LEFT JOIN track_overrides o ON o.track_id = t.id
                WHERE t.id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", trackId);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
                return null;
            var rec = ReadTrackRecord(reader, hasPlaylistItemId: false);
            reader.Close();
            LoadChipsForTracks(conn, [rec]);
            return rec;
        }
    }

    public List<TrackRecord> GetTracksByIds(IEnumerable<long> trackIds)
    {
        var uniqueIds = trackIds.Distinct().ToList();
        if (uniqueIds.Count == 0)
            return [];

        lock (_sync)
        {
            using var conn = OpenConnection();
            var results = new List<TrackRecord>(uniqueIds.Count);
            const int batchSize = 500;
            for (int i = 0; i < uniqueIds.Count; i += batchSize)
            {
                var batch = uniqueIds.GetRange(i, Math.Min(batchSize, uniqueIds.Count - i));
                using var cmd = conn.CreateCommand();
                var names = new string[batch.Count];
                for (int j = 0; j < batch.Count; j++)
                {
                    names[j] = $"$id{j}";
                    cmd.Parameters.AddWithValue(names[j], batch[j]);
                }
                cmd.CommandText = $"""
                    SELECT {TrackSelectColumns}
                    FROM tracks t
                    LEFT JOIN track_analysis a ON a.track_id = t.id
                    LEFT JOIN track_overrides o ON o.track_id = t.id
                    WHERE t.id IN ({string.Join(",", names)});
                    """;
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                    results.Add(ReadTrackRecord(reader, hasPlaylistItemId: false));
            }

            LoadChipsForTracks(conn, results);
            return results;
        }
    }

    public TrackRecord? GetTrackByPath(string path, int subsong = -1)
    {
        string full = Path.GetFullPath(path);
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT {TrackSelectColumns}
                FROM tracks t
                LEFT JOIN track_analysis a ON a.track_id = t.id
                LEFT JOIN track_overrides o ON o.track_id = t.id
                WHERE t.path = $path COLLATE NOCASE AND t.subsong = $subsong;
                """;
            cmd.Parameters.AddWithValue("$path", full);
            cmd.Parameters.AddWithValue("$subsong", subsong);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
                return null;
            var rec = ReadTrackRecord(reader, hasPlaylistItemId: false);
            reader.Close();
            LoadChipsForTracks(conn, [rec]);
            return rec;
        }
    }

    public void RemoveTrack(long trackId)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM tracks WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", trackId);
            cmd.ExecuteNonQuery();
        }
    }

    public void RemoveUnreferencedContainerTrack(string path)
    {
        string full = Path.GetFullPath(path);
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                DELETE FROM tracks
                WHERE path = $path COLLATE NOCASE
                  AND subsong = -1
                  AND NOT EXISTS (SELECT 1 FROM playlist_items pi WHERE pi.track_id = tracks.id);
                """;
            cmd.Parameters.AddWithValue("$path", full);
            cmd.ExecuteNonQuery();
        }
    }

    public void UpdateTrackStatus(long trackId, string status)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE tracks SET status = $status WHERE id = $id;";
            cmd.Parameters.AddWithValue("$status", status);
            cmd.Parameters.AddWithValue("$id", trackId);
            cmd.ExecuteNonQuery();
        }
    }

    public List<TrackRecord> SearchTracks(TrackSearchQuery query)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();

            var conditions = new List<string>();
            string fromClause;
            string selectPrefix;
            string orderBy;

            if (query.PlaylistId.HasValue)
            {
                selectPrefix = "pi.id AS playlist_item_id, ";
                fromClause = """
                    FROM playlist_items pi
                    INNER JOIN tracks t ON t.id = pi.track_id
                    LEFT JOIN track_analysis a ON a.track_id = t.id
                    LEFT JOIN track_overrides o ON o.track_id = t.id
                    """;
                conditions.Add("pi.playlist_id = $playlistId");
                cmd.Parameters.AddWithValue("$playlistId", query.PlaylistId.Value);
                orderBy = "ORDER BY pi.position ASC, pi.id ASC";
            }
            else
            {
                selectPrefix = string.Empty;
                fromClause = """
                    FROM tracks t
                    LEFT JOIN track_analysis a ON a.track_id = t.id
                    LEFT JOIN track_overrides o ON o.track_id = t.id
                    """;
                orderBy = "ORDER BY MAX(t.id) OVER (PARTITION BY t.path) DESC, t.subsong ASC, t.id DESC";
            }

            if (!string.IsNullOrWhiteSpace(query.Text))
            {
                conditions.Add("""
                    (t.title_en LIKE $q OR t.title_jp LIKE $q OR
                     t.game_en LIKE $q OR t.game_jp LIKE $q OR
                     t.system_en LIKE $q OR t.system_jp LIKE $q OR
                     t.author_en LIKE $q OR t.author_jp LIKE $q OR
                     t.notes LIKE $q OR t.path LIKE $q)
                    """);
                cmd.Parameters.AddWithValue("$q", $"%{query.Text.Trim()}%");
            }

            if (query.ChipFilters.Count > 0)
            {
                var pairs = new List<string>();
                for (int i = 0; i < query.ChipFilters.Count; i++)
                {
                    var cf = query.ChipFilters[i];
                    pairs.Add($"(tc.chip_id = $cfC{i} AND tc.variant = $cfV{i})");
                    cmd.Parameters.AddWithValue($"$cfC{i}", (long)cf.ChipId);
                    cmd.Parameters.AddWithValue($"$cfV{i}", (long)cf.Variant);
                }

                string pairExpr = string.Join(" OR ", pairs);
                if (query.MatchAllChips)
                {
                    conditions.Add($"""
                        t.id IN (
                            SELECT tc.track_id FROM track_chips tc
                            WHERE {pairExpr}
                            GROUP BY tc.track_id
                            HAVING COUNT(DISTINCT (tc.chip_id * 65536 + tc.variant)) = {query.ChipFilters.Select(c => (c.ChipId, c.Variant)).Distinct().Count()}
                        )
                        """);
                }
                else
                {
                    conditions.Add($"""
                        EXISTS (
                            SELECT 1 FROM track_chips tc
                            WHERE tc.track_id = t.id AND ({pairExpr})
                        )
                        """);
                }
            }

            if (query.DualChipOnly)
            {
                conditions.Add("EXISTS (SELECT 1 FROM track_chips tc WHERE tc.track_id = t.id AND tc.instance >= 1)");
            }

            if (query.WarningsOnly)
                conditions.Add("t.warning_count > 0");

            if (query.OpnaOnly)
                conditions.Add($"EXISTS (SELECT 1 FROM track_chips tc WHERE tc.track_id = t.id AND tc.chip_id = {(uint)VgmChipId.Ym2608})");

            if (query.UnanalyzedOnly)
                conditions.Add("a.track_id IS NULL");

            string whereClause = conditions.Count > 0 ? "WHERE " + string.Join(" AND ", conditions) : string.Empty;

            cmd.CommandText = $"""
                SELECT {selectPrefix}
                       {TrackSelectColumns}
                {fromClause}
                {whereClause}
                {orderBy};
                """;

            var results = new List<TrackRecord>();
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                    results.Add(ReadTrackRecord(reader, query.PlaylistId.HasValue));
            }

            LoadChipsForTracks(conn, results);

            if (query.MissingOnly)
                results = results.Where(r => r.IsMissing).ToList();

            return results;
        }
    }

    public void SaveAnalysis(TrackAnalysisRecord record)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO track_analysis (track_id, config_hash, integrated_lufs, true_peak_db, sample_peak_db, measured_ticks, analyzed_at, cores_json)
                VALUES ($tid, $hash, $lufs, $tp, $sp, $ticks, $at, $cores)
                ON CONFLICT(track_id) DO UPDATE SET
                    config_hash = excluded.config_hash,
                    integrated_lufs = excluded.integrated_lufs,
                    true_peak_db = excluded.true_peak_db,
                    sample_peak_db = excluded.sample_peak_db,
                    measured_ticks = excluded.measured_ticks,
                    analyzed_at = excluded.analyzed_at,
                    cores_json = excluded.cores_json;
                """;
            cmd.Parameters.AddWithValue("$tid", record.TrackId);
            cmd.Parameters.AddWithValue("$hash", record.ConfigHash);
            cmd.Parameters.AddWithValue("$lufs", double.IsFinite(record.IntegratedLufs) ? record.IntegratedLufs : -99.0);
            cmd.Parameters.AddWithValue("$tp", double.IsFinite(record.TruePeakDb) ? record.TruePeakDb : -180.0);
            cmd.Parameters.AddWithValue("$sp", double.IsFinite(record.SamplePeakDb) ? record.SamplePeakDb : -180.0);
            cmd.Parameters.AddWithValue("$ticks", (long)record.MeasuredTicks);
            cmd.Parameters.AddWithValue("$at", record.AnalyzedAt);
            cmd.Parameters.AddWithValue("$cores", record.CoresJson ?? string.Empty);
            cmd.ExecuteNonQuery();
        }
    }

    public void SaveOverride(TrackOverrideRecord ov)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO track_overrides (track_id, json_data)
                VALUES ($tid, $json)
                ON CONFLICT(track_id) DO UPDATE SET json_data = excluded.json_data;
                """;
            cmd.Parameters.AddWithValue("$tid", ov.TrackId);
            cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(ov, JsonOpts));
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteOverride(long trackId)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM track_overrides WHERE track_id = $tid;";
            cmd.Parameters.AddWithValue("$tid", trackId);
            cmd.ExecuteNonQuery();
        }
    }

    public List<PlaylistRecord> GetPlaylists()
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT p.id, p.name, p.sort_order, COUNT(pi.id) AS item_count
                FROM playlists p
                LEFT JOIN playlist_items pi ON pi.playlist_id = p.id
                GROUP BY p.id
                ORDER BY p.sort_order ASC, p.id ASC;
                """;
            var list = new List<PlaylistRecord>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(new PlaylistRecord(r.GetInt64(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3)));
            return list;
        }
    }

    public long CreatePlaylist(string name)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            string now = DateTime.UtcNow.ToString("O");
            using var maxCmd = conn.CreateCommand();
            maxCmd.CommandText = "SELECT COALESCE(MAX(sort_order), -1) + 1 FROM playlists;";
            int nextOrder = Convert.ToInt32(maxCmd.ExecuteScalar());

            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO playlists (name, sort_order, created_at, updated_at)
                VALUES ($name, $order, $now, $now)
                RETURNING id;
                """;
            cmd.Parameters.AddWithValue("$name", name.Trim());
            cmd.Parameters.AddWithValue("$order", nextOrder);
            cmd.Parameters.AddWithValue("$now", now);
            return Convert.ToInt64(cmd.ExecuteScalar());
        }
    }

    public void RenamePlaylist(long id, string newName)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE playlists SET name = $name, updated_at = $now WHERE id = $id;";
            cmd.Parameters.AddWithValue("$name", newName.Trim());
            cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O"));
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public long DuplicatePlaylist(long sourceId, string newName)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            string now = DateTime.UtcNow.ToString("O");

            long newId;
            using (var maxCmd = conn.CreateCommand())
            {
                maxCmd.Transaction = tx;
                maxCmd.CommandText = "SELECT COALESCE(MAX(sort_order), -1) + 1 FROM playlists;";
                int nextOrder = Convert.ToInt32(maxCmd.ExecuteScalar());

                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO playlists (name, sort_order, created_at, updated_at)
                    VALUES ($name, $order, $now, $now)
                    RETURNING id;
                    """;
                ins.Parameters.AddWithValue("$name", newName.Trim());
                ins.Parameters.AddWithValue("$order", nextOrder);
                ins.Parameters.AddWithValue("$now", now);
                newId = Convert.ToInt64(ins.ExecuteScalar());
            }

            using (var copy = conn.CreateCommand())
            {
                copy.Transaction = tx;
                copy.CommandText = """
                    INSERT INTO playlist_items (playlist_id, track_id, position)
                    SELECT $newId, track_id, position FROM playlist_items
                    WHERE playlist_id = $srcId
                    ORDER BY position ASC, id ASC;
                    """;
                copy.Parameters.AddWithValue("$newId", newId);
                copy.Parameters.AddWithValue("$srcId", sourceId);
                copy.ExecuteNonQuery();
            }

            tx.Commit();
            return newId;
        }
    }

    public void DeletePlaylist(long id)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM playlists WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void AddPlaylistItems(long playlistId, IReadOnlyList<long> trackIds)
    {
        if (trackIds.Count == 0)
            return;

        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            int pos;
            using (var posCmd = conn.CreateCommand())
            {
                posCmd.Transaction = tx;
                posCmd.CommandText = "SELECT COALESCE(MAX(position), -1) + 1 FROM playlist_items WHERE playlist_id = $pid;";
                posCmd.Parameters.AddWithValue("$pid", playlistId);
                pos = Convert.ToInt32(posCmd.ExecuteScalar());
            }

            foreach (long tid in trackIds)
            {
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = "INSERT INTO playlist_items (playlist_id, track_id, position) VALUES ($pid, $tid, $pos);";
                ins.Parameters.AddWithValue("$pid", playlistId);
                ins.Parameters.AddWithValue("$tid", tid);
                ins.Parameters.AddWithValue("$pos", pos++);
                ins.ExecuteNonQuery();
            }

            using (var upd = conn.CreateCommand())
            {
                upd.Transaction = tx;
                upd.CommandText = "UPDATE playlists SET updated_at = $now WHERE id = $pid;";
                upd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O"));
                upd.Parameters.AddWithValue("$pid", playlistId);
                upd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    public void RemovePlaylistItem(long playlistItemId)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM playlist_items WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", playlistItemId);
            cmd.ExecuteNonQuery();
        }
    }

    public void ReorderPlaylistItems(long playlistId, IReadOnlyList<long> orderedItemIds)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            for (int i = 0; i < orderedItemIds.Count; i++)
            {
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = "UPDATE playlist_items SET position = $pos WHERE id = $id AND playlist_id = $pid;";
                upd.Parameters.AddWithValue("$pos", i);
                upd.Parameters.AddWithValue("$id", orderedItemIds[i]);
                upd.Parameters.AddWithValue("$pid", playlistId);
                upd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    public List<EqPreset> GetEqPresets()
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT name, is_builtin, preamp_db, auto_preamp, bands_json FROM eq_presets ORDER BY is_builtin DESC, sort_order ASC, name ASC;";
            var list = new List<EqPreset>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var bands = JsonSerializer.Deserialize<double[]>(r.GetString(4), JsonOpts) ?? new double[BiquadEq15.BandCount];
                if (bands.Length != BiquadEq15.BandCount)
                {
                    var fixedBands = new double[BiquadEq15.BandCount];
                    Array.Copy(bands, fixedBands, Math.Min(bands.Length, BiquadEq15.BandCount));
                    bands = fixedBands;
                }
                list.Add(new EqPreset(r.GetString(0), r.GetInt32(1) != 0, r.GetDouble(2), r.GetInt32(3) != 0, bands));
            }
            return list;
        }
    }

    public void SaveEqPreset(EqPreset preset)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO eq_presets (name, is_builtin, preamp_db, auto_preamp, bands_json, sort_order)
                VALUES ($name, $builtin, $preamp, $auto, $bands, 100)
                ON CONFLICT(name) DO UPDATE SET
                    preamp_db = excluded.preamp_db,
                    auto_preamp = excluded.auto_preamp,
                    bands_json = excluded.bands_json;
                """;
            cmd.Parameters.AddWithValue("$name", preset.Name.Trim());
            cmd.Parameters.AddWithValue("$builtin", preset.IsBuiltin ? 1 : 0);
            cmd.Parameters.AddWithValue("$preamp", preset.PreampDb);
            cmd.Parameters.AddWithValue("$auto", preset.AutoPreamp ? 1 : 0);
            cmd.Parameters.AddWithValue("$bands", JsonSerializer.Serialize(preset.BandsDb, JsonOpts));
            cmd.ExecuteNonQuery();
        }
    }

    public void RenameEqPreset(string oldName, string newName)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE eq_presets SET name = $new WHERE name = $old AND is_builtin = 0;";
            cmd.Parameters.AddWithValue("$old", oldName);
            cmd.Parameters.AddWithValue("$new", newName.Trim());
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteEqPreset(string name)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM eq_presets WHERE name = $name AND is_builtin = 0;";
            cmd.Parameters.AddWithValue("$name", name);
            cmd.ExecuteNonQuery();
        }
    }

    public AppSettings LoadSettings()
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT value_json FROM settings WHERE key = 'app_settings';";
            object? obj = cmd.ExecuteScalar();
            if (obj is string json)
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOpts);
                if (loaded is not null)
                {
                    if (loaded.EqBandsDb.Length != BiquadEq15.BandCount)
                    {
                        var bands = new double[BiquadEq15.BandCount];
                        Array.Copy(loaded.EqBandsDb, bands, Math.Min(loaded.EqBandsDb.Length, BiquadEq15.BandCount));
                        loaded.EqBandsDb = bands;
                    }
                    return loaded;
                }
            }
            return new AppSettings();
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO settings (key, value_json) VALUES ('app_settings', $json)
                ON CONFLICT(key) DO UPDATE SET value_json = excluded.value_json;
                """;
            cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(settings, JsonOpts));
            cmd.ExecuteNonQuery();
        }
    }

    public static TrackPlaybackSettings ResolvePlaybackSettings(
        TrackRecord track,
        AppSettings app,
        double? playlistMeasuredLufs = null,
        int? subsongOverride = null)
    {
        var ov = track.Override;

        var mergedBanks = new BankSettings
        {
            OpnaRhythmPath = ov?.OpnaRhythmPath ?? app.Banks.OpnaRhythmPath,
            CheckOpnaCrc = ov?.CheckOpnaCrc ?? app.Banks.CheckOpnaCrc,
            OpnaCrc32 = ov?.OpnaCrc32 ?? app.Banks.OpnaCrc32,
            Opl4RomPath = ov?.Opl4RomPath ?? app.Banks.Opl4RomPath,
            CheckOpl4Crc = ov?.CheckOpl4Crc ?? app.Banks.CheckOpl4Crc,
            Opl4Crc32 = ov?.Opl4Crc32 ?? app.Banks.Opl4Crc32,
            OpllMelodyPath = ov?.OpllMelodyPath ?? app.Banks.OpllMelodyPath,
            OpllRhythmPath = ov?.OpllRhythmPath ?? app.Banks.OpllRhythmPath,
            OpllBankPath = ov?.OpllBankPath ?? app.Banks.OpllBankPath,
            Vrc7MelodyPath = ov?.Vrc7MelodyPath ?? app.Banks.Vrc7MelodyPath,
            MelodyMode = ov?.MelodyMode ?? app.Banks.MelodyMode,
        };

        var mergedCores = AppSettings.ParseChipKeyChoices(app.CoreChoices);
        if (ov?.CoreChoices is not null)
        {
            foreach (var (k, v) in AppSettings.ParseChipKeyChoices(ov.CoreChoices))
                mergedCores[k] = v;
        }

        var resolvedCoreVersions = new List<ResolvedChipCoreVersion>(track.Chips.Count);
        foreach (var chip in track.Chips)
        {
            var resolved = VgmStandardCoreCatalog.ResolveEffectiveCore(chip.ChipId, chip.Variant, chip.Instance, mergedCores);
            if (resolved is not null)
            {
                resolvedCoreVersions.Add(new ResolvedChipCoreVersion(
                    chip.ChipId,
                    chip.Variant,
                    chip.Instance,
                    resolved.Id,
                    resolved.Version,
                    resolved.Revision));
            }
        }

        Dictionary<VgmChipKey, (double Gain, bool Mute, bool Solo)>? initialChipControls = null;
        if (ov?.ChipControls is not null && ov.ChipControls.Count > 0)
        {
            initialChipControls = new Dictionary<VgmChipKey, (double, bool, bool)>();
            foreach (var (rawKey, ctrl) in ov.ChipControls)
            {
                var parts = rawKey.Split(':');
                if (parts.Length == 2 &&
                    uint.TryParse(parts[0], System.Globalization.NumberStyles.HexNumber, null, out uint chip) &&
                    uint.TryParse(parts[1], out uint inst))
                {
                    initialChipControls[new VgmChipKey(chip, inst)] = (
                        Math.Clamp(double.IsFinite(ctrl.Gain) ? ctrl.Gain : 1.0, 0.0, 4.0),
                        ctrl.Mute,
                        ctrl.Solo);
                }
            }
        }

        ulong? progDurMs = null;
        ulong? progFadeMs = null;
        if (track.IsProgramFormat)
        {
            if (ov?.DurationSeconds is { } d && d > 0)
                progDurMs = (ulong)Math.Round(d * 1000.0);
            else if (track.DurationMs > 0)
                progDurMs = track.DurationMs;

            if (ov?.FadeSeconds is { } f && f >= 0)
                progFadeMs = (ulong)Math.Round(f * 1000.0);
            else if (track.FadeMs > 0)
                progFadeMs = track.FadeMs;
        }

        var draft = new TrackPlaybackSettings
        {
            FilePath = track.Path,
            Format = track.Format,
            Subsong = subsongOverride ?? track.Subsong,
            ProgramDurationMs = progDurMs,
            ProgramFadeMs = progFadeMs,
            ParseMode = ov?.ParseMode ?? app.DefaultParseMode,
            LoopMode = ov?.LoopMode ?? app.DefaultLoopMode,
            Repeats = ov?.Repeats ?? app.DefaultRepeats,
            FadeSeconds = ov?.FadeSeconds ?? app.DefaultFadeSeconds,
            SampleRate = app.SampleRate,
            TargetLufs = ov?.TargetLufs ?? app.TargetLufs,
            MeasuredLufs = null,
            Banks = mergedBanks,
            CoreChoices = mergedCores,
            UsedChips = track.Chips.Select(c => (c.ChipId, c.Variant, c.Instance)).ToList(),
            ResolvedCoreVersions = resolvedCoreVersions,
            InitialChipControls = initialChipControls,
        };

        string currentHash = draft.ComputeAnalysisConfigHash();
        double? validMeasured = IsAnalysisValid(track, app, currentHash) && track.Analysis!.IntegratedLufs > -70.0
            ? track.Analysis.IntegratedLufs
            : null;

        double? effectiveMeasured = playlistMeasuredLufs.HasValue &&
            double.IsFinite(playlistMeasuredLufs.Value) &&
            playlistMeasuredLufs.Value > -70.0
                ? playlistMeasuredLufs.Value
                : validMeasured;

        return draft with { MeasuredLufs = effectiveMeasured };
    }

    public static (double? PlaylistLufs, int AnalyzedCount, int TotalCount) ComputePlaylistLufsStats(
        IEnumerable<TrackRecord> playlistTracks,
        AppSettings app)
    {
        int totalCount = 0;
        int analyzedCount = 0;
        var items = new List<(double IntegratedLufs, ulong WeightTicks)>();

        foreach (var track in playlistTracks)
        {
            totalCount++;
            var resolved = ResolvePlaybackSettings(track, app);
            if (!resolved.MeasuredLufs.HasValue)
                continue;

            analyzedCount++;
            ulong weight = track.Analysis is not null && track.Analysis.MeasuredTicks > 0
                ? track.Analysis.MeasuredTicks
                : (track.Ticks > 0 ? track.Ticks : 1UL);
            items.Add((resolved.MeasuredLufs.Value, weight));
        }

        double? playlistLufs = LoudnessMeter.ComputePlaylistLufs(items);
        return (playlistLufs, analyzedCount, totalCount);
    }

    public double? GetPlaylistLufs(long playlistId, AppSettings app)
        => GetPlaylistLufsStats(playlistId, app).PlaylistLufs;

    public (double? PlaylistLufs, int AnalyzedCount, int TotalCount) GetPlaylistLufsStats(long playlistId, AppSettings app)
    {
        var tracks = SearchTracks(new TrackSearchQuery { PlaylistId = playlistId });
        return ComputePlaylistLufsStats(tracks, app);
    }

    public static bool IsAnalysisValid(TrackRecord track, AppSettings app, string? expectedConfigHash = null)
    {
        var analysis = track.Analysis;
        if (analysis is null)
            return false;

        string desiredHash = expectedConfigHash ?? ResolvePlaybackSettings(track, app).ComputeAnalysisConfigHash();
        if (!string.Equals(analysis.ConfigHash, desiredHash, StringComparison.Ordinal))
            return false;

        if (!double.IsFinite(analysis.IntegratedLufs) ||
            analysis.IntegratedLufs < -120.0 ||
            analysis.IntegratedLufs > 60.0)
            return false;

        if (!double.IsFinite(analysis.TruePeakDb) || !double.IsFinite(analysis.SamplePeakDb))
            return false;

        if (track.Ticks > 0 && analysis.MeasuredTicks == 0)
            return false;

        return true;
    }

    public static void MarkAnalysisFreshness(IEnumerable<TrackRecord> tracks, AppSettings app)
    {
        foreach (var track in tracks)
        {
            if (track.Analysis is null)
            {
                track.AnalysisStale = false;
                continue;
            }
            track.AnalysisStale = !IsAnalysisValid(track, app);
        }
    }

    public IReadOnlyList<PcmPitchCacheEntry> LoadAllPcmPitchEntries()
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT cache_key, schema_ver, format, decoder_ver, sample_count, sha256_hex,
                       rel_start, has_loop, rel_loop, source, analysis_ver, analysis_offset, analysis_count,
                       has_pitch, cycles_per_sample, has_periodicity, periodicity,
                       manual_cycles, manual_ref_hz, manual_ref_speed, updated_at
                FROM pcm_pitch_cache;
                """;
            var list = new List<PcmPitchCacheEntry>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var sampleKey = new VgmSampleKey(
                    (uint)r.GetInt64(1),
                    (VgmPcmFormat)r.GetInt64(2),
                    (uint)r.GetInt64(3),
                    (ulong)r.GetInt64(4),
                    r.GetString(5));
                list.Add(new PcmPitchCacheEntry(
                    r.GetString(0),
                    sampleKey,
                    (ulong)r.GetInt64(6),
                    r.GetInt32(7) != 0,
                    (ulong)r.GetInt64(8),
                    (VgmPcmSource)r.GetInt64(9),
                    (uint)r.GetInt64(10),
                    (ulong)r.GetInt64(11),
                    (ulong)r.GetInt64(12),
                    r.GetInt32(13) != 0,
                    r.GetDouble(14),
                    r.GetInt32(15) != 0,
                    r.GetDouble(16),
                    r.IsDBNull(17) ? null : r.GetDouble(17),
                    r.IsDBNull(18) ? null : r.GetDouble(18),
                    r.IsDBNull(19) ? null : r.GetDouble(19),
                    r.GetString(20)));
            }
            return list;
        }
    }

    public void SavePcmPitchEntry(PcmPitchCacheEntry entry) => SavePcmPitchEntries([entry]);

    public void SavePcmPitchEntries(IReadOnlyList<PcmPitchCacheEntry> entries)
    {
        if (entries.Count == 0)
            return;

        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO pcm_pitch_cache (
                    cache_key, schema_ver, format, decoder_ver, sample_count, sha256_hex,
                    rel_start, has_loop, rel_loop, source, analysis_ver, analysis_offset, analysis_count,
                    has_pitch, cycles_per_sample, has_periodicity, periodicity,
                    manual_cycles, manual_ref_hz, manual_ref_speed, updated_at
                ) VALUES (
                    $key, $schema, $fmt, $dec, $cnt, $sha,
                    $start, $hloop, $loop, $src, $aver, $aoff, $acnt,
                    $hpitch, $cps, $hper, $per,
                    $mcps, $mhz, $mspd, $at
                )
                ON CONFLICT(cache_key) DO UPDATE SET
                    source = excluded.source,
                    analysis_ver = excluded.analysis_ver,
                    analysis_offset = excluded.analysis_offset,
                    analysis_count = excluded.analysis_count,
                    has_pitch = excluded.has_pitch,
                    cycles_per_sample = excluded.cycles_per_sample,
                    has_periodicity = excluded.has_periodicity,
                    periodicity = excluded.periodicity,
                    manual_cycles = excluded.manual_cycles,
                    manual_ref_hz = excluded.manual_ref_hz,
                    manual_ref_speed = excluded.manual_ref_speed,
                    updated_at = excluded.updated_at;
                """;
            var pKey = cmd.Parameters.Add("$key", SqliteType.Text);
            var pSchema = cmd.Parameters.Add("$schema", SqliteType.Integer);
            var pFmt = cmd.Parameters.Add("$fmt", SqliteType.Integer);
            var pDec = cmd.Parameters.Add("$dec", SqliteType.Integer);
            var pCnt = cmd.Parameters.Add("$cnt", SqliteType.Integer);
            var pSha = cmd.Parameters.Add("$sha", SqliteType.Text);
            var pStart = cmd.Parameters.Add("$start", SqliteType.Integer);
            var pHloop = cmd.Parameters.Add("$hloop", SqliteType.Integer);
            var pLoop = cmd.Parameters.Add("$loop", SqliteType.Integer);
            var pSrc = cmd.Parameters.Add("$src", SqliteType.Integer);
            var pAver = cmd.Parameters.Add("$aver", SqliteType.Integer);
            var pAoff = cmd.Parameters.Add("$aoff", SqliteType.Integer);
            var pAcnt = cmd.Parameters.Add("$acnt", SqliteType.Integer);
            var pHpitch = cmd.Parameters.Add("$hpitch", SqliteType.Integer);
            var pCps = cmd.Parameters.Add("$cps", SqliteType.Real);
            var pHper = cmd.Parameters.Add("$hper", SqliteType.Integer);
            var pPer = cmd.Parameters.Add("$per", SqliteType.Real);
            var pMcps = cmd.Parameters.Add("$mcps", SqliteType.Real);
            var pMhz = cmd.Parameters.Add("$mhz", SqliteType.Real);
            var pMspd = cmd.Parameters.Add("$mspd", SqliteType.Real);
            var pAt = cmd.Parameters.Add("$at", SqliteType.Text);

            foreach (var entry in entries)
            {
                pKey.Value = entry.CacheKey;
                pSchema.Value = (long)entry.SampleKey.Schema;
                pFmt.Value = (long)entry.SampleKey.Format;
                pDec.Value = (long)entry.SampleKey.DecoderVersion;
                pCnt.Value = (long)entry.SampleKey.SampleCount;
                pSha.Value = entry.SampleKey.Sha256Hex;
                pStart.Value = (long)entry.RelStart;
                pHloop.Value = entry.HasLoop ? 1 : 0;
                pLoop.Value = (long)entry.RelLoop;
                pSrc.Value = (long)entry.Source;
                pAver.Value = (long)entry.AnalysisVersion;
                pAoff.Value = (long)entry.AnalysisOffset;
                pAcnt.Value = (long)entry.AnalysisCount;
                pHpitch.Value = entry.HasPitch ? 1 : 0;
                pCps.Value = double.IsFinite(entry.CyclesPerSample) ? entry.CyclesPerSample : 0.0;
                pHper.Value = entry.HasPeriodicity ? 1 : 0;
                pPer.Value = double.IsFinite(entry.Periodicity) ? entry.Periodicity : 0.0;
                pMcps.Value = entry.ManualCyclesPerSample.HasValue ? entry.ManualCyclesPerSample.Value : DBNull.Value;
                pMhz.Value = entry.ManualRefHz.HasValue ? entry.ManualRefHz.Value : DBNull.Value;
                pMspd.Value = entry.ManualRefSpeed.HasValue ? entry.ManualRefSpeed.Value : DBNull.Value;
                pAt.Value = entry.UpdatedAt;
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    public void Dispose()
    {
        // Connections are short-lived and disposed per operation.
    }

    private static TrackRecord ReadTrackRecord(SqliteDataReader r, bool hasPlaylistItemId)
    {
        int o = hasPlaylistItemId ? 1 : 0;
        var rec = new TrackRecord
        {
            PlaylistItemId = hasPlaylistItemId ? r.GetInt64(0) : null,
            Id = r.GetInt64(o + 0),
            Path = r.GetString(o + 1),
            FileSize = r.GetInt64(o + 2),
            MtimeUtc = r.GetString(o + 3),
            VgmVersion = (uint)r.GetInt64(o + 4),
            Ticks = (ulong)r.GetInt64(o + 5),
            LoopTicks = (ulong)r.GetInt64(o + 6),
            TitleEn = r.GetString(o + 7),
            TitleJp = r.GetString(o + 8),
            GameEn = r.GetString(o + 9),
            GameJp = r.GetString(o + 10),
            SystemEn = r.GetString(o + 11),
            SystemJp = r.GetString(o + 12),
            AuthorEn = r.GetString(o + 13),
            AuthorJp = r.GetString(o + 14),
            ReleaseDate = r.GetString(o + 15),
            Creator = r.GetString(o + 16),
            Notes = r.GetString(o + 17),
            WarningCount = r.GetInt32(o + 18),
            Status = r.GetString(o + 19),
            AddedAt = r.GetString(o + 20),
            Format = (VgmPlayerFormat)r.GetInt64(o + 21),
            Subsong = r.GetInt32(o + 22),
            SongCount = (uint)r.GetInt64(o + 23),
            DefaultSong = (uint)r.GetInt64(o + 24),
            FirstSong = (uint)r.GetInt64(o + 25),
            LastSong = (uint)r.GetInt64(o + 26),
            DurationMs = (ulong)r.GetInt64(o + 27),
            FadeMs = (ulong)r.GetInt64(o + 28),
        };

        if (!r.IsDBNull(o + 29))
        {
            rec.Analysis = new TrackAnalysisRecord(
                rec.Id,
                r.GetString(o + 29),
                r.GetDouble(o + 30),
                r.GetDouble(o + 31),
                r.GetDouble(o + 32),
                (ulong)r.GetInt64(o + 33),
                r.GetString(o + 34),
                r.IsDBNull(o + 35) ? string.Empty : r.GetString(o + 35));
        }

        if (!r.IsDBNull(o + 36))
        {
            rec.Override = JsonSerializer.Deserialize<TrackOverrideRecord>(r.GetString(o + 36), JsonOpts);
        }

        return rec;
    }

    private static void LoadChipsForTracks(SqliteConnection conn, List<TrackRecord> tracks)
    {
        if (tracks.Count == 0)
            return;

        var map = tracks.GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.ToList());
        var uniqueIds = map.Keys.ToList();
        // Load in chunks to avoid SQLite parameter limits
        const int batchSize = 500;
        for (int i = 0; i < uniqueIds.Count; i += batchSize)
        {
            var batch = uniqueIds.GetRange(i, Math.Min(batchSize, uniqueIds.Count - i));
            using var cmd = conn.CreateCommand();
            var names = new string[batch.Count];
            for (int j = 0; j < batch.Count; j++)
            {
                names[j] = $"$id{j}";
                cmd.Parameters.AddWithValue(names[j], batch[j]);
            }
            cmd.CommandText = $"""
                SELECT track_id, chip_id, variant, instance, clock_hz, required_caps
                FROM track_chips
                WHERE track_id IN ({string.Join(",", names)})
                ORDER BY chip_id ASC, instance ASC;
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                long tid = r.GetInt64(0);
                if (map.TryGetValue(tid, out var list))
                {
                    var chip = new TrackChipRecord(
                        (uint)r.GetInt64(1),
                        (uint)r.GetInt64(2),
                        (uint)r.GetInt64(3),
                        (ulong)r.GetInt64(4),
                        (ulong)r.GetInt64(5));
                    foreach (var tr in list)
                        tr.Chips.Add(chip);
                }
            }
        }
    }
}
