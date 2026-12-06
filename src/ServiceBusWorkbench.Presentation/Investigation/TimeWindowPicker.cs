using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ServiceBusWorkbench.Core.Investigation;

namespace ServiceBusWorkbench.Presentation.Investigation;

/// <summary>A preset as a button: what it says, the period it selects, and whether it is the window.</summary>
public sealed record TimeWindowChoice(string Label, TimeWindow Window, bool IsCurrent = false);

/// <summary>A chip beside the presets that marks how the window was set: Any time before them, current without a window
/// (Time windows 3), and Custom after them, current when the window is one the user set and no preset.</summary>
public sealed record TimeWindowChip(string Label, bool IsCurrent);

/// <summary>One bar of the time strip: its height relative to the tallest, and whether it lies in the window; without a
/// window (Any time) every bar does.</summary>
public sealed record TimeStripBar(double Height, bool InWindow);

/// <summary>A label on the time strip's axis at a fraction of its width.</summary>
public sealed record TimeStripTick(double Fraction, string Label);

/// <summary>
/// Picks a time window over a list's times (Time windows 1 and 2): presets, From/To in the display zone, and a strip
/// whose two lines set the window. It only picks; the list decides what a chosen window selects.
/// </summary>
public sealed class TimeWindowPicker : ObservableObject
{
    public const int BarCount = 48;
    private const int MaxTicks = 6;

