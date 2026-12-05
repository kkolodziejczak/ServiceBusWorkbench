using System.IO;
using System.Reflection;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using ServiceBusWorkbench.App.Investigation;
using ServiceBusWorkbench.Core.Connection;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App.Tests;

public sealed class ReplayHistoryCleanupTests
{
    private static readonly ConnectionProfile Profile = ConnectionProfileDefaults.LocalEmulator;
    private static readonly EntityAddress Source = new(EntityKind.Queue, "orders");
    private static readonly EntityAddress Payments = new(EntityKind.Queue, "payments");
    private static readonly EntityAddress OrderEvents = new(EntityKind.Topic, "order-events");
    private static readonly EntityAddress Billing = new(EntityKind.Subscription, "billing", "order-events");
    private static readonly EntityAddress Shipping = new(EntityKind.Subscription, "shipping", "order-events");
    private static readonly ServiceBusReceivedMessage OriginalReceived = ServiceBusModelFactory.ServiceBusReceivedMessage(
        body: BinaryData.FromString("original body"), messageId: "original-order", sequenceNumber: 7,
        enqueuedTime: new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task CheckStatus_SavesCompleteFoundAndAbsentObservationsAndKeepsThemAfterReload()
    {
        var delivery = OriginalDelivery();
        var family = Family(delivery);
        var found = Attempt(delivery, family, 1, "replay-found");
        var absent = Attempt(delivery, family, 2, "replay-absent");
        var store = new Store(found, absent);
        var messages = new Messages();
        messages.Add(Source, MessageBucket.Active, ReplayCopy(found, 30));
        await using (var workspace = await OpenAsync(store, messages, new Receiver()))
        {
            await workspace.CheckReplayStatusAsync(workspace.CurrentReplayHistory);

            var checkedFound = store.Saved.ReplayAttempts.Single(item => item.AttemptId == found.AttemptId);
            var checkedAbsent = store.Saved.ReplayAttempts.Single(item => item.AttemptId == absent.AttemptId);
            Assert.True(checkedFound.Observation!.IsComplete);
            Assert.Single(checkedFound.Observation.Locations);
            Assert.Equal(MessageBucket.Active, Assert.Single(checkedFound.Observation.Locations).Bucket);
            Assert.True(checkedAbsent.Observation!.IsAbsent);
            Assert.NotEqual(default, checkedAbsent.Observation.CheckedAtUtc);
        }

        await using var reloaded = await OpenAsync(store, messages, new Receiver());
        Assert.True(reloaded.Preferences.ReplayAttempts.Single(item => item.AttemptId == absent.AttemptId).Observation!.IsAbsent);
    }

    [Fact]
    public async Task CheckStatus_ContinuesWhereTheLastPressStoppedAndShowsHowFarItGot()
    {
        var delivery = OriginalDelivery();
        var attempt = Attempt(delivery, Family(delivery), 1, "replay-found");
        var store = new Store(attempt) { DeliveryBudget = 1_000 };
        var messages = new Messages();
        messages.Add(Source, MessageBucket.Active, Enumerable.Range(1, 1_500)
            .Select(sequence => sequence == 1_200 ? ReplayCopy(attempt, sequence) : Message($"other-{sequence}", sequence)).ToArray());
        await using var workspace = await OpenAsync(store, messages, new Receiver());
        var seen = new List<ReplayStatusCheck?>();
        workspace.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(workspace.StatusCheck)) seen.Add(workspace.StatusCheck); };

        await workspace.CheckReplayStatusAsync(workspace.CurrentReplayHistory);

        var paused = Assert.Single(store.Saved.ReplayAttempts).Observation!;
        Assert.False(paused.IsComplete);
        Assert.Empty(paused.Locations);
        Assert.Equal(new ReplayStatusCheck(1_000, 1, false), workspace.StatusCheck);
        Assert.Contains(seen, check => check is { IsRunning: true, ScannedDeliveries: > 0 });

        await workspace.CheckReplayStatusAsync(workspace.CurrentReplayHistory);

