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
    // The broker's count of the open list when the loaded part last matched the broker; for a partly loaded list.
    private long? matchedCount;
    // The count at which the user stopped a check; another check waits until the count changes.
    private long? stoppedAtCount;

    private sealed class ListCheckRun(IReadOnlyList<EntityAddress> sources, MessageBucket bucket, long total,
        IReadOnlySet<DeliveryIdentity> listedAtStart, IReadOnlyDictionary<EntityAddress, long> readUpTo)
    {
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

    private void EndListCheck()
    {
        listCheck?.Stop.Cancel();
        listCheck = null;
        matchedCount = null;
        stoppedAtCount = null;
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
    private void CheckIfOutOfDate()
    {
        if (listCheck is not null || session is null || selectedEntity?.Address is null || pager is null) return;
        if (BrokerCount() is not { } count || count == stoppedAtCount) return;
        bool whole = !pager.HasMore;
        if (whole ? count == ObservedRowCount() : count == matchedCount)
        {
            matchedCount = count;
            return;
        }
        if (Messages.Count == 0)
        {
            matchedCount = count;
            return;
        }
        var sources = ListSources();
        var run = new ListCheckRun(sources, bucket, whole ? count : Messages.Count, rowsByKey.Keys.ToHashSet(), LoadedUpTo());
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
                    covered[source.Key] = (reached[source.Key], last);
                    reached[source.Key] = last;
                }
                Reconcile(run, page, covered);
                run.Checked += page.Count;
                OnPropertyChanged(nameof(ListCheck));
            }
            if (listCheck != run) return;
            // Whatever the read did not reach is gone from the broker.
            Reconcile(run, [], run.Sources.ToDictionary(source => source, source => (reached[source], long.MaxValue)));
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
                OnPropertyChanged(nameof(ListCheck));
                NotifyScope();
            }
        }
    }

    // Per source, the sequence number of the last loaded message. The arrivals read and Load more continue after it.
    private Dictionary<EntityAddress, long> LoadedUpTo() => Messages.GroupBy(row => row.Key.Source)
        .ToDictionary(group => group.Key, group => group.Max(row => row.Key.SequenceNumber));

    // The list is checked up to its last loaded message in every source.
    private static bool PassedLoadedPart(ListCheckRun run, IReadOnlyDictionary<EntityAddress, long> reached) =>
        run.ReadUpTo.All(source => reached.GetValueOrDefault(source.Key) >= source.Value);

    private void Reconcile(ListCheckRun run, IReadOnlyList<MessageDelivery> read,
        IReadOnlyDictionary<EntityAddress, (long After, long UpTo)> covered) =>
        Reconcile(run.ListedAtStart, read, covered, run.ReadUpTo);

    /// <summary>
    /// Brings the list in line with what a read returned: within each source's covered range, a row listed before the
    /// read and not returned is gone, and a returned message the list lacks up to its last loaded one is added in
    /// sequence order. Later messages are left to the arrivals read and Load more, which continue from there.
    /// </summary>
    private void Reconcile(IReadOnlySet<DeliveryIdentity> listedAtStart, IReadOnlyList<MessageDelivery> read,
        IReadOnlyDictionary<EntityAddress, (long After, long UpTo)> covered, IReadOnlyDictionary<EntityAddress, long> readUpTo)
    {
        var returned = read.Select(delivery => delivery.Identity).ToHashSet();
        var gone = Messages.Where(row => listedAtStart.Contains(row.Key) && !returned.Contains(row.Key)
            && covered.TryGetValue(row.Key.Source, out var range)
            && row.Key.SequenceNumber > range.After && row.Key.SequenceNumber <= range.UpTo).ToList();
        var added = new List<MessageDelivery>();
        foreach (var delivery in read)
        {
            if (rowsByKey.TryGetValue(delivery.Identity, out var listed)) listed.UpdateDelivery(delivery);
            else if (delivery.Identity.SequenceNumber <= readUpTo.GetValueOrDefault(delivery.Identity.Source))
                added.Add(delivery);
        }
        PlaceRows(gone, added);
    }

    /// <summary>
    /// Removes <paramref name="gone"/> (keeping checked and focused rows, marked as no longer observed) and adds
    /// <paramref name="added"/> before the first row of the same source with a higher sequence number.
    /// </summary>
    private void PlaceRows(IReadOnlyList<MessageRow> gone, IReadOnlyList<MessageDelivery> added)
    {
        var removed = new HashSet<MessageRow>();
        foreach (var row in gone)
        {
            if (row.IsSelected || ReferenceEquals(row, FocusedMessage)) row.MarkRetainedAsUnobserved();
            else removed.Add(row);
        }
        var newRows = added.Where(delivery => !deleted.Contains(delivery.Identity) && !rowsByKey.ContainsKey(delivery.Identity))
            .DistinctBy(delivery => delivery.Identity)
            .Select(delivery => new MessageRow(delivery, preferences.TimestampDisplay, preferences.DateFormat)).ToList();
        if (removed.Count == 0 && newRows.Count == 0) return;
        ReconcileMessages(Merge(Messages.Where(row => !removed.Contains(row)), newRows));
        FocusedMessage ??= Messages.FirstOrDefault();
        RowsRevision++;
        NotifyScope();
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
    private IReadOnlySet<DeliveryIdentity>? ListedFrom(WatchTarget target) =>
        selectedEntity?.Address is not null && bucket == target.Bucket && ListSources().Contains(target.Address)
            ? Messages.Where(row => row.Key.Source == target.Address).Select(row => row.Key).ToHashSet()
            : null;

    /// <summary>Brings the open list up to date from an emulator count, which read every message of one source.</summary>
    private void ReconcileScanned(WatchTarget target, ScannedList scanned)
    {
        if (ListedFrom(target) is null || pager is null) return;
        Reconcile(scanned.ListedAtStart, scanned.Messages,
            new Dictionary<EntityAddress, (long, long)> { [target.Address] = (0, long.MaxValue) }, LoadedUpTo());
    }
}
