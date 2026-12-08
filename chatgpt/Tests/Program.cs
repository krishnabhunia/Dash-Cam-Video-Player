using Qubo;

static void Check(bool condition, string failure)
{
    if (!condition) throw new Exception(failure);
}
var date = new DateOnly(2026, 11, 29);
var midnight = Timeline.Midnight(date);
Check(DateTimeOffset.FromUnixTimeMilliseconds(midnight).UtcDateTime.Hour == 18, "IST midnight");
Check(Timeline.DateAt(midnight - 1) == date.AddDays(-1), "midnight rollover");
var root = Path.Combine(Path.GetTempPath(), "qubo-tests");
string Source(string name) => Path.Combine(root, "Front", name);
var named = Timeline.Identify(Source("H2000_1795946400.mp4"));
Check(named == ("front", 1795946400000L), "epoch and camera");
Check(Timeline.Identify(Source(".M2000_1795946400.mp4")) == null, "preview excluded");
Check(Timeline.Identify(Path.Combine(root, "preview", "H2000_1795946400.mp4")) == null, "preview folder excluded");
Clip C(string name, long a, long b, string cam = "front") => new(name, cam, midnight+a, midnight+b, true);
var clips = new[] {C("one", -4000, 5000), C("two", 4000, 13000), C("duplicate", 4000, 12000), C("rear", 8000, 14000, "rear"), C("later", 15000, 18000), C("late", 86399000, 86402000)};
var plan = Timeline.Day(clips, date);
var expected = new (long, long, string?, string?)[] {(0,4000,"one",null), (4000,8000,"two",null), (8000,13000,"two","rear"),
    (13000,14000,null,"rear"), (15000,18000,"later",null), (86399000,86400000,"late",null)};
Check(plan.Select(p => (p.StartMs-midnight,p.EndMs-midnight,p.Front?.Path,p.Rear?.Path)).SequenceEqual(expected), "paired coverage, deduplication, gaps and midnight boundaries");
Check(Timeline.Dates(clips).Length == 3, "all overlapping dates");
Check(plan.Where(p => p.Has("both")).Sum(p => p.EndMs-p.StartMs) == 18000, "paired view counts overlap once");
Check(plan.Where(p => p.Has("front")).Sum(p => p.EndMs-p.StartMs) == 17000, "single camera skips missing periods");
Check(Timeline.Day(clips, date.AddDays(1)).Single().EndMs == midnight + 86402000, "next day contains only remaining footage");
if (OperatingSystem.IsWindows()) DestinationPaths.Run();
Console.WriteLine("Timeline tests passed.");
if (args is ["--card-check", var folder, var selectedDate, var ffmpeg, var ffprobe])
    await CardCheck.Run(folder, DateOnly.ParseExact(selectedDate, "yyyy-MM-dd"), ffmpeg, ffprobe);
if (args is ["--full-day-check", var card, var localDate, var encoder, var probe])
    await CardCheck.Run(card, DateOnly.ParseExact(localDate, "yyyy-MM-dd"), encoder, probe, fullDay:true);
