using System.Windows;
using VGMPlayer.Core;

namespace VGMPlayer.App;

public partial class App : Application
{
    public static string? DebugLanguageOverride { get; private set; }

    public static void ApplyTheme(string theme)
    {
        bool isLight = string.Equals(theme, "Light", StringComparison.OrdinalIgnoreCase);
        var uri = new Uri(isLight ? "Themes/LightTheme.xaml" : "Themes/DarkTheme.xaml", UriKind.Relative);
        var dicts = Current.Resources.MergedDictionaries;
        if (dicts.Count > 0)
            dicts[0] = new ResourceDictionary { Source = uri };
        else
            dicts.Add(new ResourceDictionary { Source = uri });
    }

    public static void ApplyLanguage(string languageCode)
    {
        string resolved = AppLanguage.ResolveLanguageCode(languageCode);
        bool isJa = string.Equals(resolved, "ja", StringComparison.Ordinal);
        var uri = new Uri(isJa ? "Localization/Strings.ja.xaml" : "Localization/Strings.en.xaml", UriKind.Relative);
        var dicts = Current.Resources.MergedDictionaries;
        if (dicts.Count > 1)
            dicts[1] = new ResourceDictionary { Source = uri };
        else if (dicts.Count == 1)
            dicts.Add(new ResourceDictionary { Source = uri });
        else
        {
            dicts.Add(new ResourceDictionary { Source = new Uri("Themes/DarkTheme.xaml", UriKind.Relative) });
            dicts.Add(new ResourceDictionary { Source = uri });
        }

        AppLanguage.SetLanguage(resolved);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
#if DEBUG
        DebugLanguageOverride = ResolveDebugLanguageOverride(e.Args);
#endif
        ApplyLanguage(AppLanguage.ResolveLanguageCode("Auto", DebugLanguageOverride));

        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(
                AppLanguage.T(
                    $"予期しないエラーが発生しました:\n{args.Exception.Message}",
                    $"An unexpected error occurred:\n{args.Exception.Message}"),
                AppLanguage.T("VGMPlayer エラー", "VGMPlayer Error"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            args.Handled = true;
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            args.SetObserved();
        };
    }

#if DEBUG
    private static string? ResolveDebugLanguageOverride(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a.StartsWith("--lang=", StringComparison.OrdinalIgnoreCase))
                return AppLanguage.NormalizeCode(a["--lang=".Length..]);
            if (a.StartsWith("/lang:", StringComparison.OrdinalIgnoreCase))
                return AppLanguage.NormalizeCode(a["/lang:".Length..]);
            if (string.Equals(a, "--lang", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                return AppLanguage.NormalizeCode(args[i + 1]);
        }

        return AppLanguage.NormalizeCode(Environment.GetEnvironmentVariable("VGMPLAYER_LANG"));
    }
#endif
}