        var finished = Assert.Single(store.Saved.ReplayAttempts).Observation!;
        Assert.True(finished.IsComplete);
        Assert.Equal(1_500, finished.ScannedDeliveries);
        Assert.Equal(MessageBucket.Active, Assert.Single(finished.Locations).Bucket);
        Assert.Null(workspace.StatusCheck);
    }

    [Fact]
    public async Task CheckStatus_OfChosenAttemptsObservesOnlyThoseAndIgnoresOnesNoLongerInHistory()
    {
        var delivery = OriginalDelivery();
        var family = Family(delivery);
        ReplayAttempt chosen = Attempt(delivery, family, 1, "replay-chosen"), other = Attempt(delivery, family, 2, "replay-other");
        var store = new Store(chosen, other);
        var messages = new Messages();
        messages.Add(Source, MessageBucket.Active, [ReplayCopy(chosen, 1), ReplayCopy(other, 2)]);
        await using var workspace = await OpenAsync(store, messages, new Receiver());
        var stranger = Attempt(delivery, family, 3, "replay-stranger");

        await workspace.CheckReplayStatusAsync([chosen, stranger]);

        var saved = store.Saved.ReplayAttempts;
        Assert.Equal(MessageBucket.Active,
            Assert.Single(saved.Single(attempt => attempt.AttemptId == chosen.AttemptId).Observation!.Locations).Bucket);
        Assert.Null(saved.Single(attempt => attempt.AttemptId == other.AttemptId).Observation);
        Assert.DoesNotContain(saved, attempt => attempt.AttemptId == stranger.AttemptId);
    }

    [Fact]
    public async Task CheckStatus_PeekFailureIsIncompleteAndCannotCreateAbsence()
    {
        var delivery = OriginalDelivery();
        var attempt = Attempt(delivery, Family(delivery), 1, "replay-absent");
        var store = new Store(attempt);
        var messages = new Messages { Failure = (Source, MessageBucket.DeadLetter) };
        await using var workspace = await OpenAsync(store, messages, new Receiver());

        await workspace.CheckReplayStatusAsync(workspace.CurrentReplayHistory);

        var result = Assert.Single(store.Saved.ReplayAttempts).Observation!;
        Assert.False(result.IsComplete);
        Assert.False(result.IsAbsent);
        Assert.False(string.IsNullOrWhiteSpace(result.Limitation));
    }

    [Fact]
    public async Task CheckStatus_OfTheSameIdSentToAnotherDestinationStartsOverAndReadsThatDestination()
    {
        var orders = OriginalDelivery();
        var payments = new MessageDelivery(new DeliveryIdentity(1, Payments, MessageBucket.DeadLetter, 7), Explorer(OriginalReceived));
        // Histories saved before reviewed IDs had to be unique can hold one ID sent to two destinations.
        var toOrders = Attempt(orders, Family(orders), 1, "m-1");
        var toPayments = Attempt(payments, Family(payments), 1, "m-1");
        var store = new Store(toOrders, toPayments) { DeliveryBudget = 1_000 };
        var messages = new Messages();
        messages.Add(Source, MessageBucket.Active, Enumerable.Range(1, 1_500).Select(sequence => Message($"other-{sequence}", sequence)).ToArray());
        messages.Add(Payments, MessageBucket.Active, ReplayCopy(toPayments, 3));
        await using var workspace = await OpenAsync(store, messages, new Receiver(), new Browser(Source, Payments));
        await workspace.CheckReplayStatusAsync([toOrders]);
        Assert.False(store.Saved.ReplayAttempts.Single(attempt => attempt.AttemptId == toOrders.AttemptId).Observation!.IsComplete);

        await workspace.CheckReplayStatusAsync([toPayments]);

        var observed = store.Saved.ReplayAttempts.Single(attempt => attempt.AttemptId == toPayments.AttemptId).Observation!;
        Assert.False(observed.IsAbsent);
        Assert.Equal(Payments, Assert.Single(observed.Locations).Source);
    }

    [Fact]
    public async Task CheckStatus_PausedNoticeStaysWhileTheHistoryStillHoldsItsReplays()
    {
        var delivery = OriginalDelivery();
        var attempt = Attempt(delivery, Family(delivery), 1, "replay-one");
        var store = new Store(attempt) { DeliveryBudget = 1_000 };
        var messages = new Messages();
        messages.Add(Source, MessageBucket.Active, Enumerable.Range(1, 1_500).Select(sequence => Message($"other-{sequence}", sequence)).ToArray());
        var copy = CopyReceived(attempt, 2_000);
        await using var workspace = await OpenAsync(store, messages, new Receiver { Deliver = copy });
        await workspace.CheckReplayStatusAsync(workspace.CurrentReplayHistory);
        Assert.Equal(new ReplayStatusCheck(1_000, 1, false), workspace.StatusCheck);

        // The paused check was not complete, so deleting the copy keeps the row (DEC-070 as amended) and the check can
        // still continue for it.
        await workspace.DeleteAsync([Delivery(copy)]);

        Assert.Single(workspace.CurrentReplayHistory);
        Assert.Equal(new ReplayStatusCheck(1_000, 1, false), workspace.StatusCheck);
    }

    [Fact]
    public async Task CheckStatus_OfOnlyUnsentReplaysReadsNothingAndKeepsThePausedCheckOfOthers()
    {
        var delivery = OriginalDelivery();
        var family = Family(delivery) with { LastAttempt = 2 };
        ReplayAttempt sent = Attempt(delivery, family, 1, "replay-one"), unsent = Attempt(delivery, family, 2, "replay-two", ReplaySendStatus.NotSent);
        var store = new Store(sent, unsent) { DeliveryBudget = 1_000 };
        var messages = new Messages();
        messages.Add(Source, MessageBucket.Active, Enumerable.Range(1, 1_500).Select(sequence => Message($"other-{sequence}", sequence)).ToArray());
        await using var workspace = await OpenAsync(store, messages, new Receiver());
        await workspace.CheckReplayStatusAsync([sent]);

        await workspace.CheckReplayStatusAsync([unsent]);

        Assert.Null(store.Saved.ReplayAttempts.Single(attempt => attempt.AttemptId == unsent.AttemptId).Observation);
        await workspace.CheckReplayStatusAsync([sent]);
        Assert.Equal(1_500, store.Saved.ReplayAttempts.Single(attempt => attempt.AttemptId == sent.AttemptId).Observation!.ScannedDeliveries);
    }

    [Fact]
    public async Task DeleteOriginal_StaysBlockedWhileTheReplayWasNeverSeenInItsDestination()
    {
        var delivery = OriginalDelivery();
        var attempt = Attempt(delivery, Family(delivery), 1, "replay-one");
        var store = new Store(attempt);
        var messages = new Messages();
        messages.Add(Source, MessageBucket.DeadLetter, Explorer(OriginalReceived));
        await using var workspace = await OpenAsync(store, messages, new Receiver());

        var prepared = await workspace.PrepareReplayCleanupAsync(attempt);

        Assert.Null(prepared);
        var saved = Assert.Single(store.Saved.ReplayAttempts);
        Assert.True(saved.Observation!.IsAbsent);
        Assert.False(saved.CopySeen);
        Assert.False(workspace.CanReviewReplayOriginalCleanup(saved));
        Assert.Contains(workspace.Activity, entry => entry.Message.Contains("never seen in its destination"));
    }

    [Fact]
    public async Task DeleteOriginal_IsAllowedOnceACheckSawTheCopyAndALaterCheckFindsItGone()
    {
        var delivery = OriginalDelivery();
        var attempt = Attempt(delivery, Family(delivery), 1, "replay-one");
        var store = new Store(attempt);
        var messages = new Messages();
        messages.Add(Source, MessageBucket.Active, ReplayCopy(attempt, 30));
        messages.Add(Source, MessageBucket.DeadLetter, Explorer(OriginalReceived));
        await using var workspace = await OpenAsync(store, messages, new Receiver());
        await workspace.CheckReplayStatusAsync(workspace.CurrentReplayHistory);
        messages.Add(Source, MessageBucket.Active);

        await workspace.CheckReplayStatusAsync(workspace.CurrentReplayHistory);

        var saved = Assert.Single(store.Saved.ReplayAttempts);
        Assert.True(saved.CopyGone);
        Assert.True(workspace.CanReviewReplayOriginalCleanup(saved));
        Assert.NotNull(await workspace.PrepareReplayCleanupAsync(saved));
    }

    [Fact]
    public async Task DeleteOriginal_StaysBlockedWhenTheSeenCopyExpiredBeforeTheCheckThatMissedIt()
    {
        var delivery = OriginalDelivery();
        var attempt = Attempt(delivery, Family(delivery), 1, "replay-one");
        var store = new Store(attempt);
        var messages = new Messages();
        var expires = DateTimeOffset.UtcNow.AddSeconds(-1);
        messages.Add(Source, MessageBucket.Active, ReplayCopy(attempt, 30) with { ExpiresAt = expires });
        messages.Add(Source, MessageBucket.DeadLetter, Explorer(OriginalReceived));
        await using var workspace = await OpenAsync(store, messages, new Receiver());
        await workspace.CheckReplayStatusAsync(workspace.CurrentReplayHistory);
        Assert.Equal(expires, Assert.Single(Assert.Single(store.Saved.ReplayAttempts).Copies).ExpiresAtUtc);
        messages.Add(Source, MessageBucket.Active);

        var prepared = await workspace.PrepareReplayCleanupAsync(workspace.CurrentReplayHistory.Single());

        Assert.Null(prepared);
        var saved = Assert.Single(store.Saved.ReplayAttempts);
        Assert.True(saved.Observation!.IsAbsent);
        Assert.True(saved.CopyMayHaveExpired);
        Assert.False(saved.CopyGone);
        Assert.False(workspace.CanReviewReplayOriginalCleanup(saved));
        Assert.Contains(workspace.Activity, entry => entry.Message.Contains("may have expired unprocessed"));
    }

    [Fact]
    public async Task DeletingACopyForgetsItsExpirySoTheNextCompleteCheckFindsItGone()
    {
        var original = OriginalDelivery();
        var expired = DateTimeOffset.UtcNow.AddMinutes(-5);
        var attempt = Attempt(original, Family(original), 1, "replay-one").Observed(new(DateTimeOffset.UtcNow.AddMinutes(-10), false, 1, 1,
            [new ReplayLocation(Source, MessageBucket.Active, "Main queue", 30, expired)], "Paused."));
        var store = new Store(attempt);
        var copy = CopyReceived(attempt, 30);
        await using var workspace = await OpenAsync(store, new Messages(), new Receiver { Deliver = copy });

        await workspace.DeleteAsync([Delivery(copy)]);
        await workspace.CheckReplayStatusAsync(workspace.CurrentReplayHistory);

        var saved = Assert.Single(store.Saved.ReplayAttempts);
        Assert.Equal(new ReplayCopy(Source, 30, MessageBucket.DeadLetter, null, ReplayCopyState.Deleted), Assert.Single(saved.Copies));
        Assert.True(saved.CopyGone);
    }

    [Fact]
    public async Task DeletingOneCopyKeepsTheExpiryOfTheCopyStillListed()
    {
        var original = OriginalDelivery();
        var expires = DateTimeOffset.UtcNow.AddMinutes(-5);
        var attempt = Attempt(original, Family(original), 1, "replay-one").Observed(new(DateTimeOffset.UtcNow, true, 1, 2, [
            new ReplayLocation(Source, MessageBucket.Active, "Main queue", 30, expires.AddHours(1)),
            new ReplayLocation(Source, MessageBucket.Active, "Main queue", 31, expires)]));
        var store = new Store(attempt);
        var copy = CopyReceived(attempt, 30);
        await using var workspace = await OpenAsync(store, new Messages(), new Receiver { Deliver = copy });

        await workspace.DeleteAsync([Delivery(copy)]);

        var saved = Assert.Single(store.Saved.ReplayAttempts);
        Assert.Equal(expires, saved.Copies.Single(copy => copy.State == ReplayCopyState.Present).ExpiresAtUtc);
        Assert.Equal(31, Assert.Single(saved.Observation!.Locations).SequenceNumber);
    }

    [Fact]
    public async Task DeleteOriginal_IsOfferedPastAHiddenSiblingThatTheHistoryCannotCheckAndPreparingChecksItAfresh()
    {
        var delivery = OriginalDelivery();
        var family = Family(delivery) with { LastAttempt = 2 };
        var mine = Gone(Attempt(delivery, family, 1, "replay-one"));
        // A hidden sibling whose last observation no longer proves absence: the history cannot check it.
        var hidden = Attempt(delivery, family, 2, "replay-two") with
        {
            HiddenFromHistory = true, CopySeen = true,
            Observation = new(DateTimeOffset.UtcNow, false, 1, 1, [], "A copy was deleted after this check.")
        };
        var store = new Store(mine, hidden);
        var messages = new Messages();
        messages.Add(Source, MessageBucket.Active, ReplayCopy(hidden, 31));
        messages.Add(Source, MessageBucket.DeadLetter, Explorer(OriginalReceived));
        await using var workspace = await OpenAsync(store, messages, new Receiver());

        Assert.True(workspace.CanReviewReplayOriginalCleanup(mine));
        // The fresh check finds the hidden sibling's copy, so the delete is not prepared.
        Assert.Null(await workspace.PrepareReplayCleanupAsync(mine));
    }

    [Fact]
    public async Task PrepareCleanup_IsBlockedByAPresentReplayOfTheSameOriginalFromAnotherProfileOfTheNamespace()
    {
        var delivery = OriginalDelivery();
        var family = Family(delivery) with { LastAttempt = 2 };
        var mine = Gone(Attempt(delivery, family, 1, "replay-one"));
        var others = Attempt(delivery, family, 2, "replay-two") with { ProfileId = "other", Observation = FoundObservation() };
        var store = new Store(mine, others) { WithOtherProfile = true };
        var messages = new Messages();
        messages.Add(Source, MessageBucket.Active, ReplayCopy(others, 30));
        messages.Add(Source, MessageBucket.DeadLetter, Explorer(OriginalReceived));
        await using var workspace = await OpenAsync(store, messages, new Receiver());

        Assert.False(workspace.CanReviewReplayOriginalCleanup(mine));
        Assert.Null(await workspace.PrepareReplayCleanupAsync(mine));
    }

    [Fact]
    public async Task DeletingACopySeenActiveAndDeadLetteredSinceDropsItsActiveSighting()
    {
        var original = OriginalDelivery();
        var attempt = Attempt(original, Family(original), 1, "replay-one") with
        {
            Observation = new(DateTimeOffset.UtcNow, true, 1, 1, [new ReplayLocation(Source, MessageBucket.Active, "Main queue", 30)])
        };
        var store = new Store(attempt);
        var copy = CopyReceived(attempt, 30);
        await using var workspace = await OpenAsync(store, new Messages(), new Receiver { Deliver = copy });

        await workspace.DeleteAsync([Delivery(copy)]);

        var saved = Assert.Single(store.Saved.ReplayAttempts);
        Assert.True(saved.HiddenFromHistory);
        Assert.True(saved.CopySeen);
    }

    [Fact]
    public async Task RemoveHistory_HidesOnlyEligibleAttemptAndPreservesItsLineage()
    {
        var delivery = OriginalDelivery();
        var family = Family(delivery) with { LastAttempt = 2 };
        var first = Gone(Attempt(delivery, family, 1, "replay-one"));
        var sibling = Attempt(delivery, family, 2, "replay-two", ReplaySendStatus.Uncertain);
        var store = new Store(first, sibling);
        store.SeedReplayFamily(family);
        await using var workspace = await OpenAsync(store, new Messages(), new Receiver());

        Assert.True(workspace.CanRemoveReplayHistory(first));
        Assert.True(await workspace.RemoveReplayHistoryAsync(first));

        Assert.DoesNotContain(workspace.CurrentReplayHistory, item => item.AttemptId == first.AttemptId);
        Assert.Contains(workspace.CurrentReplayHistory, item => item.AttemptId == sibling.AttemptId);
        Assert.True(workspace.CurrentReplayAttempts.Single(item => item.AttemptId == first.AttemptId).HiddenFromHistory);
        Assert.Equal(2, store.Saved.ReplayAttempts.Count);
        Assert.Equal(2, Assert.Single(store.Saved.ReplayFamilies["profile"]).LastAttempt);
        Assert.Equal(ReplaySendStatus.Uncertain, store.Saved.ReplayAttempts.Single(item => item.AttemptId == sibling.AttemptId).SendStatus);
    }

    [Theory]
    [InlineData("unchecked")]
    [InlineData("incomplete")]
    [InlineData("found")]
    [InlineData("not-sent")]
    [InlineData("never-seen")]
    [InlineData("may-have-expired")]
    public async Task RemoveHistory_RequiresACopyThatACompleteCheckFoundGone(string state)
    {
        var delivery = OriginalDelivery();
        var attempt = state switch
        {
            "unchecked" => Attempt(delivery, Family(delivery), 1, "replay-one"),
            "incomplete" => Attempt(delivery, Family(delivery), 1, "replay-one") with { Observation = PartialAbsence() },
            "found" => Attempt(delivery, Family(delivery), 1, "replay-one") with { Observation = FoundObservation() },
            "not-sent" => Gone(Attempt(delivery, Family(delivery), 1, "replay-one", ReplaySendStatus.NotSent)),
            "never-seen" => Attempt(delivery, Family(delivery), 1, "replay-one") with { Observation = CompleteAbsence() },
            "may-have-expired" => Attempt(delivery, Family(delivery), 1, "replay-one") with { CopySeen = true, Observation = CompleteAbsence() },
            _ => throw new ArgumentOutOfRangeException(nameof(state))
        };
        await using var workspace = await OpenAsync(new Store(attempt), new Messages(), new Receiver());

        Assert.False(workspace.CanRemoveReplayHistory(attempt));
        Assert.False(await workspace.RemoveReplayHistoryAsync(attempt));
        Assert.Contains(workspace.CurrentReplayHistory, item => item.AttemptId == attempt.AttemptId);
    }

    [Fact]
    public async Task RemoveHistory_UsesCurrentPersistedObservationAndRejectsOtherProfile()
    {
        var delivery = OriginalDelivery();
        var family = Family(delivery);
        var stored = Attempt(delivery, family, 1, "replay-one");
        var staleAbsence = Gone(stored);
        var store = new Store(stored);
        await using var workspace = await OpenAsync(store, new Messages(), new Receiver());

        Assert.False(workspace.CanRemoveReplayHistory(staleAbsence));
        Assert.False(await workspace.RemoveReplayHistoryAsync(staleAbsence));
        var other = new InvestigationProfile("other", Profile);
        await workspace.ApplyPreferencesAsync(workspace.Preferences with { Profiles = [.. workspace.Preferences.Profiles, other] });
        Assert.True(await workspace.SwitchProfileAsync(other));

        Assert.False(workspace.CanRemoveReplayHistory(staleAbsence));
        Assert.False(await workspace.RemoveReplayHistoryAsync(staleAbsence));
        Assert.False(store.Saved.ReplayAttempts.Single().HiddenFromHistory);
    }

    [Fact]
    public async Task RemoveHistory_SaveFailureLeavesVisibleAndUnhiddenAttempt()
    {
        var delivery = OriginalDelivery();
        var attempt = Gone(Attempt(delivery, Family(delivery), 1, "replay-one"));
        var store = new Store(attempt);
        await using var workspace = await OpenAsync(store, new Messages(), new Receiver());
        store.FailNextSave = true;

        Assert.False(await workspace.RemoveReplayHistoryAsync(attempt));

        Assert.Contains(workspace.CurrentReplayHistory, item => item.AttemptId == attempt.AttemptId);
        Assert.False(workspace.CurrentReplayAttempts.Single().HiddenFromHistory);
        Assert.False(store.Saved.ReplayAttempts.Single().HiddenFromHistory);
    }

    [Fact]
    public async Task StaleOutcomeSave_PreservesPersistedHiddenFlag()
    {
        var delivery = OriginalDelivery();
        var hidden = Gone(Attempt(delivery, Family(delivery), 1, "replay-one")) with { HiddenFromHistory = true };
        var store = new Store(hidden);
        await using var workspace = await OpenAsync(store, new Messages(), new Receiver());
        var staleOutcome = hidden with { HiddenFromHistory = false, SendStatus = ReplaySendStatus.Uncertain, SentAtUtc = null };
        var saveOutcomes = typeof(InvestigationWorkspace).GetMethod("SaveReplayOutcomesAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;

        Assert.True(await (Task<bool>)saveOutcomes.Invoke(workspace, [new[] { staleOutcome }])!);

        Assert.True(store.Saved.ReplayAttempts.Single().HiddenFromHistory);
        Assert.DoesNotContain(workspace.CurrentReplayHistory, item => item.AttemptId == hidden.AttemptId);
        Assert.Equal(ReplaySendStatus.Uncertain, workspace.CurrentReplayAttempts.Single().SendStatus);
    }

    [Fact]
    public async Task RemoveHistory_IsUnavailableWhileStatusScanIsInFlight()
    {
        var delivery = OriginalDelivery();
        var attempt = Gone(Attempt(delivery, Family(delivery), 1, "replay-one"));
        var store = new Store(attempt);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var messages = new Messages();
        await using var workspace = await OpenAsync(store, messages, new Receiver());
        messages.HeldPeek = async token =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return [];
        };
        var checking = workspace.CheckReplayStatusAsync(workspace.CurrentReplayHistory);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(workspace.CanRemoveReplayHistory(attempt));

        await workspace.DisconnectAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => checking);
        Assert.True(workspace.CanRemoveReplayHistory(attempt));
        Assert.True(await workspace.RemoveReplayHistoryAsync(attempt));
    }

    [Theory]
    [InlineData("not-sent", true)]
    [InlineData("uncertain", false)]
    [InlineData("found", false)]
    [InlineData("incomplete", false)]
    [InlineData("hidden-uncertain", false)]
    [InlineData("hidden-found", false)]
    public async Task PrepareCleanup_RequiresEveryConfirmedSiblingToBeCompletelyAbsent(string siblingState, bool expectedPrepared)
    {
        var delivery = OriginalDelivery();
        var family = Family(delivery) with { LastAttempt = 2 };
        var first = Gone(Attempt(delivery, family, 1, "replay-one"));
        var sibling = siblingState switch
        {
            "not-sent" => Attempt(delivery, family, 2, "replay-two", ReplaySendStatus.NotSent),
            "uncertain" => Gone(Attempt(delivery, family, 2, "replay-two", ReplaySendStatus.Uncertain)),
            "found" => Attempt(delivery, family, 2, "replay-two") with { Observation = FoundObservation() },
            "incomplete" => Attempt(delivery, family, 2, "replay-two") with { Observation = PartialAbsence() },
            "hidden-uncertain" => Attempt(delivery, family, 2, "replay-two", ReplaySendStatus.Uncertain) with { HiddenFromHistory = true },
            "hidden-found" => Attempt(delivery, family, 2, "replay-two") with { Observation = FoundObservation(), HiddenFromHistory = true },
            _ => throw new ArgumentOutOfRangeException(nameof(siblingState))
        };
        var store = new Store(first, sibling);
        var messages = new Messages
        {
            Failure = siblingState == "incomplete" ? (Source, MessageBucket.DeadLetter) : null
        };
        messages.Add(Source, MessageBucket.DeadLetter, Explorer(OriginalReceived));
        if (siblingState is "found" or "hidden-found")
            messages.Add(Source, MessageBucket.Active, ReplayCopy(sibling, 30));
        await using var workspace = await OpenAsync(store, messages, new Receiver());

        PreparedReplayCleanup? prepared = await workspace.PrepareReplayCleanupAsync(first);

        Assert.Equal(expectedPrepared, prepared is not null);
        if (expectedPrepared)
        {
            Assert.Equal(first.AttemptId, prepared!.Attempt.AttemptId);
            Assert.Equal(first.OriginalSource, prepared.Original.Identity.Source);
            Assert.Equal(first.OriginalSequenceNumber, prepared.Original.Identity.SequenceNumber);
            Assert.Equal(first.OriginalFingerprint, ReplayLineage.Fingerprint(prepared.Original));
        }
    }

    [Fact]
    public async Task ACopySeenBeforeCopiesWereRecordedKeepsTheOriginalAfterAFreshCompleteAbsence()
    {
        var delivery = OriginalDelivery();
        var family = Family(delivery);
        var attempt = Attempt(delivery, family, 1, "replay-one") with { Observation = FoundObservation() };
        var store = new Store(attempt);
        var messages = new Messages();
        messages.Add(Source, MessageBucket.DeadLetter, Explorer(OriginalReceived));
        await using var workspace = await OpenAsync(store, messages, new Receiver());

        PreparedReplayCleanup? prepared = await workspace.PrepareReplayCleanupAsync(attempt);

        // Its expiry is unknown, so its absence does not prove it was processed.
        Assert.Null(prepared);
        var refreshed = Assert.Single(store.Saved.ReplayAttempts);
        Assert.True(refreshed.Observation!.IsAbsent);
        Assert.True(refreshed.CopyMayHaveExpired);
        Assert.Contains(workspace.Activity, entry => entry.Message.Contains("may have expired unprocessed"));
    }

    [Theory]
    [InlineData(false, ReplayOriginalStatus.Deleted)]
    [InlineData(true, ReplayOriginalStatus.Uncertain)]
    public async Task DeleteOriginal_UpdatesHistoryFromExactSettlementOutcome(bool failComplete, ReplayOriginalStatus expectedStatus)
    {
        var delivery = OriginalDelivery();
        var attempt = Gone(Attempt(delivery, Family(delivery), 1, "replay-one"));
        var store = new Store(attempt);
        var messages = new Messages();
        messages.Add(Source, MessageBucket.DeadLetter, delivery.Message);
        var receiver = new Receiver { FailComplete = failComplete };
        await using var workspace = await OpenAsync(store, messages, receiver);
        var prepared = await workspace.PrepareReplayCleanupAsync(attempt);
        Assert.NotNull(prepared);

        await workspace.DeleteReplayOriginalAsync(prepared!);

        Assert.Equal(expectedStatus, Assert.Single(store.Saved.ReplayAttempts).OriginalStatus);
        Assert.Equal([7L], receiver.CompletedSequences);
        Assert.Equal(1, receiver.ReceiveCalls);
    }

    [Fact]
    public async Task DeleteOriginal_ReadsTheBrowsedListAgainSoItShowsWhatTheBrokerHasNow()
    {
        var delivery = OriginalDelivery();
        var attempt = Gone(Attempt(delivery, Family(delivery), 1, "replay-one"));
        var store = new Store(attempt);
        var messages = new Messages();
        messages.Add(Source, MessageBucket.DeadLetter, delivery.Message);
        await using var workspace = await OpenAsync(store, messages, new Receiver());
        await workspace.Browse.SelectAsync(workspace.Browse.AllEntities().Single(node => node.Address == Source), deadLetter: true);
        var arrivedLater = Azure.Messaging.ServiceBus.ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: BinaryData.FromString("{}"), messageId: "arrived-later", sequenceNumber: delivery.Message.SequenceNumber + 1);
        messages.Add(Source, MessageBucket.DeadLetter, delivery.Message, MessageProjection.Create(arrivedLater));
        var prepared = await workspace.PrepareReplayCleanupAsync(attempt);
        Assert.NotNull(prepared);

        await workspace.DeleteReplayOriginalAsync(prepared!);

        Assert.Equal(["arrived-later"], workspace.Browse.Messages.Select(row => row.Delivery.Message.MessageId));
    }

    [Fact]
    public async Task DeleteOriginal_AcknowledgedAfterReconnecting_LeavesTheNewConnectionsListAlone()
    {
        var delivery = OriginalDelivery();
        var attempt = Gone(Attempt(delivery, Family(delivery), 1, "replay-one"));
        var messages = new Messages();
        messages.Add(Source, MessageBucket.DeadLetter, delivery.Message);
        var settling = new TaskCompletionSource();
        var acknowledge = new TaskCompletionSource();
        var receiver = new Receiver { OnComplete = () => { settling.TrySetResult(); return acknowledge.Task; } };
        await using var workspace = await OpenAsync(new Store(attempt), messages, receiver);
        var prepared = await workspace.PrepareReplayCleanupAsync(attempt);
        Task deleting = workspace.DeleteReplayOriginalAsync(prepared!);
        await settling.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await workspace.DisconnectAsync();
        await workspace.ConnectAsync();
        await workspace.Browse.SelectAsync(workspace.Browse.AllEntities().Single(node => node.Address == Source), deadLetter: true);
        int revision = workspace.Browse.RowsRevision;
        acknowledge.SetResult();
        await deleting.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(revision, workspace.Browse.RowsRevision);
    }

    [Fact]
    public async Task MissingOriginalIsUnavailableAndNeverSettled()
    {
        var delivery = OriginalDelivery();
        var attempt = Gone(Attempt(delivery, Family(delivery), 1, "replay-one"));
        var store = new Store(attempt);
        var receiver = new Receiver();
        await using var workspace = await OpenAsync(store, new Messages(), receiver);

        PreparedReplayCleanup? prepared = await workspace.PrepareReplayCleanupAsync(attempt);

        Assert.Null(prepared);
        Assert.Equal(ReplayOriginalStatus.Unavailable, Assert.Single(store.Saved.ReplayAttempts).OriginalStatus);
        Assert.Equal(0, receiver.ReceiveCalls);
        Assert.Empty(receiver.CompletedSequences);
    }

    [Fact]
    public async Task OriginalLookupRejectsSameSequenceWithDifferentFingerprint()
    {
        var delivery = OriginalDelivery();
        var attempt = Attempt(delivery, Family(delivery), 1, "replay-one");
        var store = new Store(attempt);
        var changed = ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: BinaryData.FromString("changed body"), messageId: OriginalReceived.MessageId,
            sequenceNumber: OriginalReceived.SequenceNumber, enqueuedTime: OriginalReceived.EnqueuedTime);
        var messages = new Messages();
        messages.Add(Source, MessageBucket.DeadLetter, Explorer(changed));
        var receiver = new Receiver();
        await using var workspace = await OpenAsync(store, messages, receiver);

        MessageDelivery? found = await workspace.FindReplayOriginalAsync(attempt);

        Assert.Null(found);
        Assert.Equal(0, receiver.ReceiveCalls);
    }

    [Fact]
    public async Task CanceledCleanupDoesNotSettleOrMarkOriginalDeleted()
    {
        var delivery = OriginalDelivery();
        var attempt = Gone(Attempt(delivery, Family(delivery), 1, "replay-one"));
        var store = new Store(attempt);
        var messages = new Messages();
        messages.Add(Source, MessageBucket.DeadLetter, delivery.Message);
        var receiver = new Receiver();
        await using var workspace = await OpenAsync(store, messages, receiver);
        var prepared = await workspace.PrepareReplayCleanupAsync(attempt);
        Assert.NotNull(prepared);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            workspace.DeleteReplayOriginalAsync(prepared!, cancellation.Token));

        Assert.Equal(0, receiver.ReceiveCalls);
        Assert.Equal(ReplayOriginalStatus.Retained, Assert.Single(store.Saved.ReplayAttempts).OriginalStatus);
    }

    [Fact]
    public async Task PreparedCleanupFromPriorGenerationCannotSettleAfterReconnect()
    {
        var delivery = OriginalDelivery();
        var attempt = Gone(Attempt(delivery, Family(delivery), 1, "replay-one"));
        var store = new Store(attempt);
        var messages = new Messages();
        messages.Add(Source, MessageBucket.DeadLetter, delivery.Message);
        var receiver = new Receiver();
        await using var workspace = await OpenAsync(store, messages, receiver);
        var prepared = await workspace.PrepareReplayCleanupAsync(attempt);
        Assert.NotNull(prepared);
        await workspace.DisconnectAsync();
        await workspace.ConnectAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => workspace.DeleteReplayOriginalAsync(prepared!));

        Assert.Equal(0, receiver.ReceiveCalls);
        Assert.Equal(ReplayOriginalStatus.Retained, Assert.Single(store.Saved.ReplayAttempts).OriginalStatus);
    }

    [Fact]
    public async Task ConnectionChangeDuringObservationCannotCommitStaleAbsence()
    {
        var delivery = OriginalDelivery();
        var attempt = Attempt(delivery, Family(delivery), 1, "replay-one");
        var store = new Store(attempt);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var messages = new Messages();
        await using var workspace = await OpenAsync(store, messages, new Receiver());
        messages.HeldPeek = async token =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return [];
        };
        var check = workspace.CheckReplayStatusAsync(workspace.CurrentReplayHistory);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await workspace.DisconnectAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check);

        Assert.Null(Assert.Single(store.Saved.ReplayAttempts).Observation);
    }

    [Fact]
    public async Task NewlyUncertainSiblingAfterPreparationBlocksOriginalCleanup()
    {
        var delivery = OriginalDelivery();
        var attempt = Gone(Attempt(delivery, Family(delivery), 1, "replay-one"));
        var store = new Store(attempt);
        var messages = new Messages();
        messages.Add(Source, MessageBucket.DeadLetter, delivery.Message);
        var receiver = new Receiver();
        await using var workspace = await OpenAsync(store, messages, receiver);
        var preparedCleanup = await workspace.PrepareReplayCleanupAsync(attempt);
        Assert.NotNull(preparedCleanup);

        var sibling = workspace.PrepareReplay(delivery);
        await workspace.SendReplayAsync(sibling, sibling.Reservation.MessageId);

        await workspace.DeleteReplayOriginalAsync(preparedCleanup!);

        Assert.Equal(0, receiver.ReceiveCalls);
        Assert.Contains(store.Saved.ReplayAttempts, item => item.AttemptId == sibling.AttemptId
            && item.SendStatus == ReplaySendStatus.Uncertain);
        Assert.All(store.Saved.ReplayAttempts, item => Assert.Equal(ReplayOriginalStatus.Retained, item.OriginalStatus));
    }

    [Fact]
    public async Task ConfirmedDeleteWithHistorySaveFailureRetainsDurableStatusAndKeepsSessionFact()
    {
        var delivery = OriginalDelivery();
        var attempt = Gone(Attempt(delivery, Family(delivery), 1, "replay-one"));
        var store = new Store(attempt);
        var messages = new Messages();
        messages.Add(Source, MessageBucket.DeadLetter, delivery.Message);
        var receiver = new Receiver();
        await using var workspace = await OpenAsync(store, messages, receiver);
        var prepared = await workspace.PrepareReplayCleanupAsync(attempt);
        Assert.NotNull(prepared);
        store.FailOriginalStatusSave = true;

        await workspace.DeleteReplayOriginalAsync(prepared!);

        Assert.Equal([7L], receiver.CompletedSequences);
        Assert.Equal(ReplayOriginalStatus.Deleted, Assert.Single(workspace.Preferences.ReplayAttempts).OriginalStatus);
        Assert.Equal(ReplayOriginalStatus.Retained, Assert.Single(store.Saved.ReplayAttempts).OriginalStatus);
    }

    [Theory]
    [InlineData(false, ReplayOriginalStatus.Deleted, DlqDeleteStatus.Confirmed)]
    [InlineData(true, ReplayOriginalStatus.Uncertain, DlqDeleteStatus.Uncertain)]
    public async Task OrdinaryDeleteOfTrackedOriginalUpdatesReplayHistory(bool failComplete,
        ReplayOriginalStatus expectedHistoryStatus, DlqDeleteStatus expectedDeleteStatus)
    {
        var delivery = OriginalDelivery();
        var attempt = Attempt(delivery, Family(delivery), 1, "replay-one");
        var store = new Store(attempt);
        var receiver = new Receiver { FailComplete = failComplete };
        await using var workspace = await OpenAsync(store, new Messages(), receiver);

        var result = await workspace.DeleteAsync([delivery]);

        Assert.Equal(expectedDeleteStatus, Assert.Single(result.Deletion.Outcomes).Status);
        Assert.Equal([7L], receiver.CompletedSequences);
        Assert.Equal(expectedHistoryStatus, Assert.Single(store.Saved.ReplayAttempts).OriginalStatus);
    }

    [Fact]
    public async Task DeletingTheOnlyReplayCopyHidesItsHistoryRowAndKeepsItsLineage()
    {
        var original = OriginalDelivery();
        var attempt = Attempt(original, Family(original), 1, "replay-one") with { Observation = DlqCopyObservation() };
        var store = new Store(attempt);
        var copy = CopyReceived(attempt, 30);
        await using var workspace = await OpenAsync(store, new Messages(), new Receiver { Deliver = copy });

        await workspace.DeleteAsync([Delivery(copy)]);

        var saved = Assert.Single(store.Saved.ReplayAttempts);
        Assert.True(saved.HiddenFromHistory);
        Assert.Equal(ReplayOriginalStatus.Retained, saved.OriginalStatus);
        Assert.Equal(attempt.Reservation, saved.Reservation);
        Assert.Empty(workspace.CurrentReplayHistory);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeletingACopyKeepsTheRowWhenNoCompleteCheckSawOnlyThatCopy(bool checkedIncompletely)
    {
        // A topic replay may have copies in subscriptions no check has read, so only a complete check proves the deleted
        // copy was the last one.
        var original = OriginalDelivery();
        var observation = checkedIncompletely ? DlqCopyObservation() with { IsComplete = false, Limitation = "Paused" } : null;
        var attempt = Attempt(original, Family(original), 1, "replay-one") with { Observation = observation };
        var store = new Store(attempt);
        var copy = CopyReceived(attempt, 30);
        await using var workspace = await OpenAsync(store, new Messages(), new Receiver { Deliver = copy });

        await workspace.DeleteAsync([Delivery(copy)]);

        var saved = Assert.Single(store.Saved.ReplayAttempts);
        Assert.False(saved.HiddenFromHistory);
        Assert.True(saved.CopySeen);
        Assert.Empty(saved.Observation?.Locations ?? []);
        Assert.Single(workspace.CurrentReplayHistory);
    }

    [Fact]
    public async Task DeletingOneOfSeveralSeenCopiesKeepsTheRowAndDropsOnlyThatCopy()
    {
        var original = OriginalDelivery();
        var active = new ReplayLocation(Source, MessageBucket.Active, "Main queue");
        var attempt = Attempt(original, Family(original), 1, "replay-one") with
        {
            Observation = DlqCopyObservation() with { Locations = [active, DlqCopyObservation().Locations[0]] }
        };
        var store = new Store(attempt);
        var copy = CopyReceived(attempt, 30);
        await using var workspace = await OpenAsync(store, new Messages(), new Receiver { Deliver = copy });

        await workspace.DeleteAsync([Delivery(copy)]);

        var saved = Assert.Single(store.Saved.ReplayAttempts);
        Assert.False(saved.HiddenFromHistory);
        Assert.Equal([active], saved.Observation!.Locations);
        Assert.Single(workspace.CurrentReplayHistory);
    }

    [Theory]
    [InlineData(true, "replay-one")]
    [InlineData(false, "unrelated")]
    public async Task AnUncertainOrUnrelatedDeleteKeepsTheHistoryRow(bool failComplete, string deletedId)
    {
        var original = OriginalDelivery();
        var attempt = Attempt(original, Family(original), 1, "replay-one") with { Observation = DlqCopyObservation() };
        var store = new Store(attempt);
        var copy = deletedId == "unrelated" ? CopyReceived(deletedId, 30) : CopyReceived(attempt, 30);
        await using var workspace = await OpenAsync(store, new Messages(), new Receiver { Deliver = copy, FailComplete = failComplete });

        await workspace.DeleteAsync([Delivery(copy)]);

        Assert.False(Assert.Single(store.Saved.ReplayAttempts).HiddenFromHistory);
        Assert.Single(workspace.CurrentReplayHistory);
    }

    [Fact]
    public async Task CheckStatus_CountsOnlyTheAttemptsOwnCopiesInItsDestinationAsSightings()
    {
        var orders = OriginalDelivery();
        var payments = new MessageDelivery(new DeliveryIdentity(1, Payments, MessageBucket.DeadLetter, 7), Explorer(OriginalReceived));
        var toOrders = Attempt(orders, Family(orders), 1, "replay-one");
        var toPayments = Attempt(payments, Family(payments), 1, "replay-two");
        var store = new Store(toOrders, toPayments);
        var messages = new Messages();
        // A message that only shares the replay ID, and the replay's own copy in a queue it was not sent to.
        messages.Add(Source, MessageBucket.Active, Message("replay-one", 30));
        messages.Add(Payments, MessageBucket.Active, ReplayCopy(toOrders, 31));
        await using var workspace = await OpenAsync(store, messages, new Receiver(), new Browser(Source, Payments));

        await workspace.CheckReplayStatusAsync(workspace.CurrentReplayHistory);

        var saved = store.Saved.ReplayAttempts.Single(attempt => attempt.AttemptId == toOrders.AttemptId);
        Assert.True(saved.Observation!.IsAbsent);
        Assert.False(saved.CopySeen);
    }

    [Fact]
    public async Task DeleteOriginal_StaysBlockedWhenTheSeenCopyExpiresWithinTheClockMarginOfTheCheck()
    {
        var delivery = OriginalDelivery();
        var attempt = Attempt(delivery, Family(delivery), 1, "replay-one");
        var store = new Store(attempt);
        var messages = new Messages();
        // The broker's clock can run ahead of this computer's, so a copy expiring in two minutes may already have expired.
        messages.Add(Source, MessageBucket.Active, ReplayCopy(attempt, 30) with { ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(2) });
        messages.Add(Source, MessageBucket.DeadLetter, Explorer(OriginalReceived));
        await using var workspace = await OpenAsync(store, messages, new Receiver());
        await workspace.CheckReplayStatusAsync(workspace.CurrentReplayHistory);
        messages.Add(Source, MessageBucket.Active);

        var prepared = await workspace.PrepareReplayCleanupAsync(workspace.CurrentReplayHistory.Single());

        Assert.Null(prepared);
        Assert.True(Assert.Single(store.Saved.ReplayAttempts).CopyMayHaveExpired);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(60, true)]
    public async Task DeleteOriginal_AfterASubscriptionCopyWasDeletedBeforeAnyCheckWaitsForUnseenCopiesToOutliveTheCheck(
        int deletedCopyExpiresInMinutes, bool expectedPrepared)
    {
        var original = new MessageDelivery(new DeliveryIdentity(1, Billing, MessageBucket.DeadLetter, 7), Explorer(OriginalReceived));
        var attempt = Attempt(original, Family(original), 1, "replay-one");
        var store = new Store(attempt);
        var messages = new Messages();
        messages.Add(Billing, MessageBucket.DeadLetter, Explorer(OriginalReceived));
        // Shipping took a copy too; no check saw it, and it expires when the deleted billing copy does.
        var copy = CopyReceived(attempt, 30, DateTimeOffset.UtcNow.AddMinutes(deletedCopyExpiresInMinutes));
        await using var workspace = await OpenAsync(store, messages, new Receiver { Deliver = copy }, new Browser(OrderEvents, Billing, Shipping));
        await workspace.DeleteAsync([Delivery(copy, Billing)]);

        var prepared = await workspace.PrepareReplayCleanupAsync(attempt);

        Assert.Equal(expectedPrepared, prepared is not null);
        var saved = Assert.Single(store.Saved.ReplayAttempts);
        Assert.Equal(!expectedPrepared, saved.CopyMayHaveExpired);
        if (!expectedPrepared) Assert.Contains(workspace.Activity, entry => entry.Message.Contains("may have expired unprocessed"));
    }

    [Fact]
    public async Task DeletingACopyAfterACompleteCheckThatListedNoCopyKeepsTheRow()
    {
        var original = OriginalDelivery();
        var attempt = Attempt(original, Family(original), 1, "replay-one") with { Observation = CompleteAbsence() };
        var store = new Store(attempt);
        var copy = CopyReceived(attempt, 30);
        await using var workspace = await OpenAsync(store, new Messages(), new Receiver { Deliver = copy });

        await workspace.DeleteAsync([Delivery(copy)]);

        Assert.False(Assert.Single(store.Saved.ReplayAttempts).HiddenFromHistory);
        Assert.Single(workspace.CurrentReplayHistory);
    }

    [Fact]
    public async Task DeletingTheQueueCopyACompleteCheckListedHidesTheRowAndProvesItGoneWithoutInventingAnAbsence()
    {
        var original = OriginalDelivery();
        var attempt = Attempt(original, Family(original), 1, "replay-one").Observed(new(DateTimeOffset.UtcNow, true, 1, 1,
            [new ReplayLocation(Source, MessageBucket.DeadLetter, "Dead letter", 30)]));
        var store = new Store(attempt);
        var copy = CopyReceived(attempt, 30);
        await using var workspace = await OpenAsync(store, new Messages(), new Receiver { Deliver = copy });

        await workspace.DeleteAsync([Delivery(copy)]);

        var saved = Assert.Single(store.Saved.ReplayAttempts);
        Assert.True(saved.HiddenFromHistory);
        Assert.False(saved.Observation!.IsAbsent); // Only a check establishes absence.
        Assert.True(saved.CopyGone); // A queue replay has one copy, and the app deleted it.
    }

    [Theory]
    [InlineData("hidden")]
    [InlineData("other-profile")]
    public async Task SendReplay_RejectsAnIdUsedByAHiddenReplayOrAnotherProfilesReplay(string owner)
    {
        var delivery = OriginalDelivery();
        var used = owner == "hidden"
            ? Gone(Attempt(delivery, Family(delivery), 1, "used-id")) with { HiddenFromHistory = true }
            : Attempt(delivery, Family(delivery), 1, "used-id") with { ProfileId = "other" };
        var store = new Store(used) { WithOtherProfile = true };
        var messages = new Messages();
        messages.Add(Source, MessageBucket.DeadLetter, Explorer(OriginalReceived));
        await using var workspace = await OpenAsync(store, messages, new Receiver());
        var prepared = workspace.PrepareReplay(delivery);

        await Assert.ThrowsAsync<ArgumentException>(() => workspace.SendReplayAsync(prepared, "used-id"));

        Assert.Equal([used.AttemptId], store.Saved.ReplayAttempts.Select(attempt => attempt.AttemptId));
    }

    [Fact]
    public async Task RemovingUnusedReplayCounterPreservesAttemptHistory()
    {
        var delivery = OriginalDelivery();
        var attempt = Attempt(delivery, Family(delivery), 1, "replay-one");
        var store = new Store(attempt);
        var counter = Family(delivery) with { CleanupNamespace = ReplayNamespace.Fingerprint(Profile) };
        store.SeedReplayFamily(counter);
        await using var workspace = await OpenAsync(store, new Messages(), new Receiver());

        _ = await workspace.CleanupReplayFamiliesAsync();

        Assert.False(store.Saved.ReplayFamilies.ContainsKey("profile"));
        Assert.Equal(attempt, Assert.Single(workspace.Preferences.ReplayAttempts));
        Assert.Equal(attempt, Assert.Single(store.Saved.ReplayAttempts));
    }

    private static MessageDelivery OriginalDelivery(long generation = 1) => new(
        new DeliveryIdentity(generation, Source, MessageBucket.DeadLetter, OriginalReceived.SequenceNumber),
        Explorer(OriginalReceived));

    private static ExplorerMessage Explorer(ServiceBusReceivedMessage message) => MessageProjection.Create(message);

    private static readonly DateTimeOffset CopyEnqueued = new(2026, 9, 1, 1, 0, 0, TimeSpan.Zero);

    /// <summary>The broker computes a copy's expiry from when it was enqueued and its time to live.</summary>
    private static ServiceBusReceivedMessage CopyReceived(string id, long sequence,
        IDictionary<string, object>? properties = null, DateTimeOffset? expiresAt = null) => ServiceBusModelFactory.ServiceBusReceivedMessage(
        body: BinaryData.FromString("original body"), messageId: id, sequenceNumber: sequence, properties: properties,
        enqueuedTime: CopyEnqueued, timeToLive: expiresAt is { } expires ? expires - CopyEnqueued : TimeSpan.MaxValue);

    /// <summary>A replay copy of <paramref name="attempt"/> as the broker returns it, with the lineage the send wrote.</summary>
    private static ServiceBusReceivedMessage CopyReceived(ReplayAttempt attempt, long sequence, DateTimeOffset? expiresAt = null) =>
        CopyReceived(attempt.Reservation.MessageId, sequence, Lineage(attempt), expiresAt);

    /// <summary>A replay copy of <paramref name="attempt"/> as a check reads it; its time to live never ends unless given.</summary>
    private static ExplorerMessage ReplayCopy(ReplayAttempt attempt, long sequence) =>
        Message(attempt.Reservation.MessageId, sequence) with { ApplicationProperties = Lineage(attempt)!, ExpiresAt = DateTimeOffset.MaxValue };

    private static Dictionary<string, object> Lineage(ReplayAttempt attempt) =>
        ReplayLineage.CreateMessage(OriginalDelivery(), attempt.Reservation).ApplicationProperties.ToDictionary();

    /// <summary>A replay whose copy a check saw and a later complete check found gone.</summary>
    private static ReplayAttempt Gone(ReplayAttempt attempt) => attempt with
    {
        CopySeen = true,
        Copies = [new ReplayCopy(attempt.OriginalSource, 30, MessageBucket.DeadLetter, null, ReplayCopyState.Gone)],
        Observation = CompleteAbsence()
    };

    private static MessageDelivery Delivery(ServiceBusReceivedMessage message, EntityAddress? source = null) => new(
        new DeliveryIdentity(1, source ?? Source, MessageBucket.DeadLetter, message.SequenceNumber), Explorer(message));

    private static ReplayObservation DlqCopyObservation() => new(DateTimeOffset.UtcNow, true, 1, 1,
        [new ReplayLocation(Source, MessageBucket.DeadLetter, "DLQ")]);

    private static ExplorerMessage Message(string id, long sequence) => new(
        id, sequence, id, id.Length, null, null, 0, "application/json", null, null, null,
        new Dictionary<string, object?>(), new Dictionary<string, object?>());

    private static ReplayFamilyState Family(MessageDelivery delivery) => ReplayLineage.Reserve(delivery, []).Family;

    private static ReplayAttempt Attempt(MessageDelivery original, ReplayFamilyState family, long number, string id,
        ReplaySendStatus status = ReplaySendStatus.Confirmed) =>
        new(Guid.NewGuid(), "profile", ReplayNamespace.Fingerprint(Profile),
            new ReplayReservation(family with { LastAttempt = number }, id), original.Identity.Source,
            original.Identity.SequenceNumber, ReplayLineage.Fingerprint(original), original.Message.MessageId,
            DateTimeOffset.UtcNow.AddMinutes(-1), status,
            status == ReplaySendStatus.Confirmed ? DateTimeOffset.UtcNow.AddSeconds(-50) : null);

    private static ReplayObservation CompleteAbsence() => new(DateTimeOffset.UtcNow, true, 1, 0, []);

    private static ReplayObservation FoundObservation() => new(DateTimeOffset.UtcNow, true, 1, 1,
        [new ReplayLocation(Source, MessageBucket.Active, "Main queue")]);

    private static ReplayObservation PartialAbsence() => new(DateTimeOffset.UtcNow, false, 1, 0, [], "Scan incomplete.");

    private static async Task<InvestigationWorkspace> OpenAsync(Store store, Messages messages, Receiver receiver, Browser? browser = null)
    {
        var workspace = new InvestigationWorkspace(store,
            new BrokerConnectionWorkflow(() => new Factory(), _ => browser ?? new Browser(), _ => messages),
            _ => new Sender(), (_, source) =>
            {
                Assert.Contains(source, new[] { Source, Billing });
                return receiver;
            });
        await workspace.InitializeAsync();
        if (!workspace.IsConnected) await workspace.ConnectAsync();
        Assert.True(workspace.IsConnected);
        return workspace;
    }

    private sealed class Store(params ReplayAttempt[] attempts) : IWorkspacePreferencesStore
    {
        public WorkspacePreferences Saved { get; private set; } = new()
        {
            Profiles = [new("profile", Profile)],
            SelectedProfileId = "profile",
            ReplayAttempts = attempts
        };
        public int DeliveryBudget { init => Saved = Saved with { SearchDeliveryBudget = value }; }
        /// <summary>Adds the profile "other" on the same namespace.</summary>
        public bool WithOtherProfile { init => Saved = Saved with { Profiles = value ? [.. Saved.Profiles, new("other", Profile)] : Saved.Profiles }; }
        public bool FailOriginalStatusSave { get; set; }
        public bool FailNextSave { get; set; }
        public void SeedReplayFamily(ReplayFamilyState family) => Saved = Saved with
        {
            ReplayFamilies = new Dictionary<string, IReadOnlyList<ReplayFamilyState>> { ["profile"] = [family] }
        };
        public Task<PreferencesLoadResult> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(new PreferencesLoadResult(Saved));
        public Task SaveAsync(WorkspacePreferences preferences, CancellationToken cancellationToken)
        {
            if (FailNextSave)
            {
                FailNextSave = false;
                throw new IOException("Preferences storage unavailable.");
            }
            if (FailOriginalStatusSave && preferences.ReplayAttempts.Any(attempt =>
                    Saved.ReplayAttempts.SingleOrDefault(existing => existing.AttemptId == attempt.AttemptId)?.OriginalStatus != attempt.OriginalStatus))
                throw new IOException("Replay status storage unavailable.");
            Saved = preferences;
            return Task.CompletedTask;
        }
    }

    /// <summary>A namespace with the given queues and subscriptions; "orders" by default.</summary>
    private sealed class Browser(params EntityAddress[] entities) : IInvestigationEntityBrowser
    {
        public Task<EntityDiscoverySnapshot> DiscoverAsync(CancellationToken cancellationToken) => Task.FromResult(
            new EntityDiscoverySnapshot(
                (entities.Length == 0 ? [Source] : entities).Select(entity => new EntityObservation(new DiscoveredEntity(entity.Kind, entity.Name,
                    entity.TopicName, new EntityMetadata(entity.Name, "Active", null, null, null, null, null, null, null)),
                    new EntityCountObservation(new(0, CountAvailability.Known), new(0, CountAvailability.Known), new(0, CountAvailability.Known)))).ToArray(),
                DateTimeOffset.UtcNow, true, []));
    }

    private sealed class Messages : IServiceBusMessageService
    {
        private readonly Dictionary<(EntityAddress Address, MessageBucket Bucket), IReadOnlyList<ExplorerMessage>> messages = [];
        public (EntityAddress Address, MessageBucket Bucket)? Failure { get; init; }
        public Func<CancellationToken, Task<IReadOnlyList<ExplorerMessage>>>? HeldPeek { get; set; }
        public void Add(EntityAddress address, MessageBucket bucket, params ExplorerMessage[] values) => messages[(address, bucket)] = values;

        public Task<IReadOnlyList<ExplorerMessage>> PeekMessagesAsync(EntityAddress address, MessageBucket bucket,
            int take, long? fromSequenceNumber, CancellationToken cancellationToken)
        {
            if (HeldPeek is not null) return HeldPeek(cancellationToken);
            if (Failure is { } failure && failure.Address == address && failure.Bucket == bucket)
                throw new IOException("Peek unavailable.");
            IReadOnlyList<ExplorerMessage> result = messages.TryGetValue((address, bucket), out var found)
                ? found.Where(message => fromSequenceNumber is null || message.SequenceNumber >= fromSequenceNumber)
                    .Take(take).ToArray()
                : [];
            return Task.FromResult(result);
        }

        public Task SendMessageAsync(SendMessageCommand command, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("History cleanup must not send messages.");
    }

    private sealed class Receiver : IDlqDeleteReceiver
    {
        private bool returned;
        public int ReceiveCalls { get; private set; }
        public bool FailComplete { get; init; }
        public Func<Task>? OnComplete { get; init; }
        public ServiceBusReceivedMessage Deliver { get; init; } = OriginalReceived;
        public List<long> CompletedSequences { get; } = [];

        public Task<IReadOnlyList<ServiceBusReceivedMessage>> ReceiveAsync(int take, CancellationToken cancellationToken)
        {
            ReceiveCalls++;
            bool returnMessage = !returned;
            returned = true;
            return Task.FromResult<IReadOnlyList<ServiceBusReceivedMessage>>(returnMessage ? [Deliver] : []);
        }

        public Task<ServiceBusReceivedMessage?> PeekAsync(long sequenceNumber, CancellationToken cancellationToken) =>
            Task.FromResult<ServiceBusReceivedMessage?>(null);

        public async Task CompleteAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken)
        {
            CompletedSequences.Add(message.SequenceNumber);
            if (OnComplete is not null) await OnComplete();
            if (FailComplete) throw new IOException("Settlement response lost.");
        }

        public Task AbandonAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Sender : IReplayCopySender
    {
        public Task SendAsync(EntityAddress destination, ServiceBusMessage message, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("This fixture must not replay messages.");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Factory : IServiceBusClientFactory
    {
        public ServiceBusAdministrationClient AdministrationClient => throw new InvalidOperationException();
        public ServiceBusClient RuntimeClient => throw new InvalidOperationException();
        public Task ConnectAsync(ConnectionProfile profile, CancellationToken cancellationToken) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
