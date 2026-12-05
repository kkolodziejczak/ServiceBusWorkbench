using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Core.Investigation;

public enum DeliverySearchStopReason
{
    Completed,
    MaxDeliveries,
    TimeBudget,
    Canceled,
    SourceFailure,
    Superseded
}

public sealed record DeliverySearchSourceFailure(
    EntityAddress Source,
    MessageBucket Bucket,
    string Detail);

public sealed record DeliverySearchResult(
    IReadOnlyList<MessageDelivery> Matches,
    int ScannedDeliveries,
    bool IsComplete,
    DeliverySearchStopReason StopReason,
    IReadOnlyList<DeliverySearchSourceFailure> SourceFailures);

/// <summary>
/// Performs a bounded, non-consuming search over the receiving sources in a connection.
/// </summary>
public sealed class DeliverySearch
{
    public const int DefaultMaxDeliveries = 10_000;
    public static readonly TimeSpan DefaultTimeBudget = TimeSpan.FromSeconds(30);

    private const int BrokerBatchSize = 100;
    private readonly IServiceBusMessageService _messageService;
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();
    private List<SourceState> _sources = [];
    private int _nextSourceIndex;
    private long _configurationVersion;
    private ScanOperation? _activeScan;
    private Func<MessageDelivery, bool>? _matches;

    public DeliverySearch(IServiceBusMessageService messageService, TimeProvider? timeProvider = null)
    {
        _messageService = messageService ?? throw new ArgumentNullException(nameof(messageService));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public void Reset(
        long generation,
        IReadOnlyList<EntityAddress> sources,
        MessageSearchQuery query,
        bool defaultMessageId = false)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(query);

        EntityAddress[] receivingSources = sources
            .Where(source => source is not null && source.Kind != EntityKind.Topic)
            .Distinct().ToArray();
        ResetSources(
            receivingSources.Select(source => new SourceState(source, generation, MessageBucket.Active))
                .Concat(receivingSources.Select(source => new SourceState(source, generation, MessageBucket.DeadLetter)))
                .ToList(),
            delivery => query.Matches(delivery.Message.MessageId, delivery.Message.CorrelationId, defaultMessageId));
    }

    internal void ResetBucket(long generation, IReadOnlyList<EntityAddress> receivingSources, MessageBucket bucket,
        Func<MessageDelivery, bool> matches) =>
        ResetSources(receivingSources.Select(source => new SourceState(source, generation, bucket)).ToList(), matches);

    private void ResetSources(List<SourceState> sources, Func<MessageDelivery, bool> matches)
    {
        lock (_gate)
        {
            _activeScan?.Cancel();
            _configurationVersion++;
            _sources = sources;
            _nextSourceIndex = 0;
            _matches = matches;
        }
    }

