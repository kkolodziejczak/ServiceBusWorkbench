using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ServiceBusWorkbench.Core.Investigation;

namespace ServiceBusWorkbench.Presentation.Investigation;

/// <summary>A found window or preset as a button: what it says, the period it selects, and whether it is the window.</summary>
public sealed record TimeWindowChoice(string Label, TimeWindow Window, int Count = 0, bool IsCurrent = false);

/// <summary>One bar of the time strip: its height relative to the tallest, and whether it lies in the window.</summary>
public sealed record TimeStripBar(double Height, bool InWindow);

/// <summary>A label on the time strip's axis at a fraction of its width.</summary>
public sealed record TimeStripTick(double Fraction, string Label);

/// <summary>
/// Selects dead-letter messages by enqueue time (Time windows 1): found runs, presets, From/To, a strip whose two lines
/// set the window, and Select all in window, which loads pages until one ends after the window. A window checks exactly
/// the loaded messages inside it.
/// </summary>
public sealed class TimeWindowViewModel : ObservableObject
{
    public const int BarCount = 48;
    private const int MaxFound = 3;
    private const int MaxTicks = 6;

    private readonly InvestigationWorkspace workspace;
    private MessageBrowseWorkflow Browse => workspace.Browse;
    private TimeWindow? window;
    private TimeWindow range = new(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
    private IReadOnlyList<TimeWindowChoice> found = [];
    private IReadOnlyList<TimeWindowChoice> presets = [];
    private IReadOnlyList<TimeStripBar> bars = [];
    private IReadOnlyList<TimeStripTick> ticks = [];
    private string fromText = "", toText = "";
    private string? inputError;
    private bool isAvailable, isLoading, stopLoading;
    private int loaded;

    public TimeWindowViewModel(InvestigationWorkspace workspace)
    {
        this.workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        Browse.PropertyChanged += BrowseChanged;
        workspace.PropertyChanged += WorkspaceChanged;
        Recompute();
    }

    /// <summary>Only a dead-letter list with loaded messages has time windows.</summary>
    public bool IsAvailable { get => isAvailable; private set => SetProperty(ref isAvailable, value); }

    /// <summary>Runs of loaded messages split by gaps longer than the Settings gap, newest first.</summary>
    public IReadOnlyList<TimeWindowChoice> Found { get => found; private set => SetProperty(ref found, value); }

    public IReadOnlyList<TimeWindowChoice> Presets { get => presets; private set => SetProperty(ref presets, value); }

    public TimeWindow? Window { get => window; private set => SetProperty(ref window, value); }

    /// <summary>The period the strip shows: every loaded message and the window, with a margin.</summary>
    public TimeWindow Range { get => range; private set => SetProperty(ref range, value); }

    public IReadOnlyList<TimeStripBar> Bars { get => bars; private set => SetProperty(ref bars, value); }

    public IReadOnlyList<TimeStripTick> Ticks { get => ticks; private set => SetProperty(ref ticks, value); }

    public bool HasWindow => window is not null;

    public string StartLabel => window is null ? "" : Clock(window.Start);

    public string EndLabel => window is null ? "" : Clock(window.End);

    public double StartFraction => window is null ? 0 : Fraction(window.Start);

    public double EndFraction => window is null ? 1 : Fraction(window.End);

    /// <summary>"40 selected · 10:00–10:39 UTC" while a window is set.</summary>
    public string Summary => window is null ? "" : $"{Browse.SelectedCount.ToString("N0", CultureInfo.CurrentCulture)} selected · "
        + $"{Clock(window.Start)}–{Clock(window.End)} {Zone}";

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
    public string? InputError { get => inputError; private set => SetProperty(ref inputError, value); }

    public bool IsLoading { get => isLoading; private set => SetProperty(ref isLoading, value); }

    /// <summary>How many messages are loaded while Select all in window reads more.</summary>
    public int Loaded { get => loaded; private set => SetProperty(ref loaded, value); }

    /// <summary>Sets the window and checks exactly the loaded messages inside it.</summary>
    public void Choose(TimeWindow chosen)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        Window = chosen;
        InputError = null;
        SetProperty(ref fromText, Typeable(chosen.Start), nameof(FromText));
        SetProperty(ref toText, Typeable(chosen.End), nameof(ToText));
        Browse.SetChecked(row => Enqueued(row) is { } time && chosen.Contains(time));
        Recompute();
    }

    /// <summary>Moves the start line to a fraction of the strip, to the nearest minute, never past the end.</summary>
    public void MoveStart(double fraction)
    {
        var time = AtFraction(fraction);
        Choose(new(time, window is { } current && current.End > time ? current.End : time));
    }

    /// <summary>Moves the end line to a fraction of the strip, to the nearest minute, never before the start.</summary>
    public void MoveEnd(double fraction)
    {
        var time = AtFraction(fraction);
        Choose(new(window is { } current && current.Start < time ? current.Start : time, time));
    }

    /// <summary>Loads pages until one has no message at or before the window's end, then checks the window's messages.</summary>
    public async Task SelectAllInWindowAsync()
    {
        if (window is null || IsLoading) return;
        IsLoading = true;
        stopLoading = false;
        try
        {
            while (!stopLoading && Browse.CanLoadMore)
            {
                var before = Browse.Messages.Select(row => row.Key).ToHashSet();
                await Browse.LoadMoreAsync();
                Loaded = Browse.Messages.Count;
                if (!Browse.Messages.Any(row => !before.Contains(row.Key) && Enqueued(row) <= window.End)) break;
            }
        }
        finally
        {
            IsLoading = false;
            if (window is { } current) Choose(current);
        }
    }

