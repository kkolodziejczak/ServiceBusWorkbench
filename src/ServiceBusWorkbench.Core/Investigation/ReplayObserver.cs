using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Core.Investigation;

/// <summary>Fresh, bounded, non-consuming namespace observations for exact replay IDs, in one press.</summary>
public sealed class ReplayObserver(IInvestigationEntityBrowser browser, IServiceBusMessageService messages,
    TimeProvider? timeProvider = null)
{
    public Task<ReplayObservationBatch> ObserveAsync(IReadOnlyList<string> ids, long generation,
        int maxDeliveries, TimeSpan timeBudget, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        return new ReplayStatusScan(browser, messages, ids, null, generation, timeProvider)
            .ContinueAsync(maxDeliveries, timeBudget, null, cancellationToken);
    }
}
