using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using DashCamVideoPlayer.Core;
using LibVLCSharp.Shared;

namespace DashCamVideoPlayer.App.Services;

/// <summary>
/// Plays one clip with VLC. VLC hands every picture to this class as plain pixels, which are copied into a
/// bitmap the window shows; that way the same code runs on Windows, macOS and Android, and text can be drawn
/// over the video. All events are raised on the window's thread. With both cameras on screen there are two of
/// these, one per picture.
/// </summary>
public sealed class VlcEngine : IPlayerEngine
{
    /// <summary>Pictures are scaled down to this width; the camera records up to 2592 pixels wide.</summary>
    public const int LargestWidth = 1280;

    private readonly LibVLC _vlc;
    private readonly MediaPlayer _player;
    private readonly object _gate = new();
    // VLC calls these from its own threads; they are fields so they stay alive as long as the player.
    private readonly MediaPlayer.LibVLCVideoFormatCb _format;
    private readonly MediaPlayer.LibVLCVideoCleanupCb _cleanup;
    private readonly MediaPlayer.LibVLCVideoLockCb _lock;
    private readonly MediaPlayer.LibVLCVideoUnlockCb _unlock;
    private readonly MediaPlayer.LibVLCVideoDisplayCb _display;

    private IntPtr _buffer;
    private int _bufferBytes;
    private byte[] _staging = Array.Empty<byte>();
    private int _width, _height;
    private int _stagedWidth, _stagedHeight;
    private bool _stagedFresh;
    private int _postPending;
    private WriteableBitmap? _bitmap;
    private double _position;
    private double _rate = 1;
    private bool _wantPaused;
    private bool _shownSinceOpen;
    private int _session;
    private bool _disposed;
    private bool _sound = true;

    /// <summary>The newest picture, ready to show. Raised on the window's thread.</summary>
    public event Action<WriteableBitmap>? Frame;
    public event Action? Ended;
    public event Action<string>? Failed;

    /// <summary>Pictures shown since the app started; the self-test reads it.</summary>
    public long FramesShown { get; private set; }

    public VlcEngine(bool sound)
    {
        LibVLCSharp.Shared.Core.Initialize(FindLibVlc());
        var options = new List<string> { "--no-video-title-show", "--no-osd", "--no-snapshot-preview", "--no-sub-autodetect-file", "--quiet" };
        if (!sound) options.Add("--no-audio");
        _vlc = new LibVLC(options.ToArray());
        _player = new MediaPlayer(_vlc) { EnableHardwareDecoding = true };
        _format = OnFormat;
        _cleanup = OnCleanup;
        _lock = OnLock;
        _unlock = (_, _, _) => { };
        _display = OnDisplay;
        _player.SetVideoFormatCallbacks(_format, _cleanup);
        _player.SetVideoCallbacks(_lock, _unlock, _display);
        _player.TimeChanged += (_, e) => Volatile.Write(ref _position, e.Time / 1000.0);
        _player.EndReached += (_, _) => Raise(_session, () => Ended?.Invoke());
        _player.EncounteredError += (_, _) => Raise(_session, () => Failed?.Invoke("VLC could not play the clip."));
    }

    /// <summary>The folder with VLC's own files next to the app (Windows), or null to use the VLC installed on the system.</summary>
    private static string? FindLibVlc()
    {
        var arch = RuntimeInformation.ProcessArchitecture == Architecture.X86 ? "win-x86" : "win-x64";
        var folder = Path.Combine(AppContext.BaseDirectory, "libvlc", arch);
        return OperatingSystem.IsWindows() && Directory.Exists(folder) ? folder : null;
    }

    /// <summary>False is Mute. VLC may forget this while no clip plays, so <see cref="EnsureSound"/> puts it back.</summary>
    public bool Sound
    {
        get => _sound;
        set
        {
            _sound = value;
            _player.Mute = !value;
        }
    }

    /// <summary>
    /// False opens the next clips without their sound track. With both cameras on screen only one engine may
    /// have sound at all, so two sound tracks can never be heard together.
    /// </summary>
    public bool DecodeSound { get; set; } = true;

    /// <summary>What <see cref="DecodeSound"/> was when the clip that is open now was opened.</summary>
    public bool OpenedWithSound { get; private set; } = true;

    /// <summary>Puts Mute back the way <see cref="Sound"/> says; called a few times a second, never from a VLC callback.</summary>
    public void EnsureSound()
    {
        if (_disposed) return;
        try
        {
            if (_player.Mute == _sound) _player.Mute = !_sound;
        }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
    }

    /// <summary>True once a picture of the open clip has been shown.</summary>
    public bool HasPicture => _shownSinceOpen && _bitmap is not null;

    public double Position => Volatile.Read(ref _position);

    public double Rate
    {
        get => _rate;
        set
        {
            _rate = value;
            _player.SetRate((float)value);
        }
    }

