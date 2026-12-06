using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Presentation.Investigation;

/// <summary>How far a check of the loaded list has read: <see cref="Checked"/> messages of about <see cref="Total"/>.</summary>
public sealed record ListCheckProgress(int Checked, long Total)
{
    /// <summary>The banner's title (List check 1 v1); the user asked for no explanatory text under it.</summary>
    public string Title => $"Checking {Checked:N0} of {Total:N0} for removed messages";

    public double Fraction => Total <= 0 ? 0 : Math.Min(1, (double)Checked / Total);
}

// #71, List check 1 v1 (DEC-086). A refresh reads only the messages after the last loaded one. Whether loaded messages
// are gone, or a message was dead-lettered between loaded ones (it keeps its queue sequence number), shows only in the
// broker's count; when the count says the list is out of date, the loaded part is read again in the background, and
// Delete and Replay wait for it. The emulator has no count: its background count reads every message anyway, so the
// list is brought up to date from that read, without a check.
public sealed partial class MessageBrowseWorkflow
{
    private ListCheckRun? listCheck;
    private Task currentListCheck = Task.CompletedTask;
    // The broker's count of the open list when the loaded list last matched the broker, plus the arrivals read since and
    // minus the app's deletes; another count means the loaded part changed.
    private long? matchedCount;
    // The count at which the user stopped a check; another check waits until the count changes.
    private long? stoppedAtCount;
    // Counts each opening of a list, so an emulator count started for an earlier one leaves the current one alone.
    private int listOpening;
    // Rows a check or count found gone but kept because they were checked or focused; Replay refuses them.
    private readonly HashSet<DeliveryIdentity> goneRows = [];

    private sealed class ListCheckRun(IReadOnlyList<EntityAddress> sources, MessageBucket bucket, long total,
        IReadOnlySet<DeliveryIdentity> listedAtStart, IReadOnlyDictionary<EntityAddress, long> readUpTo, bool automatic)
    {
        /// <summary>Started by automatic refresh, which stopping automatic refresh also stops.</summary>
        public bool Automatic { get; } = automatic;
        public IReadOnlyList<EntityAddress> Sources { get; } = sources;
        public MessageBucket Bucket { get; } = bucket;
        public long Total { get; } = total;
        public IReadOnlySet<DeliveryIdentity> ListedAtStart { get; } = listedAtStart;
        /// <summary>Per source, the last loaded sequence number; later messages are for the arrivals read or Load more.</summary>
        public IReadOnlyDictionary<EntityAddress, long> ReadUpTo { get; } = readUpTo;
        public CancellationTokenSource Stop { get; } = new();
        public int Checked { get; set; }
    }

    /// <summary>The check of the loaded list that is running, or null.</summary>
    public ListCheckProgress? ListCheck => listCheck is { } run ? new(run.Checked, run.Total) : null;

    /// <summary>The check that is running, or a completed task.</summary>
    public Task CurrentListCheck => currentListCheck;

    /// <summary>The emulator's background count, or a completed task when none runs.</summary>
    public Task CountsIdle => counter?.Idle ?? Task.CompletedTask;

    /// <summary>Ends the check; the list keeps what the check has changed so far.</summary>
    public void StopListCheck() => listCheck?.Stop.Cancel();

    /// <summary>Ends the check when automatic refresh started it.</summary>
    public void StopAutomaticListCheck()
    {
        if (listCheck is { Automatic: true }) StopListCheck();
    }

    /// <summary>Whether a check or count found this delivery gone from the broker while it stayed listed.</summary>
    public bool IsGone(DeliveryIdentity identity) => goneRows.Contains(identity);

    // The list is opened again or replaced: what was known about the old one no longer applies.
    private void EndListCheck()
    {
        listCheck?.Stop.Cancel();
        listCheck = null;
        matchedCount = null;
        stoppedAtCount = null;
        goneRows.Clear();
        listOpening++;
        OnPropertyChanged(nameof(ListCheck));
    }

