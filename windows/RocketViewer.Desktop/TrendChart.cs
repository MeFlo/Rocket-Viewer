using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace RocketViewer;

internal sealed record TrendPoint(DateOnly Day, double Value, int Count);
internal sealed record TrendLine(string Name, Brush Brush, IReadOnlyList<TrendPoint> Points);

public sealed class TrendChart : FrameworkElement
{
    private static readonly Typeface Face = new("Segoe UI");
    private IReadOnlyList<TrendLine> _lines = Array.Empty<TrendLine>();
    private double _start, _end, _minimum, _maximum;
    private bool _percent;
    private Point? _hover, _dragFrom;
    private readonly ToolTip _tip = new() { StaysOpen = true, Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse };

    public TrendChart()
    {
        Focusable = true;
        Cursor = Cursors.Cross;
        SnapsToDevicePixels = true;
        _tip.PlacementTarget = this;
        System.Windows.Automation.AutomationProperties.SetName(this, "Interaktiver Statistikverlauf");
    }

    internal void Data(IReadOnlyList<TrendLine> lines, bool percent, bool reset)
    {
        bool atFullExtent = _start <= _minimum && _end >= _maximum;
        _lines = lines;
        _percent = percent;
        var points = lines.SelectMany(line => line.Points).ToArray();
        _minimum = points.Length > 0 ? points.Min(point => (double)point.Day.DayNumber) : 0;
        _maximum = points.Length > 0 ? points.Max(point => (double)point.Day.DayNumber) : 0;
        if (_maximum - _minimum < 1) { _minimum -= .5; _maximum += .5; }
        if (reset || atFullExtent || _end <= _minimum || _start >= _maximum) ResetView();
        else SetView(_start, _end - _start);
    }

    internal void ResetView() => SetView(_minimum, _maximum - _minimum);
    internal void ThemeChanged() => InvalidateVisual();
    private Rect Plot => new(45, 16, Math.Max(1, ActualWidth - 66), Math.Max(1, ActualHeight - 52));
    private double Span => Math.Max(.01, _end - _start);

    private void SetView(double start, double span)
    {
        double extent = Math.Max(.01, _maximum - _minimum);
        span = Math.Clamp(span, Math.Min(1, extent), extent);
        _start = Math.Clamp(start, _minimum, _maximum - span);
        _end = _start + span;
        _tip.IsOpen = false;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        Brush line = BrushResource("Line", Brushes.Gray), muted = BrushResource("Muted", Brushes.Gray);
        if (_lines.All(series => series.Points.Count == 0))
        {
            DrawText(dc, "Keine Messwerte für diese Auswahl", new Point(14, 30), muted);
            return;
        }
        Rect plot = Plot;
        double maximum = _percent ? 100 : Math.Max(1, _lines.SelectMany(series => series.Points).Max(point => point.Value) * 1.08);
        var grid = new Pen(line, 1);
        for (int tick = 0; tick <= 4; tick++)
        {
            double y = plot.Bottom - plot.Height * tick / 4;
            dc.DrawLine(grid, new Point(plot.Left, y), new Point(plot.Right, y));
            DrawText(dc, (maximum * tick / 4).ToString("0.#") + (_percent ? "%" : ""), new Point(1, y - 8), muted);
        }
        for (int tick = 0; tick <= 3; tick++)
        {
            int day = (int)Math.Round(_start + Span * tick / 3);
            if (tick > 0 && day == (int)Math.Round(_start + Span * (tick - 1) / 3)) continue;
            var text = DateOnly.FromDayNumber(Math.Clamp(day, 0, DateOnly.MaxValue.DayNumber)).ToString("dd.MM.");
            DrawText(dc, text, new Point(Math.Max(plot.Left, plot.Left + plot.Width * tick / 3 - 25), plot.Bottom + 9), muted);
        }
        dc.PushClip(new RectangleGeometry(plot));
        if (_hover is Point hover && plot.Contains(hover))
            dc.DrawLine(grid, new Point(hover.X, plot.Top), new Point(hover.X, plot.Bottom));
        foreach (var series in _lines)
        {
            var pen = new Pen(series.Brush, 2.2);
            Point? previous = null;
            foreach (var sample in series.Points)
            {
                var location = new Point(plot.Left + (sample.Day.DayNumber - _start) / Span * plot.Width,
                    plot.Bottom - sample.Value / maximum * plot.Height);
                if (previous is Point last) dc.DrawLine(pen, last, location);
                if (plot.Contains(location)) dc.DrawEllipse(series.Brush, null, location, 3.5, 3.5);
                previous = location;
            }
        }
        dc.Pop();
        if (IsKeyboardFocused)
            dc.DrawRectangle(null, new Pen(BrushResource("Accent", Brushes.SteelBlue), 1), new Rect(0.5, 0.5, Math.Max(0, ActualWidth - 1), Math.Max(0, ActualHeight - 1)));
    }

    private Brush BrushResource(string name, Brush fallback) => TryFindResource(name) as Brush ?? fallback;

    private void DrawText(DrawingContext dc, string text, Point position, Brush color) => dc.DrawText(
        new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 11, color,
            VisualTreeHelper.GetDpi(this).PixelsPerDip), position);

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (_lines.All(series => series.Points.Count == 0)) return;
        Zoom(e.Delta > 0 ? .75 : 1.33, Math.Clamp((e.GetPosition(this).X - Plot.Left) / Plot.Width, 0, 1));
        e.Handled = true;
    }

    private void Zoom(double factor, double at)
    {
        double target = Span * factor;
        SetView(_start + (Span - target) * at, target);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (_lines.All(series => series.Points.Count == 0)) return;
        _dragFrom = e.GetPosition(this);
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        _dragFrom = null;
        ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) => _dragFrom = null;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        Point mouse = e.GetPosition(this);
        _hover = mouse;
        if (_dragFrom is Point previous)
        {
            SetView(_start - (mouse.X - previous.X) / Plot.Width * Span, Span);
            _dragFrom = mouse;
            return;
        }
        if (!Plot.Contains(mouse)) { _tip.IsOpen = false; InvalidateVisual(); return; }
        double day = _start + (mouse.X - Plot.Left) / Plot.Width * Span;
        var closest = _lines.SelectMany(line => line.Points).Where(point =>
            point.Day.DayNumber >= _start - .01 && point.Day.DayNumber <= _end + .01)
            .OrderBy(point => Math.Abs(day - point.Day.DayNumber)).FirstOrDefault();
        if (closest is null) { _tip.IsOpen = false; return; }
        var data = _lines.Select(line => (line.Name, Match: line.Points.FirstOrDefault(point => point.Day == closest.Day)))
            .Where(item => item.Match is not null)
            .Select(item => $"{item.Name}: {item.Match!.Value:0.##}{(_percent ? " %" : "")} · {item.Match.Count} Spiele");
        string content = $"{closest.Day:dd.MM.yyyy} (UTC)\n{string.Join("\n", data)}";
        if (!Equals(_tip.Content, content)) { _tip.IsOpen = false; _tip.Content = content; }
        _tip.IsOpen = true;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _hover = null;
        _tip.IsOpen = false;
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Add: case Key.OemPlus: Zoom(.75, .5); break;
            case Key.Subtract: case Key.OemMinus: Zoom(1.33, .5); break;
            case Key.Left: SetView(_start - Span * .16, Span); break;
            case Key.Right: SetView(_start + Span * .16, Span); break;
            case Key.Home: ResetView(); break;
            default: base.OnKeyDown(e); return;
        }
        e.Handled = true;
    }
}
