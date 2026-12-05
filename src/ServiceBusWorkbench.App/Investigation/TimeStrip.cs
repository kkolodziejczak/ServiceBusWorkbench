using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App.Investigation;

/// <summary>
/// The time strip of Time windows 1: message bars over a time axis, the window shaded between two lines. Each line runs
/// below the axis to an upward handle with its time in a tag under it (v5, as App Insights draws them). A line, its
/// handle or its tag can be dragged, with a resize pointer on hover, or moved with the arrow keys (Shift moves the start
/// line). It only draws and reports; the view model decides.
/// </summary>
public sealed class TimeStrip : FrameworkElement
{
    private const double BarArea = 28, AxisGap = 4, MetaSize = 12;
    // Below the axis: the tick labels, then each line's handle (an upward triangle) and its time tag.
    private const double HandleTip = BarArea + 22, HandleSize = 8, HandleHalfWidth = 6, TagTop = HandleTip + HandleSize + 2,
        TagHeight = 18, TagPadding = 6, GrabDistance = 6;

    public static readonly DependencyProperty BarsProperty = Register<IReadOnlyList<TimeStripBar>>(nameof(Bars), []);
    public static readonly DependencyProperty TicksProperty = Register<IReadOnlyList<TimeStripTick>>(nameof(Ticks), []);
    public static readonly DependencyProperty StartFractionProperty = Register(nameof(StartFraction), 0d);
    public static readonly DependencyProperty EndFractionProperty = Register(nameof(EndFraction), 1d);
    public static readonly DependencyProperty StartLabelProperty = Register(nameof(StartLabel), "");
    public static readonly DependencyProperty EndLabelProperty = Register(nameof(EndLabel), "");
    public static readonly DependencyProperty HasWindowProperty = Register(nameof(HasWindow), false);

    // The line being dragged; None while a press between or on both lines waits for the first move; null without a press.
    private TimeStripHandle? dragging;
    private double pressedAt;
    private TimeStripHandle hovered;

    public TimeStrip()
    {
        Focusable = true;
        Height = TagTop + TagHeight + 2;
        FocusVisualStyle = null;
    }

    public IReadOnlyList<TimeStripBar> Bars { get => (IReadOnlyList<TimeStripBar>)GetValue(BarsProperty); set => SetValue(BarsProperty, value); }
    public IReadOnlyList<TimeStripTick> Ticks { get => (IReadOnlyList<TimeStripTick>)GetValue(TicksProperty); set => SetValue(TicksProperty, value); }
    public double StartFraction { get => (double)GetValue(StartFractionProperty); set => SetValue(StartFractionProperty, value); }
    public double EndFraction { get => (double)GetValue(EndFractionProperty); set => SetValue(EndFractionProperty, value); }
    public string StartLabel { get => (string)GetValue(StartLabelProperty); set => SetValue(StartLabelProperty, value); }
    public string EndLabel { get => (string)GetValue(EndLabelProperty); set => SetValue(EndLabelProperty, value); }
    public bool HasWindow { get => (bool)GetValue(HasWindowProperty); set => SetValue(HasWindowProperty, value); }

    /// <summary>Raised with the fraction of the width the start line was moved to.</summary>
    public event Action<double>? StartMoved;

    /// <summary>Raised with the fraction of the width the end line was moved to.</summary>
    public event Action<double>? EndMoved;

    private static DependencyProperty Register<T>(string name, T fallback) => DependencyProperty.Register(name, typeof(T),
        typeof(TimeStrip), new FrameworkPropertyMetadata(fallback, FrameworkPropertyMetadataOptions.AffectsRender));

