using Azure.Identity;
using Azure.Messaging.ServiceBus;
using ServiceBusWorkbench.Core.Connection;
using ServiceBusWorkbench.Core.Investigation;

namespace ServiceBusWorkbench.Core.ServiceBus;

/// <summary>Dedicated DLQ-only receiver; settlement errors are not automatically retried.</summary>
public sealed class DlqDeleteReceiver : IDlqDeleteReceiver
{
    private readonly ServiceBusClient client;
    private readonly ServiceBusReceiver receiver;

    public DlqDeleteReceiver(ConnectionProfile profile, EntityAddress source)
    {
        _ = ReplayLineage.Destination(source);
        var options = new ServiceBusClientOptions { RetryOptions = new ServiceBusRetryOptions { MaxRetries = 0, TryTimeout = TimeSpan.FromSeconds(30) } };
        client = profile.AuthenticationMode == ConnectionAuthenticationMode.AzureCli
            ? new ServiceBusClient(profile.FullyQualifiedNamespace, new AzureCliCredential(), options)
            : new ServiceBusClient(profile.RuntimeConnectionString, options);
        var receiverOptions = new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter, ReceiveMode = ServiceBusReceiveMode.PeekLock, PrefetchCount = 0 };
        receiver = source.Kind == EntityKind.Subscription ? client.CreateReceiver(source.TopicName, source.Name, receiverOptions)
            : client.CreateReceiver(source.Name, receiverOptions);
    }

    public Task<IReadOnlyList<ServiceBusReceivedMessage>> ReceiveAsync(int take, CancellationToken cancellationToken) =>
        receiver.ReceiveMessagesAsync(take, TimeSpan.FromSeconds(5), cancellationToken);

    /// <summary>The delivery with this sequence number, even while another receiver holds its lock; <c>null</c> when it is gone.</summary>
    public async Task<ServiceBusReceivedMessage?> PeekAsync(long sequenceNumber, CancellationToken cancellationToken)
    {
        var message = await receiver.PeekMessageAsync(sequenceNumber, cancellationToken).ConfigureAwait(false);
        return message?.SequenceNumber == sequenceNumber ? message : null;
    }

    public Task CompleteAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken) =>
        receiver.CompleteMessageAsync(message, cancellationToken);

    public Task AbandonAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken) =>
        receiver.AbandonMessageAsync(message, cancellationToken: cancellationToken);

    public async ValueTask DisposeAsync()
    {
        try { await receiver.DisposeAsync().ConfigureAwait(false); }
        finally { await client.DisposeAsync().ConfigureAwait(false); }
    }
}
