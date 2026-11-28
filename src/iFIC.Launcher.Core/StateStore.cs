using System.Text.Json;
using System.Text.Json.Serialization;

namespace iFIC.Launcher.Core;

public sealed class StateStore(LauncherPaths paths)
{
    private readonly object gate = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public LauncherState Load()
    {
        lock (gate)
        {
            var main = paths.Config;
            var backup = main + ".bak";
            if (!File.Exists(main) && !File.Exists(backup))
                return new(1, new(paths.DefaultGameDirectory), [], []);

            LauncherState state;
            try { state = Read(main); }
            catch (Exception error) when (error is JsonException or InvalidDataException or FileNotFoundException)
            {
                state = Read(backup);
                Write(main, state, null);
            }
            return state.Settings.Theme == ThemeMode.Default
                ? state with { Settings = state.Settings with { Theme = ThemeMode.Wallpaper } }
                : state;
        }
    }

    public void Save(LauncherState state)
    {
        lock (gate)
        {
            Directory.CreateDirectory(paths.DataDirectory);
            Write(paths.Config, state, paths.Config + ".bak");
        }
    }

    private static LauncherState Read(string file)
    {
        using var stream = File.OpenRead(file);
        var state = JsonSerializer.Deserialize<LauncherState>(stream, Json);
        if (state is null || state.Settings is null || state.Instances is null || state.Accounts is null
            || !Path.IsPathFullyQualified(state.Settings.GameDirectory))
            throw new InvalidDataException("The launcher configuration is incomplete.");
        if (state.SchemaVersion != 1)
            throw new NotSupportedException($"Launcher configuration version {state.SchemaVersion} is unsupported.");
        return state;
    }

    private static void Write(string file, LauncherState state, string? backup)
    {
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = File.Create(temp))
            {
                JsonSerializer.Serialize(stream, state, Json);
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(file)) File.Replace(temp, file, backup);
            else File.Move(temp, file);
        }
        finally { File.Delete(temp); }
    }
}