    /// <param name="progress">Receives the number of deliveries read by this call, every page of 100.</param>
    public async Task<DeliverySearchResult> ScanNextAsync(
        int maxDeliveries = DefaultMaxDeliveries,
        TimeSpan? timeBudget = null,
        CancellationToken cancellationToken = default,
        IProgress<int>? progress = null)
    {
        ValidateLimits(maxDeliveries, timeBudget);
        TimeSpan budget = timeBudget ?? DefaultTimeBudget;

        ScanOperation operation;
        lock (_gate)
        {
            if (_matches is null)
            {
                throw new InvalidOperationException("Reset must be called before scanning.");
            }

            _activeScan?.Cancel();
            operation = new ScanOperation(
                _configurationVersion,
                SnapshotSources(_sources),
                _nextSourceIndex,
                _matches,
                cancellationToken);
            _activeScan = operation;
        }

        var matches = new List<MessageDelivery>();
        var failures = new List<DeliverySearchSourceFailure>();
        int scanned = 0;
        long startedAt = _timeProvider.GetTimestamp();
        DeliverySearchStopReason stopReason = DeliverySearchStopReason.Completed;
        bool timeBudgetElapsed = false;

        try
        {
            while (scanned < maxDeliveries && !HasBudgetElapsed(startedAt, budget))
            {
                operation.CancellationToken.ThrowIfCancellationRequested();
                if (operation.Sources.Count == 0)
                {
                    break;
                }

                bool madeProgress = false;
                int roundStartIndex = operation.NextSourceIndex;
                // Each round reads ahead only among its own remaining sources, and cancels what it did not reach.
                await using var readAhead = new ReadAhead(this, operation, startedAt, budget);
                for (int offset = 0; offset < operation.Sources.Count && scanned < maxDeliveries; offset++)
                {
                    operation.CancellationToken.ThrowIfCancellationRequested();
                    if (HasBudgetElapsed(startedAt, budget))
                    {
                        break;
                    }

                    int sourceIndex = (roundStartIndex + offset) % operation.Sources.Count;
                    SourceState source = operation.Sources[sourceIndex];
                    if (source.Exhausted || source.FailedThisScan)
                    {
                        continue;
                    }

                    if (source.Buffer.Count == 0)
                    {
                        try
                        {
                            readAhead.Start(sourceIndex, Math.Min(operation.Sources.Count - offset, maxDeliveries - scanned));
                            await readAhead.FillAsync(source).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (TimeBudgetExceededException)
                        {
                            timeBudgetElapsed = true;
                            break;
                        }
                        catch (Exception exception)
                        {
                            source.FailedThisScan = true;
                            failures.Add(CreateFailure(source, exception));
                            continue;
                        }
                    }

                    if (timeBudgetElapsed || HasBudgetElapsed(startedAt, budget))
                    {
                        timeBudgetElapsed = true;
                        break;
                    }

                    if (source.Buffer.Count == 0)
                    {
                        continue;
                    }

                    MessageDelivery delivery = source.Buffer.Dequeue();
                    if (source.ExhaustedAfterBuffer && source.Buffer.Count == 0)
                    {
                        source.Exhausted = true;
                    }
                    scanned++;
                    if (scanned % BrokerBatchSize == 0) progress?.Report(scanned);
                    madeProgress = true;
                    operation.NextSourceIndex = (sourceIndex + 1) % operation.Sources.Count;

                    if (operation.Matches(delivery))
                    {
                        matches.Add(delivery);
                    }
                }

                if (timeBudgetElapsed || HasBudgetElapsed(startedAt, budget))
                {
                    timeBudgetElapsed = true;
                    break;
                }

                if (!madeProgress)
                {
                    break;
                }
            }

            stopReason = DetermineStopReason(operation, scanned, maxDeliveries, startedAt, budget, failures, timeBudgetElapsed);
        }
        catch (OperationCanceledException)
        {
            stopReason = DeliverySearchStopReason.Canceled;
        }

        try
        {
            bool committed = Commit(operation);
            if (!committed)
            {
                // A Reset or a newer scan has replaced this operation. Never expose
                // rows or counters produced from the superseded source configuration.
                return new DeliverySearchResult(
                    [],
                    0,
                    false,
                    DeliverySearchStopReason.Superseded,
                    []);
            }

            bool complete = committed && IsComplete(operation.Sources, failures);
            return new DeliverySearchResult(matches, scanned, complete, stopReason, failures);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_activeScan, operation))
                {
                    _activeScan = null;
                }
            }

