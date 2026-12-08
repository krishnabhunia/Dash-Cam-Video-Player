using DashCamVideoPlayer.Core;
using Xunit;

namespace DashCamVideoPlayer.Core.Tests;

/// <summary>Front and rear together: the front clip leads and a second engine plays the rear clip of the same minute.</summary>
public class BothCamerasTests
{
    private static (PlayerController Player, FakeEngine Lead, FakeEngine Second, DayTimeline Day) Loaded(SampleCard sample, PlayerView view = PlayerView.Both, bool play = true)
    {
        var lead = new FakeEngine();
        var second = new FakeEngine();
        var player = new PlayerController(lead, () => second);
        var day = sample.Day();
        player.Load(day, view, StreamKind.Full, play);
        return (player, lead, second, day);
    }

    [Fact]
    public void Both_plays_the_front_and_the_rear_clip_of_the_same_minute()
    {
        using var sample = SampleCard.Typical();
        var (player, lead, second, day) = Loaded(sample);

        Assert.Equal(PlayerView.Both, player.View);
        Assert.Equal(Camera.Front, player.Camera);
        Assert.Equal(day.Moments[0].Front!.Path, lead.Path);
        Assert.Equal(day.Moments[0].Rear!.Path, second.Path);
        Assert.True(lead.Playing && second.Playing && player.SecondOpen);
        Assert.Equal(SecondNote.None, player.Second);
    }

    [Fact]
    public void The_front_clip_leads_and_the_next_minute_starts_on_both()
    {
        using var sample = SampleCard.Typical();
        var (player, lead, second, day) = Loaded(sample);

        second.End(); // the rear clip is a little shorter: nothing moves until the front clip ends
        Assert.Equal(0, player.MomentIndex);
        lead.End();
        Assert.Equal(1, player.MomentIndex);
        Assert.Equal(day.Moments[1].Front!.Path, lead.Path);
        Assert.Equal(day.Moments[1].Rear!.Path, second.Path);
    }

    [Fact]
    public void Emergency_clips_play_on_both_cameras_too()
    {
        using var sample = SampleCard.Typical();
        var (player, lead, second, _) = Loaded(sample);

        player.NextEmergency();
        Assert.True(player.Current!.IsEmergency);
        Assert.Contains(Path.Combine("Emergency", "Front"), lead.Path);
        Assert.Contains(Path.Combine("Emergency", "Rear"), second.Path);
    }

    [Fact]
    public void A_minute_without_a_rear_clip_says_so_and_the_front_goes_on()
    {
        using var sample = SampleCard.Typical();
        var (player, lead, second, day) = Loaded(sample);

        player.GoToMoment(6);
        Assert.Equal(day.Moments[6].Front!.Path, lead.Path);
        Assert.True(lead.Playing && player.IsPlaying);
        Assert.False(player.SecondOpen);
        Assert.True(second.Stopped);
        Assert.Equal(SecondNote.NoRecording, player.Second);
        Assert.Equal(PlayerNote.None, player.Note);

        player.GoToMoment(5);
        Assert.Equal(SecondNote.None, player.Second);
        Assert.Equal(day.Moments[5].Rear!.Path, second.Path);
    }

    [Fact]
    public void Pause_play_speed_and_jumps_reach_both_pictures()
    {
        using var sample = SampleCard.Typical();
        var (player, lead, second, day) = Loaded(sample);

        player.TogglePlay();
        Assert.False(lead.Playing || second.Playing);
        player.TogglePlay();
        Assert.True(lead.Playing && second.Playing);
        player.SetRate(4);
        Assert.Equal((4, 4), (lead.Rate, second.Rate));

        player.GoTo(day.Moments[1].StartUnix + 20);
        Assert.Equal(1, player.MomentIndex);
        Assert.Equal((20, 20), (lead.Position, second.Position));
        Assert.Equal(4, second.Rate);
    }

    [Fact]
    public void Switching_to_both_and_back_keeps_the_front_clip_running()
    {
        using var sample = SampleCard.Typical();
        var (player, lead, second, day) = Loaded(sample, PlayerView.Front);
        lead.Position = 25;
        var opened = lead.Opened.Count;

        Assert.True(player.SetView(PlayerView.Both));
        Assert.Equal(opened, lead.Opened.Count); // the front clip was not started again
        Assert.Equal(day.Moments[0].Rear!.Path, second.Path);
        Assert.Equal(25, second.Position);

        Assert.True(player.SetView(PlayerView.Front));
        Assert.Equal(opened, lead.Opened.Count);
        Assert.True(second.Stopped);
        Assert.False(player.SecondOpen);

        // Rear alone is played by the engine that leads, at the same moment.
        player.SetView(PlayerView.Both);
        lead.Position = 30;
        player.SetView(PlayerView.Rear);
        Assert.Equal(Camera.Rear, player.Camera);
        Assert.Equal(day.Moments[0].Rear!.Path, lead.Path);
        Assert.Equal(30, lead.Position);
        Assert.False(player.SecondOpen);
    }

    [Fact]
    public void A_paused_day_opens_both_pictures_paused()
    {
        using var sample = SampleCard.Typical();
        var (player, lead, second, _) = Loaded(sample, play: false);
        Assert.False(player.IsPlaying || lead.Playing || second.Playing);
        Assert.True(player.SecondOpen);
    }

