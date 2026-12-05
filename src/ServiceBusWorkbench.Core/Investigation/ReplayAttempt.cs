using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Core.Investigation;

public enum ReplaySendStatus { Confirmed, Uncertain, NotSent }
public enum ReplaySendFailure { None, Cancelled, Timeout, Authorization, EntityUnavailable, ServiceBusy, QuotaExceeded, Transport, Unknown }

/// <summary>Durable replay identity, without message bodies or connection credentials.</summary>
public sealed record ReplayAttempt(Guid AttemptId, string ProfileId, string NamespaceFingerprint,
    ReplayReservation Reservation, EntityAddress OriginalSource, long OriginalSequenceNumber,
    string OriginalFingerprint, string OriginalMessageId, DateTimeOffset RequestedAtUtc,
    ReplaySendStatus SendStatus, DateTimeOffset? SentAtUtc = null)
{
    public ReplayObservation? Observation { get; init; }

    private readonly bool copySeen;

    /// <summary>
    /// Whether a check, or a delete of the copy, has seen the replay copy at least once. Histories saved before this was
    /// recorded count an observation that lists a location.
    /// </summary>
    public bool CopySeen { get => copySeen || Observation is { Locations.Count: > 0 }; init => copySeen = value; }

    /// <summary>
    /// When the time to live of the first of the active copies the last sighting listed ends: copies in different
    /// subscriptions can expire at different times, and any one expiring makes absence ambiguous. <c>null</c> when the
    /// copies were last seen in the DLQ, were deleted, or were never seen with one.
    /// </summary>
    public DateTimeOffset? CopyExpiresAtUtc { get; init; }

    /// <summary>
    /// The copy was seen once and the latest complete check no longer finds it, so it left its destination. Only this
    /// absence counts: a copy never seen may never have arrived, such as a topic replay no subscription took, and a copy
    /// whose time to live ended before the check may have expired unprocessed.
    /// </summary>
    public bool CopyGone => CopySeen && Observation is { IsAbsent: true } && !CopyMayHaveExpired;

    /// <summary>A complete check no longer finds a copy that was seen, but the copy's time to live had ended by then.</summary>
    public bool CopyMayHaveExpired => CopySeen && Observation is { IsAbsent: true } observation
        && CopyExpiresAtUtc is { } expires && expires <= observation.CheckedAtUtc;

    /// <summary>This attempt with a new observation, remembering that its copy was seen and when that copy expires.</summary>
    public ReplayAttempt Observed(ReplayObservation observation) => this with
    {
        CopySeen = CopySeen,
        Observation = observation,
        CopyExpiresAtUtc = observation.Locations.Count == 0 ? CopyExpiresAtUtc
            : Expiry(observation.Locations)
    };

    /// <summary>The earliest time to live among these copies; DLQ copies and copies saved without one have none.</summary>
    public static DateTimeOffset? Expiry(IEnumerable<ReplayLocation> locations) => locations.Min(location => location.ExpiresAtUtc);

    public ReplayOriginalStatus OriginalStatus { get; init; }
    public bool HiddenFromHistory { get; init; }
    public ReplaySendFailure SendFailure { get; init; }
    public static string? MessageIdProblem(string? messageId) =>
        string.IsNullOrWhiteSpace(messageId) ? "Enter a message ID."
        : messageId.Length > 128 ? "Use a message ID of at most 128 characters."
        : null;

    public void Validate()
    {
        if (AttemptId == Guid.Empty || string.IsNullOrWhiteSpace(ProfileId)
            || !IsFingerprint(NamespaceFingerprint) || !IsFingerprint(OriginalFingerprint)
            || OriginalSequenceNumber < 0 || OriginalMessageId is null || RequestedAtUtc == default
            || !Enum.IsDefined(SendStatus) || !Enum.IsDefined(OriginalStatus) || !Enum.IsDefined(SendFailure) || Reservation is null
            || MessageIdProblem(Reservation.MessageId) is not null
            || (SendStatus == ReplaySendStatus.Confirmed && SentAtUtc is null))
            throw new ArgumentException("Invalid saved replay attempt.");
        ReplayLineage.ValidateFamily(Reservation.Family);
        _ = ReplayLineage.Destination(OriginalSource);
        Observation?.Validate();
    }

    private static bool IsFingerprint(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
}
