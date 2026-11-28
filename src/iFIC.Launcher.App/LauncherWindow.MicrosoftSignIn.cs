using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Avalonia;
using Microsoft.Win32;

namespace iFIC.Launcher.App;

internal sealed partial class LauncherWindow
{
    private const int SignInWidth = 440;
    private const int SignInHeight = 600;

    private void OpenMicrosoftSignIn(Uri url, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows() || !TryOpenCompactBrowser(url, token))
            Open(url.AbsoluteUri);
    }

    [SupportedOSPlatform("windows")]
    private bool TryOpenCompactBrowser(Uri url, CancellationToken token)
    {
        try
        {
            using var association = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            var browser = association?.GetValue("ProgId") as string;
            var executableName = browser switch
            {
                "ChromeHTML" => "chrome.exe",
                "MSEdgeHTM" => "msedge.exe",
                _ => null
            };
            if (executableName is null) return false;

            using var handler = Registry.ClassesRoot.OpenSubKey($@"{browser}\shell\open\command");
            var command = (handler?.GetValue(null) as string)?.Trim();
            if (string.IsNullOrEmpty(command)) return false;
            var end = command[0] == '"' ? command.IndexOf('"', 1) : command.IndexOf(' ');
            var executable = (end < 0 ? command : command[..end]).Trim('"');
            if (!Path.IsPathFullyQualified(executable) ||
                !string.Equals(Path.GetFileName(executable), executableName, StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(executable)) return false;

            var browserProcessName = Path.GetFileNameWithoutExtension(executableName);
            var priorWindows = new HashSet<nint>();
            EnumWindows((handle, _) => { priorWindows.Add(handle); return true; }, 0);
            var screen = Screens.ScreenFromWindow(this);
            var center = this.PointToScreen(Bounds.Center);
            var info = new ProcessStartInfo(executable) { UseShellExecute = false };
            info.ArgumentList.Add("--app=" + url.AbsoluteUri);
            info.ArgumentList.Add($"--window-size={SignInWidth},{SignInHeight}");
            using var process = Process.Start(info);
            if (process is not null && screen is not null)
                _ = SizeSignInWindowAsync(browserProcessName, priorWindows, screen.WorkingArea, center, screen.Scaling, token);
            return process is not null;
        }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    private static async Task SizeSignInWindowAsync(string browserProcessName, HashSet<nint> priorWindows,
        PixelRect workArea, PixelPoint center, double scaling, CancellationToken token)
    {
        // An already-running Chromium process can use its remembered window bounds instead of --window-size.
        try
        {
            var timer = Stopwatch.StartNew();
            while (!token.IsCancellationRequested && timer.Elapsed < TimeSpan.FromSeconds(5))
            {
                nint signIn = 0;
                EnumWindows((handle, _) =>
                {
                    if (priorWindows.Contains(handle) || !IsWindowVisible(handle)) return true;
                    var title = new StringBuilder(256);
                    GetWindowText(handle, title, title.Capacity);
                    var text = title.ToString();
                    if (!text.StartsWith("login.microsoftonline.com", StringComparison.OrdinalIgnoreCase) &&
                        !text.StartsWith("login.live.com", StringComparison.OrdinalIgnoreCase) &&
                        text is not ("Microsoft account" or "Microsoft 帐户" or "Microsoft 账户" or "Choose an account" or "选择帐户" or "选择账户"))
                        return true;
                    GetWindowThreadProcessId(handle, out var processId);
                    try
                    {
                        using var browser = Process.GetProcessById((int)processId);
                        if (!string.Equals(browser.ProcessName, browserProcessName, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    catch (ArgumentException) { return true; }
                    signIn = handle;
                    return false;
                }, 0);
                if (signIn != 0)
                {
                    var width = Math.Min((int)Math.Round(SignInWidth * scaling), workArea.Width);
                    var height = Math.Min((int)Math.Round(SignInHeight * scaling), workArea.Height);
                    var x = Math.Clamp(center.X - width / 2, workArea.X, workArea.Right - width);
                    var y = Math.Clamp(center.Y - height / 2, workArea.Y, workArea.Bottom - height);
                    if (IsZoomed(signIn)) ShowWindow(signIn, 9); // SW_RESTORE
                    SetWindowPos(signIn, 0, x, y, width, height, 0x0014); // SWP_NOZORDER | SWP_NOACTIVATE
                    return;
                }
                await Task.Delay(30, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            Debug.WriteLine(error);
        }
    }

    private delegate bool WindowEnumerator(nint handle, nint parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(WindowEnumerator callback, nint parameter);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint handle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint handle, StringBuilder title, int capacity);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint handle, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(nint handle);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint handle, int command);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint handle, nint insertAfter, int x, int y, int width, int height, uint flags);
}
