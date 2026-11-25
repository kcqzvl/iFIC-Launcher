using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using iFIC.Launcher.Core;

namespace iFIC.Launcher.App;

public sealed partial class LauncherApp : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var testLocation = Environment.GetEnvironmentVariable("IFIC_LAUNCHER_DATA");
            var paths = string.IsNullOrWhiteSpace(testLocation) ? LauncherPaths.Default() : new LauncherPaths(testLocation);
            desktop.MainWindow = new LauncherWindow(new LauncherViewModel(paths));
        }
        base.OnFrameworkInitializationCompleted();
    }
}