    public void Open(string path, double startSeconds)
    {
        var session = Interlocked.Increment(ref _session);
        Volatile.Write(ref _position, startSeconds);
        _wantPaused = false;
        _shownSinceOpen = false;
        using var media = new Media(_vlc, path, FromType.FromPath);
        if (startSeconds > 0.05) media.AddOption(string.Create(CultureInfo.InvariantCulture, $":start-time={startSeconds:0.###}"));
        OpenedWithSound = DecodeSound;
        if (!DecodeSound) media.AddOption(":no-audio");
        if (!_player.Play(media)) Raise(session, () => Failed?.Invoke("The clip could not be opened."));
        else _player.SetRate((float)_rate);
    }

    public void Play()
    {
        _wantPaused = false;
        _player.SetPause(false);
    }

    /// <summary>Pauses. Right after opening, the first picture is shown first, so the window is not left empty.</summary>
    public void Pause()
    {
        _wantPaused = true;
        if (_shownSinceOpen) _player.SetPause(true);
    }

    public void Stop()
    {
        Interlocked.Increment(ref _session);
        _wantPaused = false;
        try { _player.Stop(); }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
    }

    public void Seek(double seconds)
    {
        Volatile.Write(ref _position, seconds);
        _player.Time = (long)(seconds * 1000);
    }

    private void Raise(int session, Action action) => Dispatcher.UIThread.Post(() =>
    {
        // A clip that was replaced in the meantime has nothing to say any more.
        if (!_disposed && session == Volatile.Read(ref _session)) action();
    });

    private uint OnFormat(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, ref uint pitches, ref uint lines)
    {
        var w = (int)width;
        var h = (int)height;
        if (w > LargestWidth)
        {
            h = (int)Math.Round(h * (LargestWidth / (double)w));
            w = LargestWidth;
        }
        w = Math.Max(2, w & ~1);
        h = Math.Max(2, h & ~1);
        // "RV32": four bytes per pixel in the order blue, green, red, unused.
        Marshal.Copy(new[] { (byte)'R', (byte)'V', (byte)'3', (byte)'2' }, 0, chroma, 4);
        width = (uint)w;
        height = (uint)h;
        pitches = (uint)(w * 4);
        lines = (uint)h;
        lock (_gate)
        {
            if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
            _bufferBytes = w * h * 4;
            _buffer = Marshal.AllocHGlobal(_bufferBytes);
            _width = w;
            _height = h;
        }
        return 1;
    }

    private void OnCleanup(ref IntPtr opaque)
    {
        lock (_gate)
        {
            if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
            _buffer = IntPtr.Zero;
            _bufferBytes = 0;
        }
    }

    private IntPtr OnLock(IntPtr opaque, IntPtr planes)
    {
        Marshal.WriteIntPtr(planes, _buffer);
        return IntPtr.Zero;
    }

    private void OnDisplay(IntPtr opaque, IntPtr picture)
    {
        lock (_gate)
        {
            if (_buffer == IntPtr.Zero) return;
            if (_staging.Length != _bufferBytes) _staging = new byte[_bufferBytes];
            Marshal.Copy(_buffer, _staging, 0, _bufferBytes);
            _stagedWidth = _width;
            _stagedHeight = _height;
            _stagedFresh = true;
        }
        if (Interlocked.Exchange(ref _postPending, 1) == 0) Dispatcher.UIThread.Post(ShowStaged, DispatcherPriority.Render);
    }

    private void ShowStaged()
    {
        Interlocked.Exchange(ref _postPending, 0);
        if (_disposed) return;
        lock (_gate)
        {
            if (!_stagedFresh || _staging.Length == 0) return;
            _stagedFresh = false;
            // A new bitmap for every picture would be wasteful; a new one is made only when the size changes.
            if (_bitmap is null || _bitmap.PixelSize.Width != _stagedWidth || _bitmap.PixelSize.Height != _stagedHeight)
                _bitmap = new WriteableBitmap(new PixelSize(_stagedWidth, _stagedHeight), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            using var locked = _bitmap.Lock();
            var rowBytes = _stagedWidth * 4;
            for (var y = 0; y < _stagedHeight; y++)
                Marshal.Copy(_staging, y * rowBytes, locked.Address + y * locked.RowBytes, rowBytes);
        }
        FramesShown++;
        if (!_shownSinceOpen)
        {
            _shownSinceOpen = true;
            if (_wantPaused) _player.SetPause(true);
            EnsureSound();
        }
        Frame?.Invoke(_bitmap!);
    }

    /// <summary>The picture on screen as a PNG file.</summary>
    public bool SavePicture(string path)
    {
        if (_bitmap is null) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _bitmap.Save(path, PngBitmapEncoderOptions.Default);
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Interlocked.Increment(ref _session);
        try
        {
            _player.Stop();
            _player.Dispose();
            _vlc.Dispose();
        }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { }
    }
}
