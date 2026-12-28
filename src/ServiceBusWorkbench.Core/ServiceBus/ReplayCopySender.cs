using Azure.Identity;
using Azure.Messaging.ServiceBus;
using ServiceBusWorkbench.Core.Connection;
using ServiceBusWorkbench.Core.Investigation;

namespace ServiceBusWorkbench.Core.ServiceBus;

/// <summary>A replay ready to send, so callers outside Core never handle the SDK message.</summary>
public sealed record ReplayCopy(EntityAddress Destination, ServiceBusMessage Message)
{
    public static ReplayCopy Create(MessageDelivery delivery, ReplayReservation reservation, string? editedBody) =>
        new(ReplayLineage.Destination(delivery.Identity.Source), ReplayLineage.CreateMessage(delivery, reservation, editedBody));
}

public interface IReplayCopySender : IAsyncDisposable
{
    Task SendAsync(ReplayCopy copy, CancellationToken cancellationToken) => SendAsync(copy.Destination, copy.Message, cancellationToken);

    Task SendAsync(EntityAddress destination, ServiceBusMessage message, CancellationToken cancellationToken);
}

/// <summary>
/// A dedicated client prevents automatic SDK retries from duplicating an uncertain replay. One instance serves a whole
/// replay run: its connection and one sender per destination are opened once and closed when it is disposed.
/// </summary>
public sealed class ReplayCopySender : IReplayCopySender
{
    private readonly ServiceBusClient client;
    private readonly Dictionary<string, ServiceBusSender> senders = new(StringComparer.Ordinal);

    public ReplayCopySender(ConnectionProfile profile)
    {
        var options = new ServiceBusClientOptions { RetryOptions = new ServiceBusRetryOptions { MaxRetries = 0, TryTimeout = TimeSpan.FromSeconds(30) } };
        client = profile.AuthenticationMode == ConnectionAuthenticationMode.AzureCli
            ? new ServiceBusClient(profile.FullyQualifiedNamespace, new AzureCliCredential(), options)
            : new ServiceBusClient(profile.RuntimeConnectionString, options);
    }

    public Task SendAsync(EntityAddress destination, ServiceBusMessage message, CancellationToken cancellationToken)
    {
        if (destination.Kind is not (EntityKind.Queue or EntityKind.Topic) || string.IsNullOrWhiteSpace(destination.Name))
            throw new ArgumentException("Replay destination must be a queue or topic.", nameof(destination));
        if (!senders.TryGetValue(destination.Name, out var sender))
            senders.Add(destination.Name, sender = client.CreateSender(destination.Name));
        return sender.SendMessageAsync(message, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        // Closing must not turn a confirmed send into an apparent failure, so cleanup errors are ignored.
        foreach (var sender in senders.Values)
        {
            try { await sender.DisposeAsync(); }
            catch (Exception) { }
        }
        senders.Clear();
        await client.DisposeAsync();
    }
}