            operation.Dispose();
        }
    }

    private const int ParallelPeeks = 4;

    /// <summary>
    /// Peeks the empty sources a round is about to visit ahead of it, up to four at a time. A page only changes its source
    /// when the round visits that source, in order, so a fast source's deliveries are used as soon as the round reaches
    /// it, a stalled one delays only what comes after it, and a page the round never reached is dropped unread.
    /// </summary>
    private sealed class ReadAhead(DeliverySearch search, ScanOperation operation, long startedAt, TimeSpan budget) : IAsyncDisposable
    {
        private readonly Dictionary<SourceState, Task<IReadOnlyList<ExplorerMessage>>> pages = [];
        private readonly CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(operation.CancellationToken);

        /// <summary>
        /// Starts peeks for the empty ones of the next <paramref name="count"/> sources from <paramref name="fromIndex"/>,
        /// in round order, while fewer than four pages are pending.
        /// </summary>
        public void Start(int fromIndex, int count)
        {
            List<SourceState> sources = operation.Sources;
            for (int offset = 0; offset < Math.Min(count, sources.Count) && pages.Count < ParallelPeeks; offset++)
            {
                SourceState source = sources[(fromIndex + offset) % sources.Count];
                if (source.Buffer.Count == 0 && !source.Exhausted && !source.FailedThisScan && !pages.ContainsKey(source))
                {
                    pages[source] = search.PeekPageAsync(source, stop.Token, startedAt, budget);
                }
            }
        }

        /// <summary>Waits for the source's page, peeked ahead or now, and puts it in the source; it fails the way a direct peek would.</summary>
        public async Task FillAsync(SourceState source)
        {
            Task<IReadOnlyList<ExplorerMessage>> page = pages.Remove(source, out var ahead)
                ? ahead
                : search.PeekPageAsync(source, stop.Token, startedAt, budget);
            ApplyPage(source, await page.ConfigureAwait(false));
        }

        public async ValueTask DisposeAsync()
        {
            stop.Cancel();
            foreach (Task page in pages.Values)
            {
                try
                {
                    await page.ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // A page the round never reached is dropped; its source is simply read again next time.
                }
            }

            stop.Dispose();
        }
    }

    // Reads the source's next page without changing the source, so it can run ahead of the round.
    private async Task<IReadOnlyList<ExplorerMessage>> PeekPageAsync(
        SourceState source,
        CancellationToken cancellationToken,
        long startedAt,
        TimeSpan budget)
    {
        TimeSpan remaining = budget - _timeProvider.GetElapsedTime(startedAt);
        if (remaining <= TimeSpan.Zero)
        {
            throw new TimeBudgetExceededException();
        }

        using var requestCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            Task<IReadOnlyList<ExplorerMessage>> request = _messageService.PeekMessagesAsync(
                source.Address,
                source.Bucket,
                BrokerBatchSize,
                source.NextSequenceNumber,
                requestCancellation.Token);
            Task timeout = Task.Delay(remaining, _timeProvider, requestCancellation.Token);
            Task completed = await Task.WhenAny(request, timeout).ConfigureAwait(false);
            if (completed == timeout)
            {
                _ = request.ContinueWith(
                    static task => _ = task.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
                cancellationToken.ThrowIfCancellationRequested();
                requestCancellation.Cancel();
                throw new TimeBudgetExceededException();
            }

            return await request.ConfigureAwait(false);
        }
        finally
        {
            // Cancel the delay as soon as the broker task has completed so a
            // completed search does not retain a timer for the rest of its budget.
            requestCancellation.Cancel();
        }
    }

    // Puts a peeked page in its source when the round visits it: an empty page means the source is exhausted.
    private static void ApplyPage(SourceState source, IReadOnlyList<ExplorerMessage> messages)
    {
        if (messages.Count == 0)
        {
            source.Exhausted = true;
            return;
        }

        foreach (ExplorerMessage message in messages)
        {
            source.Buffer.Enqueue(new MessageDelivery(
                new DeliveryIdentity(source.Generation, source.Address, source.Bucket, message.SequenceNumber),
                message));
        }

        long maximumSequence = messages.Max(message => message.SequenceNumber);
        source.NextSequenceNumber = maximumSequence == long.MaxValue
            ? null
            : maximumSequence + 1;
        if (maximumSequence == long.MaxValue)
        {
            source.ExhaustedAfterBuffer = true;
        }
    }

    private static DeliverySearchSourceFailure CreateFailure(SourceState source, Exception exception)
    {
        return new DeliverySearchSourceFailure(
            source.Address,
            source.Bucket,
            $"Peeking messages failed ({exception.GetType().Name}).");
    }

    private bool Commit(ScanOperation operation)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_activeScan, operation)
                || operation.ConfigurationVersion != _configurationVersion)
            {
                return false;
            }

            _sources = operation.Sources;
            _nextSourceIndex = operation.NextSourceIndex;
            return true;
        }
    }

    private DeliverySearchStopReason DetermineStopReason(
        ScanOperation operation,
        int scanned,
        int maxDeliveries,
        long startedAt,
        TimeSpan budget,
        IReadOnlyList<DeliverySearchSourceFailure> failures,
        bool timeBudgetElapsed)
    {
        if (IsComplete(operation.Sources, failures))
        {
            return DeliverySearchStopReason.Completed;
        }

        if (scanned >= maxDeliveries)
        {
            return DeliverySearchStopReason.MaxDeliveries;
        }

        if (timeBudgetElapsed || _timeProvider.GetElapsedTime(startedAt) >= budget)
        {
            return DeliverySearchStopReason.TimeBudget;
        }

        return failures.Count > 0
            ? DeliverySearchStopReason.SourceFailure
            : DeliverySearchStopReason.Completed;
    }

    private bool HasBudgetElapsed(long startedAt, TimeSpan budget) =>
        _timeProvider.GetElapsedTime(startedAt) >= budget;

    private sealed class TimeBudgetExceededException : Exception
    {
    }

    private static bool IsComplete(
        IReadOnlyList<SourceState> sources,
        IReadOnlyList<DeliverySearchSourceFailure> failures)
    {
        return failures.Count == 0
            && sources.All(source => source.Exhausted && source.Buffer.Count == 0);
    }

    private static List<SourceState> SnapshotSources(IReadOnlyList<SourceState> sources) =>
        sources.Select(source => source.Clone()).ToList();

    private static void ValidateLimits(int maxDeliveries, TimeSpan? timeBudget)
    {
        if (maxDeliveries < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDeliveries), maxDeliveries, "Maximum deliveries must be positive.");
        }

        if (timeBudget is { } budget && budget <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeBudget), timeBudget, "Time budget must be positive.");
        }
    }

    private sealed class ScanOperation : IDisposable
    {
        private readonly CancellationTokenSource _cancellationSource;

        public ScanOperation(
            long configurationVersion,
            List<SourceState> sources,
            int nextSourceIndex,
            Func<MessageDelivery, bool> matches,
            CancellationToken cancellationToken)
        {
            ConfigurationVersion = configurationVersion;
            Sources = sources;
            NextSourceIndex = nextSourceIndex;
            Matches = matches;
            _cancellationSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        }

        public long ConfigurationVersion { get; }
        public List<SourceState> Sources { get; }
        public int NextSourceIndex { get; set; }
        public Func<MessageDelivery, bool> Matches { get; }
        public CancellationToken CancellationToken => _cancellationSource.Token;

        public void Cancel() => _cancellationSource.Cancel();

        public void Dispose() => _cancellationSource.Dispose();
    }

    private sealed class SourceState
    {
        public SourceState(EntityAddress address, long generation, MessageBucket bucket)
        {
            Address = address ?? throw new ArgumentNullException(nameof(address));
            Generation = generation;
            Bucket = bucket;
        }

        private SourceState(SourceState source)
        {
            Address = source.Address;
            Generation = source.Generation;
            Bucket = source.Bucket;
            NextSequenceNumber = source.NextSequenceNumber;
            Exhausted = source.Exhausted;
            ExhaustedAfterBuffer = source.ExhaustedAfterBuffer;
            Buffer = new Queue<MessageDelivery>(source.Buffer);
        }

        public EntityAddress Address { get; }
        public long Generation { get; }
        public MessageBucket Bucket { get; }
        public long? NextSequenceNumber { get; set; }
        public bool Exhausted { get; set; }
        public bool ExhaustedAfterBuffer { get; set; }
        public bool FailedThisScan { get; set; }
        public Queue<MessageDelivery> Buffer { get; } = [];

        public SourceState Clone() => new(this);
    }
}
