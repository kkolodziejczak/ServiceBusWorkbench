using ServiceBusWorkbench.Core.Connection;

namespace ServiceBusWorkbench.Core.Investigation;

public sealed record InvestigationProfile(
    string Id,
    ConnectionProfile Connection,
    string ColorHex = "#0069FA",
    string WarningMessage = "");

public enum TimestampDisplay { Utc, Local }
public enum DateDisplayFormat { Windows, Iso, DayFirst, MonthFirst, NamedMonth }

public sealed record WatchPreference(string ScopeKey, bool? Active, bool? DeadLetter, bool? Included = null);

public sealed record WorkspacePreferences
{
    public IReadOnlyList<InvestigationProfile> Profiles { get; init; } =
        [new("local-emulator", ConnectionProfileDefaults.LocalEmulator)];
    public string SelectedProfileId { get; init; } = "local-emulator";
    public bool CloseToTray { get; init; } = true;
    public bool NotificationsEnabled { get; init; } = true;
    public bool AutoConnectOnSwitch { get; init; }
    public bool WasConnected { get; init; }
    public bool LogExpanded { get; init; } = false;
    public TimestampDisplay TimestampDisplay { get; init; }
    public DateDisplayFormat DateFormat { get; init; }
    // Null is the pre-selector default layout; an explicit selection is global across profiles.
    public IReadOnlyList<string>? MessageColumns { get; init; }
    public IReadOnlyList<string>? MessageColumnOrder { get; init; }
    public int QueuePageSize { get; init; } = 50;
    public int TopicPageSize { get; init; } = 50;
    public int SubscriptionPageSize { get; init; } = 50;
    public int SearchTimeBudgetSeconds { get; init; } = 30;
    public int SearchDeliveryBudget { get; init; } = 10_000;
    /// <summary>Messages further apart than this start a new found time window (Time windows 1).</summary>
    public int TimeWindowGapMinutes { get; init; } = 15;
    /// <summary>How many messages the Load button reads; <see cref="LoadAllAmount"/> reads every remaining one.</summary>
    public int LoadAmount { get; init; } = 50;
    public const int LoadAllAmount = 0;
    public int AutoRefreshSeconds { get; init; }
    public string SelectedEntityPath { get; init; } = "";
    public bool DeadLetter { get; init; }
    public double WindowWidth { get; init; } = 1200;
    public double WindowHeight { get; init; } = 800;
    public IReadOnlyDictionary<string, IReadOnlyList<WatchPreference>> Watches { get; init; } =
        new Dictionary<string, IReadOnlyList<WatchPreference>>();
    public IReadOnlyDictionary<string, IReadOnlyList<ReplayFamilyState>> ReplayFamilies { get; init; } =
        new Dictionary<string, IReadOnlyList<ReplayFamilyState>>();
    public IReadOnlyList<ReplayAttempt> ReplayAttempts { get; init; } = [];
}

public sealed record PreferencesLoadResult(WorkspacePreferences Preferences, string? Warning = null);

public interface IWorkspacePreferencesStore
{
    Task<PreferencesLoadResult> LoadAsync(CancellationToken cancellationToken);
    Task SaveAsync(WorkspacePreferences preferences, CancellationToken cancellationToken);
}
