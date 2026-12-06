using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using ServiceBusWorkbench.Core.Connection;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;
using ServiceBusWorkbench.Integration.Tests.Infrastructure;
using Xunit.Abstractions;

namespace ServiceBusWorkbench.Integration.Tests;

/// <summary>
/// Replay evidence (DEC-083, owner decision D5) counts a dead-lettered copy's message expiry when it decides whether a
/// check saw every copy while none could have expired. That holds only while dead-lettering keeps the message's sequence
/// number and expiry, whether a receiver dead-letters it or its time to live ends.
/// </summary>
[Collection(ServiceBusEmulatorCollection.Name)]
public sealed class ReplayDeadLetterExpiryIntegrationTests(ITestOutputHelper output)
{
    [IntegrationFact]
    [Trait("TestCategory", "Integration")]
    public async Task A_dead_lettered_copy_keeps_its_sequence_number_and_message_expiry()
    {
        string runId = Guid.NewGuid().ToString("N");
        string queueName = $"it-dlq-expiry-{runId}";
        string byReceiver = $"by-receiver-{runId}";
        string byExpiry = $"by-expiry-{runId}";
        var queue = new EntityAddress(EntityKind.Queue, queueName);
        var admin = new ServiceBusAdministrationClient(ServiceBusEmulatorEnvironment.AdminConnectionString);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        Exception? testFailure = null;

        try
        {
            await admin.CreateQueueAsync(new CreateQueueOptions(queueName) { DeadLetteringOnMessageExpiration = true }, timeout.Token);
            await using var factory = new DirectServiceBusClientFactory();
            await factory.ConnectAsync(new ConnectionProfile("Dead-letter expiry proof", ServiceBusEmulatorEnvironment.RuntimeConnectionString,
                ServiceBusEmulatorEnvironment.AdminConnectionString), timeout.Token);
            var messages = new ServiceBusMessageService(factory);
            await using ServiceBusSender sender = factory.RuntimeClient.CreateSender(queueName);
            await sender.SendMessageAsync(new ServiceBusMessage("receiver") { MessageId = byReceiver, TimeToLive = TimeSpan.FromMinutes(10) }, timeout.Token);
            await sender.SendMessageAsync(new ServiceBusMessage("expiry") { MessageId = byExpiry, TimeToLive = TimeSpan.FromSeconds(5) }, timeout.Token);
            var active = (await messages.PeekMessagesAsync(queue, MessageBucket.Active, 10, 0, timeout.Token)).ToDictionary(message => message.MessageId);
            Write("active", active.Values);
            Assert.All(active.Values, message => Assert.NotNull(message.ExpiresAt));

            await using ServiceBusReceiver receiver = factory.RuntimeClient.CreateReceiver(queueName);
            ServiceBusReceivedMessage received = Assert.IsType<ServiceBusReceivedMessage>(
                await receiver.ReceiveMessageAsync(TimeSpan.FromSeconds(10), timeout.Token));
            Assert.Equal(byReceiver, received.MessageId);
            await receiver.DeadLetterMessageAsync(received, "replay evidence proof", cancellationToken: timeout.Token);
            var deadLetters = await DeadLettersAsync(messages, queue, receiver, timeout.Token);
            Write("dlq", deadLetters.Values);

            foreach (string id in new[] { byReceiver, byExpiry })
            {
                Assert.Equal(active[id].SequenceNumber, deadLetters[id].SequenceNumber);
                Assert.Equal(active[id].ExpiresAt, deadLetters[id].ExpiresAt);
            }
        }
        catch (Exception exception)
        {
            testFailure = exception;
            throw;
        }
        finally
        {
            await DeleteQueueAsync(admin, queueName, testFailure is null);
        }
    }

    /// <summary>
    /// A covering check must know each destination source's own time to live (#69): a status check over a topic reports the
    /// shortest default message time to live of its subscriptions, as the broker's discovery gives it.
    /// </summary>
    [IntegrationFact]
    [Trait("TestCategory", "Integration")]
    public async Task A_status_check_reports_the_shortest_time_to_live_of_the_subscriptions_it_read()
    {
        string runId = Guid.NewGuid().ToString("N");
        string topicName = $"it-source-ttl-{runId}";
        string replayId = $"replay-{runId}";
        var admin = new ServiceBusAdministrationClient(ServiceBusEmulatorEnvironment.AdminConnectionString);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        Exception? testFailure = null;

        try
        {
            await admin.CreateTopicAsync(topicName, timeout.Token);
            await admin.CreateSubscriptionAsync(new CreateSubscriptionOptions(topicName, "long"), timeout.Token);
            await admin.CreateSubscriptionAsync(
                new CreateSubscriptionOptions(topicName, "short") { DefaultMessageTimeToLive = TimeSpan.FromHours(1) }, timeout.Token);
            await using var factory = new DirectServiceBusClientFactory();
            await factory.ConnectAsync(new ConnectionProfile("Source time to live proof", ServiceBusEmulatorEnvironment.RuntimeConnectionString,
                ServiceBusEmulatorEnvironment.AdminConnectionString), timeout.Token);
            var topic = new EntityAddress(EntityKind.Topic, topicName);
            var scan = new ReplayStatusScan(new InvestigationEntityBrowser(factory), new ServiceBusMessageService(factory),
                [new ReplayStatusTarget(replayId, topic)], generation: 1);

            var batch = await scan.ContinueAsync(1_000, TimeSpan.FromSeconds(60), null, timeout.Token);

            var observation = batch.Observations.Values.Single();
            output.WriteLine($"read={observation.ReadSources?.Count}; sourceTimeToLive={observation.SourceTimeToLive}");
            Assert.Equal(2, observation.ReadSources?.Count);
            Assert.Equal(TimeSpan.FromHours(1), observation.SourceTimeToLive);
        }
        catch (Exception exception)
        {
            testFailure = exception;
            throw;
        }
        finally
        {
            using var cleanupTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                if (await admin.TopicExistsAsync(topicName, cleanupTimeout.Token)) await admin.DeleteTopicAsync(topicName, cleanupTimeout.Token);
            }
            catch when (testFailure is not null)
            {
            }
        }
    }

    // The broker moves an expired message to the DLQ lazily, when a receive reaches it.
    private static async Task<Dictionary<string, ExplorerMessage>> DeadLettersAsync(ServiceBusMessageService messages, EntityAddress queue,
        ServiceBusReceiver receiver, CancellationToken cancellationToken)
    {
        while (true)
        {
            var found = await messages.PeekMessagesAsync(queue, MessageBucket.DeadLetter, 10, 0, cancellationToken);
            if (found.Count == 2) return found.ToDictionary(message => message.MessageId);
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            foreach (var message in await receiver.ReceiveMessagesAsync(10, TimeSpan.FromSeconds(1), cancellationToken))
                await receiver.AbandonMessageAsync(message, cancellationToken: cancellationToken);
        }
    }

    private void Write(string stage, IEnumerable<ExplorerMessage> found)
    {
        foreach (var message in found)
            output.WriteLine($"{stage}: MessageId={message.MessageId}; SequenceNumber={message.SequenceNumber}; ExpiresAt={message.ExpiresAt:O}");
    }

    private static async Task DeleteQueueAsync(ServiceBusAdministrationClient admin, string queueName, bool failOnError)
    {
        using var cleanupTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            if (await admin.QueueExistsAsync(queueName, cleanupTimeout.Token))
                await admin.DeleteQueueAsync(queueName, cleanupTimeout.Token);
        }
        catch when (!failOnError)
        {
        }
    }
}
