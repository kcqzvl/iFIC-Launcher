using System.Runtime.InteropServices;

namespace iFIC.Launcher.Core;

public readonly record struct MemorySnapshot(int TotalMiB, int? AvailableMiB)
{
    public int MaximumAllocationMiB => Math.Clamp(TotalMiB - 512, GameMemory.MinimumMiB, GameMemory.MaximumMiB);
}

public static class GameMemory
{
    public const int MinimumMiB = 512;
    public const int MaximumMiB = 65536;
    public const int DefaultMiB = 4096;

    public static bool UsesVersionOverride(InstanceConfig instance) =>
        instance.OverrideMemory ?? instance.MemoryMiB != DefaultMiB;

    public static int Resolve(InstanceConfig instance, LauncherSettings settings, MemorySnapshot memory) =>
        UsesVersionOverride(instance) ? Math.Clamp(instance.MemoryMiB, MinimumMiB, MaximumMiB)
            : Resolve(settings.MemoryAllocation ?? new(), memory);

    public static int Resolve(MemoryAllocationSettings settings, MemorySnapshot memory)
    {
        if (!settings.Automatic)
            return Math.Clamp(settings.CustomMiB, MinimumMiB, memory.MaximumAllocationMiB);

        var usable = Math.Min(memory.TotalMiB / 2, 8192);
        if (memory.AvailableMiB is { } available) usable = Math.Min(usable, available - 512);
        return Math.Clamp(usable / 256 * 256, MinimumMiB, memory.MaximumAllocationMiB);
    }

    public static MemorySnapshot Read()
    {
        if (OperatingSystem.IsWindows())
        {
            var info = new WindowsMemory { Length = (uint)Marshal.SizeOf<WindowsMemory>() };
            if (GlobalMemoryStatusEx(ref info))
                return new(ToMiB(info.TotalPhysical), ToMiB(info.AvailablePhysical));
        }
        else if (OperatingSystem.IsLinux())
        {
            try
            {
                int total = 0;
                int? available = null;
                foreach (var line in File.ReadLines("/proc/meminfo"))
                {
                    if (line.StartsWith("MemTotal:", StringComparison.Ordinal)) total = ReadMemInfoMiB(line);
                    if (line.StartsWith("MemAvailable:", StringComparison.Ordinal)) available = ReadMemInfoMiB(line);
                    if (total > 0 && available.HasValue) break;
                }
                if (total > 0) return new(total, available);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        else if (OperatingSystem.IsMacOS())
        {
            nuint length = sizeof(ulong);
            if (SysctlByName("hw.memsize", out var total, ref length, IntPtr.Zero, 0) == 0)
                return new(ToMiB(total), null);
        }

        var limit = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return new(limit > 0 ? ToMiB((ulong)limit) : DefaultMiB, null);
    }

    private static int ReadMemInfoMiB(string line)
    {
        var value = line.AsSpan(line.IndexOf(':') + 1).Trim();
        if (value.EndsWith("kB", StringComparison.Ordinal)) value = value[..^2].TrimEnd();
        return ulong.TryParse(value, out var kib) ? (int)Math.Min(kib / 1024, int.MaxValue) : 0;
    }

    private static int ToMiB(ulong bytes) => (int)Math.Min(bytes / 1048576, int.MaxValue);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsMemory
    {
        internal uint Length, Load;
        internal ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual,
            AvailableVirtual, AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref WindowsMemory info);

    [DllImport("libSystem.B.dylib", EntryPoint = "sysctlbyname")]
    private static extern int SysctlByName(string name, out ulong value, ref nuint length, IntPtr newValue, nuint newLength);
}
