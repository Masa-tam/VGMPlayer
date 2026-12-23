using System.Windows;

namespace VGMPlayer.App;

public partial class App : Application
{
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

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(
                $"予期しないエラーが発生しました:\n{args.Exception.Message}",
                "VGMPlayer エラー",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            args.Handled = true;
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            args.SetObserved();
        };
    }
}
