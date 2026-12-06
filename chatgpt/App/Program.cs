using System.IO;
using System.Windows;
using System.Text.Json;

namespace Qubo;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var app = new Application();
        var window = new PlayerWindow(args.FirstOrDefault(Directory.Exists));
        app.Run(window);
    }
}

internal sealed record Preferences(string? Root = null, bool IncludeBeta = false)
{
    internal static readonly string Data = Environment.GetEnvironmentVariable("QUBO_DATA_DIRECTORY") is { } path && Path.IsPathFullyQualified(path)
        ? path : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuboPlayer", "v1");
    private static string FilePath => Path.Combine(Data, "settings.json");
    internal static Preferences Load()
    {
        try { return JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }
    internal void Save()
    {
        Directory.CreateDirectory(Data);
        var tmp = FilePath + "." + Guid.NewGuid().ToString("N");
        try { File.WriteAllText(tmp, JsonSerializer.Serialize(this)); File.Move(tmp, FilePath, true); }
        finally { File.Delete(tmp); }
    }
}

internal static class MediaTools
{
    public static string Find(string name)
    {
        foreach (var folder in new[] { Path.Combine(AppContext.BaseDirectory, "tools"), AppContext.BaseDirectory })
        {
            var path = Path.Combine(folder, name + ".exe");
            if (File.Exists(path)) return path;
        }
        // Source builds may use FFmpeg on PATH. Installed builds contain both binaries.
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (!Path.IsPathFullyQualified(folder)) continue;
            var path = Path.Combine(folder, name + ".exe");
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException($"The build is missing {name}. Extract the complete Qubo Player download.");
    }
}
