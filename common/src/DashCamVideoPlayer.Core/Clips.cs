using System.Globalization;

namespace DashCamVideoPlayer.Core;

public enum Camera { Front, Rear }

/// <summary>Normal clips are in the card's Rec folder, emergency clips in its Emergency folder.</summary>
public enum ClipKind { Normal, Emergency }

/// <summary>The front camera writes every clip twice: full size and a small 640×480 preview.</summary>
public enum StreamKind { Full, Preview }

/// <summary>One video file on the card.</summary>
public sealed record Clip(Camera Camera, ClipKind Kind, StreamKind Stream, long StartUnix, string Path, long Size);

/// <summary>
/// Qubo file names: a letter, the local time as HHMM, an underscore and the start as Unix seconds (UTC).
/// H = front full size, .M = front preview (hidden file), L = rear. Example: H1126_1796277404.mp4
/// </summary>
public static class ClipName
{
    public static bool TryParse(string fileName, out Camera camera, out StreamKind stream, out long startUnix)
    {
        camera = Camera.Front;
        stream = StreamKind.Full;
        startUnix = 0;
        if (!fileName.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) return false;
        var name = fileName[..^4];
        string rest;
        if (name.StartsWith(".M", StringComparison.Ordinal)) { stream = StreamKind.Preview; rest = name[2..]; }
        else if (name.StartsWith('H')) rest = name[1..];
        else if (name.StartsWith('L')) { camera = Camera.Rear; rest = name[1..]; }
        else return false;
        var parts = rest.Split('_');
        if (parts.Length != 2 || parts[0].Length != 4 || !parts[0].All(char.IsAsciiDigit)) return false;
        if (parts[1].Length is < 9 or > 11 || !parts[1].All(char.IsAsciiDigit)) return false;
        return long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out startUnix) && startUnix > 0;
    }
}

/// <summary>Everything the app found in a dashcam folder.</summary>
public sealed record Card(string Root, IReadOnlyList<Clip> Clips)
{
    public bool HasRear => Clips.Any(c => c.Camera == Camera.Rear);
    public int EmergencyCount => Clips.Count(c => c is { Kind: ClipKind.Emergency, Camera: Camera.Front, Stream: StreamKind.Full });
}

public static class CardScanner
{
    /// <summary>True when the folder looks like a Qubo dashcam folder (it has a Rec folder with Front or Rear in it).</summary>
    public static bool LooksLikeCard(string folder)
    {
        try
        {
            var rec = System.IO.Path.Combine(folder, "Rec");
            return Directory.Exists(System.IO.Path.Combine(rec, "Front")) || Directory.Exists(System.IO.Path.Combine(rec, "Rear"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// The dashcam folder for what the user picked: the folder itself, or a folder one or two levels below it
    /// (picking E:\ or E:\QUBO finds E:\QUBO\90FA22). Null when there is none.
    /// </summary>
    public static string? Resolve(string? picked)
    {
        if (string.IsNullOrWhiteSpace(picked)) return null;
        try
        {
            if (!Directory.Exists(picked)) return null;
            if (LooksLikeCard(picked)) return picked;
            foreach (var child in SafeDirectories(picked))
            {
                if (LooksLikeCard(child)) return child;
                foreach (var grandchild in SafeDirectories(child))
                    if (LooksLikeCard(grandchild)) return grandchild;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Not readable: treated as "no card here".
        }
        return null;
    }

    /// <summary>Looks on every ready drive for a QUBO folder with a dashcam folder in it.</summary>
    public static string? Detect()
    {
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (!drive.IsReady) continue;
                var qubo = System.IO.Path.Combine(drive.RootDirectory.FullName, "QUBO");
                if (Directory.Exists(qubo) && Resolve(qubo) is { } found) return found;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // No drive list: the user chooses the folder.
        }
        return null;
    }

    public static Card Scan(string root)
    {
        var clips = new List<Clip>();
        foreach (var camera in new[] { Camera.Front, Camera.Rear })
        {
            var rec = System.IO.Path.Combine(root, "Rec", camera.ToString());
            foreach (var day in SafeDirectories(rec)) AddClips(clips, day, camera, ClipKind.Normal);
            AddClips(clips, System.IO.Path.Combine(root, "Emergency", camera.ToString()), camera, ClipKind.Emergency);
        }
        return new Card(root, clips);
    }

    private static void AddClips(List<Clip> clips, string folder, Camera folderCamera, ClipKind kind)
    {
        IEnumerable<FileInfo> files;
        try
        {
            if (!Directory.Exists(folder)) return;
            files = new DirectoryInfo(folder).EnumerateFiles("*.mp4").ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }
        foreach (var file in files)
        {
            // macOS leaves "._name" companions on cards; they are not videos.
            if (file.Name.StartsWith("._", StringComparison.Ordinal)) continue;
            if (!ClipName.TryParse(file.Name, out var camera, out var stream, out var start) || camera != folderCamera) continue;
            long size;
            try { size = file.Length; }
            catch (IOException) { continue; }
            if (size <= 0) continue;
            clips.Add(new Clip(camera, kind, stream, start, file.FullName, size));
        }
    }

    private static IEnumerable<string> SafeDirectories(string folder)
    {
        try
        {
            return Directory.Exists(folder) ? Directory.GetDirectories(folder) : Array.Empty<string>();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }
}
