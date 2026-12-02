using ServiceBusWorkbench.App.Investigation;
using ServiceBusWorkbench.Core.Connection;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;
using Azure;
using Azure.Messaging.ServiceBus;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App.Tests;

public sealed class InvestigationWorkspaceTests
{
    [Fact]
    public async Task Initialize_collapses_activity_log_even_when_saved_preference_is_expanded()
    {
        var profile = Profile("saved-profile", "Saved");
        var preferences = new WorkspacePreferences
        {
            Profiles = [profile],
            SelectedProfileId = profile.Id,
            LogExpanded = true
        };
        var factory = new FakeFactory();
        var workspace = new InvestigationWorkspace(new FakeStore(preferences), new BrokerConnectionWorkflow(
            () => factory, _ => new FakeBrowser(Snapshot()), _ => new FakeMessages()));
        await using (workspace)
        {
            await workspace.InitializeAsync().WaitAsync(TimeSpan.FromSeconds(5));

            Assert.False(new WorkspacePreferences().LogExpanded);
            Assert.False(workspace.Preferences.LogExpanded);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Fresh_store_automatically_attempts_local_emulator_and_handles_failure(bool failure)
    {
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sbw-startup-tests", Guid.NewGuid().ToString("N"));
        var store = new ServiceBusWorkbench.App.Investigation.Settings.ProtectedWorkspacePreferencesStore(
            System.IO.Path.Combine(directory, "profiles.json"));
        var factory = new FakeFactory { FailConnect = failure };
        try
        {
            await using var workspace = new InvestigationWorkspace(store, new BrokerConnectionWorkflow(
                () => factory, _ => new FakeBrowser(Snapshot()), _ => new FakeMessages()));
            await workspace.InitializeAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, factory.ConnectCount);
            Assert.Equal(ConnectionProfileDefaults.LocalEmulator, factory.LastProfile);
            Assert.Equal(!failure, workspace.IsConnected);
            if (failure) Assert.Contains(workspace.Activity, entry => entry.Warning);
        }
        finally
        {
            if (System.IO.Directory.Exists(directory)) System.IO.Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task DisposeWhilePreferencesLoadIsPending_DoesNotOverwriteStoreOrPublishLatePreferences()
    {
        var store = new DelayedStore();
        var factory = new FakeFactory();
        var workspace = new InvestigationWorkspace(store, new BrokerConnectionWorkflow(
            () => factory, _ => new FakeBrowser(Snapshot()), _ => new FakeMessages()));
        var before = workspace.Preferences;
        Task initialize = workspace.InitializeAsync();
        await store.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await workspace.UpdateWindowBoundsAsync(1100, 800);
        await workspace.DisposeAsync();
        var atShutdown = workspace.Preferences;
        int notifications = 0;
        workspace.PropertyChanged += (_, _) => notifications++;
        store.Release.SetResult(new PreferencesLoadResult(new WorkspacePreferences
        {
            Profiles = [Profile("saved-profile", "Saved")],
            SelectedProfileId = "saved-profile",
            WasConnected = true
        }));
        await initialize.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Same(atShutdown, workspace.Preferences);
        Assert.Empty(store.Saves);
        Assert.Equal(before.SelectedProfileId, workspace.Preferences.SelectedProfileId);
        Assert.Equal(0, notifications);
        Assert.Equal(0, factory.ConnectCount);
        Assert.False(workspace.IsConnected);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SwitchProfile_WithDraft_RequiresBothApprovalsBeforeDiscardingSession(
        bool discardApproved, bool warningApproved)
    {
        var profileA = Profile("profile-a", "A");
        var profileB = Profile("profile-b", "B") with { WarningMessage = "Check the destination namespace." };
        var factory = new FakeFactory();
        var browser = new FakeBrowser(Snapshot(Queue("orders")));
        await using var workspace = CreateWorkspace(profileA, factory, browser, new FakeMessages(), profileB);
        await workspace.InitializeAsync();
        await workspace.ConnectAsync();
        var entity = workspace.Browse.AllEntities().Single();
        ExplorerMessage message = new("draft-id", 12, "{}", 2, null, null, 0,
            "application/json", null, null, null,
            new Dictionary<string, object?>(), new Dictionary<string, object?>());
        var delivery = new MessageDelivery(new DeliveryIdentity(1,
            new EntityAddress(EntityKind.Queue, "orders"), MessageBucket.DeadLetter, 12), message);
        workspace.Inspector.Select(delivery);
        var document = workspace.Inspector.Document;
        document.Text = "{\"edited\":true}";
        var prompts = new List<string>();
        workspace.ConfirmDiscard = () =>
        {
            prompts.Add("discard");
            Assert.True(workspace.IsConnected);
            Assert.Same(document, workspace.Inspector.Document);
            return Task.FromResult(discardApproved);
        };
        workspace.ConfirmWarning = profile =>
        {
            prompts.Add("warning");
            Assert.Equal(profileB, profile);
            Assert.True(workspace.IsConnected);
            Assert.True(workspace.Inspector.HasDrafts);
            return Task.FromResult(warningApproved);
        };

        bool switched = await workspace.SwitchProfileAsync(profileB);

        Assert.Equal(discardApproved && warningApproved, switched);
        Assert.Equal(discardApproved ? new[] { "discard", "warning" } : new[] { "discard" }, prompts);
        if (!switched)
        {
            Assert.Equal(profileA, workspace.SelectedProfile);
            Assert.True(workspace.IsConnected);
            Assert.True(workspace.Preferences.WasConnected);
            Assert.Same(entity, workspace.Browse.AllEntities().Single());
            Assert.Same(document, workspace.Inspector.Document);
            Assert.Equal("{\"edited\":true}", document.Text);
            Assert.True(workspace.Inspector.HasDrafts);
            Assert.Equal(0, factory.DisposeCount);
        }
        else
        {
            Assert.Equal(profileB, workspace.SelectedProfile);
            Assert.False(workspace.IsConnected);
            Assert.False(workspace.Preferences.WasConnected);
            Assert.Empty(workspace.Browse.AllEntities());
            Assert.Empty(workspace.Search.Messages);
            Assert.Null(workspace.Inspector.Current);
            Assert.False(workspace.Inspector.HasDrafts);
            Assert.Equal(1, factory.DisposeCount);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SwitchProfile_WithAutoConnect_PromptsOnceAndConnectsOnlyAfterApproval(bool approved)
    {
        var profileA = Profile("profile-a", "A");
        var profileB = Profile("profile-b", "B") with { WarningMessage = "Check the destination namespace." };
        var factory = new FakeFactory();
        await using var workspace = CreateWorkspace(profileA, factory,
            new FakeBrowser(Snapshot(Queue("orders"))), new FakeMessages(), profileB);
        await workspace.InitializeAsync();
        await workspace.ApplyPreferencesAsync(workspace.Preferences with { AutoConnectOnSwitch = true });
        int prompts = 0;
        workspace.ConfirmWarning = profile =>
        {
            Assert.Equal(profileB, profile);
            Assert.Equal(0, factory.ConnectCount);
            prompts++;
            return Task.FromResult(approved);
        };

        Assert.Equal(approved, await workspace.SwitchProfileAsync(profileB));

        Assert.Equal(1, prompts);
        Assert.Equal(approved ? 1 : 0, factory.ConnectCount);
        Assert.Equal(approved, workspace.IsConnected);
        Assert.Equal(approved ? profileB : profileA, workspace.SelectedProfile);
    }

    [Fact]
    public async Task DisconnectDuringInitialRead_DoesNotMarkWorkspaceConnectedAfterReadCompletes()
    {
        var profile = Profile("profile-a", "A");
        var factory = new FakeFactory();
        var browser = new FakeBrowser(Snapshot(Queue("orders")));
        var messages = new FakeMessages { BlockSecondPeek = true };
        await using var workspace = CreateWorkspace(profile, factory, browser, messages);
        await workspace.InitializeAsync();

        Task connect = workspace.ConnectAsync();
        await messages.InitialReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await workspace.DisconnectAsync();
        messages.ReleaseInitialRead();
        await connect;

        Assert.False(workspace.IsConnected);
        Assert.False(workspace.Preferences.WasConnected);
        Assert.Equal("Disconnected.", workspace.Status);
    }

    [Fact]
    public async Task SwitchProfileDuringConnection_IgnoresStaleSessionWhenOriginalConnectCompletes()
    {
        var profileA = Profile("profile-a", "A");
        var profileB = Profile("profile-b", "B");
        var factory = new FakeFactory { BlockConnect = true };
        var browser = new FakeBrowser(Snapshot(Queue("orders")));
        var messages = new FakeMessages();
        await using var workspace = CreateWorkspace(profileA, factory, browser, messages, profileB);
        await workspace.InitializeAsync();

        Task connect = workspace.ConnectAsync();
        await factory.ConnectStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(await workspace.SwitchProfileAsync(profileB));
        factory.ReleaseConnect();
        await connect;

        Assert.Equal(profileB.Id, workspace.Preferences.SelectedProfileId);
        Assert.False(workspace.IsConnected);
        Assert.False(workspace.Preferences.WasConnected);
        Assert.Equal(1, factory.DisposeCount);
    }

    [Fact]
    public async Task SwitchProfileWhileWarningApprovalIsPending_DoesNotConnectTheOldProfileAfterApproval()
    {
        var profileA = Profile("profile-a", "A") with { WarningMessage = "Use the test namespace?" };
        var profileB = Profile("profile-b", "B");
        var factory = new FakeFactory();
        var browser = new FakeBrowser(Snapshot(Queue("orders")));
        var messages = new FakeMessages();
        await using var workspace = CreateWorkspace(profileA, factory, browser, messages, profileB);
        var approvalRequested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var approval = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.ConfirmWarning = profile =>
        {
            approvalRequested.TrySetResult(true);
            return approval.Task;
        };
        await workspace.InitializeAsync();

        Task connect = workspace.ConnectAsync();
        await approvalRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(await workspace.SwitchProfileAsync(profileB));
        approval.SetResult(true);
        await connect;

        Assert.Equal(profileB.Id, workspace.Preferences.SelectedProfileId);
        Assert.False(workspace.IsConnected);
        Assert.Equal(0, factory.ConnectCount);
    }

    [Fact]
    public async Task UpdateWindowBoundsAsync_PersistsFiniteBoundsAndIgnoresInvalidValues()
    {
        var profile = Profile("profile-a", "A");
        var factory = new FakeFactory();
        var browser = new FakeBrowser(Snapshot(Queue("orders")));
        var messages = new FakeMessages();
        await using var workspace = CreateWorkspace(profile, factory, browser, messages);
        await workspace.InitializeAsync();

        await workspace.UpdateWindowBoundsAsync(1200, 800);
        await workspace.UpdateWindowBoundsAsync(double.NaN, 800);
        await workspace.UpdateWindowBoundsAsync(1200, double.PositiveInfinity);
        await workspace.UpdateWindowBoundsAsync(979, 640);

        Assert.Equal(1200, workspace.Preferences.WindowWidth);
        Assert.Equal(800, workspace.Preferences.WindowHeight);
    }

    [Fact]
    public async Task Read_failure_keeps_multiline_diagnostics_in_activity_and_shows_short_status()
    {
        var workspace = CreateWorkspace(Profile("profile-a", "A"), new FakeFactory(),
            new FakeBrowser(Snapshot()), new FakeMessages());
        await using (workspace)
        {
            await workspace.InitializeAsync();
            const string token = "test-secret-token";
            string diagnostic = "<Error><Code>503</Code><Detail>Service is warming up. Please try after some time. TrackingId: b2f760d6-f581-4c79-8832-503081d58210</Detail></Error>\r\n\r\n" +
                "Headers:\r\nConnection: keep-alive\r\nDate: Sat, 03 Oct 2026 08:16:42 GMT\r\nServer: Kestrel\r\n" +
                "Content-Type: application/xml; charset=utf-8\r\nAuthorization: Bearer " + token;
            var exception = new ServiceBusException(diagnostic, ServiceBusFailureReason.GeneralError, "orders");

            await workspace.RunReadAsync(() => Task.FromException(exception));

            Assert.Equal("The operation failed. See Activity log for details.", workspace.Status);
            string latestActivity = workspace.Activity.Last().Message;
            Assert.Contains("ServiceBusException: <Error><Code>503</Code>", latestActivity, StringComparison.Ordinal);
            Assert.Contains("Service is warming up. Please try after some time.", latestActivity, StringComparison.Ordinal);
            Assert.Contains("Headers:\r\nConnection: keep-alive", latestActivity, StringComparison.Ordinal);
            Assert.DoesNotContain(token, latestActivity, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Short_activity_message_remains_the_workspace_status()
    {
        var workspace = CreateWorkspace(Profile("profile-a", "A"), new FakeFactory(),
            new FakeBrowser(Snapshot()), new FakeMessages());
        await using (workspace)
        {
            await workspace.InitializeAsync();
            workspace.Log("Connected to Orders.");

            Assert.Equal("Connected to Orders.", workspace.Status);
        }
    }

    [Fact]
    public async Task Authorization_failure_keeps_actionable_guidance_in_workspace_status()
    {
        var workspace = CreateWorkspace(Profile("profile-a", "A"), new FakeFactory(),
            new FakeBrowser(Snapshot()), new FakeMessages());
        await using (workspace)
        {
            await workspace.InitializeAsync();
            var exception = new RequestFailedException(403, "Localized server detail", "AuthorizationFailed", null);

            await workspace.RunReadAsync(() => Task.FromException(exception));

            Assert.StartsWith("Connection-string authorization failed. Verify the connection string and its SAS permissions, then retry.",
                workspace.Status, StringComparison.Ordinal);
            Assert.Contains("See Activity log for details.", workspace.Status, StringComparison.Ordinal);
            Assert.Contains("HTTP 403 (AuthorizationFailed).", workspace.Activity.Last().Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Multiline_activity_message_is_flattened_in_workspace_status()
    {
        var workspace = CreateWorkspace(Profile("profile-a", "A"), new FakeFactory(),
            new FakeBrowser(Snapshot()), new FakeMessages());
        await using (workspace)
        {
            await workspace.InitializeAsync();
            workspace.Log("Queue unavailable.\r\nRetry after the emulator starts.");

            Assert.Equal("Queue unavailable. Retry after the emulator starts.", workspace.Status);
        }
    }

    [Fact]
    public async Task DisposeAsync_IsIdempotentAndSavesWasConnectedBeforeDisconnecting()
    {
        var profile = Profile("profile-a", "A");
        var preferences = new WorkspacePreferences
        {
            Profiles = [profile],
            SelectedProfileId = profile.Id
        };
        var store = new FakeStore(preferences);
        var factory = new FakeFactory();
        var workflow = new BrokerConnectionWorkflow(
            () => factory,
            _ => new FakeBrowser(Snapshot()),
            _ => new FakeMessages());
        var workspace = new InvestigationWorkspace(store, workflow);

        await workspace.InitializeAsync();
        await workspace.ConnectAsync();
        Assert.True(workspace.IsConnected);

        await workspace.DisposeAsync();
        await workspace.DisposeAsync();

        Assert.Equal(2, store.Saves.Count);
        Assert.True(store.Saves[^1].WasConnected);
    }

    private static InvestigationWorkspace CreateWorkspace(
        InvestigationProfile selected,
        FakeFactory factory,
        FakeBrowser browser,
        FakeMessages messages,
        params InvestigationProfile[] additionalProfiles)
    {
        var profiles = new[] { selected }.Concat(additionalProfiles).ToArray();
        var preferences = new WorkspacePreferences
        {
            Profiles = profiles,
            SelectedProfileId = selected.Id,
            WasConnected = false
        };
        var store = new FakeStore(preferences);
        var workflow = new BrokerConnectionWorkflow(
            () => factory,
            _ => browser,
            _ => messages);
        return new InvestigationWorkspace(store, workflow);
    }

    private static InvestigationProfile Profile(string id, string name) =>
        new(id, new ConnectionProfile(name, $"runtime-{id}", $"admin-{id}"));

    private static EntityDiscoverySnapshot Snapshot(params ServiceBusEntityNode[] entities) =>
        new(
            entities.Select(entity => new EntityObservation(
                entity,
                new EntityCountObservation(
                    new(0, CountAvailability.Known),
                    new(0, CountAvailability.Known),
                    new(0, CountAvailability.Known)))).ToArray(),
            DateTimeOffset.UtcNow,
            IsComplete: true,
            Issues: []);

    private static ServiceBusEntityNode Queue(string name) =>
        new(
            EntityKind.Queue,
            name,
            TopicName: null,
            new EntityRuntimeCounts(0, 0, 0, 0),
            new EntityMetadata(name, "Active", null, null, null, null, null, null, null));

    private sealed class DelayedStore : IWorkspacePreferencesStore
    {
        public TaskCompletionSource<bool> Started { get; } = NewSignal();
        public TaskCompletionSource<PreferencesLoadResult> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<WorkspacePreferences> Saves { get; } = [];
        public Task<PreferencesLoadResult> LoadAsync(CancellationToken cancellationToken)
        {
            Started.SetResult(true);
            return Release.Task;
        }
        public Task SaveAsync(WorkspacePreferences preferences, CancellationToken cancellationToken)
        {
            Saves.Add(preferences);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeStore(WorkspacePreferences initial) : IWorkspacePreferencesStore
    {
        public List<WorkspacePreferences> Saves { get; } = [];

        public Task<PreferencesLoadResult> LoadAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new PreferencesLoadResult(initial));

        public Task SaveAsync(WorkspacePreferences preferences, CancellationToken cancellationToken)
        {
            Saves.Add(preferences);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeFactory : IServiceBusClientFactory
    {
        public bool FailConnect { get; init; }
        public ConnectionProfile? LastProfile { get; private set; }
        public bool BlockConnect { get; init; }
        public TaskCompletionSource<bool> ConnectStarted { get; } = NewSignal();
        private TaskCompletionSource<bool> ConnectRelease { get; } = NewSignal();
        public int ConnectCount { get; private set; }
        public int DisposeCount { get; private set; }

        public Azure.Messaging.ServiceBus.Administration.ServiceBusAdministrationClient AdministrationClient => null!;
        public Azure.Messaging.ServiceBus.ServiceBusClient RuntimeClient => null!;

        public Task ConnectAsync(ConnectionProfile profile, CancellationToken cancellationToken)
        {
            ConnectCount++;
            LastProfile = profile;
            if (FailConnect) throw new InvalidOperationException("Emulator unavailable");
            ConnectStarted.TrySetResult(true);
            return BlockConnect ? WaitForReleaseAsync() : Task.CompletedTask;
        }

        public void ReleaseConnect() => ConnectRelease.TrySetResult(true);

        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            return ValueTask.CompletedTask;
        }

        private async Task WaitForReleaseAsync() => await ConnectRelease.Task;
    }

    private sealed class FakeBrowser(EntityDiscoverySnapshot snapshot) : IInvestigationEntityBrowser
    {
        public Task<EntityDiscoverySnapshot> DiscoverAsync(CancellationToken cancellationToken) =>
            Task.FromResult(snapshot);
    }

    private sealed class FakeMessages : IServiceBusMessageService
    {
        private int peekCount;
        private TaskCompletionSource<IReadOnlyList<ExplorerMessage>> InitialReadRelease { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool BlockSecondPeek { get; init; }
        public TaskCompletionSource<bool> InitialReadStarted { get; } = NewSignal();

        public Task<IReadOnlyList<ExplorerMessage>> PeekMessagesAsync(
            EntityAddress address,
            MessageBucket bucket,
            int take,
            long? fromSequenceNumber,
            CancellationToken cancellationToken)
        {
            if (BlockSecondPeek && Interlocked.Increment(ref peekCount) == 2)
            {
                InitialReadStarted.TrySetResult(true);
                return WaitForInitialReadAsync();
            }

            return Task.FromResult<IReadOnlyList<ExplorerMessage>>([]);
        }

        public void ReleaseInitialRead() => InitialReadRelease.TrySetResult([]);

        public Task SendMessageAsync(SendMessageCommand command, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        private async Task<IReadOnlyList<ExplorerMessage>> WaitForInitialReadAsync() =>
            await InitialReadRelease.Task;
    }

    private static TaskCompletionSource<bool> NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}
