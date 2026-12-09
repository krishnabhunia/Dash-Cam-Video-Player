using System.Runtime.InteropServices;
using System.Text;

namespace DashCamVideoPlayer.App.Services;

public sealed record InfoRow(string Name, string Value);

/// <summary>One line of a simple document: "# heading", "## heading", "- bullet" or plain text.</summary>
public sealed record DocLine(string Text, bool IsH1, bool IsH2, bool IsBullet)
{
    public static IReadOnlyList<DocLine> Parse(string markdown)
    {
        var lines = new List<DocLine>();
        foreach (var raw in markdown.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var clean = line.Replace("**", "").Replace("`", "");
            if (line.StartsWith("## ")) lines.Add(new DocLine(clean[3..], false, true, false));
            else if (line.StartsWith("# ")) lines.Add(new DocLine(clean[2..], true, false, false));
            else if (line.StartsWith("- ")) lines.Add(new DocLine(clean[2..], false, false, true));
            else lines.Add(new DocLine(clean, false, false, false));
        }
        return lines;
    }
}

public static class InfoContent
{
    public static IReadOnlyList<InfoRow> BuildRows()
    {
        string Or(string value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;
        return new[]
        {
            new InfoRow("Version", BuildInfo.VersionText),
            new InfoRow("Channel", BuildInfo.Channel),
            new InfoRow("Release tag", Or(BuildInfo.ReleaseTag, "none (local build)")),
            new InfoRow("Built (UTC)", Or(BuildInfo.BuildTimeUtc, "not recorded")),
            new InfoRow("Commit", Or(BuildInfo.SourceCommit, "not recorded")),
            new InfoRow("Pull request", string.IsNullOrWhiteSpace(BuildInfo.SourcePr) ? "none (built from main)" : "#" + BuildInfo.SourcePr),
            new InfoRow("Install type", BuildInfo.InstallKind),
            new InfoRow("Program file", BuildInfo.ExePath),
            new InfoRow("Settings file", AppState.SettingsPath),
            new InfoRow("Dashcam folder", AppState.Settings.CardFolder ?? "not chosen yet"),
            new InfoRow("Saved videos", SaveRunner.FolderFor(AppState.Settings)),
            new InfoRow("Lists of deleted files", Views.DeleteWindow.ListFolder),
            new InfoRow("Colours", AppState.Settings.Theme),
            new InfoRow("System", RuntimeInformation.OSDescription + " · " + RuntimeInformation.OSArchitecture),
            new InfoRow("Runtime", RuntimeInformation.FrameworkDescription),
        };
    }

    public static string AsText(IEnumerable<InfoRow> rows)
    {
        var sb = new StringBuilder("Dash Cam Video Player\n");
        foreach (var r in rows) sb.Append(r.Name).Append(": ").Append(r.Value).Append('\n');
        return sb.ToString();
    }

    public const string UnderTheHood = """
        # Under the hood
        ## How the card is read
        - The app looks for the Rec and Emergency folders, each with Front and Rear inside.
        - A clip's name holds its camera and its start: H is front, .M is the small front preview, L is rear, and the number after the underscore is the start time.
        - That start time, not the file date, puts the clips in order. File dates on the card can be hours off.
        - Emergency clips are the missing minutes of a drive that the camera moved to another folder. They are put back in their place.
        - A break of the number of minutes set in Settings starts a new trip.
        - Days far older than the rest were recorded before the camera clock was set. They are odd dates.
        ## How clips are played
        - VLC plays one clip at a time and the app starts the next one when it ends.
        - Front and Rear clips of the same minute carry the same start time, so switching keeps the moment.
        - Each clip's own index lists the time of every frame. A pause of more than half a second between two frames means the camera skipped frames there.
        ## How both cameras play together
        - Both starts a second player for the rear clip of the same minute. The front clip leads: when it ends, the next minute starts on both.
        - A few times a second the two places are compared. When the rear picture has drifted, it is put back at the front picture's place.
        - Only one of the two clips is opened with its sound track, so two sounds can never play together.
        - Two pictures at once are heavier for the computer. If they stutter, choose Preview under Picture, or watch one camera.
        ## How videos are saved
        - FFmpeg joins the clips without changing the picture (Full and Preview), or makes a smaller 1080p picture (Compact).
        - The video is written under a temporary name and gets its real name only when it is complete.
        - The footage report is read from the clips' indexes; no video is decoded for it.
        ## How deleting works
        - Only the Delete from card window deletes, and only after its check step.
        - It deletes clips and pictures it knows by name, in the Rec, Emergency, Event, Parking and Timelapse folders. The camera's own files and all folders stay.
        - Emergency clips are left out unless you tick them.
        - With "copy first", a file is deleted only after its copy on the computer has the same size.
        - There is no Recycle Bin on a memory card: a deleted file is gone.
        ## What the app never does
        - Playing and saving never write to, rename or delete anything in the dashcam folder.
        - It sends nothing anywhere. The only network use is looking for and downloading new versions from GitHub.
        ## Third-party parts
        - VLC (libVLC) by VideoLAN, under the LGPL.
        - FFmpeg, under the GPL. Its source is at ffmpeg.org.
        - Avalonia, under the MIT licence.
        """;
}