    private readonly Func<IReadOnlyList<DateTimeOffset>> times;
    private readonly Func<WorkspacePreferences> preferences;
    private readonly TimeProvider clock;
    private readonly Action<TimeWindow> chosen;
    private TimeWindow? window;
    private (string Label, bool Local)? chosenPreset;
    private TimeWindow range = new(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
    private TimeWindow content = new(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
    private IReadOnlyList<TimeWindowChoice> presets = [];
    private TimeWindowChip anyTime = new("Any time", true);
    private TimeWindowChip custom = new("Custom", false);
    private IReadOnlyList<TimeStripBar> bars = [];
    private IReadOnlyList<TimeStripTick> ticks = [];
    private string fromText = "", toText = "";
    private string? inputError;

    /// <param name="times">The list's times, read again on every <see cref="Recompute"/>.</param>
    /// <param name="chosen">Applies a chosen window to the list.</param>
    public TimeWindowPicker(Func<IReadOnlyList<DateTimeOffset>> times, Func<WorkspacePreferences> preferences,
        TimeProvider clock, Action<TimeWindow> chosen)
    {
        this.times = times ?? throw new ArgumentNullException(nameof(times));
        this.preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.chosen = chosen ?? throw new ArgumentNullException(nameof(chosen));
        Recompute();
    }

    public IReadOnlyList<TimeWindowChoice> Presets { get => presets; private set => SetProperty(ref presets, value); }

    public TimeWindowChip AnyTime { get => anyTime; private set => SetProperty(ref anyTime, value); }

    public TimeWindowChip Custom { get => custom; private set => SetProperty(ref custom, value); }

    public TimeWindow? Window { get => window; private set => SetProperty(ref window, value); }

    /// <summary>The period the strip shows: every time and the window, with a margin.</summary>
    public TimeWindow Range { get => range; private set => SetProperty(ref range, value); }

    public IReadOnlyList<TimeStripBar> Bars { get => bars; private set => SetProperty(ref bars, value); }

    public IReadOnlyList<TimeStripTick> Ticks { get => ticks; private set => SetProperty(ref ticks, value); }

    public bool HasWindow => window is not null;

    public string StartLabel => window is null ? "" : Clock(window.Start);

    public string EndLabel => window is null ? "" : Clock(window.End);

    public double StartFraction => window is null ? 0 : Fraction(window.Start);

    public double EndFraction => window is null ? 1 : Fraction(window.End);

    /// <summary>"10:00–10:39 UTC" while a window is set.</summary>
    public string Span => window is null ? "" : $"{Clock(window.Start)}–{Clock(window.End)} {Zone}";

    public string Zone => Local ? "Local" : "UTC";

    public string FromText
    {
        get => fromText;
        set { if (SetProperty(ref fromText, value)) Typed(); }
    }

    public string ToText
    {
        get => toText;
        set { if (SetProperty(ref toText, value)) Typed(); }
    }

    /// <summary>Why From or To was not used, naming the expected form; null when both are times.</summary>
    public string? InputError
    {
        get => inputError;
        private set { if (SetProperty(ref inputError, value)) OnPropertyChanged(nameof(HasInputError)); }
    }

    public bool HasInputError => inputError is not null;

    /// <summary>
    /// Sets the window and applies it to the list. The window counts as <paramref name="preset"/> when given, otherwise
    /// as the preset whose window it is now, if any.
    /// </summary>
    public void Choose(TimeWindow window, string? preset = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        Window = window;
        chosenPreset = (preset ?? PresetsNow().FirstOrDefault(choice => choice.Window == window)?.Label) is { } label
            ? (label, Local) : null;
        InputError = null;
        chosen(window);
        Recompute();
    }

    /// <summary>Chooses a preset's window as of now; it stays that preset while time passes, until the window is set another way.</summary>
    public void ChoosePreset(string label) => Choose(PresetsNow().Single(preset => preset.Label == label).Window, label);

    /// <summary>The preset the window was chosen as, while the display zone is the one its window was worked out in.</summary>
    public string? Preset => chosenPreset is { } remembered && remembered.Local == Local ? remembered.Label : null;

    private IReadOnlyList<TimeWindowPreset> PresetsNow() => TimeWindows.Presets(clock.GetUtcNow(), DisplayZone);

    /// <summary>Today in the display zone, from midnight to midnight.</summary>
    public TimeWindow Today => DayOf(clock.GetUtcNow());

    /// <summary>The day of <paramref name="instant"/> in the display zone, from midnight to midnight.</summary>
    public TimeWindow DayOf(DateTimeOffset instant) => TimeWindows.DayOf(instant, DisplayZone);

    /// <summary>Removes the window without applying anything to the list: the Any time chip.</summary>
    public void Clear()
    {
        Window = null;
        chosenPreset = null;
        InputError = null;
        SetProperty(ref fromText, "", nameof(FromText));
        SetProperty(ref toText, "", nameof(ToText));
        Recompute();
    }

    /// <summary>
    /// Moves the start line to a fraction of the strip, to the nearest minute. Past the end it takes the end along to
    /// the end of its minute.
    /// </summary>
    public void MoveStart(double fraction)
    {
        var start = MinuteOf(AtFraction(fraction).AddSeconds(30));
        Choose(new(start, window is { } current && current.End > start ? current.End : start.AddMinutes(1).AddTicks(-1)));
    }

    /// <summary>
    /// Moves the end line to the end of the minute at a fraction of the strip, like a typed To. Before the start it
    /// takes the start along to the start of that minute.
    /// </summary>
    public void MoveEnd(double fraction)
    {
        var minute = MinuteOf(AtFraction(fraction));
        Choose(new(window is { } current && current.Start <= minute ? current.Start : minute, minute.AddMinutes(1).AddTicks(-1)));
    }

    private static DateTimeOffset MinuteOf(DateTimeOffset time) =>
        new(time.UtcTicks / TimeSpan.TicksPerMinute * TimeSpan.TicksPerMinute, TimeSpan.Zero);

    /// <summary>Reads the list's times and the preferences again.</summary>
    public void Recompute()
    {
        // From and To show the window in the current zone and date format; text with an error stays to be corrected.
        if (window is not null && inputError is null)
        {
            SetProperty(ref fromText, Typeable(window.Start), nameof(FromText));
            SetProperty(ref toText, Typeable(window.End), nameof(ToText));
        }
        var current = times();
        Presets = PresetsNow()
            .Select(preset => new TimeWindowChoice(preset.Label, preset.Window, IsCurrent: preset.Label == Preset)).ToArray();
        AnyTime = anyTime with { IsCurrent = window is null };
        Custom = custom with { IsCurrent = window is not null && Preset is null };
        content = Content(current, window);
        Range = StripRange(content);
        int[] counts = TimeWindows.Histogram(current, Range, BarCount);
        int tallest = Math.Max(1, counts.Max());
        double span = (Range.End - Range.Start).Ticks;
        Bars = counts.Select((count, index) => new TimeStripBar((double)count / tallest,
            window is not { } chosenWindow || Overlaps(chosenWindow, Range.Start.AddTicks((long)(span * index / BarCount)),
                Range.Start.AddTicks((long)(span * (index + 1) / BarCount))))).ToArray();
        var axis = TimeWindows.Axis(Range, MaxTicks, DisplayZone);
        Ticks = axis.Ticks.Select(tick => new TimeStripTick(Fraction(tick),
            axis.Dates ? DateDisplay.Date(Display(tick).DateTime, preferences().DateFormat) : Clock(tick))).ToArray();
        OnPropertyChanged(nameof(HasWindow));
        OnPropertyChanged(nameof(StartLabel));
        OnPropertyChanged(nameof(EndLabel));
        OnPropertyChanged(nameof(StartFraction));
        OnPropertyChanged(nameof(EndFraction));
        OnPropertyChanged(nameof(Span));
        OnPropertyChanged(nameof(Zone));
    }

    /// <summary>Formats an instant as hours and minutes in the display zone.</summary>
    public string Clock(DateTimeOffset instant) => Display(instant).ToString("HH:mm", CultureInfo.CurrentCulture);

    private void Typed()
    {
        if (!TryParse(fromText, out var start) || !TryParse(toText, out var end))
        {
            InputError = $"Enter times like {Typeable(clock.GetUtcNow())}.";
            return;
        }
        if (end < start) { InputError = "To must not be before From."; return; }
        Choose(new(start, end.AddMinutes(1).AddTicks(-1)));
    }

    // The times and the window, which the strip shows with a margin.
    private static TimeWindow Content(IReadOnlyList<DateTimeOffset> current, TimeWindow? window)
    {
        var all = window is null ? current : [.. current, window.Start, window.End];
        return all.Count == 0 ? new(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1)) : new(all.Min(), all.Max());
    }

    private static TimeWindow StripRange(TimeWindow content)
    {
        var margin = TimeSpan.FromTicks(Math.Max(TimeSpan.FromMinutes(5).Ticks, (content.End - content.Start).Ticks / 20));
        return new(content.Start - margin, content.End + margin);
    }

    private static bool Overlaps(TimeWindow window, DateTimeOffset start, DateTimeOffset end) => window.Start < end && window.End >= start;

    private double Fraction(DateTimeOffset time)
    {
        double span = (range.End - range.Start).Ticks;
        return span == 0 ? 0 : Math.Clamp((time - range.Start).Ticks / span, 0, 1);
    }

    // A line goes no further than the times and the window, not into the strip's margin, so holding it at the edge
    // does not keep widening the strip and the window with it.
    private DateTimeOffset AtFraction(double fraction)
    {
        var time = range.Start.AddTicks((long)((range.End - range.Start).Ticks * Math.Clamp(fraction, 0, 1)));
        return time < content.Start ? content.Start : time > content.End ? content.End : time;
    }

    private bool Local => preferences().TimestampDisplay == TimestampDisplay.Local;

    private TimeZoneInfo DisplayZone => Local ? clock.LocalTimeZone : TimeZoneInfo.Utc;

    private TimeSpan Offset(DateTimeOffset instant) => DisplayZone.GetUtcOffset(instant);

    private DateTimeOffset Display(DateTimeOffset instant) => instant.ToOffset(Offset(instant));

    private string Typeable(DateTimeOffset instant) => DateDisplay.Timestamp(Display(instant), preferences().DateFormat, seconds: false);

    private bool TryParse(string text, out DateTimeOffset instant)
    {
        instant = default;
        if (!DateDisplay.TryParseTimestamp(text, preferences().DateFormat, out var local)) return false;
        var offset = Local ? clock.LocalTimeZone.GetUtcOffset(local) : TimeSpan.Zero;
        instant = new DateTimeOffset(local, offset);
        return true;
    }
}
