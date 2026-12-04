using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App.Investigation;

/// <summary>
/// The time strip of Time windows 1: message bars over a time axis, the window shaded between two lines that can be
/// dragged, or moved with the arrow keys (Shift moves the start line). It only draws and reports; the view model decides.
/// </summary>
public sealed class TimeStrip : FrameworkElement
{
    private const double BarArea = 28, AxisGap = 4, MetaSize = 12;

    public static readonly DependencyProperty BarsProperty = Register<IReadOnlyList<TimeStripBar>>(nameof(Bars), []);
    public static readonly DependencyProperty TicksProperty = Register<IReadOnlyList<TimeStripTick>>(nameof(Ticks), []);
    public static readonly DependencyProperty StartFractionProperty = Register(nameof(StartFraction), 0d);
    public static readonly DependencyProperty EndFractionProperty = Register(nameof(EndFraction), 1d);
    public static readonly DependencyProperty StartLabelProperty = Register(nameof(StartLabel), "");
    public static readonly DependencyProperty EndLabelProperty = Register(nameof(EndLabel), "");
    public static readonly DependencyProperty HasWindowProperty = Register(nameof(HasWindow), false);

    private bool? draggingStart;

    public TimeStrip()
    {
        Focusable = true;
        Height = BarArea + AxisGap + 2 * MetaSize + 12;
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
        foreach (var tick in Ticks) DrawText(drawing, tick.Label, tick.Fraction * width, BarArea + AxisGap, secondary, FontWeights.Normal);
        if (!HasWindow) return;
        var pen = new Pen(primary, 2);
        double start = StartFraction * width, end = EndFraction * width, labels = BarArea + AxisGap + MetaSize + 4;
        drawing.DrawLine(pen, new Point(start, 0), new Point(start, BarArea));
        drawing.DrawLine(pen, new Point(end, 0), new Point(end, BarArea));
        // Lines too close for two labels share one, centred between them.
        if (end - start < Measure(StartLabel).Width / 2 + Measure(EndLabel).Width / 2 + 8)
            DrawText(drawing, $"{StartLabel}–{EndLabel}", (start + end) / 2, labels, primary, FontWeights.SemiBold);
        else
        {
            DrawText(drawing, StartLabel, start, labels, primary, FontWeights.SemiBold);
            DrawText(drawing, EndLabel, end, labels, primary, FontWeights.SemiBold);
        }
    }

    private void DrawText(DrawingContext drawing, string text, double centre, double top, Brush brush, FontWeight weight)
    {
        var formatted = Measure(text, brush, weight);
        double left = Math.Clamp(centre - formatted.Width / 2, 0, Math.Max(0, ActualWidth - formatted.Width));
        drawing.DrawText(formatted, new Point(left, top));
    }

    private FormattedText Measure(string text, Brush? brush = null, FontWeight? weight = null)
    {
        var typeface = new Typeface((FontFamily)GetValue(TextElement.FontFamilyProperty), FontStyles.Normal,
            weight ?? FontWeights.SemiBold, FontStretches.Normal);
        return new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, MetaSize,
            brush ?? Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }

    private Brush BrushOf(string key) => TryFindResource(key) as Brush ?? Brushes.Gray;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        double x = e.GetPosition(this).X;
        double start = StartFraction * ActualWidth, end = EndFraction * ActualWidth;
        if (!HasWindow) return;
        // The nearer line follows the pointer, so a click anywhere moves one end of the window there.
        draggingStart = Math.Abs(x - start) <= Math.Abs(x - end);
        CaptureMouse();
        Move(x);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (draggingStart is not null && IsMouseCaptured) Move(e.GetPosition(this).X);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        draggingStart = null;
        ReleaseMouseCapture();
    }

    private void Move(double x)
    {
        double fraction = ActualWidth <= 0 ? 0 : Math.Clamp(x / ActualWidth, 0, 1);
        if (draggingStart == true) StartMoved?.Invoke(fraction);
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