    [Fact]
    public void The_rear_picture_is_pulled_back_when_it_drifts()
    {
        using var sample = SampleCard.Typical();
        var (player, lead, second, _) = Loaded(sample);

        // Straight after a clip starts the two are left alone for a moment.
        lead.Position = 10;
        second.Position = 5;
        for (var i = 0; i < PlayerController.StepPause; i++) Assert.False(player.KeepInStep());
        Assert.True(player.KeepInStep());
        Assert.Equal(10, second.Position);

        // A small difference is normal and is left as it is.
        for (var i = 0; i < PlayerController.StepPause; i++) player.KeepInStep();
        lead.Position = 12;
        second.Position = 12.6;
        Assert.False(player.KeepInStep());
        Assert.Equal(12.6, second.Position);

        // Faster playing reports its place more coarsely, so more is allowed.
        player.SetRate(8);
        second.Position = 14.5;
        Assert.False(player.KeepInStep());
        second.Position = 16;
        Assert.True(player.KeepInStep());

        // A rear clip that has ended, or a paused player, is never moved.
        for (var i = 0; i < PlayerController.StepPause; i++) player.KeepInStep();
        second.Position = 0;
        player.TogglePlay();
        Assert.False(player.KeepInStep());
        player.TogglePlay();
        second.End();
        Assert.False(player.KeepInStep());
    }

    [Fact]
    public void A_rear_clip_that_cannot_be_played_does_not_stop_the_front()
    {
        using var sample = SampleCard.Typical();
        var (player, lead, second, _) = Loaded(sample);

        second.Fail();
        Assert.Equal(SecondNote.NotPlayable, player.Second);
        Assert.False(player.SecondOpen);
        Assert.True(lead.Playing && player.IsPlaying);
        Assert.Equal(0, player.MomentIndex);

        lead.End(); // the next minute tries the rear clip again
        Assert.Equal(SecondNote.None, player.Second);
        Assert.True(player.SecondOpen);
    }

    [Fact]
    public void Both_is_refused_without_rear_clips_or_without_a_second_engine()
    {
        using var noRear = new SampleCard();
        noRear.Minute(SampleCard.At(11, 5), rear: false);
        noRear.Minute(SampleCard.At(11, 6), rear: false);
        var (player, _, second, _) = Loaded(noRear);
        Assert.Equal(PlayerView.Front, player.View);
        Assert.False(player.SetView(PlayerView.Both));
        Assert.Empty(second.Opened);

        using var sample = SampleCard.Typical();
        var alone = new PlayerController(new FakeEngine());
        alone.Load(sample.Day(), PlayerView.Both, StreamKind.Full, play: true);
        Assert.Equal(PlayerView.Front, alone.View);
        Assert.False(alone.CanShowBoth);
        Assert.False(alone.SetView(PlayerView.Both));

        var broken = new PlayerController(new FakeEngine(), () => null); // the second engine could not be started
        broken.Load(sample.Day(), PlayerView.Front, StreamKind.Full, play: true);
        Assert.True(broken.CanShowBoth);
        Assert.False(broken.SetView(PlayerView.Both));
        Assert.False(broken.CanShowBoth);
    }

    [Fact]
    public void Unloading_stops_both_engines()
    {
        using var sample = SampleCard.Typical();
        var (player, lead, second, _) = Loaded(sample);
        player.Unload();
        Assert.True(lead.Stopped && second.Stopped);
        Assert.False(player.SecondOpen);
    }

    [Fact]
    public void New_settings_have_safe_defaults_and_survive_a_save()
    {
        var fresh = new AppSettings().Normalized();
        Assert.Equal((PlayerView.Front, BothLayout.Halves, Camera.Front, Camera.Front, FullScreenIdle.ClockAndLine, 3),
            (fresh.FirstView, fresh.BothLayout, fresh.BothFirst, fresh.SoundFrom, fresh.FullScreenIdle, fresh.FullScreenHideSeconds));

        // Settings saved by an older version only know the starting camera.
        Assert.Equal(PlayerView.Rear, new AppSettings { StartCamera = Camera.Rear }.Normalized().FirstView);
        Assert.Equal(PlayerView.Both, new AppSettings { StartCamera = Camera.Rear, StartView = PlayerView.Both }.Normalized().FirstView);

        var odd = new AppSettings { BothLayout = (BothLayout)7, SoundFrom = (Camera)5, FullScreenIdle = (FullScreenIdle)9, FullScreenHideSeconds = 0, StartView = (PlayerView)8 }.Normalized();
        Assert.Equal((BothLayout.Halves, Camera.Front, FullScreenIdle.ClockAndLine, 1, PlayerView.Front), (odd.BothLayout, odd.SoundFrom, odd.FullScreenIdle, odd.FullScreenHideSeconds, odd.FirstView));
        Assert.Equal(30, new AppSettings { FullScreenHideSeconds = 500 }.Normalized().FullScreenHideSeconds);

        var path = Path.Combine(Path.GetTempPath(), "dcvp-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var saved = new AppSettings { StartView = PlayerView.Both, BothLayout = BothLayout.LargeSmall, BothFirst = Camera.Rear, SoundFrom = Camera.Rear, FullScreenIdle = FullScreenIdle.Nothing, FullScreenHideSeconds = 8, Sound = false };
            Assert.True(SettingsStore.Save(path, saved));
            var loaded = SettingsStore.Load(path);
            Assert.Equal((PlayerView.Both, BothLayout.LargeSmall, Camera.Rear, Camera.Rear, FullScreenIdle.Nothing, 8, false),
                (loaded.FirstView, loaded.BothLayout, loaded.BothFirst, loaded.SoundFrom, loaded.FullScreenIdle, loaded.FullScreenHideSeconds, loaded.Sound));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