    private IReadOnlyList<EntityAddress> ListSources() => selectedEntity!.Kind == nameof(EntityKind.Topic)
        ? selectedEntity.Children.Select(child => child.Address!).ToArray()
        : [selectedEntity.Address!];

    /// <summary>The broker's count of the open list, or null where it gives none (the emulator) or does not know it.</summary>
    private long? BrokerCount()
    {
        if (UsesObservedCounts || selectedEntity is null) return null;
        var nodes = selectedEntity.Kind == nameof(EntityKind.Topic) ? selectedEntity.Children.ToArray() : [selectedEntity];
        long total = 0;
        foreach (var node in nodes)
        {
            if (node.Observation?.Counts is not { } counts) return null;
            // A peek of the main queue also returns scheduled messages.
            long? count = bucket == MessageBucket.DeadLetter ? counts.DeadLetter.Value
                : counts.Active.Value + (counts.Scheduled.Value ?? 0);
            if (count is not { } known) return null;
            total += known;
        }
        return total;
    }

    // Rows the broker returned; rows kept only because they are checked or focused are not on the broker.
    private int ObservedRowCount() => Messages.Count(row => row.ObservationDetail.Length == 0);

    /// <summary>Reads the messages that arrived after the last loaded one, when the whole list is loaded.</summary>
    private async Task ReadNewArrivalsAsync(CancellationTokenSource cancellation)
    {
        if (pager is not { HasMore: false } list) return;
        cancellation.CancelAfter(ReadTimeout);
        var arrived = await list.LoadArrivalsAsync(PageSize(), cancellation.Token);
        if (pager != list) return;
        int before = Messages.Count;
        AddRows(arrived);
        // New messages raise the broker's count; only a count beyond them says the loaded part changed.
        matchedCount += Messages.Count - before;
    }

    /// <summary>Starts a check when the broker's count says the loaded list is out of date.</summary>
    /// <param name="automatic">Automatic refresh asks; stopping it then stops the check too.</param>
    private void CheckIfOutOfDate(bool automatic)
    {
        if (listCheck is not null || session is null || selectedEntity?.Address is null || pager is null) return;
        if (BrokerCount() is not { } count || count == stoppedAtCount) return;
        bool whole = !pager.HasMore;
        // Until the list has matched once, a whole list matches when the count equals its rows; a partly loaded one,
        // such as a watched list shown from the background cache, is checked once.
        if (matchedCount is null && whole) matchedCount = ObservedRowCount();
        if (count == matchedCount) return;
        if (Messages.Count == 0)
        {
            matchedCount = count;
            return;
        }
        stoppedAtCount = null;
        var run = new ListCheckRun(ListSources(), bucket, whole ? count : Messages.Count, rowsByKey.Keys.ToHashSet(), LoadedUpTo(),
            automatic);
        listCheck = run;
        OnPropertyChanged(nameof(ListCheck));
        currentListCheck = RunListCheckAsync(run, session, count);
    }

