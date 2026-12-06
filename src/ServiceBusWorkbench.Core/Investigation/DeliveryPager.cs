using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Core.Investigation;

/// <summary>
/// Pages peeked deliveries across one or more receiving sources.
/// </summary>
public sealed class DeliveryPager
{
    public const int DefaultPageSize = 50;
    public const int MaximumPageSize = 200;
    private const int BrokerPageSize = 100;

    private readonly IServiceBusMessageService _messageService;
    private readonly object _gate = new();
    private List<SourceState> _sources = [];
    private int _nextSourceIndex;
    private long _configurationVersion;
    private LoadOperation? _activeLoad;

    public DeliveryPager(IServiceBusMessageService messageService)
    {
        _messageService = messageService ?? throw new ArgumentNullException(nameof(messageService));
    }

    public bool HasMore
    {
        get
        {
            lock (_gate)
            {
                return _sources.Any(source => !source.Exhausted || source.Buffer.Count > 0);
            }
        }
    }

    /// <summary>The queues and subscriptions this pager reads.</summary>
    public IReadOnlyList<EntityAddress> Sources
    {
        get
        {
            lock (_gate)
            {
                return _sources.Select(source => source.Address).ToArray();
            }
        }
    }

    /// <summary>
    /// Per source, the sequence number up to which deliveries were returned, including ones since removed; the next
    /// page continues after it.
    /// </summary>
    public IReadOnlyDictionary<EntityAddress, long> ReturnedUpTo
    {
        get
        {
            lock (_gate)
            {
                return _sources.ToDictionary(source => source.Address, source =>
                    source.Buffer.Count > 0 ? source.Buffer.Peek().Identity.SequenceNumber - 1
                    : source.ExhaustedAfterBuffer ? long.MaxValue
                    : (source.NextSequenceNumber ?? 1) - 1);
            }
        }
    }

    /// <summary>
    /// Forgets deliveries read ahead but not returned yet, so the next page reads them from the broker again instead of
    /// returning ones that may have left it since.
    /// </summary>
    public void DiscardReadAhead()
    {
        lock (_gate)
        {
            foreach (SourceState source in _sources.Where(source => source.Buffer.Count > 0))
            {
                source.NextSequenceNumber = source.Buffer.Peek().Identity.SequenceNumber;
                source.Buffer.Clear();
                source.Exhausted = false;
                source.ExhaustedAfterBuffer = false;
            }
        }
    }

    public void Reset(
        long generation,
        IReadOnlyList<EntityAddress> sources,
        MessageBucket bucket)
    {
        ArgumentNullException.ThrowIfNull(sources);
        List<SourceState> nextSources = sources
            .Where(source => source is not null && source.Kind != EntityKind.Topic)
            .Distinct()
            .Select(source => new SourceState(source, bucket, generation))
            .ToList();

        lock (_gate)
        {
            _activeLoad?.Cancel();
            _configurationVersion++;
            _sources = nextSources;
            _nextSourceIndex = 0;
        }
    }

    public Task<IReadOnlyList<MessageDelivery>> LoadNextAsync(
        int pageSize,
        CancellationToken cancellationToken) => LoadAsync(pageSize, readOnFromEnd: false, cancellationToken);

    /// <summary>
    /// Reads the next page, first letting sources that ran out be read again from after their last delivery, so the page
    /// holds only messages that arrived since. Nothing already returned is read again; a read that fails changes nothing.
    /// </summary>
    public Task<IReadOnlyList<MessageDelivery>> LoadArrivalsAsync(
        int pageSize,
        CancellationToken cancellationToken) => LoadAsync(pageSize, readOnFromEnd: true, cancellationToken);

