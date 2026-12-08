using System.Globalization;
using System.Text.RegularExpressions;

namespace Qubo;

public sealed record Clip(string Path, string Camera, long StartMs, long EndMs, bool HasAudio);
public sealed record SpanPart(long StartMs, long EndMs, Clip? Front, Clip? Rear)
{
    public bool Has(string layout) => layout switch {
        "front" => Front != null, "rear" => Rear != null, "both" => Front != null || Rear != null, _ => false
    };
}

public static partial class Timeline
{
    public static readonly TimeSpan IndiaOffset = TimeSpan.FromMinutes(330);

    [GeneratedRegex(@"_(?<epoch>\d{10})(?:\D|$)", RegexOptions.CultureInvariant)]
    private static partial Regex Epoch();

    public static (string Camera, long StartMs)? Identify(string path)
    {
        var file = Path.GetFileName(path);
        if (file.Length < 2 || file[0] == '.' || !file.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) return null;
        var dirs = (Path.GetDirectoryName(path) ?? "").Split(new[] {'/', '\\'}, StringSplitOptions.RemoveEmptyEntries);
        if (dirs.Any(d => d.Equals("Preview", StringComparison.OrdinalIgnoreCase) || d.Equals("Thumbnails", StringComparison.OrdinalIgnoreCase))) return null;
        var front = dirs.Contains("Front", StringComparer.OrdinalIgnoreCase);
        var rear = dirs.Contains("Rear", StringComparer.OrdinalIgnoreCase);
        var camera = front && !rear ? "front" : rear && !front ? "rear" : char.ToUpperInvariant(file[0]) switch {'H' => "front", 'L' => "rear", _ => null};
        var match = Epoch().Match(file);
        return camera != null && match.Success && long.TryParse(match.Groups["epoch"].Value, out var epoch)
            ? (camera, epoch * 1000) : null;
    }

    public static DateOnly DateAt(long ms) => DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeMilliseconds(ms).ToOffset(IndiaOffset).DateTime);
    public static long Midnight(DateOnly date) => new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), IndiaOffset).ToUnixTimeMilliseconds();

    public static string[] Dates(IEnumerable<Clip> clips) => clips
        .Where(c => c.EndMs > c.StartMs)
        .SelectMany(c => new[] { DateAt(c.StartMs), DateAt(c.EndMs - 1) })
        .Distinct().OrderDescending().Select(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).ToArray();

    // Sweep only the selected day. Overlapping copies occupy one point on the clock.
    public static List<SpanPart> Day(IEnumerable<Clip> library, DateOnly day)
    {
        long begin = Midnight(day), end = begin + 86_400_000;
        var changes = library.Where(c => c.StartMs < end && c.EndMs > begin && c.EndMs > c.StartMs)
            .SelectMany(c => new[] { (Time: Math.Max(begin, c.StartMs), Add: true, Clip: c), (Time: Math.Min(end, c.EndMs), Add: false, Clip: c) })
            .OrderBy(e => e.Time).GroupBy(e => e.Time);
        var active = new HashSet<Clip>();
        var parts = new List<SpanPart>();
        long last = begin;
        foreach (var group in changes) {
            if (last < group.Key && active.Count > 0) {
                var ordered = active.OrderByDescending(c => c.StartMs).ThenByDescending(c => c.EndMs).ThenBy(c => c.Path, StringComparer.OrdinalIgnoreCase);
                var front = ordered.FirstOrDefault(c => c.Camera == "front");
                var rear = ordered.FirstOrDefault(c => c.Camera == "rear");
                if (parts.Count > 0 && parts[^1].EndMs == last && parts[^1].Front == front && parts[^1].Rear == rear)
                    parts[^1] = parts[^1] with { EndMs = group.Key };
                else parts.Add(new(last, group.Key, front, rear));
            }
            foreach (var e in group.Where(e => !e.Add)) active.Remove(e.Clip);
            foreach (var e in group.Where(e => e.Add)) active.Add(e.Clip);
            last = group.Key;
        }
        return parts;
    }
}
