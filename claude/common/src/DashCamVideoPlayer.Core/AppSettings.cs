using System.Text.Json;
using System.Text.Json.Serialization;

namespace DashCamVideoPlayer.Core;

/// <summary>What the app remembers between runs.</summary>
public sealed record AppSettings
{
    private const int MaxWindows = 32;
    public static readonly IReadOnlyList<string> Themes = new[] { "Light", "Dark" };
    public static readonly IReadOnlyList<string> TextSizes = new[] { "Normal", "Large", "Larger" };
    public const int SmallestTripBreak = 1;
    public const int LargestTripBreak = 60;
    public const int SmallestHideSeconds = 1;
    public const int LargestHideSeconds = 30;

    /// <summary>The dashcam folder (the one that holds Rec and Emergency). Null until one was chosen.</summary>
    public string? CardFolder { get; init; }
    /// <summary>Where saved videos go. Null means Videos\Dash Cam Video Player.</summary>
    public string? SaveFolder { get; init; }

    public Camera StartCamera { get; init; } = Camera.Front;
    /// <summary>What the player opens with: Front, Rear or Both. Null in settings saved before Both existed; then <see cref="StartCamera"/> counts.</summary>
    public PlayerView? StartView { get; init; }
    /// <summary>How Both places its two pictures.</summary>
    public BothLayout BothLayout { get; init; } = BothLayout.Halves;
    /// <summary>With Both: the camera on the left (equal halves), or the large one (one large, one small).</summary>
    public Camera BothFirst { get; init; } = Camera.Front;
    /// <summary>With Both: the camera whose sound is played. Only one plays at a time.</summary>
    public Camera SoundFrom { get; init; } = Camera.Front;
    /// <summary>Full screen: what stays on the picture while the mouse is still.</summary>
    public FullScreenIdle FullScreenIdle { get; init; } = FullScreenIdle.ClockAndLine;
    /// <summary>Full screen: the controls hide after this many seconds without the mouse.</summary>
    public int FullScreenHideSeconds { get; init; } = 3;
    /// <summary>Full picture, or the camera's small preview copies (lighter for a slow computer).</summary>
    public StreamKind Picture { get; init; } = StreamKind.Full;
    /// <summary>A new trip starts after a break of this many minutes.</summary>
    public int TripBreakMinutes { get; init; } = 3;
    public bool ContinueToNextTrip { get; init; } = true;
    public bool ShowOddDates { get; init; }
    /// <summary>False is Mute.</summary>
    public bool Sound { get; init; } = true;

    public SaveQuality SaveQuality { get; init; } = SaveQuality.Full;
    public EmergencyMode SaveEmergency { get; init; } = EmergencyMode.InPlace;
    public bool SaveChapters { get; init; } = true;
    public bool SaveReport { get; init; } = true;

    /// <summary>The numbers last used in the Delete window's quick picks.</summary>
    public int DeleteOlderThanDays { get; init; } = 30;
    public int DeleteKeepNewestDays { get; init; } = 7;
    public int DeleteFreeGigabytes { get; init; } = 20;
    /// <summary>"Copy these clips to the computer first" in the Delete window's check step.</summary>
    public bool DeleteCopyFirst { get; init; }
    /// <summary>Where that copy goes. Null means a "Before deleting" folder next to the saved videos.</summary>
    public string? DeleteCopyFolder { get; init; }

    /// <summary>One of <see cref="Themes"/>.</summary>
    public string Theme { get; init; } = "Light";
    /// <summary>One of <see cref="TextSizes"/>.</summary>
    public string TextSize { get; init; } = "Normal";