    private async Task<IReadOnlyList<MessageDelivery>> LoadAsync(
        int pageSize,
        bool readOnFromEnd,
        CancellationToken cancellationToken)
    {
        ValidatePageSize(pageSize);

        LoadOperation operation;
        lock (_gate)
        {
            _activeLoad?.Cancel();
            List<SourceState> sources = SnapshotSources(_sources);
            if (readOnFromEnd)
            {
                foreach (SourceState source in sources.Where(source => source.Exhausted && !source.ExhaustedAfterBuffer))
                    source.Exhausted = false;
            }
            operation = new LoadOperation(
                _configurationVersion,
                sources,
                _nextSourceIndex,
                cancellationToken);
            _activeLoad = operation;
        }

        try
        {
            IReadOnlyList<MessageDelivery> page = await LoadPageAsync(operation, pageSize).ConfigureAwait(false);
            operation.CancellationToken.ThrowIfCancellationRequested();

            lock (_gate)
            {
                if (!ReferenceEquals(_activeLoad, operation)
                    || operation.ConfigurationVersion != _configurationVersion)
                {
                    throw new OperationCanceledException(operation.CancellationToken);
                }

                _sources = operation.Sources;
                _nextSourceIndex = operation.NextSourceIndex;
            }

            return page;
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_activeLoad, operation))
                {
                    _activeLoad = null;
                }
            }

            operation.Dispose();
        }
    }

    private async Task<IReadOnlyList<MessageDelivery>> LoadPageAsync(
        LoadOperation operation,
        int pageSize)
    {
        List<MessageDelivery> page = new(pageSize);

        while (page.Count < pageSize)
        {
            operation.CancellationToken.ThrowIfCancellationRequested();
            bool madeProgress = false;
            int roundStartIndex = operation.NextSourceIndex;

            for (int offset = 0; offset < operation.Sources.Count && page.Count < pageSize; offset++)
            {
                operation.CancellationToken.ThrowIfCancellationRequested();
                if (operation.Sources.Count == 0)
                {
                    break;
                }

                int sourceIndex = (roundStartIndex + offset) % operation.Sources.Count;
                SourceState source = operation.Sources[sourceIndex];
                if (source.Buffer.Count == 0 && !source.Exhausted)
                {
                    await FillBufferAsync(
                        source,
                        Math.Min(BrokerPageSize, pageSize),
                        operation.CancellationToken).ConfigureAwait(false);
                }

                if (source.Buffer.Count == 0)
                {
                    continue;
                }

                page.Add(source.Buffer.Dequeue());
                if (source.ExhaustedAfterBuffer && source.Buffer.Count == 0)
                    source.Exhausted = true;
                operation.NextSourceIndex = (sourceIndex + 1) % operation.Sources.Count;
                madeProgress = true;
            }

            if (!madeProgress)
            {
                break;
            }
        }

        return page;
    }

    private async Task FillBufferAsync(
        SourceState source,
        int take,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<ExplorerMessage> messages = await _messageService.PeekMessagesAsync(
            source.Address,
            source.Bucket,
            take,
            source.NextSequenceNumber,
            cancellationToken).ConfigureAwait(false);

        if (messages.Count == 0)
        {
            source.Exhausted = true;
            return;
        }

        foreach (ExplorerMessage message in messages)
        {
            source.Buffer.Enqueue(new MessageDelivery(
                new DeliveryIdentity(
                    source.Generation,
                    source.Address,
                    source.Bucket,
                    message.SequenceNumber),
                message));
        }

        long maximumSequence = messages.Max(message => message.SequenceNumber);
        source.NextSequenceNumber = maximumSequence == long.MaxValue
            ? null
            : maximumSequence + 1;
        if (maximumSequence == long.MaxValue)
            source.ExhaustedAfterBuffer = true;
    }

    private static List<SourceState> SnapshotSources(IReadOnlyList<SourceState> sources)
    {
        return sources.Select(source => source.Clone()).ToList();
    }

    private static void ValidatePageSize(int pageSize)
    {
        if (pageSize is < 1 or > MaximumPageSize)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize), pageSize, $"Page size must be between 1 and {MaximumPageSize}.");
        }
    }

    private sealed class LoadOperation : IDisposable
    {
        private readonly CancellationTokenSource _cancellationSource;

        public LoadOperation(
            long configurationVersion,
            List<SourceState> sources,
            int nextSourceIndex,
            CancellationToken cancellationToken)
        {
            ConfigurationVersion = configurationVersion;
            Sources = sources;
            NextSourceIndex = nextSourceIndex;
            _cancellationSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        }

        public long ConfigurationVersion { get; }
        public List<SourceState> Sources { get; }
        public int NextSourceIndex { get; set; }
        public CancellationToken CancellationToken => _cancellationSource.Token;

        public void Cancel() => _cancellationSource.Cancel();

        public void Dispose() => _cancellationSource.Dispose();
    }

    private sealed class SourceState
    {
        public SourceState(EntityAddress address, MessageBucket bucket, long generation)
        {
            Address = address ?? throw new ArgumentNullException(nameof(address));
            Bucket = bucket;
            Generation = generation;
        }

        private SourceState(SourceState source)
        {
            Address = source.Address;
            Bucket = source.Bucket;
            Generation = source.Generation;
            NextSequenceNumber = source.NextSequenceNumber;
            Exhausted = source.Exhausted;
            ExhaustedAfterBuffer = source.ExhaustedAfterBuffer;
            Buffer = new Queue<MessageDelivery>(source.Buffer);
        }

        public EntityAddress Address { get; }
        public MessageBucket Bucket { get; }
        public long Generation { get; }
        public long? NextSequenceNumber { get; set; }
        public bool Exhausted { get; set; }
        public bool ExhaustedAfterBuffer { get; set; }
        public Queue<MessageDelivery> Buffer { get; } = [];

        public SourceState Clone() => new(this);
    }
}