    private async Task RunListCheckAsync(ListCheckRun run, BrokerSession checkedSession, long count)
    {
        var reader = new DeliveryPager(checkedSession.Messages);
        reader.Reset(generation, run.Sources, run.Bucket);
        var reached = run.Sources.ToDictionary(source => source, _ => 0L);
        bool finished = false;
        try
        {
            while (reader.HasMore && !PassedLoadedPart(run, reached))
            {
                using var read = new CancellationTokenSource(ReadTimeout, clock);
                using var stopping = run.Stop.Token.Register(read.Cancel);
                var page = await reader.LoadNextAsync(DeliveryPager.MaximumPageSize, read.Token);
                if (listCheck != run) return;
                if (page.Count == 0) break;
                var covered = new Dictionary<EntityAddress, (long After, long UpTo)>();
                foreach (var source in page.GroupBy(delivery => delivery.Identity.Source))
                {
                    long last = source.Max(delivery => delivery.Identity.SequenceNumber);
                    if (last <= reached[source.Key]) continue;
                    covered[source.Key] = (reached[source.Key], last);
                    reached[source.Key] = last;
                }
                // A broker that sends nothing new would keep the check reading forever.
                if (covered.Count == 0) return;
                Reconcile(run.ListedAtStart, page.Select(delivery => delivery.Identity).ToHashSet(), page, covered, run.ReadUpTo);
                run.Checked += page.Count;
                OnPropertyChanged(nameof(ListCheck));
            }
            if (listCheck != run) return;
            // Whatever the read did not reach is gone from the broker.
            Reconcile(run.ListedAtStart, new HashSet<DeliveryIdentity>(), [],
                run.Sources.ToDictionary(source => source, source => (reached[source], long.MaxValue)), run.ReadUpTo);
            finished = true;
        }
        catch (OperationCanceledException) when (run.Stop.IsCancellationRequested)
        {
            if (listCheck == run) stoppedAtCount = count;
        }
        catch (Exception) when (listCheck == run)
        {
            BackgroundRefreshWarning?.Invoke($"Checking {selectedEntity?.Name} for removed messages failed. The list is kept; the next refresh checks again.");
        }
        finally
        {
            if (listCheck == run)
            {
                listCheck = null;
                if (finished) matchedCount = count;
                RememberWatchedPage();
                OnPropertyChanged(nameof(ListCheck));
                NotifyScope();
            }
        }
    }

    // Per source, how far the list's pager returned messages, including ones since gone. The arrivals read and Load more
    // continue after it, so a check or count adds only what lands before it.
    private IReadOnlyDictionary<EntityAddress, long> LoadedUpTo() =>
        pager?.ReturnedUpTo ?? new Dictionary<EntityAddress, long>();

    /// <summary>
    /// Before a refresh reads arrivals: forgets what the pager read ahead, which may have left the broker since, and
    /// drops rows kept only because they were checked or focused when they left it, once they are neither.
    /// </summary>
    private void PrepareRefresh()
    {
        pager?.DiscardReadAhead();
        DropReleasedRows();
    }

    /// <summary>
    /// Drops rows kept only because they were checked or focused when they left the broker, once they are neither, as a
    /// refresh that read the whole list did.
    /// </summary>
    private void DropReleasedRows()
    {
        var released = Messages.Where(row => row.ObservationDetail.Length > 0 && !row.IsSelected
            && !ReferenceEquals(row, FocusedMessage)).ToHashSet();
        if (released.Count == 0) return;
        ReconcileMessages(Messages.Where(row => !released.Contains(row)).ToArray());
        RowsRevision++;
        NotifyScope();
    }

    // The list is checked up to its last loaded message in every source.
    private static bool PassedLoadedPart(ListCheckRun run, IReadOnlyDictionary<EntityAddress, long> reached) =>
        run.ReadUpTo.All(source => reached.GetValueOrDefault(source.Key) >= source.Value);

    /// <summary>
    /// Brings the list in line with what a read returned: within each source's covered range, a row listed before the
    /// read and not <paramref name="returned"/> is gone, and a message of <paramref name="read"/> the list lacks up to its
    /// last loaded one is added in sequence order. Later messages are left to the arrivals read and Load more, which
    /// continue from there.
    /// </summary>
    private void Reconcile(IReadOnlySet<DeliveryIdentity> listedAtStart, IReadOnlySet<DeliveryIdentity> returned,
        IReadOnlyList<MessageDelivery> read, IReadOnlyDictionary<EntityAddress, (long After, long UpTo)> covered,
        IReadOnlyDictionary<EntityAddress, long> readUpTo)
    {
        var gone = Messages.Where(row => listedAtStart.Contains(row.Key) && !returned.Contains(row.Key)
            && covered.TryGetValue(row.Key.Source, out var range)
            && row.Key.SequenceNumber > range.After && row.Key.SequenceNumber <= range.UpTo).ToList();
        var added = new List<MessageDelivery>();
        bool updated = false;
        foreach (var delivery in read)
        {
            if (rowsByKey.TryGetValue(delivery.Identity, out var listed))
            {
                listed.UpdateDelivery(delivery);
                updated = true;
            }
            else if (delivery.Identity.SequenceNumber <= readUpTo.GetValueOrDefault(delivery.Identity.Source))
                added.Add(delivery);
        }
        if (!PlaceRows(gone, added) && updated)
        {
            RowsRevision++;
            NotifyScope();
        }
    }