    /// <summary>Ends Select all in window after the page being read.</summary>
    public void StopLoading() => stopLoading = true;

    private void Typed()
    {
        if (!TryParse(fromText, out var start) || !TryParse(toText, out var end))
        {
            InputError = $"Enter times like {Typeable(workspace.Clock.GetUtcNow())}.";
            return;
        }
        if (end < start) { InputError = "To must not be before From."; return; }
        Choose(new(start, end.AddMinutes(1).AddTicks(-1)));
    }

    private void BrowseChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MessageBrowseWorkflow.CountSummary)) Recompute();
        else if (e.PropertyName == nameof(MessageBrowseWorkflow.SelectedCount)) OnPropertyChanged(nameof(Summary));
    }

    private void WorkspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InvestigationWorkspace.Preferences)) Recompute();
    }

    private void Recompute()
    {
        var times = Browse.IsDeadLetter ? Browse.Messages.Select(Enqueued).OfType<DateTimeOffset>().ToArray() : [];
        IsAvailable = times.Length > 0;
        var now = workspace.Clock.GetUtcNow();
        Found = TimeWindows.Found(times, TimeSpan.FromMinutes(workspace.Preferences.TimeWindowGapMinutes)).Take(MaxFound)
            .Select(run => new TimeWindowChoice(Label(run.Window, now) + $" · {run.Count.ToString("N0", CultureInfo.CurrentCulture)}",
                run.Window, run.Count, run.Window == window)).ToArray();
        Presets = TimeWindows.Presets(now, Offset(now))
            .Select(preset => new TimeWindowChoice(preset.Label, preset.Window, IsCurrent: preset.Window == window)).ToArray();
        Range = StripRange(times);
        int[] counts = TimeWindows.Histogram(times, Range, BarCount);
        int tallest = Math.Max(1, counts.Max());
        double span = (Range.End - Range.Start).Ticks;
        Bars = counts.Select((count, index) => new TimeStripBar((double)count / tallest,
            window is { } current && Overlaps(current, Range.Start.AddTicks((long)(span * index / BarCount)),
                Range.Start.AddTicks((long)(span * (index + 1) / BarCount))))).ToArray();
        Ticks = TimeWindows.Ticks(Range, MaxTicks, Offset(Range.Start))
            .Select(tick => new TimeStripTick(Fraction(tick), Clock(tick))).ToArray();
        OnPropertyChanged(nameof(HasWindow));
        OnPropertyChanged(nameof(StartLabel));
        OnPropertyChanged(nameof(EndLabel));
        OnPropertyChanged(nameof(StartFraction));
        OnPropertyChanged(nameof(EndFraction));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(Zone));
    }

    private TimeWindow StripRange(IReadOnlyList<DateTimeOffset> times)
    {
        var all = window is null ? times : [.. times, window.Start, window.End];
        if (all.Count == 0) return new(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1));
        DateTimeOffset first = all.Min(), last = all.Max();
        var margin = TimeSpan.FromTicks(Math.Max(TimeSpan.FromMinutes(5).Ticks, (last - first).Ticks / 20));
        return new(first - margin, last + margin);
    }

    private static bool Overlaps(TimeWindow window, DateTimeOffset start, DateTimeOffset end) => window.Start < end && window.End >= start;

    private double Fraction(DateTimeOffset time)
    {
        double span = (range.End - range.Start).Ticks;
        return span == 0 ? 0 : Math.Clamp((time - range.Start).Ticks / span, 0, 1);
    }

    private DateTimeOffset AtFraction(double fraction)
    {
        var time = range.Start.AddTicks((long)((range.End - range.Start).Ticks * Math.Clamp(fraction, 0, 1)));
        long minute = TimeSpan.TicksPerMinute;
        return new DateTimeOffset((time.UtcTicks + minute / 2) / minute * minute, TimeSpan.Zero);
    }

    private string Label(TimeWindow run, DateTimeOffset now)
    {
        var start = Display(run.Start);
        var end = Display(run.End);
        if (start.Date != end.Date) return $"{Typeable(run.Start)}–{Typeable(run.End)}";
        var today = Display(now).Date;
        string day = start.Date == today ? "" : start.Date == today.AddDays(-1) ? "Yesterday "
            : DateDisplay.Date(start.DateTime, workspace.Preferences.DateFormat) + " ";
        return $"{day}{Clock(run.Start)}–{Clock(run.End)}";
    }

    private bool Local => workspace.Preferences.TimestampDisplay == TimestampDisplay.Local;

    private TimeSpan Offset(DateTimeOffset instant) => Local ? workspace.Clock.LocalTimeZone.GetUtcOffset(instant) : TimeSpan.Zero;

    private DateTimeOffset Display(DateTimeOffset instant) => instant.ToOffset(Offset(instant));

    private string Clock(DateTimeOffset instant) => Display(instant).ToString("HH:mm", CultureInfo.CurrentCulture);

    private string Typeable(DateTimeOffset instant) => DateDisplay.Timestamp(Display(instant), workspace.Preferences.DateFormat, seconds: false);

    private bool TryParse(string text, out DateTimeOffset instant)
    {
        instant = default;
        if (!DateDisplay.TryParseTimestamp(text, workspace.Preferences.DateFormat, out var local)) return false;
        var offset = Local ? workspace.Clock.LocalTimeZone.GetUtcOffset(local) : TimeSpan.Zero;
        instant = new DateTimeOffset(local, offset);
        return true;
    }

    private static DateTimeOffset? Enqueued(MessageRow row) => row.Delivery.Message.EnqueuedTime;
}
