using Avalonia;
using Avalonia.Media;

namespace iFIC.Launcher.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (args is [GameProcess.WorkerArgument]) GameProcess.RunAsync().GetAwaiter().GetResult();
        else Build().StartWithClassicDesktopLifetime(args);
    }

    internal static AppBuilder Build()
    {
        var builder = AppBuilder.Configure<LauncherApp>().UsePlatformDetect().LogToTrace();
        if (OperatingSystem.IsWindows())
        {
            builder.With(new FontManagerOptions
            {
                FontFallbacks =
                [
                    new FontFallback
                    {
                        FontFamily = new("Microsoft YaHei UI"),
                        UnicodeRange = UnicodeRange.Parse("U+3000-303F, U+3400-4DBF, U+4E00-9FFF, U+F900-FAFF, U+FF00-FFEF")
                    }
                ]
            });
        }
        return builder;
    }
}