    protected override void OnRender(DrawingContext drawing)
    {
        double width = ActualWidth;
        if (width <= 0) return;
        Brush primary = BrushOf("PrimaryBrush"), muted = BrushOf("DividerBrush"), secondary = BrushOf("SecondaryBrush");
        drawing.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, ActualHeight));
        if (HasWindow)
            drawing.DrawRectangle(BrushOf("NeutralHoverBrush"), null,
                new Rect(StartFraction * width, 0, Math.Max(1, (EndFraction - StartFraction) * width), BarArea));
        var bars = Bars;
        double slot = bars.Count == 0 ? 0 : width / bars.Count;
        for (int index = 0; index < bars.Count; index++)
        {
            double height = bars[index].Height * (BarArea - 4);
            if (height <= 0) continue;
            drawing.DrawRectangle(bars[index].InWindow ? primary : muted, null,
                new Rect(index * slot + 1, BarArea - height, Math.Max(1, slot - 2), height));
        }
        drawing.DrawLine(new Pen(muted, 1), new Point(0, BarArea + 0.5), new Point(width, BarArea + 0.5));
        foreach (var tick in Ticks) DrawText(drawing, tick.Label, tick.Fraction * width, BarArea + AxisGap, secondary);
        if (!HasWindow) return;
        Brush darker = BrushOf("PrimaryPressedBrush");
        Brush Shade(TimeStripHandle handle) => hovered == handle ? darker : primary;
        DrawHandle(drawing, StartFraction * width, Shade(TimeStripHandle.Start));
        DrawHandle(drawing, EndFraction * width, Shade(TimeStripHandle.End));
        foreach (var tag in Tags())
        {
            drawing.DrawRoundedRectangle(Shade(tag.Handle), null, tag.Bounds, 3, 3);
            drawing.DrawText(tag.Text, new Point(tag.Bounds.Left + TagPadding, tag.Bounds.Top + (TagHeight - tag.Text.Height) / 2));
        }
    }

    private void DrawText(DrawingContext drawing, string text, double centre, double top, Brush brush)
    {
        var formatted = Measure(text, brush, FontWeights.Normal);
        double left = Math.Clamp(centre - formatted.Width / 2, 0, Math.Max(0, ActualWidth - formatted.Width));
        drawing.DrawText(formatted, new Point(left, top));
    }

    private static void DrawHandle(DrawingContext drawing, double x, Brush brush)
    {
        drawing.DrawLine(new Pen(brush, 2), new Point(x, 0), new Point(x, HandleTip + 1));
        var triangle = new StreamGeometry();
        using (var figure = triangle.Open())
        {
            figure.BeginFigure(new Point(x, HandleTip), true, true);
            figure.LineTo(new Point(x + HandleHalfWidth, HandleTip + HandleSize), false, false);
            figure.LineTo(new Point(x - HandleHalfWidth, HandleTip + HandleSize), false, false);
        }
        triangle.Freeze();
        drawing.DrawGeometry(brush, null, triangle);
    }

    private sealed record Tag(TimeStripHandle Handle, FormattedText Text, Rect Bounds);

    /// <summary>A time tag under each handle; handles too close for two tags share one, centred between them.</summary>
    private IEnumerable<Tag> Tags()
    {
        double start = StartFraction * ActualWidth, end = EndFraction * ActualWidth;
        if (end - start < Measure(StartLabel).Width / 2 + Measure(EndLabel).Width / 2 + 2 * TagPadding + 4)
        {
            yield return TagAt(hovered == TimeStripHandle.End ? TimeStripHandle.End : TimeStripHandle.Start,
                $"{StartLabel}–{EndLabel}", (start + end) / 2);
            yield break;
        }
        yield return TagAt(TimeStripHandle.Start, StartLabel, start);
        yield return TagAt(TimeStripHandle.End, EndLabel, end);
    }

    private Tag TagAt(TimeStripHandle handle, string label, double centre)
    {
        var text = Measure(label, Brushes.White);
        double width = text.Width + 2 * TagPadding;
        double left = Math.Clamp(centre - width / 2, 0, Math.Max(0, ActualWidth - width));
        return new Tag(handle, text, new Rect(left, TagTop, width, TagHeight));
    }

    private FormattedText Measure(string text, Brush? brush = null, FontWeight? weight = null)
    {
        var typeface = new Typeface((FontFamily)GetValue(TextElement.FontFamilyProperty), FontStyles.Normal,
            weight ?? FontWeights.SemiBold, FontStretches.Normal);
        return new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, MetaSize,
            brush ?? Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }

    private Brush BrushOf(string key) => TryFindResource(key) as Brush ?? Brushes.Gray;

    /// <summary>The line a pointer at <paramref name="point"/> would grab: near a line or its handle, or on its tag.</summary>
    public TimeStripHandle HandleAt(Point point)
    {
        if (!HasWindow) return TimeStripHandle.None;
        double toStart = Math.Abs(point.X - StartFraction * ActualWidth), toEnd = Math.Abs(point.X - EndFraction * ActualWidth);
        bool grabbed = Math.Min(toStart, toEnd) <= GrabDistance || Tags().Any(tag => tag.Bounds.Contains(point));
        if (!grabbed) return TimeStripHandle.None;
        return toStart <= toEnd ? TimeStripHandle.Start : TimeStripHandle.End;
    }

    /// <summary>
    /// The line a press at <paramref name="x"/> drags, so a click anywhere moves one end of the window there: the
    /// nearer line; where both are as near, the start left of them and the end right of them, and between or on them
    /// none until the first move says which way.
    /// </summary>
    public static TimeStripHandle Dragged(double x, double startX, double endX)
    {
        double toStart = Math.Abs(x - startX), toEnd = Math.Abs(x - endX);
        if (toStart != toEnd) return toStart < toEnd ? TimeStripHandle.Start : TimeStripHandle.End;
        return x < startX ? TimeStripHandle.Start : x > endX ? TimeStripHandle.End : TimeStripHandle.None;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (!HasWindow) return;
        pressedAt = e.GetPosition(this).X;
        dragging = Dragged(pressedAt, StartFraction * ActualWidth, EndFraction * ActualWidth);
        CaptureMouse();
        if (dragging != TimeStripHandle.None) Move(pressedAt);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        double x = e.GetPosition(this).X;
        if (dragging is null || !IsMouseCaptured)
        {
            Hover(HandleAt(e.GetPosition(this)));
            return;
        }
        if (dragging == TimeStripHandle.None && x != pressedAt) dragging = x > pressedAt ? TimeStripHandle.End : TimeStripHandle.Start;
        if (dragging == TimeStripHandle.None) return;
        Hover(dragging.Value);
        Move(x);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        dragging = null;
        ReleaseMouseCapture();
        Hover(HandleAt(e.GetPosition(this)));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (dragging is null) Hover(TimeStripHandle.None);
    }

    // A line the pointer can grab shows the resize pointer and a darker handle.
    private void Hover(TimeStripHandle handle)
    {
        Cursor = handle == TimeStripHandle.None ? null : Cursors.SizeWE;
        if (hovered == handle) return;
        hovered = handle;
        InvalidateVisual();
    }

    private void Move(double x)
    {
        double fraction = ActualWidth <= 0 ? 0 : Math.Clamp(x / ActualWidth, 0, 1);
        if (dragging == TimeStripHandle.Start) StartMoved?.Invoke(fraction);
        else EndMoved?.Invoke(fraction);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!HasWindow || e.Key is not (Key.Left or Key.Right)) return;
        double step = (e.Key == Key.Left ? -1d : 1d) / Math.Max(1, Bars.Count);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) StartMoved?.Invoke(Math.Clamp(StartFraction + step, 0, 1));
        else EndMoved?.Invoke(Math.Clamp(EndFraction + step, 0, 1));
        e.Handled = true;
    }
}

/// <summary>Which line of the time strip a pointer is over.</summary>
public enum TimeStripHandle { None, Start, End }
