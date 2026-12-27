using System.Globalization;

namespace VGMPlayer.Core;

public static class AppLanguage
{
    private static volatile bool _isJapanese = DetectSystemIsJapanese();

    public static bool IsJapanese => _isJapanese;
    public static string CurrentCode => _isJapanese ? "ja" : "en";

    public static event Action? Changed;

    public static bool DetectSystemIsJapanese(CultureInfo? culture = null)
        => string.Equals((culture ?? CultureInfo.CurrentUICulture).TwoLetterISOLanguageName, "ja", StringComparison.OrdinalIgnoreCase);

    public static string? NormalizeCode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        string trimmed = raw.Trim();
        if (trimmed.StartsWith("ja", StringComparison.OrdinalIgnoreCase))
            return "ja";
        if (trimmed.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            return "en";
        return null;
    }

    public static string ResolveLanguageCode(string? preference, string? cliOrEnvOverride = null, CultureInfo? systemCulture = null)
    {
        string? over = NormalizeCode(cliOrEnvOverride);
        if (over is not null)
            return over;

        string? pref = NormalizeCode(preference);
        if (pref is not null)
            return pref;

        return DetectSystemIsJapanese(systemCulture) ? "ja" : "en";
    }

    public static void SetLanguage(string code)
    {
        bool nextIsJa = string.Equals(NormalizeCode(code) ?? "en", "ja", StringComparison.Ordinal);
        bool prev = _isJapanese;
        _isJapanese = nextIsJa;
        if (prev != nextIsJa)
            Changed?.Invoke();
    }

    public static string T(string ja, string en) => _isJapanese ? ja : en;
}
