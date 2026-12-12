using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using DashCamVideoPlayer.App.ViewModels;
using DashCamVideoPlayer.App.Views;
using DashCamVideoPlayer.Core;

namespace DashCamVideoPlayer.App.Services;

/// <summary>
/// Self-test used by the pipeline. It makes a small sample card with FFmpeg, opens it, plays it with VLC, switches
/// camera, shows both cameras together, goes to full screen, jumps in time, saves videos, opens every window in both colours, checks that nothing is cut off and
/// saves a picture of each. Start the app with --smoke-test &lt;folder&gt;. It never touches the user's own data.
/// </summary>
public static class SmokeTest
{
    private const double MaxHeight = 1000;
    private const int ClipSeconds = 4;

    public static async Task<int> RunAsync(MainWindow window, string dir)
    {
        var log = new StringBuilder();
        var failures = new List<string>();
        try
        {
            Directory.CreateDirectory(dir);
            if (string.Equals(Path.GetFullPath(AppState.DataDir), Path.GetFullPath(AppState.DefaultDataDir), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The self-test must not run on the user's real data folder.");
            void Expect(bool ok, string what) { if (!ok) failures.Add(what); }
            // Everything the test saves goes into its own folder, never into the user's Videos folder.
            var saveFolder = Path.Combine(dir, "saved");
            AppState.Settings = AppState.Settings with { SaveFolder = saveFolder };

            // ---- Start screen with no folder
            await Settle();
            Expect(window.StartShown, "Start: with no folder chosen the start screen should show");
            Check(window, "Start (no folder)", failures);
            Save(window, Path.Combine(dir, "01-start-no-folder.png"));

            // ---- A sample card
            var ffmpeg = FfmpegLocator.Find() ?? throw new InvalidOperationException(SaveRunner.MissingFfmpeg);
            var drive = Path.Combine(dir, "drive");
            var card = Path.Combine(drive, "QUBO", "90FA22");
            var day = new DateOnly(2026, 12, 4);
            await MakeCardAsync(ffmpeg, card, day);
            log.AppendLine("Sample card: made with FFmpeg");

            window.TryStartFolder(drive); // the folder two levels above the card
            await Settle();
            Expect(window.StartShown && window.Index is not null, "Start: the sample card was not found from the folder above it");
            Check(window, "Start (found)", failures);
            Save(window, Path.Combine(dir, "02-start-found.png"));
            window.OpenCard(card);
            await Settle();
            Expect(!window.StartShown, "Player: the player should show after the folder is known");
            var index = window.Index ?? throw new InvalidOperationException("The sample card could not be read.");
            Expect(index.Days.Count == 3 && index.Days.Count(d => d.OddDate) == 1, $"Card: expected 3 days with 1 odd date, found {index.Days.Count} and {index.Days.Count(d => d.OddDate)}");
            Expect(index.LatestDay == day, $"Card: the latest day should be {day}, it is {index.LatestDay}");

            var player = window.Player ?? throw new InvalidOperationException("VLC did not start: " + window.NoteShown);
            var engine = window.Engine!;
            var timeline = player.Day ?? throw new InvalidOperationException("No day was loaded.");
            Expect(timeline.Moments.Count == 6 && timeline.Trips.Count == 2 && timeline.Emergencies.Count == 1,
                $"Day: expected 6 clips, 2 trips and 1 emergency, found {timeline.Moments.Count}, {timeline.Trips.Count} and {timeline.Emergencies.Count}");

            // ---- Playing: the first picture, then on into the next clip by itself
            Expect(await WaitFor(() => engine.FramesShown > 0, 30), "Play: VLC showed no picture of the first clip within 30 seconds");
            Expect(!player.IsPlaying, "Play: the day should open paused on its first picture");
            player.TogglePlay();
            Expect(await WaitFor(() => player.MomentIndex >= 1, 30), "Play: the next clip did not start by itself");
            Expect(await WaitFor(() => player.MomentIndex >= 2 && player.Current!.IsEmergency, 30), "Play: the emergency clip did not play in its place");
            Expect(window.ClockShown.Contains("Emergency clip") && window.ClockShown.Contains("Trip 1"), $"Play: the clock line reads \"{window.ClockShown}\"");
            log.AppendLine($"Play: {engine.FramesShown} pictures shown; clips follow each other, the emergency clip in its place");

            // ---- Front and Rear at the same moment
            player.GoTo(timeline.Moments[1].StartUnix + 1, play: true);
            await WaitFor(() => player.MomentIndex == 1 && engine.Position > 1.2, 15);
            var before = player.NowUnix;
            var shown = engine.FramesShown;
            player.SetCamera(Camera.Rear);
            Expect(await WaitFor(() => engine.FramesShown > shown + 2, 20), "Rear: no rear picture was shown");
            Expect(Math.Abs(player.NowUnix - before) < 2.5, $"Rear: switching moved the time by {player.NowUnix - before:0.0} seconds");
            Expect(player.Camera == Camera.Rear && player.MomentIndex == 1, "Rear: the rear clip of the same minute should play");
            await Settle();
            Check(window, "Player (rear)", failures);
            Expect(window.VideoFits, "Player (rear): the video covers the timeline or has no room");
            Save(window, Path.Combine(dir, "04-player-rear.png"));

            // ---- A minute without a rear clip
            player.GoToMoment(5, play: true);
            await Settle();
            Expect(player.Note == PlayerNote.NoRear && window.NoteShown.Contains("no Rear recording"), $"Rear: a minute without a rear clip should say so, it says \"{window.NoteShown}\"");
            Save(window, Path.Combine(dir, "05-player-no-rear.png"));
            player.SetCamera(Camera.Front);
            Expect(await WaitFor(() => player.Note == PlayerNote.None && player.MomentIndex == 5, 10), "Front: switching back should keep the place");

            // ---- Go to time, trips, emergency, speed
            Expect(window.GoToTime("11:05") && player.MomentIndex == 0, "Go to time: 11:05 should open the first clip");
            Expect(window.GoToTime("1120") && player.MomentIndex == 4, "Go to time: 1120 should open the second trip");
            Expect(!window.GoToTime("25:99") && !window.GoToTime("09:00"), "Go to time: a wrong time or a time outside the day must be refused");
            Check(window, "Player (time refused)", failures);
            player.GoToMoment(0, play: false);
            player.NextEmergency();
            Expect(player.MomentIndex == 2, "Next emergency should jump to the emergency clip");
            player.NextTrip();
            Expect(player.MomentIndex == 4, "Next trip should jump to the second trip");
            player.SetRate(4);
            var position = player.NowUnix;
            player.GoToMoment(0, play: true);
            Expect(await WaitFor(() => player.MomentIndex >= 2, 20), "Speed: at 4× the clips should pass quickly");
            player.SetRate(1);
            var chosen = window.TimelineControl.TimeAt(window.TimelineControl.Bounds.Width * 0.999);
            Expect(chosen > timeline.Trips[1].StartUnix, "Timeline: the right end of the bar should be in the last trip");

            // ---- The main picture, with a video frame in it
            player.GoTo(timeline.Moments[0].StartUnix + 1, play: false);
            shown = engine.FramesShown;
            await WaitFor(() => engine.FramesShown > shown, 15);
            await Settle();
            Check(window, "Player", failures);
            Expect(window.VideoFits, "Player: the video covers the timeline or has no room");
            Save(window, Path.Combine(dir, "03-player.png"));
            var picture = window.SavePicture();
            Expect(picture is not null && File.Exists(picture) && new FileInfo(picture).Length > 1000, "Save a picture: no picture file was written");
            Expect(picture is null || Path.GetFullPath(picture).StartsWith(Path.GetFullPath(saveFolder), StringComparison.Ordinal), "Save a picture: the picture went outside the test's own folder");

            // ---- Both cameras, the sound buttons and full screen
            await BothAndFullScreen(window, dir, saveFolder, failures, log);

            // ---- Saving
            var save = new SaveWindow(index, timeline, timeline.Trips[0], SaveScope.Trip, timeline.Local(timeline.StartUnix));
            save.Show();
            await Settle();
            Check(save, "Save", failures);
            Expect(save.Scope == SaveScope.Trip && save.CanStart, "Save: it should open on this trip, ready to start. " + save.Problem);
            Save(save, Path.Combine(dir, "06-save.png"));
            save.Choose(SaveScope.Range, EmergencyMode.InPlace, SaveQuality.Full, saveFolder, "12:00", "11:00");
            Expect(!save.CanStart && save.Problem.Contains("after the start"), "Save: an end time before the start time must be refused");
            await Settle();
            Check(save, "Save (refused)", failures);
            save.Choose(SaveScope.Day, EmergencyMode.InPlace, SaveQuality.Full, saveFolder);
            var requests = save.Requests;
            Expect(requests.Count == 1 && requests[0].Jobs.Select(j => j.FileName).SequenceEqual(new[] { "2026-12-04_Front.mp4", "2026-12-04_Rear.mp4" }),
                "Save: a whole day should give one Front and one Rear file");
            save.Choose(SaveScope.Day, EmergencyMode.Separate, SaveQuality.Full, saveFolder);
            var separate = save.Requests;
            save.Choose(SaveScope.Trip, EmergencyMode.InPlace, SaveQuality.Compact, saveFolder);
            var compact = save.Requests;
            save.Close();

            var result = await window.RunSaveAsync(requests, showDone: false);
            Expect(result.Ok && result.Files.Count == 2 && result.ReportFile is not null, "Save: the day was not saved. " + result.Error);
            if (result.Ok && result.Files.Count == 2)
            {
                var front = Mp4Reader.TryRead(result.Files[0]);
                var rear = Mp4Reader.TryRead(result.Files[1]);
                Expect(front is not null && Math.Abs(front.Seconds - 6 * ClipSeconds) < 1.5, $"Save: the Front video should be {6 * ClipSeconds} seconds long, it is {front?.Seconds:0.0}");
                Expect(rear is not null && Math.Abs(rear.Seconds - 5 * ClipSeconds) < 1.5, $"Save: the Rear video should be {5 * ClipSeconds} seconds long, it is {rear?.Seconds:0.0}");
                var report = result.ReportFile is null ? "" : File.ReadAllText(result.ReportFile);
                Expect(Path.GetFileName(result.ReportFile) == "2026-12-04_report.txt" && report.Contains("footage report") && report.Contains("Camera: Rear"), "Save: the footage report is missing or incomplete");
                log.AppendLine($"Save: day joined, Front {front?.Seconds:0.0} s, Rear {rear?.Seconds:0.0} s, report written");
            }
            var second = await window.RunSaveAsync(separate, showDone: false);
            Expect(second.Ok && second.Files.Select(Path.GetFileName).SequenceEqual(new[] { "2026-12-04_Front (2).mp4", "2026-12-04_Front_Emergency.mp4", "2026-12-04_Rear (2).mp4", "2026-12-04_Rear_Emergency.mp4" }),
                "Save: separate files were not made as expected: " + string.Join(", ", second.Files.Select(Path.GetFileName)) + " " + second.Error);
            var third = await window.RunSaveAsync(compact, showDone: false);
            Expect(third.Ok && third.Files.Count == 2 && Path.GetFileName(third.Files[0]).EndsWith("_Front_Compact.mp4"), "Save: Compact quality failed. " + third.Error);
            Expect(Directory.GetFiles(saveFolder, "~saving-*").Length == 0, "Save: an unfinished file was left behind");
            Expect(Directory.GetFiles(card, "*", SearchOption.AllDirectories).Length == CardFiles, "Save: the number of files on the card changed");
            await Settle();
            Expect(!window.SavingShown, "Save: the saving bar should be gone when saving has finished");

            var done = new SaveDoneWindow(result, saveFolder);
            done.Show();
            await Settle();
            Check(done, "Saved", failures);
            Save(done, Path.Combine(dir, "07-saved.png"));
            done.Close();
            var failed = new SaveDoneWindow(new SaveResult(Array.Empty<string>(), null, "2026-12-04_Front.mp4: the clip from 11:05 could not be read.", false), saveFolder);
            failed.Show();
            await Settle();
            Check(failed, "Saving stopped", failures);
            Save(failed, Path.Combine(dir, "08-saving-stopped.png"));
            failed.Close();

            // ---- Settings, colours and text size
            var settings = new SettingsWindow(window);
            settings.Show();
            await Settle();
            Check(settings, "Settings", failures);
            Save(settings, Path.Combine(dir, "09-settings.png"));
            settings.ChooseLook("Dark", "Large");
            await Settle();
            Expect(AppState.Settings is { Theme: "Dark", TextSize: "Large" }, "Settings: Dark and Large were not taken");
            Check(settings, "Settings (dark, large)", failures);
            Save(settings, Path.Combine(dir, "10-settings-dark-large.png"));
            Check(window, "Player (dark, large)", failures);
            Expect(window.VideoFits, "Player (dark, large): the video covers the timeline or has no room");
            Save(window, Path.Combine(dir, "11-player-dark-large.png"));
            var darkDelete = window.OpenDelete(day) ?? throw new InvalidOperationException("The Delete window did not open.");
            await Settle();
            darkDelete.PickOdd();
            await Settle();
            Check(darkDelete, "Delete (dark, large)", failures);
            Save(darkDelete, Path.Combine(dir, "18-delete-dark-large.png"));
            var darkCheck = new DeleteCheckWindow(card, darkDelete.Plan, darkDelete.Options);
            darkCheck.Show();
            await Settle();
            Check(darkCheck, "Delete check (dark, large)", failures);
            Save(darkCheck, Path.Combine(dir, "19-delete-check-dark-large.png"));
            darkCheck.Close();
            darkDelete.Close();
            await Settle();
            Expect(window.DeleteWindowOpen is null, "Delete: closing the window should let a new one open");
            settings.ChooseLook("Dark", "Normal");
            await Settle();
            Save(window, Path.Combine(dir, "12-player-dark.png"));
            await VersionWindows(window, dir, "dark", failures);
            settings.ChooseLook("Light", "Normal");
            settings.Close();
            await Settle();
            Expect(AppState.Settings is { Theme: "Light", TextSize: "Normal" }, "Settings: Light and Normal were not put back");

            // ---- Info, Update or downgrade
            var info = new InfoWindow();
            info.Show();
            await Settle();
            for (var tab = 0; tab < info.TabCount; tab++)
            {
                info.SelectTab(tab);
                await Settle();
                Check(info, $"Info tab {tab + 1}", failures, limitHeight: false);
                Save(info, Path.Combine(dir, $"13-info-{tab + 1}.png"));
            }
            info.Close();
            await VersionWindows(window, dir, "light", failures);
            window.UpdateText = "Update to v9.9.9";
            await Settle();
            Expect(window.UpdateVisible, "Update: the button should show when a newer version was found");
            Check(window, "Player (update found)", failures);
            Expect(window.VideoFits, "Player (update found): the video covers the timeline or has no room");
            Save(window, Path.Combine(dir, "16-player-update-found.png"));
            window.UpdateText = null;

            // ---- Delete from card: only on the test's own sample card
            await DeleteFromCard(window, dir, card, day, saveFolder, failures, log);

            // ---- The folder goes missing
            player.TogglePlay();
            window.OpenCard(Path.Combine(dir, "no-such-folder"));
            await Settle();
            Expect(window.StartShown, "Missing folder: the start screen should show");
            Check(window, "Start (missing folder)", failures);
            Save(window, Path.Combine(dir, "17-start-missing-folder.png"));
            log.AppendLine("Windows: start, player, save, saved, settings, info, update, downgrade and delete opened and checked in both colours");
        }
        catch (Exception e)
        {
            failures.Add("Exception: " + e);
        }

        var result2 = (failures.Count == 0 ? "PASSED" : "FAILED") + Environment.NewLine + log + string.Join(Environment.NewLine, failures);
        File.WriteAllText(Path.Combine(dir, "smoke-result.txt"), result2);
        return failures.Count == 0 ? 0 : 1;
    }

    /// <summary>
    /// Both cameras together in both layouts, a minute without a rear clip, an emergency clip on both pictures,
    /// the sound buttons, every new key, and full screen with its bars and with what stays while the mouse is still.
    /// It leaves the player as it found it: front camera, paused on the first clip.
    /// </summary>
    private static async Task BothAndFullScreen(MainWindow window, string dir, string saveFolder, List<string> failures, StringBuilder log)
    {
        void Expect(bool ok, string what) { if (!ok) failures.Add(what); }
        var player = window.Player!;
        var engine = window.Engine!;
        var timeline = player.Day!;
        var before = AppState.Settings;

        // ---- Two equal halves
        Expect(window.SecondEngine is null, "Both: the second picture should not exist before Both is used");
        Expect(window.PressKey(Avalonia.Input.Key.B) && player.View == PlayerView.Both, "Both: the B key should show both cameras");
        var second = window.SecondEngine ?? throw new InvalidOperationException("Both: the second picture could not be started.");
        Expect(await WaitFor(() => second.FramesShown > 0, 30), "Both: VLC showed no rear picture within 30 seconds");
        Expect(player.SecondOpen && window.BothShown, "Both: the rear clip of the same minute should be open beside the front clip");
        await Settle();
        var (frontPane, rearPane) = window.PaneBounds;
        Expect(frontPane.X < rearPane.X && Math.Abs(frontPane.Width - rearPane.Width) < 4 && frontPane.Width > 100,
            $"Both: the halves should be equal with Front on the left; they are {frontPane} and {rearPane}");
        Check(window, "Player (both, equal halves)", failures);
        Expect(window.VideoFits, "Player (both): the video covers the timeline or has no room");
        Save(window, Path.Combine(dir, "24-both-equal-halves.png"));

        // ---- Playing: both pictures move, stay in step and go on into the emergency clip
        player.GoTo(timeline.Moments[1].StartUnix, play: true);
        var (leadShown, secondShown) = (engine.FramesShown, second.FramesShown);
        Expect(await WaitFor(() => engine.Position > 1.5 && engine.FramesShown > leadShown + 5 && second.FramesShown > secondShown + 5, 20), "Both: the two pictures did not both play");
        var apart = Math.Abs(engine.Position - second.Position);
        Expect(apart < 1.5, $"Both: the two pictures are {apart:0.0} seconds apart");
        Expect(await WaitFor(() => player.MomentIndex == 2 && player.Current!.IsEmergency && player.SecondOpen, 20), "Both: the emergency clip should play on both pictures in its place");
        secondShown = second.FramesShown;
        Expect(await WaitFor(() => second.FramesShown > secondShown + 3, 15), "Both: the rear picture of the emergency clip did not play");
        Expect(window.ClockShown.Contains("Emergency clip"), $"Both: the clock line should say Emergency clip, it reads \"{window.ClockShown}\"");
        log.AppendLine($"Both: front and rear played together, {apart:0.00} s apart, and went on into the emergency clip");

        // ---- A minute without a rear clip: the front goes on, the rear half says so
        player.GoToMoment(5, play: true);
        leadShown = engine.FramesShown;
        Expect(await WaitFor(() => engine.FramesShown > leadShown + 3, 15), "Both: the front picture should go on in a minute without a rear clip");
        await Settle();
        Expect(player.Note == PlayerNote.None && player.Second == SecondNote.NoRecording && window.SecondNoteShown.Contains("no Rear recording"),
            $"Both: the rear half should say there is no rear recording, it says \"{window.SecondNoteShown}\"");
        Check(window, "Player (both, no rear)", failures);
        Save(window, Path.Combine(dir, "25-both-no-rear.png"));

        // ---- One large, one small, and the swap
        player.GoTo(timeline.Moments[0].StartUnix + 1, play: false);
        secondShown = second.FramesShown;
        await WaitFor(() => second.FramesShown > secondShown, 15);
        Expect(window.PressKey(Avalonia.Input.Key.L) && AppState.Settings.BothLayout == BothLayout.LargeSmall, "Both: the L key should change the layout");
        await Settle();
        (frontPane, rearPane) = window.PaneBounds;
        Expect(rearPane.Width < frontPane.Width * 0.4 && rearPane.Width > 100 && rearPane.Right <= frontPane.Right && rearPane.Bottom <= frontPane.Bottom,
            $"Both: Rear should be the small picture inside the large one; they are {frontPane} and {rearPane}");
        Check(window, "Player (both, large and small)", failures);
        Save(window, Path.Combine(dir, "26-both-large-small.png"));
        Expect(window.PressKey(Avalonia.Input.Key.S) && AppState.Settings.BothFirst == Camera.Rear, "Both: the S key should swap the pictures");
        await Settle();
        (frontPane, rearPane) = window.PaneBounds;
        Expect(frontPane.Width < rearPane.Width * 0.4, $"Both: after the swap Front should be the small picture; they are {frontPane} and {rearPane}");
        Check(window, "Player (both, swapped)", failures);
        Save(window, Path.Combine(dir, "27-both-swapped.png"));
        window.SwapBoth();

        // ---- Save a picture writes one file per camera
        var picture = window.SavePicture();
        Expect(picture is not null && File.Exists(picture) && window.LastRearPicture is { } rearPicture && File.Exists(rearPicture) && rearPicture.EndsWith("_Rear.png", StringComparison.Ordinal)
            && Path.GetFullPath(rearPicture).StartsWith(Path.GetFullPath(saveFolder), StringComparison.Ordinal), "Both: Save a picture should write a Front and a Rear picture into the save folder");

        // ---- Sound: only one camera is heard, and Mute
        Expect(window.SoundCamera == Camera.Front && engine.OpenedWithSound && !second.OpenedWithSound, "Sound: with Both the front camera should be heard first, and the rear clip opened without sound");
        Expect(window.PressKey(Avalonia.Input.Key.A) && window.SoundCamera == Camera.Rear && !engine.OpenedWithSound && second.OpenedWithSound,
            "Sound: the A key should move the sound to the rear camera and take it from the front one");
        Expect(window.SoundShown == "Sound: Rear", $"Sound: the full screen button should read \"Sound: Rear\", it reads \"{window.SoundShown}\"");
        Expect(window.PressKey(Avalonia.Input.Key.M) && window.SoundCamera is null && !engine.Sound && !second.Sound && window.SoundShown == "Sound: Mute", "Sound: the M key should mute both pictures");
        window.PressKey(Avalonia.Input.Key.M);
        Expect(window.SoundCamera == Camera.Rear && second.Sound, "Sound: M again should bring the rear sound back");
        window.NextSound();
        Expect(window.SoundCamera is null, "Sound: after Rear the sound button should go to Mute");
        window.NextSound();
        Expect(window.SoundCamera == Camera.Front && engine.OpenedWithSound && !second.OpenedWithSound, "Sound: after Mute the sound button should go to Front");
        window.SetSound(Camera.Rear);
        Expect(window.SetView(PlayerView.Front) && !window.BothShown && engine.OpenedWithSound && window.SoundCamera == Camera.Front,
            "Sound: with only the front camera on screen its own sound should play, whatever was chosen for Both");
        window.SetSound(Camera.Rear);
        Expect(window.SoundCamera == Camera.Front, "Sound: with only the front camera on screen the rear sound cannot be chosen");
        Expect(window.SetView(PlayerView.Both) && window.SoundCamera == Camera.Rear && !engine.OpenedWithSound, "Sound: back in Both the rear sound that was chosen should be heard again");
        window.SetSound(Camera.Front);
        window.SetLayout(BothLayout.Halves);
        log.AppendLine("Sound: front, rear and mute are exclusive; the clip of the camera that is not heard is opened without its sound track");

        // ---- Full screen: the bars, what stays while the mouse is still, the keys, and back
        AppState.Settings = AppState.Settings with { FullScreenHideSeconds = 30, FullScreenIdle = FullScreenIdle.ClockAndLine };
        var size = window.ClientSize;
        Expect(window.PressKey(Avalonia.Input.Key.F11) && window.IsFullScreen && window.FullBarsShown, "Full screen: F11 should open it with the bars showing");
        await Task.Delay(1200);
        Check(window, "Full screen (bars)", failures, limitHeight: false);
        Expect(window.VideoFits, "Full screen: the video has no room");
        Save(window, Path.Combine(dir, "28-full-screen-bars.png"));
        window.ShowFullBars(false);
        await Settle();
        Expect(!window.FullBarsShown && window.FullIdleShown && window.FullClockShown.Length >= 8, $"Full screen: with the mouse still the small clock and the progress line should stay; the clock reads \"{window.FullClockShown}\"");
        Check(window, "Full screen (clock and line)", failures, limitHeight: false);
        Save(window, Path.Combine(dir, "29-full-screen-clock-and-line.png"));
        var playing = player.IsPlaying;
        Expect(window.PressKey(Avalonia.Input.Key.Space) && player.IsPlaying != playing, "Full screen: Space should still play and pause");
        if (player.IsPlaying) player.TogglePlay();
        window.SetLayout(BothLayout.LargeSmall);
        AppState.Settings = AppState.Settings with { FullScreenIdle = FullScreenIdle.Nothing };
        window.SettingsChanged(cardOrTrips: false);
        await Settle();
        Expect(!window.FullBarsShown && !window.FullIdleShown, "Full screen: with Nothing chosen in Settings only the video should be left");
        Check(window, "Full screen (nothing)", failures, limitHeight: false);
        Save(window, Path.Combine(dir, "30-full-screen-nothing.png"));
        window.SetLayout(BothLayout.Halves);
        AppState.Settings = AppState.Settings with { FullScreenHideSeconds = 1 };
        window.ShowFullBars(true);
        Expect(window.FullBarsShown, "Full screen: moving the mouse should bring the bars");
        Expect(await WaitFor(() => !window.FullBarsShown, 6), "Full screen: the bars should hide by themselves after the seconds set in Settings");
        Expect(window.PressKey(Avalonia.Input.Key.Escape) && !window.IsFullScreen, "Full screen: Esc should leave it");
        await WaitFor(() => window.ClientSize == size, 5);
        await Settle();
        Expect(!window.FullBarsShown && !window.FullIdleShown, "Full screen: nothing of it should be left after Esc");
        Check(window, "Player (after full screen)", failures);
        Expect(window.VideoFits, "Player (after full screen): the video covers the timeline or has no room");
        log.AppendLine("Full screen: bars, clock and progress line, nothing, auto-hide, keys and Esc");

        // ---- The same choices in Settings
        AppState.Settings = before with { SaveFolder = AppState.Settings.SaveFolder };
        window.SettingsChanged(cardOrTrips: false);
        var settings = new SettingsWindow(window);
        settings.Show();
        await Settle();
        settings.ChooseViews(PlayerView.Both, BothLayout.LargeSmall, Camera.Rear, Camera.Rear, FullScreenIdle.Nothing, 9);
        Expect(AppState.Settings is { StartView: PlayerView.Both, BothLayout: BothLayout.LargeSmall, BothFirst: Camera.Rear, SoundFrom: Camera.Rear, FullScreenIdle: FullScreenIdle.Nothing, FullScreenHideSeconds: 9 },
            "Settings: the choices for both cameras and full screen were not taken");
        if (settings.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } scroll)
        {
            scroll.Offset = new Vector(0, 300);
            await Settle();
        }
        Check(settings, "Settings (both cameras, full screen)", failures);
        Save(settings, Path.Combine(dir, "31-settings-both-full-screen.png"));
        settings.ChooseViews(PlayerView.Front, BothLayout.Halves, Camera.Front, Camera.Front, FullScreenIdle.ClockAndLine, 3);
        settings.Close();
        await Settle();
        Expect(AppState.Settings is { FirstView: PlayerView.Front, BothLayout: BothLayout.Halves, SoundFrom: Camera.Front, Sound: true }, "Settings: the choices were not put back");

        // ---- Back to one camera, as the rest of the test expects
        Expect(window.PressKey(Avalonia.Input.Key.F) && player.View == PlayerView.Front && !window.BothShown && !player.SecondOpen, "Both: the F key should go back to the front camera alone");
        player.GoTo(timeline.Moments[0].StartUnix + 1, play: false);
        leadShown = engine.FramesShown;
        await WaitFor(() => engine.FramesShown > leadShown, 15);
        await Settle();
    }

    /// <summary>
    /// The Delete window on the sample card: quick picks, the check step, a deletion with a copy first and one
    /// without, and what must still be there afterwards (emergency clips, the camera's own files, the other days).
    /// </summary>
    private static async Task DeleteFromCard(MainWindow window, string dir, string card, DateOnly day, string saveFolder, List<string> failures, StringBuilder log)
    {
        void Expect(bool ok, string what) { if (!ok) failures.Add(what); }
        int OnCard() => Directory.GetFiles(card, "*", SearchOption.AllDirectories).Length;
        var dayBefore = day.AddDays(-1);
        var odd = new DateOnly(2024, 4, 3);

        Expect(window.DeleteButtonsShown, "Delete: the header button and the day panel button should show with the player");
        Expect(OnCard() == CardFiles, $"Delete: the card should still hold {CardFiles} files before deleting, it holds {OnCard()}");
        var delete = window.OpenDelete(day) ?? throw new InvalidOperationException("The Delete window did not open.");
        await Settle();
        Expect(ReferenceEquals(window.OpenDelete(null), delete), "Delete: a second press should bring the same window forward");
        Expect(delete.List.Days.Select(d => d.Date).SequenceEqual(new[] { day, dayBefore, odd }), "Delete: the list should hold the three days, newest first");
        Expect(!delete.CanCheck && delete.SummaryShown.StartsWith("Nothing is ticked"), "Delete: with nothing ticked the way on must be closed");
        Check(delete, "Delete", failures);
        Save(delete, Path.Combine(dir, "20-delete.png"));

        // Quick picks tick rows; "older than" leaves the odd date to its own quick pick.
        delete.Today = day.AddDays(1);
        Expect(delete.PickOlderThan(1) && delete.List.IsDayTicked(dayBefore) && !delete.List.IsDayTicked(day) && !delete.List.IsDayTicked(odd),
            "Delete: Older than 1 day should tick only the day before");
        delete.PickOdd();
        Expect(delete.List.IsDayTicked(odd), "Delete: Odd dates should tick the odd day");
        var plan = delete.Plan;
        Expect(plan is { Clips: 2, Pictures: 0, Items.Count: 6 } && delete.CanCheck, $"Delete: two clips in six files should be ticked, the plan has {plan.Clips} clips in {plan.Items.Count} files");
        await Settle();
        Check(delete, "Delete (ticked)", failures);
        Save(delete, Path.Combine(dir, "21-delete-ticked.png"));

        // The check step: locked until the tick, and a copy folder on the card is refused.
        var check = new DeleteCheckWindow(card, plan, delete.Options);
        check.Show();
        await Settle();
        Expect(!check.CanDelete && check.ActionText == "Delete 2 clips", $"Delete check: the button should read \"Delete 2 clips\" and be locked, it reads \"{check.ActionText}\"");
        Expect(check.KeptShown.Contains("every emergency clip") && check.KeptShown.Contains("the camera's own files"), "Delete check: it should say what is kept");
        check.Choose(know: true, copy: true, folder: Path.Combine(card, "copy"));
        Expect(!check.CanDelete && check.Problem.Contains("on the card"), "Delete check: a copy folder on the card must be refused");
        var copyFolder = Path.Combine(dir, "before-deleting");
        check.Choose(know: true, copy: true, folder: copyFolder);
        Expect(check.CanDelete, "Delete check: with the tick and a folder on the computer the button should work. " + check.Problem);
        await Settle();
        Check(check, "Delete check", failures);
        Save(check, Path.Combine(dir, "22-delete-check.png"));
        check.Close();
        Expect(OnCard() == CardFiles, "Delete: nothing may be deleted before the check step is confirmed");

        // Deleting with a copy first.
        var first = await delete.RunDeleteAsync(copyFolder);
        await Settle();
        Expect(first is { Complete: true, Deleted.Count: 6, Copied: 6 }, $"Delete: six files should be copied and deleted, {first?.Deleted.Count} were deleted and {first?.Copied} copied");
        Expect(OnCard() == CardFiles - 6, $"Delete: the card should hold {CardFiles - 6} files, it holds {OnCard()}");
        Expect(Directory.Exists(copyFolder) && Directory.GetFiles(copyFolder, "*.mp4", SearchOption.AllDirectories).Length == 6, "Delete: the six copies are not in the copy folder");
        Expect(first?.ListFile is { } list && File.Exists(list) && Path.GetFullPath(list).StartsWith(Path.GetFullPath(saveFolder), StringComparison.Ordinal) && File.ReadAllText(list).Contains("Deleted: 6 of 6 files"),
            "Delete: the list of what was deleted is missing, incomplete or outside the test's own folder");
        Expect(delete.DoneShown && delete.DoneHeadingShown == "2 clips deleted", $"Delete: the Done step should read \"2 clips deleted\", it reads \"{delete.DoneHeadingShown}\"");
        Expect(!window.StartShown && window.Index is { Days.Count: 1 } && window.Player?.Day?.Date == day, "Delete: the player should show the remaining day again after deleting");
        Check(delete, "Delete (done)", failures);
        Save(delete, Path.Combine(dir, "23-delete-done.png"));

        // A whole day with its event pictures: the emergency clip, the timelapse picture and the camera's own files stay.
        delete.ShowList();
        delete.SetOptions(new DeleteOptions(Events: true));
        delete.TickDay(day, true);
        plan = delete.Plan;
        Expect(plan is { Clips: 5, Pictures: 2, KeptEmergencyClips: 1, Items.Count: 16 }, $"Delete: the day should give 5 clips, 2 pictures and 16 files with 1 emergency clip kept; it gives {plan.Clips}, {plan.Pictures}, {plan.Items.Count} and {plan.KeptEmergencyClips}");
        var second = await delete.RunDeleteAsync(null);
        await Settle();
        Expect(second is { Complete: true, Deleted.Count: 16, Copied: 0 }, $"Delete: sixteen files should be deleted, {second?.Deleted.Count} were. " + second?.Failures.FirstOrDefault()?.Reason);
        Expect(Directory.GetFiles(Path.Combine(card, "Emergency"), "*.mp4", SearchOption.AllDirectories).Length == 3, "Delete: the emergency clip must stay");
        Expect(Directory.GetFiles(card, "*.bin", SearchOption.AllDirectories).Length == 2, "Delete: the camera's own files must stay");
        Expect(Directory.GetFiles(Path.Combine(card, "Timelapse"), "*.jpeg", SearchOption.AllDirectories).Length == 1, "Delete: the timelapse picture must stay, its kind was not ticked");
        Expect(Directory.GetFiles(Path.Combine(card, "Event"), "*.jpeg", SearchOption.AllDirectories).Length == 0, "Delete: the event pictures should be gone");
        Expect(OnCard() == 3 + 2 + 1, $"Delete: six files should be left on the card, there are {OnCard()}");
        Expect(Directory.Exists(Path.Combine(card, "Rec", "Front", day.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture))), "Delete: folders must be left in place");
        Expect(window.Player?.Day is { Moments.Count: 1 } left && left.Moments[0].IsEmergency, "Delete: the player should show the day with only its emergency clip");
        delete.Close();
        await Settle();
        log.AppendLine("Delete: quick picks, check step, 6 files copied and deleted, then 16 deleted; emergency clip, timelapse picture and the camera's own files kept");
    }