    /// <summary>
    /// Removes <paramref name="gone"/> (keeping checked and focused rows, marked as no longer observed) and adds
    /// <paramref name="added"/> before the first row of the same source with a higher sequence number.
    /// </summary>
    /// <returns>Whether the list changed.</returns>
    private bool PlaceRows(IReadOnlyList<MessageRow> gone, IReadOnlyList<MessageDelivery> added)
    {
        var removed = new HashSet<MessageRow>();
        foreach (var row in gone)
        {
            if (row.IsSelected || ReferenceEquals(row, FocusedMessage))
            {
                row.MarkRetainedAsUnobserved();
                goneRows.Add(row.Key);
            }
            else removed.Add(row);
        }
        var newRows = added.Where(delivery => !deleted.Contains(delivery.Identity) && !rowsByKey.ContainsKey(delivery.Identity))
            .DistinctBy(delivery => delivery.Identity)
            .Select(delivery => new MessageRow(delivery, preferences.TimestampDisplay, preferences.DateFormat)).ToList();
        if (removed.Count == 0 && newRows.Count == 0) return false;
        ReconcileMessages(Merge(Messages.Where(row => !removed.Contains(row)), newRows));
        FocusedMessage ??= Messages.FirstOrDefault();
        RowsRevision++;
        NotifyScope();
        return true;
    }

    // The kept rows in their order, each new row placed before the first kept row of its source with a higher number.
    private static List<MessageRow> Merge(IEnumerable<MessageRow> kept, IReadOnlyList<MessageRow> newRows)
    {
        var pending = newRows.GroupBy(row => row.Key.Source)
            .ToDictionary(group => group.Key, group => new Queue<MessageRow>(group.OrderBy(row => row.Key.SequenceNumber)));
        var result = new List<MessageRow>();
        foreach (var row in kept)
        {
            if (pending.TryGetValue(row.Key.Source, out var waiting))
                while (waiting.Count > 0 && waiting.Peek().Key.SequenceNumber < row.Key.SequenceNumber) result.Add(waiting.Dequeue());
            result.Add(row);
        }
        result.AddRange(pending.Values.SelectMany(waiting => waiting));
        return result;
    }

    /// <summary>For a count starting on the emulator: the deliveries the open list holds from that source and bucket.</summary>
    private ListedAtStart? ListedFrom(WatchTarget target) =>
        selectedEntity?.Address is not null && bucket == target.Bucket && ListSources().Contains(target.Address)
            ? new(Messages.Where(row => row.Key.Source == target.Address).Select(row => row.Key).ToHashSet(), listOpening)
            : null;

    /// <summary>Brings the open list up to date from an emulator count, which read every message of one source.</summary>
    private void ReconcileScanned(WatchTarget target, IReadOnlySet<DeliveryIdentity> counted, ScannedList scanned)
    {
        if (scanned.Listed.Opening != listOpening || ListedFrom(target) is null || pager is null) return;
        Reconcile(scanned.Listed.Deliveries, counted, scanned.Unlisted,
            new Dictionary<EntityAddress, (long, long)> { [target.Address] = (0, long.MaxValue) }, LoadedUpTo());
        RememberWatchedPage();
    }
}