    /// <summary>Download and install updates without asking.</summary>
    public bool AutoUpdate { get; init; }
    /// <summary>Also offer beta versions at start-up and on the Update button.</summary>
    public bool IncludeBeta { get; init; }
    /// <summary>Set by a downgrade: no update is offered or installed until the user presses Resume updates.</summary>
    public bool UpdatesPaused { get; init; }
    /// <summary>The version a downgrade started from; shown once after the restart, then cleared.</summary>
    public string? DowngradedFrom { get; init; }
    /// <summary>What <see cref="AutoUpdate"/> was before the pause, so Resume updates can put it back.</summary>
    public bool AutoUpdateBeforePause { get; init; }
    /// <summary>Size, position and maximized state of the resizable windows, by window name. Null until one was closed.</summary>
    public IReadOnlyDictionary<string, WindowPlacement>? Windows { get; init; }

    /// <summary>How much larger the text is drawn for <see cref="TextSize"/>.</summary>
    /// <summary>The view the player opens with.</summary>
    [JsonIgnore]
    public PlayerView FirstView => StartView is { } view && Enum.IsDefined(view) ? view : StartCamera == Camera.Rear ? PlayerView.Rear : PlayerView.Front;

    [JsonIgnore]
    public double TextScale => TextSize switch { "Large" => 1.15, "Larger" => 1.3, _ => 1.0 };

    public AppSettings Normalized() => this with
    {
        CardFolder = string.IsNullOrWhiteSpace(CardFolder) ? null : CardFolder.Trim(),
        SaveFolder = string.IsNullOrWhiteSpace(SaveFolder) ? null : SaveFolder.Trim(),
        StartCamera = Enum.IsDefined(StartCamera) ? StartCamera : Camera.Front,
        StartView = StartView is { } view && Enum.IsDefined(view) ? view : null,
        BothLayout = Enum.IsDefined(BothLayout) ? BothLayout : BothLayout.Halves,
        BothFirst = Enum.IsDefined(BothFirst) ? BothFirst : Camera.Front,
        SoundFrom = Enum.IsDefined(SoundFrom) ? SoundFrom : Camera.Front,
        FullScreenIdle = Enum.IsDefined(FullScreenIdle) ? FullScreenIdle : FullScreenIdle.ClockAndLine,
        FullScreenHideSeconds = Math.Clamp(FullScreenHideSeconds, SmallestHideSeconds, LargestHideSeconds),
        Picture = Enum.IsDefined(Picture) ? Picture : StreamKind.Full,
        TripBreakMinutes = Math.Clamp(TripBreakMinutes, SmallestTripBreak, LargestTripBreak),
        SaveQuality = Enum.IsDefined(SaveQuality) ? SaveQuality : SaveQuality.Full,
        SaveEmergency = Enum.IsDefined(SaveEmergency) ? SaveEmergency : EmergencyMode.InPlace,
        DeleteOlderThanDays = Math.Clamp(DeleteOlderThanDays, 0, 3650),
        DeleteKeepNewestDays = Math.Clamp(DeleteKeepNewestDays, 0, 3650),
        DeleteFreeGigabytes = Math.Clamp(DeleteFreeGigabytes, 1, 2000),
        DeleteCopyFolder = string.IsNullOrWhiteSpace(DeleteCopyFolder) ? null : DeleteCopyFolder.Trim(),
        Theme = Themes.Contains(Theme) ? Theme : "Light",
        TextSize = TextSizes.Contains(TextSize) ? TextSize : "Normal",
        Windows = Windows?.Where(w => !string.IsNullOrEmpty(w.Key) && w.Value is not null).Take(MaxWindows)
            .ToDictionary(w => w.Key, w => w.Value.Normalized()),
    };
}

public static class SettingsStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    /// <summary>Reads settings; a missing or damaged file gives the defaults.</summary>
    public static AppSettings Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new AppSettings();
            return (JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json) ?? new AppSettings()).Normalized();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
        {
            return new AppSettings();
        }
    }

    /// <summary>Writes settings; returns false when the file could not be written.</summary>
    public static bool Save(string path, AppSettings settings)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(settings.Normalized(), Json));
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }
}
