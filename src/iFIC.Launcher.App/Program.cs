using Avalonia;

namespace iFIC.Launcher.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args) => Build().StartWithClassicDesktopLifetime(args);

    internal static AppBuilder Build() =>
        AppBuilder.Configure<LauncherApp>().UsePlatformDetect().LogToTrace();
}
