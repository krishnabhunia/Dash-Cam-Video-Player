using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using DashCamVideoPlayer.App.Services;
using DashCamVideoPlayer.App.Views;

namespace DashCamVideoPlayer.App;

public partial class App : Application
{
    private static readonly Uri BaseUri = new("avares://DashCamVideoPlayer/");

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            AppState.Load();
            ApplyTheme(AppState.Settings.Theme);
            var window = new MainWindow();
            desktop.MainWindow = window;
            if (AppState.SmokeTestDir is { } dir)
                window.Opened += async (_, _) => desktop.Shutdown(await SmokeTest.RunAsync(window, dir));
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Switches the colours (and light or dark controls): "Light" or "Dark".</summary>
    public void ApplyTheme(string theme)
    {
        var dark = theme == "Dark";
        var palette = new ResourceInclude(BaseUri) { Source = new Uri($"/Palettes/{(dark ? "Dark" : "Light")}.axaml", UriKind.Relative) };
        if (Resources.MergedDictionaries.Count > 0) Resources.MergedDictionaries[0] = palette;
        else Resources.MergedDictionaries.Add(palette);
        RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
    }
}