    /// <summary>The number of files MakeCardAsync writes: the clips, then two event pictures, a timelapse picture and two files of the camera's own.</summary>
    private const int CardFiles = 6 * 2 + 5 + 3 + 3 + 2 + 1 + 2;

    /// <summary>
    /// A card like the real one, with 4-second clips: on the given day a drive of four clips (the third an emergency
    /// clip) and, 15 minutes later, a drive of two clips whose last one has no rear clip; one clip the day before;
    /// one clip with an odd date.
    /// </summary>
    private static async Task MakeCardAsync(string ffmpeg, string card, DateOnly day)
    {
        var work = Path.Combine(Path.GetDirectoryName(card)!, "make");
        Directory.CreateDirectory(work);
        var front = Path.Combine(work, "front.mp4");
        var preview = Path.Combine(work, "preview.mp4");
        var rear = Path.Combine(work, "rear.mp4");
        await RunAsync(ffmpeg, "-f", "lavfi", "-i", $"testsrc2=size=1280x960:rate=30", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=16000", "-t", ClipSeconds.ToString(CultureInfo.InvariantCulture),
            "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-g", "30", "-c:a", "aac", "-y", front);
        await RunAsync(ffmpeg, "-i", front, "-vf", "scale=640:480", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-g", "30", "-c:a", "copy", "-y", preview);
        await RunAsync(ffmpeg, "-f", "lavfi", "-i", $"smptebars=size=1280x720:rate=25", "-f", "lavfi", "-i", "sine=frequency=220:sample_rate=16000", "-t", ClipSeconds.ToString(CultureInfo.InvariantCulture),
            "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-g", "25", "-c:a", "aac", "-y", rear);

        void Minute(DateTime local, bool emergency = false, bool withRear = true)
        {
            var start = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)).ToUnixTimeSeconds();
            string Folder(string camera) => emergency
                ? Path.Combine(card, "Emergency", camera)
                : Path.Combine(card, "Rec", camera, local.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture));
            Directory.CreateDirectory(Folder("Front"));
            File.Copy(front, Path.Combine(Folder("Front"), $"H{local:HHmm}_{start}.mp4"), true);
            File.Copy(preview, Path.Combine(Folder("Front"), $".M{local:HHmm}_{start}.mp4"), true);
            if (!withRear) return;
            Directory.CreateDirectory(Folder("Rear"));
            File.Copy(rear, Path.Combine(Folder("Rear"), $"L{local:HHmm}_{start}.mp4"), true);
        }

        var first = day.ToDateTime(new TimeOnly(11, 5));
        Minute(first);
        Minute(first.AddSeconds(ClipSeconds));
        Minute(first.AddSeconds(2 * ClipSeconds), emergency: true);
        Minute(first.AddSeconds(3 * ClipSeconds));
        var second = day.ToDateTime(new TimeOnly(11, 20));
        Minute(second);
        Minute(second.AddSeconds(ClipSeconds), withRear: false);
        Minute(day.AddDays(-1).ToDateTime(new TimeOnly(17, 25)));
        Minute(new DateTime(2024, 4, 3, 21, 17, 0));

        // Pictures, and files the camera keeps for itself. The Delete window must never remove the *.bin files.
        void Small(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, new byte[2048]);
        }
        var folder = day.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture);
        var ms = new DateTimeOffset(first, TimeZoneInfo.Local.GetUtcOffset(first)).ToUnixTimeMilliseconds() + 1500;
        Small(Path.Combine(card, "Event", "Front", folder, $"EVENT_01_{ms}.jpeg"));
        Small(Path.Combine(card, "Event", "Rear", folder, $"EVENT_01_{ms}.jpeg"));
        Small(Path.Combine(card, "Event", "Front", folder, folder + "_EVENT.bin"));
        Small(Path.Combine(card, "Timelapse", "Front", folder, "DRIVE_MODE", "1", $"timelapse_{ms + 2000}.jpeg"));
        Small(Path.Combine(card, "rootTableMain.bin"));
        Directory.Delete(work, recursive: true);
    }

    private static async Task RunAsync(string program, params string[] arguments)
    {
        var info = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        info.ArgumentList.Add("-hide_banner");
        info.ArgumentList.Add("-nostdin");
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("FFmpeg could not be started.");
        var errors = process.StandardError.ReadToEndAsync();
        _ = process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new InvalidOperationException("FFmpeg could not make the sample clips: " + string.Join(" ", (await errors).Split('\n').TakeLast(4)));
    }

    private static async Task<bool> WaitFor(Func<bool> condition, int seconds)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
        {
            if (condition()) return true;
            await Task.Delay(100);
        }
        return condition();
    }

    private static IReadOnlyList<ReleaseInfo> SampleReleases()
    {
        static string Release(string version, string published, bool portable = true)
        {
            static string Asset(string version, string name) =>
                $$"""{"name":"{{name}}","browser_download_url":"https://github.com/krishnabhunia/dash_cam_video_player/releases/download/v{{version}}/{{name}}"}""";
            var assets = new List<string> { Asset(version, $"DashCamVideoPlayer_{version}_setup.exe"), Asset(version, UpdateFeed.ChecksumsAssetName) };
            if (portable) assets.Add(Asset(version, $"DashCamVideoPlayer_{version}_portable.exe"));
            var beta = version.Contains("-beta") ? "true" : "false";
            return $$"""{"tag_name":"v{{version}}","prerelease":{{beta}},"draft":false,"body":"- Sample notes for {{version}}.","published_at":"{{published}}","assets":[{{string.Join(",", assets)}}]}""";
        }
        return UpdateFeed.Parse("[" + string.Join(",",
            Release("1.4.0", "2026-12-02T14:13:48Z"), Release("1.4.0-beta002", "2026-11-26T06:10:41Z"), Release("1.4.0-beta001", "2026-11-26T05:59:13Z"),
            Release("1.3.0", "2026-11-25T16:48:15Z"), Release("1.3.0-beta002", "2026-11-24T17:15:25Z"), Release("1.3.0-beta001", "2026-11-24T17:06:43Z"),
            Release("1.2.0", "2026-11-10T16:14:55Z"), Release("1.2.0-beta001", "2026-11-10T15:28:50Z"), Release("1.1.0", "2026-11-10T13:40:51Z"),
            Release("1.1.0-beta003", "2026-11-10T13:31:24Z"), Release("1.0.0", "2026-11-10T10:35:55Z"),
            // No portable file: listed, but it cannot be chosen by the portable app.
            Release("1.0.0-beta001", "2026-11-10T10:06:36Z", portable: false)) + "]");
    }

    /// <summary>
    /// The Update or downgrade window: one window, one list, two pipelines. Newest first: the newer versions on top,
    /// the current version in its place (light yellow), the older ones below, and three filters (All, Release, Beta).
    /// </summary>
    private static async Task VersionWindows(MainWindow window, string dir, string colours, List<string> failures)
    {
        var releases = SampleReleases();
        AppVersion.TryParse("1.3.0", out var installed);
        var first = colours == "dark";

        var versions = new VersionsWindow(window, releases, installed, installedCopy: false);
        var opened = new List<string>();
        versions.PageOpener = opened.Add;
        versions.Show();
        await Settle();
        var name = "Update or downgrade " + colours;
        Check(versions, name, failures);
        var v = versions.ViewModel;
        bool Newer(VersionRowVm r) => r.Choice is { } c && c.Release.Version.CompareTo(installed) > 0;
        double Top(Control c) => c.TranslatePoint(new Point(0, 0), versions)?.Y ?? -1;
        double Left(Control c) => c.TranslatePoint(new Point(0, 0), versions)?.X ?? -1;
        List<Border> Lines() => versions.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("vrow")).ToList();
        if (!v.Filters.Select(f => f.Label).SequenceEqual(new[] { "All", "Release", "Beta" }))
            failures.Add($"{name}: the filters are {string.Join(", ", v.Filters.Select(f => f.Label))}");
        if (!v.Filters.Select(f => f.Count).SequenceEqual(new[] { 11, 4, 7 }))
            failures.Add($"{name}: the filter counts are {string.Join(", ", v.Filters.Select(f => f.Count))}, expected 11, 4, 7");
        if (v.NewerRows.Count != 3 || !v.NewerRows.All(Newer) || v.NewerRows.Any(r => r.Tag != "New" || !r.IsNew))
            failures.Add($"{name}: above the current version there must be only the 3 newer versions, tagged New: {string.Join(", ", v.NewerRows.Select(r => r.Tag + " " + r.Version))}");
        if (v.OlderRows.Count != 8 || v.OlderRows.Any(Newer) || v.OlderRows.Any(r => r.Tag != "Old" || !r.IsOlder))
            failures.Add($"{name}: below the current version there must be only the 8 older versions, tagged Old: {string.Join(", ", v.OlderRows.Select(r => r.Tag + " " + r.Version))}");
        if (v.Selected?.Version != "v1.4.0" || v.ActionText != "Update to v1.4.0" || !v.CanAct || v.IsDowngrade)
            failures.Add($"{name}: the latest release should be selected, the button reads \"{v.ActionText}\"");
        if (v.NewerRows.Count(r => r.Latest) != 1 || !v.NewerRows[0].Latest || v.OlderRows.Any(r => r.Latest) || v.CurrentRow.Latest)
            failures.Add($"{name}: only the newest release is the latest one");

        // ONE list, newest first: new versions on top, the current version in its place, old versions below.
        var lines = Lines();
        var expected = new[] { "v1.4.0", "v1.4.0-beta002", "v1.4.0-beta001", "v1.3.0", "v1.3.0-beta002", "v1.3.0-beta001", "v1.2.0", "v1.2.0-beta001", "v1.1.0", "v1.1.0-beta003", "v1.0.0", "v1.0.0-beta001" };
        var onScreen = lines.OrderBy(Top).Select(b => (b.DataContext as VersionRowVm)?.Version ?? "?").ToArray();
        if (!onScreen.SequenceEqual(expected) || !v.Rows.Select(r => r.Version).SequenceEqual(expected))
            failures.Add($"{name}: the list must be one list, newest first; it shows {string.Join(", ", onScreen)}");
        if (v.CurrentRow is not { IsCurrent: true, Tag: "Current", Version: "v1.3.0", Channel: "Release", Choice: null })
            failures.Add($"{name}: the current version's line should read Current, v1.3.0, Release; it reads {v.CurrentRow.Tag}, {v.CurrentRow.Version}, {v.CurrentRow.Channel}");
        // Nothing folds, and there are no headings and no separate card for the current version.
        if (versions.FindControl<Control>("NewerHead") is not null || versions.FindControl<Control>("OlderHead") is not null || versions.FindControl<Control>("CurrentCard") is not null)
            failures.Add($"{name}: a heading or the separate current-version card is still there");

        // Two tags on every line: New / Current / Old, then Release / Beta.
        foreach (var line in lines)
        {
            if (line.DataContext is not VersionRowVm row) continue;
            var tags = line.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("tag") && b.IsEffectivelyVisible)
                .SelectMany(b => b.GetVisualDescendants().OfType<TextBlock>()).Select(t => t.Text ?? "").ToList();
            if (tags.Count < 2 || tags[0] != row.Tag || tags[1] != row.Channel || (row.Latest && !tags.Contains("Latest")))
                failures.Add($"{name}: the tags of {row.Version} read \"{string.Join(", ", tags)}\", expected {row.Tag}, {row.Channel}");
        }

        // The current version is light yellow; no other line is.
        static bool Yellow(Border b) => b.Background is ISolidColorBrush { Color: var c } && c.R > c.B + 30 && c.G > c.B + 20;
        if (lines.SingleOrDefault(b => b.DataContext is VersionRowVm { IsCurrent: true }) is not { } currentLine || !Yellow(currentLine)
            || !Equals(currentLine.Background, versions.FindResource("Pg.CurrentBg")))
            failures.Add($"{name}: the current version's line is not light yellow");
        if (lines.Any(b => b.DataContext is VersionRowVm { IsCurrent: false } && Equals(b.Background, versions.FindResource("Pg.CurrentBg"))))
            failures.Add($"{name}: a line other than the current version is yellow");

        // Small lines, the same text size: a line is 36 high.
        var plain = lines.Where(b => b.DataContext is VersionRowVm { HasNote: false }).ToList();
        if (plain.Count == 0 || plain.Any(b => b.Bounds.Height < 35.5 || b.Bounds.Height > 40))
            failures.Add($"{name}: a line should be 36 high, the lines are {string.Join(", ", plain.Select(b => b.Bounds.Height.ToString("0")).Distinct())}");
        if (lines.SelectMany(b => b.GetVisualDescendants().OfType<TextBlock>()).FirstOrDefault(t => t.Text == "v1.4.0") is not { FontSize: 15 })
            failures.Add($"{name}: the version text is no longer 15");
        Save(versions, Path.Combine(dir, $"14-versions-{colours}.png"));

        // "What's changed" is one common button at the bottom left; it opens the notes of the selected line.
        var changes = versions.FindControl<Button>("ChangesButton");
        var action = versions.FindControl<Button>("ActionButton");
        if (changes is not { IsEffectivelyVisible: true } || action is null || Left(changes) > 40 || Left(changes) >= Left(action)
            || Top(changes) < versions.ClientSize.Height - 80)
            failures.Add($"{name}: \"What's changed\" should be one button at the bottom left");
        if (lines.Any(b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "What's changed")))
            failures.Add($"{name}: a line still has its own \"What's changed\"");
        if (versions.GetVisualDescendants().OfType<TextBlock>().Count(t => t.Text == "What's changed" && t.IsEffectivelyVisible) != 1)
            failures.Add($"{name}: \"What's changed\" should be shown exactly once");
        foreach (var row in v.Rows.ToList())
        {
            opened.Clear();
            row.SelectCommand.Execute(null);
            v.PageCommand.Execute(null);
            if (v.Selected != row || v.SelectedVersion != row.Version || opened.Count != 1 || !opened[0].StartsWith("https://github.com/")
                || !opened[0].EndsWith("/releases/tag/" + row.Version))
                failures.Add($"{name}: with {row.Version} selected, \"What's changed\" opens \"{string.Join(", ", opened)}\"");
        }
        if (v.Rows.Count(r => r.IsSelected) != 1) failures.Add($"{name}: more than one line is selected");

        // The current version's line can be selected for its notes; the main button is then off and says so.
        v.CurrentRow.SelectCommand.Execute(null);
        await Settle();
        Check(versions, name + " (the current version chosen)", failures);
        if (v.Selected != v.CurrentRow || v.CanAct || v.ActionText != "Current version" || !v.CanOpenPage || !v.StatusText.StartsWith("This is the version you have now"))
            failures.Add($"{name}: with the current version chosen the button should read \"Current version\" and be off; it reads \"{v.ActionText}\"");
        if (action is not { IsEffectivelyEnabled: false }) failures.Add($"{name}: the main button is not off for the current version");
        if (Lines().SingleOrDefault(b => b.DataContext is VersionRowVm { IsCurrent: true }) is not { } chosenLine || !Yellow(chosenLine))
            failures.Add($"{name}: the current version's line lost its yellow when chosen");
        if (first) Save(versions, Path.Combine(dir, "15-versions-current.png"));

        // A version this copy cannot install: its notes can be read, it cannot be installed.
        var blocked = v.OlderRows.Single(r => r.IsOff);
        blocked.SelectCommand.Execute(null);
        if (v.Selected != blocked || v.CanAct || v.ActionText != "Not available" || !v.CanOpenPage || !v.StatusText.Contains("no portable file"))
            failures.Add($"{name}: a version that cannot be installed should read \"Not available\"; it reads \"{v.ActionText}\"");

        // An older version: the same button becomes "Downgrade to", in the second colour.
        v.OlderRows.First(r => r.Version == "v1.2.0").SelectCommand.Execute(null);
        await Settle();
        Check(versions, name + " (an older version chosen)", failures);
        if (v.Selected?.Version != "v1.2.0" || v.ActionText != "Downgrade to v1.2.0" || !v.IsDowngrade || !v.CanAct || !v.StatusText.Contains("always asks"))
            failures.Add($"{name}: an older version should read \"Downgrade to v1.2.0\", the button reads \"{v.ActionText}\"");
        if (v.Rows.Count(r => r.IsSelected) != 1) failures.Add($"{name}: more than one line is selected");
        if (first) Save(versions, Path.Combine(dir, "15-versions-downgrade.png"));

        // The three filters work on the whole list; the current version stays in its place.
        v.SelectFilter(2);
        await Settle();
        Check(versions, name + " (Beta)", failures);
        if (v.NewerRows.Count != 2 || v.OlderRows.Count != 5 || v.NewerRows.Concat(v.OlderRows).Any(r => !r.IsBeta) || v.ActionText != "Update to v1.4.0-beta002")
            failures.Add($"{name}: Beta shows {string.Join(", ", v.NewerRows.Concat(v.OlderRows).Select(r => r.Version))} and the button reads \"{v.ActionText}\"");
        var betaLines = Lines().OrderBy(Top).Select(b => (b.DataContext as VersionRowVm)?.Version ?? "?").ToArray();
        if (betaLines.Length != 8 || betaLines[2] != "v1.3.0") failures.Add($"{name}: under Beta the current version should stay in its place: {string.Join(", ", betaLines)}");
        if (first) Save(versions, Path.Combine(dir, "15-versions-beta.png"));
        v.SelectFilter(1);
        await Settle();
        if (v.NewerRows.Count != 1 || v.OlderRows.Count != 3 || v.NewerRows.Concat(v.OlderRows).Any(r => r.IsBeta) || v.ActionText != "Update to v1.4.0")
            failures.Add($"{name}: Release shows {string.Join(", ", v.NewerRows.Concat(v.OlderRows).Select(r => r.Version))}");
        // A filter does not move the selection off the current version.
        v.CurrentRow.SelectCommand.Execute(null);
        v.SelectFilter(0);
        await Settle();
        if (v.Selected != v.CurrentRow || v.Rows.Count() != 12) failures.Add($"{name}: changing the filter moved the selection off the current version");
        v.NewerRows[0].SelectCommand.Execute(null);

        // While it runs, the steps take the place of the list: four for an update, five (backup first) for a downgrade.
        v.Start(v.Selected!.Choice!);
        v.Advance(InstallStep.Verify);
        await Settle();
        Check(versions, name + " (update steps)", failures);
        if (v.ShowList || v.CanAct || v.CanOpenPage || v.IsDowngrade || v.Steps.Count != 4 || !v.Steps[0].IsDone || !v.Steps[1].IsNow || v.Steps[2].IsDone)
            failures.Add($"{name}: the steps are not shown as download done, check running");
        if (first) Save(versions, Path.Combine(dir, "15-versions-update-steps.png"));
        v.Advance(InstallStep.Install);
        if (v.CanCancel) failures.Add($"{name}: Cancel is still offered while the files are being replaced");
        v.Stop();
        v.Start(v.OlderRows.First(r => r.Version == "v1.2.0").Choice!);
        v.Advance(InstallStep.Download);
        await Settle();
        Check(versions, name + " (downgrade steps)", failures);
        if (!v.IsDowngrade || v.Steps.Count != 5 || v.Steps[0].Step != InstallStep.Backup || !v.Steps[0].IsDone || !v.Steps[1].IsNow)
            failures.Add($"{name}: the downgrade steps should start with the backup, then the download");
        if (first) Save(versions, Path.Combine(dir, "15-versions-downgrade-steps.png"));
        v.Stop();

        // Nothing newer: the list says so above the current version, which is the selected line; the older versions stay.
        v.Load(releases.Where(r => r.Version.CompareTo(installed) <= 0));
        await Settle();
        Check(versions, name + " (up to date)", failures);
        if (!v.ShowNewerEmpty || !v.NewerEmptyText.Contains("up to date") || v.CanAct || v.Selected != v.CurrentRow || v.ActionText != "Current version" || v.OlderRows.Count != 8)
            failures.Add($"{name}: with nothing newer the window should say it is up to date and select the current version: \"{v.NewerEmptyText}\", \"{v.ActionText}\"");
        if (first) Save(versions, Path.Combine(dir, "15-versions-up-to-date.png"));

        // Nothing at all (a build GitHub does not list): only the current version's line, and no notes to open.
        v.Load(Array.Empty<ReleaseInfo>());
        await Settle();
        Check(versions, name + " (no versions)", failures);
        if (!v.ShowNewerEmpty || !v.ShowOlderEmpty || v.CanAct || v.CanOpenPage || v.Rows.Count() != 1 || changes is not { IsEffectivelyEnabled: false })
            failures.Add($"{name}: with no versions the window should offer nothing");
        versions.Close();
        await Settle();
    }

    private static Task Settle() => Task.Delay(350);

    /// <summary>Fails when a control sticks out of the window or got less room than it needs. Returns the window height.</summary>
    private static double Check(Window window, string name, List<string> failures, bool limitHeight = true)
    {
        var size = window.ClientSize;
        // The limit is for the size a window opens with; a window the user made larger may be higher.
        if (limitHeight && size.Height > MaxHeight) failures.Add($"{name}: the window is {size.Height:0} high, more than {MaxHeight:0}");
        foreach (var control in window.GetVisualDescendants().OfType<Control>())
        {
            if (control is not (TextBlock or Button or ToggleSwitch or Slider or ProgressBar or CheckBox or RadioButton)) continue;
            if (!control.IsEffectivelyVisible || control.Bounds.Width <= 0) continue;
            if (control.FindAncestorOfType<ScrollViewer>() is not null) continue; // scrolls, so it may be off screen
            var origin = control.TranslatePoint(new Point(0, 0), window);
            if (origin is not { } p) continue;
            var what = $"{name}: {control.GetType().Name} \"{Describe(control)}\"";
            if (p.X < -0.5 || p.Y < -0.5 || p.X + control.Bounds.Width > size.Width + 0.5 || p.Y + control.Bounds.Height > size.Height + 0.5)
                failures.Add($"{what} is outside the window");
            if (control is TextBlock && Overflows(control) is { } holder)
                failures.Add($"{what} runs past the edge of its {holder}");
            var needed = control.DesiredSize.Width - control.Margin.Left - control.Margin.Right;
            if (control is TextBlock { TextWrapping: Avalonia.Media.TextWrapping.NoWrap } tb && tb.TextTrimming == Avalonia.Media.TextTrimming.None && needed > control.Bounds.Width + 1)
                failures.Add($"{what} is cut off (needs {needed:0}, has {control.Bounds.Width:0})");
        }
        return size.Height;
    }

    /// <summary>The first container whose edge the control crosses by more than a few pixels, or null.</summary>
    private static string? Overflows(Control control)
    {
        const double tolerance = 4; // chip rows use a small negative margin on purpose
        foreach (var ancestor in control.GetVisualAncestors().OfType<Control>())
        {
            if (ancestor is Window) break;
            if (control.TranslatePoint(new Point(0, 0), ancestor) is not { } p) continue;
            if (p.X < -tolerance || p.Y < -tolerance
                || p.X + control.Bounds.Width > ancestor.Bounds.Width + tolerance
                || p.Y + control.Bounds.Height > ancestor.Bounds.Height + tolerance)
                return ancestor.GetType().Name;
        }
        return null;
    }

    private static string Describe(Control control) => control switch
    {
        TextBlock t => t.Text ?? "",
        ContentControl { Content: string s } => s,
        _ => control.Name ?? "",
    };

    private static void Save(Window window, string path)
    {
        var size = window.ClientSize;
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)(size.Width * 2), (int)(size.Height * 2)), new Vector(192, 192));
        bitmap.Render(window);
        bitmap.Save(path, PngBitmapEncoderOptions.Default);
    }
}
