using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using DashCamVideoPlayer.Core;

namespace DashCamVideoPlayer.App.Views;

/// <summary>
/// The day as a bar: a block for every trip, a mark for every emergency clip and a line for the moment on
/// screen. Clicking or dragging jumps to that time.
/// </summary>
public sealed class TimelineBar : Control
{
    private const double MarkHeight = 10;
    private DayTimeline? _day;
    private double _now;
    private int _trip = -1;
    private bool _dragging;
    private bool _thin;

    /// <summary>The user chose a time (Unix seconds).</summary>
    public event Action<long>? Chosen;

    public TimelineBar()
    {
        Height = 44;
        Cursor = new Cursor(StandardCursorType.Hand);
        Focusable = false;
    }

    /// <summary>Drawn over the video (full screen): the line for the moment on screen is white instead of the text colour.</summary>
    public bool OnDark { get; set; }

    /// <summary>
    /// A thin line that only shows how far the day has played, with the emergency marks on it. It stays on the
    /// picture in full screen while the mouse is still, and cannot be clicked.
    /// </summary>
    public bool Thin
    {
        get => _thin;
        set
        {
            _thin = value;
            Height = value ? ThinHeight : 44;
            IsHitTestVisible = !value;
            InvalidateVisual();
        }
    }

    public const double ThinHeight = 5;

    public void Show(DayTimeline? day, double nowUnix, int tripNumber)
    {
        _day = day;
        _now = nowUnix;
        _trip = tripNumber;
        InvalidateVisual();
    }

    /// <summary>The time under a point of the bar; the self-test uses it too.</summary>
    public long TimeAt(double x)
    {
        if (_day is not { IsEmpty: false } day || Bounds.Width <= 0) return 0;
        var share = Math.Clamp(x / Bounds.Width, 0, 1);
        return day.StartUnix + (long)Math.Round(share * (day.EndUnix - day.StartUnix));
    }

    private IBrush Brush(string key, Color fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : new SolidColorBrush(fallback);

    private void RenderThin(DrawingContext context)
    {
        var width = Bounds.Width;
        var height = Bounds.Height;
        context.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)), null, new Rect(0, 0, width, height));
        if (_day is not { IsEmpty: false } day || width <= 0) return;
        double span = Math.Max(1, day.EndUnix - day.StartUnix);
        double X(double unix) => Math.Clamp((unix - day.StartUnix) / span, 0, 1) * width;
        context.DrawRectangle(Brushes.White, null, new Rect(0, 0, X(_now), height));
        var emergency = Brush("Dc.Emergency", Colors.OrangeRed);
        foreach (var e in day.Emergencies)
            context.DrawRectangle(emergency, null, new Rect(Math.Clamp(X(e.StartUnix) - 2, 0, Math.Max(0, width - 4)), 0, 4, height));
    }

    public override void Render(DrawingContext context)
    {
        if (_thin)
        {
            RenderThin(context);
            return;
        }
        var width = Bounds.Width;
        var bar = new Rect(0, MarkHeight + 4, width, 22);
        context.DrawRectangle(Brush("Dc.Track", Colors.LightGray), null, new RoundedRect(bar, 4));
        if (_day is not { IsEmpty: false } day || width <= 0) return;
        double span = Math.Max(1, day.EndUnix - day.StartUnix);
        double X(double unix) => Math.Clamp((unix - day.StartUnix) / span, 0, 1) * width;

        var trip = Brush("Dc.Trip", Colors.LightBlue);
        var tripNow = Brush("Dc.TripNow", Colors.DodgerBlue);
        foreach (var t in day.Trips)
        {
            var from = X(t.StartUnix);
            var to = Math.Max(from + 2, X(t.EndUnix));
            context.DrawRectangle(t.Number == _trip ? tripNow : trip, null, new Rect(from, bar.Y, to - from, bar.Height));
        }

        var emergency = Brush("Dc.Emergency", Colors.OrangeRed);
        foreach (var e in day.Emergencies)
        {
            var x = X(e.StartUnix);
            var mark = new StreamGeometry();
            using (var g = mark.Open())
            {
                g.BeginFigure(new Point(x - 6, 0), true);
                g.LineTo(new Point(x + 6, 0));
                g.LineTo(new Point(x, MarkHeight));
                g.EndFigure(true);
            }
            context.DrawGeometry(emergency, null, mark);
        }

        var head = X(_now);
        context.DrawRectangle(OnDark ? Brushes.White : Brush("Pg.Text", Colors.Black), null, new Rect(Math.Clamp(head - 1.5, 0, width - 3), MarkHeight, 3, 30));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_day is null || _thin) return;
        _dragging = true;
        e.Pointer.Capture(this);
        Chosen?.Invoke(TimeAt(e.GetPosition(this).X));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragging) Chosen?.Invoke(TimeAt(e.GetPosition(this).X));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragging = false;
        e.Pointer.Capture(null);
    }
}
