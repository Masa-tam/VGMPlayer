using System.Text;

namespace VGMPlayer.Core;

public sealed record M3uEntry(string FilePath, int DurationSeconds = -1, string? Title = null);

public static class M3uPlaylistCodec
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly UTF8Encoding OutputUtf8 = new(encoderShouldEmitUTF8Identifier: false);

    public static void Export(string playlistPath, IReadOnlyList<M3uEntry> entries)
    {
        string fullPlaylistPath = Path.GetFullPath(playlistPath);
        string? baseDir = Path.GetDirectoryName(fullPlaylistPath);
        if (!string.IsNullOrEmpty(baseDir))
            Directory.CreateDirectory(baseDir);

        using var writer = new StreamWriter(fullPlaylistPath, append: false, OutputUtf8);
        writer.WriteLine("#EXTM3U");

        foreach (var entry in entries)
        {
            string title = string.IsNullOrWhiteSpace(entry.Title)
                ? Path.GetFileNameWithoutExtension(entry.FilePath)
                : entry.Title;
            writer.WriteLine($"#EXTINF:{entry.DurationSeconds},{title}");
            writer.WriteLine(FormatPath(baseDir, entry.FilePath));
        }
    }

    public static IReadOnlyList<M3uEntry> Import(string playlistPath)
    {
        string fullPlaylistPath = Path.GetFullPath(playlistPath);
        string baseDir = Path.GetDirectoryName(fullPlaylistPath) ?? Environment.CurrentDirectory;
        byte[] raw = File.ReadAllBytes(fullPlaylistPath);

        string content = DecodeText(fullPlaylistPath, raw);
        var entries = new List<M3uEntry>();

        int pendingDuration = -1;
        string? pendingTitle = null;

        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            string trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed))
                continue;

            if (trimmed.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
            {
                ParseExtInf(trimmed[8..], out pendingDuration, out pendingTitle);
                continue;
            }

            if (trimmed.StartsWith('#'))
                continue;

            string resolved = ResolveEntryPath(baseDir, trimmed);
            entries.Add(new M3uEntry(resolved, pendingDuration, pendingTitle));
            pendingDuration = -1;
            pendingTitle = null;
        }

        return entries;
    }

    private static string FormatPath(string? baseDir, string targetPath)
    {
        if (string.IsNullOrEmpty(baseDir))
            return targetPath;

        try
        {
            string fullTarget = Path.GetFullPath(targetPath);
            string? baseRoot = Path.GetPathRoot(baseDir);
            string? targetRoot = Path.GetPathRoot(fullTarget);

            if (string.Equals(baseRoot, targetRoot, StringComparison.OrdinalIgnoreCase))
                return Path.GetRelativePath(baseDir, fullTarget);

            return fullTarget;
        }
        catch
        {
            return targetPath;
        }
    }

    private static string ResolveEntryPath(string baseDir, string rawPath)
    {
        // Support file:/// URI or plain Windows/relative path
        if (Uri.TryCreate(rawPath, UriKind.Absolute, out var uri) && uri.IsFile)
            return Path.GetFullPath(uri.LocalPath);

        if (Path.IsPathRooted(rawPath))
            return Path.GetFullPath(rawPath);

        return Path.GetFullPath(Path.Combine(baseDir, rawPath));
    }

    private static string DecodeText(string path, byte[] raw)
    {
        // Strip UTF-8 BOM if present
        if (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF)
            return StrictUtf8.GetString(raw, 3, raw.Length - 3);

        if (path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
            return Encoding.UTF8.GetString(raw);

        try
        {
            return StrictUtf8.GetString(raw);
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(932).GetString(raw);
        }
    }

    private static void ParseExtInf(string payload, out int duration, out string? title)
    {
        duration = -1;
        title = null;
        int comma = payload.IndexOf(',');
        string durPart = comma >= 0 ? payload[..comma] : payload;
        if (int.TryParse(durPart.Trim(), out int parsed))
            duration = parsed;
        if (comma >= 0)
        {
            string t = payload[(comma + 1)..].Trim();
            if (!string.IsNullOrEmpty(t))
                title = t;
        }
    }
}
