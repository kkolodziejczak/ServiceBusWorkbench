using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Presentation.Investigation;

public sealed record ReplayHistoryRow(ReplayAttempt Attempt, WorkspacePreferences Preferences, bool CanRemove = false,
    bool BrokerAvailable = true, bool CanDeleteOriginal = false)
{
    public string OriginalMessageId => Attempt.OriginalMessageId;
    public string DisplayOriginalId => CompactId(OriginalMessageId);
    public string DisplayReplayId => CompactId(MessageId);
    public string OriginalSearchName => "Find original " + OriginalMessageId;
    public string ReplaySearchName => "Find replay " + MessageId;
    public string RemoveName => "Remove from history " + MessageId;
    public string Destination => FormatAddress(ReplayLineage.Destination(Attempt.OriginalSource));
    public string OriginalSourceName => Attempt.OriginalSource.Name;
    public ReplayHistorySource SourceLocation => new(Attempt.OriginalSource);
    public string ObservationTime => Attempt.Observation is { } observation
        ? "Checked " + Format(observation.CheckedAtUtc, multiline: true)
        : "";
    /// <summary>The original's source as filters show it: "orders", or "order-events / billing".</summary>
    public string OriginalSourceText => Attempt.OriginalSource.TopicName is null ? Attempt.OriginalSource.Name
        : Attempt.OriginalSource.TopicName + " / " + Attempt.OriginalSource.Name;
    /// <summary>The send status as filters show it.</summary>
    public string SendText => SendSummary;
    private static string CompactId(string id) => id.Length <= 24 ? id : id[..12] + "\u2026" + id[^8..];
    private static string FormatAddress(EntityAddress source) => source.TopicName is null
        ? source.Name + " (" + source.Kind + ")" : source.TopicName + " / " + source.Name;
    public string MessageId => Attempt.Reservation.MessageId;
    public string Sent => (Attempt.SendStatus == ReplaySendStatus.Confirmed ? "Sent " : "Requested ")
        + Format(Attempt.SentAtUtc ?? Attempt.RequestedAtUtc, multiline: true) + " · "
        + (Attempt.SendStatus == ReplaySendStatus.Confirmed ? "Accepted" : SendSummary);
    private string SendSummary => Attempt.SendStatus switch
    {
        ReplaySendStatus.Confirmed => "Accepted by broker",
        ReplaySendStatus.Uncertain => "Send uncertain",
        _ => "Not sent"
    };
    public bool HasDeadLetterCopy => Attempt.Observation?.Locations.Any(location => location.Bucket == MessageBucket.DeadLetter) == true;
    public IReadOnlyList<ReplayHistoryState> ObservedStates
    {
        get
        {
            if (Attempt.Observation is not { } observation) return [new("Not checked")];
            if (observation.Locations.Count == 0)
                return [AbsentNeverSeen ? new(NeverSeen, IsProblem: true)
                    : Attempt.CopyMayHaveExpired ? new(MayHaveExpired, IsProblem: true)
                    : new(observation.IsAbsent ? "Not found" : "Incomplete / unavailable", IsProblem: !observation.IsAbsent)];
            var states = observation.Locations
                .GroupBy(location => location.Bucket == MessageBucket.DeadLetter ? "DLQ" : location.State)
                .OrderByDescending(group => group.Key == "DLQ")
                .ThenBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase)
                .Select(group => new ReplayHistoryState($"{group.Count()} {group.Key}", group.Key == "DLQ"));
            return observation.IsComplete ? states.ToArray()
                : states.Append(new ReplayHistoryState("Partial coverage", IsProblem: true)).ToArray();
        }
    }
    public string Observation => string.Join(" \u00b7 ", ObservedStates.Select(state => state.Label));
    public string ObservationTimeTooltip => Attempt.Observation is not { } observation ? ""
        : $"{observation.SourceCount} receiving sources; {observation.ScannedDeliveries} deliveries scanned. Active and DLQ. "
            + (observation.Limitation ?? "Pending topic schedules and forwarding outside this namespace are not covered.");
    public string ObservationReason
    {
        get
        {
            string diagnostic = Describe(Attempt.SendFailure);
            if (diagnostic.Length > 0) return diagnostic;
            if (Attempt.Observation is not { } observation) return "";
            return !observation.IsComplete ? "Scan incomplete. " + (observation.Limitation ?? "Absence has not been established.")
                : AbsentNeverSeen ? NeverSeenReason
                : Attempt.CopyMayHaveExpired ? MayHaveExpiredReason
                : AbsentNotCovered ? NotCoveredReason
                : "";
        }
    }
    public bool HasObservationReason => ObservationReason.Length > 0;
    public string Original => Attempt.OriginalStatus switch
    {
        ReplayOriginalStatus.Deleted => "Deleted",
        ReplayOriginalStatus.Uncertain => "Delete uncertain",
        ReplayOriginalStatus.Unavailable => "Unavailable",
        _ => "Retained"
    };
    public string Detail
    {
        get
        {
            string diagnostic = Describe(Attempt.SendFailure);
            string send = SendSummary + ". " + (diagnostic.Length == 0 ? "" : diagnostic + "\n");
            if (Attempt.Observation is not { } observation) return send + "Active/DLQ status has not been checked. Check before manually retrying.";
            string result = AbsentNeverSeen
                    ? "Not found in active messages or DLQ during the last complete scan. " + NeverSeenReason
                        + " It may never have arrived, so Delete original stays unavailable."
                : Attempt.CopyMayHaveExpired
                    ? "Not found in active messages or DLQ during the last complete scan. " + MayHaveExpiredReason
                        + " It may not have been processed, so Delete original stays unavailable."
                : AbsentNotCovered
                    ? "Not found in active messages or DLQ during the last complete scan. " + NotCoveredReason
                        + " Delete original stays unavailable."
                : observation.IsAbsent ? "Not found in active messages or DLQ during the last complete scan. API processing is not verified."
                : observation.Locations.Count > 0 ? "Last observed in: " + string.Join("; ", observation.Locations.Select(location =>
                    (location.Source.TopicName is null ? location.Source.Name : location.Source.TopicName + " / " + location.Source.Name)
                    + " \u00b7 " + location.State)) + "."
                : "The scan was incomplete; absence has not been established.";
            return send + result + "\nLast checked: " + Format(observation.CheckedAtUtc)
                + $" \u00b7 {observation.SourceCount} receiving sources \u00b7 Active and DLQ \u00b7 {observation.ScannedDeliveries} deliveries scanned."
                + (observation.Limitation is null ? "" : "\n" + observation.Limitation)
                + "\nLast observation only; pending topic schedules and forwarding outside this namespace are not covered.";
        }
    }
    /// <summary>A complete check finds no copy, but no check ever saw one, so it may never have arrived (decision 4a).</summary>
    private bool AbsentNeverSeen => Attempt.Observation is { IsAbsent: true } && !Attempt.CopySeen;
    /// <summary>A complete check finds no copy, but no check saw the copies while none could have expired (DEC-083).</summary>
    private bool AbsentNotCovered => Attempt.Observation is { IsAbsent: true } && !Attempt.Evidence.Covered;
    private const string NotCoveredReason =
        "The replay was not seen by a complete check while it could still be processed, so its absence proves nothing.";
    private const string NeverSeen = "Never seen";
    private const string NeverSeenReason = "The replay was never seen in its destination.";
    private const string MayHaveExpired = "May have expired";
    private string MayHaveExpiredReason => Attempt.Evidence.EarliestExpiryUtc is { } ended && ended != ReplayCopyEvidence.UnknownExpiry
        ? $"Its time to live ended {Format(ended)}, before or within minutes of this check."
        : "It was seen before the app recorded time to live, so its absence does not prove it was processed.";

    /// <summary>User-facing text for the allowlisted failure category saved with an attempt; never exception text.</summary>
    private static string Describe(ReplaySendFailure failure) => failure switch
    {
        ReplaySendFailure.Cancelled => "Send cancelled or connection changed. Check status before retrying.",
        ReplaySendFailure.Timeout => "Send timed out. Check status before retrying.",
        ReplaySendFailure.Authorization => "Authorization failed. Check the connection credentials and permissions.",
        ReplaySendFailure.EntityUnavailable => "Destination unavailable. Check the destination entity.",
        ReplaySendFailure.ServiceBusy => "Service busy. Check status before retrying.",
        ReplaySendFailure.QuotaExceeded => "Broker quota exceeded. Check destination capacity.",
        ReplaySendFailure.Transport => "Transport error. Check the connection and status before retrying.",
        ReplaySendFailure.Unknown => "Send failed. Check the connection and status before retrying.",
        _ => ""
    };

    private string Format(DateTimeOffset instant, bool multiline = false)
    {
        var value = Preferences.TimestampDisplay == TimestampDisplay.Utc ? instant.ToUniversalTime() : instant.ToLocalTime();
        return (multiline ? DateDisplay.TwoLineTimestamp(value, Preferences.DateFormat) : DateDisplay.Timestamp(value, Preferences.DateFormat))
            + (Preferences.TimestampDisplay == TimestampDisplay.Utc ? " UTC" : " Local");
    }
}

public sealed record ReplayHistoryState(string Label, bool IsDeadLetter = false, bool IsProblem = false)
{
    public bool IsActive => Label.EndsWith(" Active", StringComparison.Ordinal);
    public bool IsUnchecked => Label == "Not checked";
}

public sealed record ReplayHistorySource(EntityAddress Address)
{
    public string SourceTopic => Address.TopicName ?? string.Empty;
    public string SourceName => Address.Name;
    public bool IsSubscription => Address.Kind == EntityKind.Subscription;
    public string SourceDetail => IsSubscription
        ? $"Topic: {SourceTopic}\nSubscription: {SourceName}"
        : $"{Address.Kind}: {SourceName}";
}
