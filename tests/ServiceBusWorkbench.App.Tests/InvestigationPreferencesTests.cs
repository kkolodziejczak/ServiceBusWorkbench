using System.IO;
using System.Text.Json;
using ServiceBusWorkbench.App.Tests.VisualBaselines;
using ServiceBusWorkbench.App.Investigation.Settings;
using ServiceBusWorkbench.Core.Connection;
using ServiceBusWorkbench.Core.Investigation;

namespace ServiceBusWorkbench.App.Tests;

public sealed class InvestigationPreferencesTests
{
    [Fact]
    public async Task Fresh_installation_selects_local_emulator_and_connects_at_startup()
    {
        var result = await new ProtectedWorkspacePreferencesStore(CreatePath()).LoadAsync(CancellationToken.None);
        Assert.Null(result.Warning);
        Assert.Equal(ConnectionProfileDefaults.LocalEmulator, Assert.Single(result.Preferences.Profiles).Connection);
        Assert.Equal("local-emulator", result.Preferences.SelectedProfileId);
        Assert.True(result.Preferences.WasConnected);
        Assert.Equal(1200, result.Preferences.WindowWidth);
        Assert.Equal(800, result.Preferences.WindowHeight);
    }

    [Fact]
    public async Task Saved_disconnected_startup_choice_is_preserved()
    {
        var store = new ProtectedWorkspacePreferencesStore(CreatePath());
        await store.SaveAsync(new WorkspacePreferences { WasConnected = false }, CancellationToken.None);
        Assert.False((await store.LoadAsync(CancellationToken.None)).Preferences.WasConnected);
    }

    [Fact]
    public async Task Save_and_load_round_trip_protects_connection_strings_and_preserves_approved_preferences()
    {
        string path = CreatePath();
        var preferences = new WorkspacePreferences
        {
            Profiles =
            [
                new InvestigationProfile(
                    "local-emulator",
                    ConnectionProfileDefaults.LocalEmulator,
                    "#007F80",
                    "Use this profile only for local development."),
                new InvestigationProfile(
                    "azure-cli",
                    new ConnectionProfile("Azure", "ignored-runtime", "ignored-admin",
                        ConnectionAuthenticationMode.AzureCli, "orders.servicebus.windows.net"),
                    "#7540BF")
            ],
            SelectedProfileId = "azure-cli",
            CloseToTray = false,
            NotificationsEnabled = false,
            AutoConnectOnSwitch = true,
            WasConnected = true,
            LogExpanded = false,
            TimestampDisplay = TimestampDisplay.Local,
            QueuePageSize = 100,
            TopicPageSize = 200,
            SubscriptionPageSize = 25,
            SearchTimeBudgetSeconds = 120,
            SearchDeliveryBudget = 100_000,
            AutoRefreshSeconds = 15,
            SelectedEntityPath = "orders/billing",
            DeadLetter = true,
            WindowWidth = 1200,
            WindowHeight = 800,
            Watches = new Dictionary<string, IReadOnlyList<WatchPreference>>
            {
                ["local-emulator"] =
                [
                    new WatchPreference(WatchScopeResolver.QueueScopeKey("orders"), true, false, Included: false),
                    new WatchPreference(WatchScopeResolver.QueueScopeKey("orders"), null, true, Included: true)
                ]
            }
        };

        var store = new ProtectedWorkspacePreferencesStore(path);
        await store.SaveAsync(preferences, CancellationToken.None);
        string onDisk = await File.ReadAllTextAsync(path);

        Assert.DoesNotContain(ConnectionProfileDefaults.LocalEmulator.RuntimeConnectionString, onDisk, StringComparison.Ordinal);
        Assert.DoesNotContain(ConnectionProfileDefaults.LocalEmulator.AdministrationConnectionString, onDisk, StringComparison.Ordinal);
        Assert.DoesNotContain("ignored-runtime", onDisk, StringComparison.Ordinal);
        Assert.DoesNotContain("ignored-admin", onDisk, StringComparison.Ordinal);
        Assert.DoesNotContain("logs", onDisk, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("draft", onDisk, StringComparison.OrdinalIgnoreCase);

        PreferencesLoadResult loaded = await store.LoadAsync(CancellationToken.None);

        Assert.Null(loaded.Warning);
        Assert.Equal(preferences.SelectedProfileId, loaded.Preferences.SelectedProfileId);
        Assert.Equal(preferences.QueuePageSize, loaded.Preferences.QueuePageSize);
        Assert.Equal(preferences.TopicPageSize, loaded.Preferences.TopicPageSize);
        Assert.Equal(preferences.SubscriptionPageSize, loaded.Preferences.SubscriptionPageSize);
        Assert.Equal(preferences.SearchTimeBudgetSeconds, loaded.Preferences.SearchTimeBudgetSeconds);
        Assert.Equal(preferences.SearchDeliveryBudget, loaded.Preferences.SearchDeliveryBudget);
        Assert.Equal(preferences.TimestampDisplay, loaded.Preferences.TimestampDisplay);
        Assert.Equal(preferences.Profiles[0], loaded.Preferences.Profiles[0]);
        Assert.Equal(preferences.Profiles[1].Id, loaded.Preferences.Profiles[1].Id);
        Assert.Equal(preferences.Profiles[1].Connection.Name, loaded.Preferences.Profiles[1].Connection.Name);
        Assert.Equal(preferences.Profiles[1].Connection.AuthenticationMode, loaded.Preferences.Profiles[1].Connection.AuthenticationMode);
        Assert.Empty(loaded.Preferences.Profiles[1].Connection.RuntimeConnectionString);
        Assert.Empty(loaded.Preferences.Profiles[1].Connection.AdministrationConnectionString);
        Assert.Equal(preferences.Profiles[1].Connection.FullyQualifiedNamespace,
            loaded.Preferences.Profiles[1].Connection.FullyQualifiedNamespace);
        Assert.Equal(preferences.Watches["local-emulator"], loaded.Preferences.Watches["local-emulator"]);
    }

    [Fact]
    public async Task Load_legacy_profile_array_migrates_in_place_and_retains_azure_cli_profiles()
    {
        string path = CreatePath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        const string runtime = "Endpoint=sb://legacy-runtime;SharedAccessKey=legacy-runtime-secret;";
        const string administration = "Endpoint=sb://legacy-admin;SharedAccessKey=legacy-admin-secret;";
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new object[]
        {
            new { name = "Legacy", runtimeConnectionString = runtime, administrationConnectionString = administration },
            new
            {
                name = "Azure", authenticationMode = ConnectionAuthenticationMode.AzureCli,
                fullyQualifiedNamespace = "orders.servicebus.windows.net"
            }
        }));

        PreferencesLoadResult loaded = await new ProtectedWorkspacePreferencesStore(path).LoadAsync(CancellationToken.None);
        string migrated = await File.ReadAllTextAsync(path);

        Assert.Null(loaded.Warning);
        Assert.Equal(2, loaded.Preferences.Profiles.Count);
        Assert.Equal(ConnectionAuthenticationMode.ConnectionString, loaded.Preferences.Profiles[0].Connection.AuthenticationMode);
        Assert.Equal(runtime, loaded.Preferences.Profiles[0].Connection.RuntimeConnectionString);
        Assert.Equal(ConnectionAuthenticationMode.AzureCli, loaded.Preferences.Profiles[1].Connection.AuthenticationMode);
        Assert.Equal("orders.servicebus.windows.net", loaded.Preferences.Profiles[1].Connection.FullyQualifiedNamespace);
        Assert.StartsWith("{", migrated.TrimStart(), StringComparison.Ordinal);
        Assert.DoesNotContain(runtime, migrated, StringComparison.Ordinal);
        Assert.DoesNotContain(administration, migrated, StringComparison.Ordinal);
        Assert.DoesNotContain("runtimeConnectionString", migrated, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Corrupt_file_returns_defaults_with_a_sanitized_warning()
    {
        string path = CreatePath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "{ definitely not valid preferences }");

        PreferencesLoadResult loaded = await new ProtectedWorkspacePreferencesStore(path).LoadAsync(CancellationToken.None);

        Assert.NotNull(loaded.Warning);
        Assert.Contains("Defaults", loaded.Warning, StringComparison.Ordinal);
        Assert.DoesNotContain("JsonException", loaded.Warning, StringComparison.Ordinal);
        Assert.Single(loaded.Preferences.Profiles);
        Assert.Equal("local-emulator", loaded.Preferences.SelectedProfileId);
        Assert.False(loaded.Preferences.WasConnected);
    }

    [Fact]
    public async Task Unreadable_file_is_copied_aside_before_the_next_save_replaces_it()
    {
        string path = CreatePath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        const string unreadable = "{ saved by a newer version }";
        await File.WriteAllTextAsync(path, unreadable);
        var store = new ProtectedWorkspacePreferencesStore(path, BaselineClock.Instance);

        PreferencesLoadResult loaded = await store.LoadAsync(CancellationToken.None);
        await store.SaveAsync(loaded.Preferences, CancellationToken.None);

        string copy = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!, "connection-profiles.json.unreadable-*"));
        Assert.EndsWith(".unreadable-20261018T093000Z", copy, StringComparison.Ordinal);
        Assert.Equal(unreadable, await File.ReadAllTextAsync(copy));
        Assert.Contains(Path.GetFileName(copy), loaded.Warning, StringComparison.Ordinal);
        Assert.NotEqual(unreadable, await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task A_file_locked_during_load_is_copied_aside_before_a_later_save_replaces_it()
    {
        string path = CreatePath();
        var store = new ProtectedWorkspacePreferencesStore(path);
        await store.SaveAsync(new WorkspacePreferences { WasConnected = true }, CancellationToken.None);
        byte[] saved = await File.ReadAllBytesAsync(path);
        PreferencesLoadResult loaded;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            loaded = await store.LoadAsync(CancellationToken.None);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "connection-profiles.json.unreadable-*"));

        await store.SaveAsync(loaded.Preferences, CancellationToken.None);

        string copy = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!, "connection-profiles.json.unreadable-*"));
        Assert.Equal(saved, await File.ReadAllBytesAsync(copy));
    }

    [Fact]
    public async Task Canceled_save_leaves_the_previous_valid_file_unchanged()
    {
        string path = CreatePath();
        var store = new ProtectedWorkspacePreferencesStore(path);
        await store.SaveAsync(new WorkspacePreferences(), CancellationToken.None);
        byte[] before = await File.ReadAllBytesAsync(path);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => store.SaveAsync(new WorkspacePreferences
        {
            QueuePageSize = 200
        }, cancellation.Token));

        Assert.Equal(before, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task Invalid_page_timestamp_and_selection_values_are_defaulted_without_duplicate_profiles()
    {
        string path = CreatePath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var validProfile = new
        {
            id = "profile-one", name = "One", colorHex = "#0069FA", authenticationMode = 1,
            runtimeConnection = (string?)null, administrationConnection = (string?)null,
            fullyQualifiedNamespace = "orders.servicebus.windows.net", warningMessage = ""
        };
        var envelope = new
        {
            version = 1,
            profiles = new[] { validProfile },
            settings = new
            {
                selectedProfileId = "missing",
                timestampDisplay = 99,
                queuePageSize = 10,
                topicPageSize = 999,
                subscriptionPageSize = 0,
                searchTimeBudgetSeconds = 11,
                searchDeliveryBudget = 1,
                watches = new Dictionary<string, object>()
            }
        };
        // The profile has no protected values because Azure CLI credentials are not persisted.
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(envelope));

        PreferencesLoadResult loaded = await new ProtectedWorkspacePreferencesStore(path).LoadAsync(CancellationToken.None);

        Assert.Null(loaded.Warning);
        Assert.Equal("profile-one", loaded.Preferences.SelectedProfileId);
        Assert.Equal(TimestampDisplay.Utc, loaded.Preferences.TimestampDisplay);
        Assert.Equal(50, loaded.Preferences.QueuePageSize);
        Assert.Equal(50, loaded.Preferences.TopicPageSize);
        Assert.Equal(50, loaded.Preferences.SubscriptionPageSize);
        Assert.Equal(30, loaded.Preferences.SearchTimeBudgetSeconds);
        Assert.Equal(10_000, loaded.Preferences.SearchDeliveryBudget);
    }

    [Fact]
    public async Task Older_envelopes_without_search_budget_fields_use_the_new_defaults()
    {
        string path = CreatePath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, """
            {
              "version": 1,
              "profiles": [{
                "id": "profile-one",
                "name": "One",
                "colorHex": "#0069FA",
                "authenticationMode": 1,
                "fullyQualifiedNamespace": "orders.servicebus.windows.net",
                "warningMessage": ""
              }],
              "settings": {"selectedProfileId": "profile-one", "watches": {
                "profile-one": [{"scopeKey":"connection:*", "active":true, "deadLetter":false}]
              }}
            }
            """);

        PreferencesLoadResult loaded = await new ProtectedWorkspacePreferencesStore(path).LoadAsync(CancellationToken.None);

        Assert.Null(loaded.Warning);
        Assert.Equal(30, loaded.Preferences.SearchTimeBudgetSeconds);
        Assert.Equal(10_000, loaded.Preferences.SearchDeliveryBudget);
        var watch = Assert.Single(loaded.Preferences.Watches["profile-one"]);
        Assert.True(watch.Active);
        Assert.False(watch.DeadLetter);
        Assert.Null(watch.Included);
    }

    [Fact]
    public async Task Preferences_saved_under_the_former_product_name_move_to_the_current_folder()
    {
        string localApplicationData = CreateLocalApplicationData();
        string formerFile = await SaveDisconnectedAsync(Path.Combine(localApplicationData, "ServiceBusEmulatorExplorer"));

        var store = CreateDefaultAsTheAppDoes(localApplicationData);

        Assert.False((await store.LoadAsync(CancellationToken.None)).Preferences.WasConnected);
        Assert.True(File.Exists(Path.Combine(localApplicationData, "ServiceBusWorkbench", "connection-profiles.json")));
        Assert.False(File.Exists(formerFile));
        // The app locks this path before the move (DEC-084), so the lock and the moved file are one store.
        Assert.Equal(ProtectedWorkspacePreferencesStore.DefaultFilePath(localApplicationData), store.FilePath);
    }

    [Fact]
    public async Task Preferences_saved_under_the_former_product_name_move_into_a_current_folder_without_preferences()
    {
        string localApplicationData = CreateLocalApplicationData();
        await SaveDisconnectedAsync(Path.Combine(localApplicationData, "ServiceBusEmulatorExplorer"));
        Directory.CreateDirectory(Path.Combine(localApplicationData, "ServiceBusWorkbench"));

        var store = CreateDefaultAsTheAppDoes(localApplicationData);

        Assert.False((await store.LoadAsync(CancellationToken.None)).Preferences.WasConnected);
        Assert.True(File.Exists(Path.Combine(localApplicationData, "ServiceBusWorkbench", "connection-profiles.json")));
    }

    [Fact]
    public async Task Current_preferences_win_over_preferences_left_under_the_former_product_name()
    {
        string localApplicationData = CreateLocalApplicationData();
        string formerFile = await SaveDisconnectedAsync(Path.Combine(localApplicationData, "ServiceBusEmulatorExplorer"));
        await new ProtectedWorkspacePreferencesStore(
                Path.Combine(localApplicationData, "ServiceBusWorkbench", "connection-profiles.json"))
            .SaveAsync(new WorkspacePreferences { WasConnected = true }, CancellationToken.None);

        var store = CreateDefaultAsTheAppDoes(localApplicationData);

        Assert.True((await store.LoadAsync(CancellationToken.None)).Preferences.WasConnected);
        Assert.True(File.Exists(formerFile));
    }

    [Fact]
    public async Task Former_folder_stays_in_use_while_it_cannot_be_moved()
    {
        string localApplicationData = CreateLocalApplicationData();
        string formerFile = await SaveDisconnectedAsync(Path.Combine(localApplicationData, "ServiceBusEmulatorExplorer"));

        using var launch = SingleInstance.Acquire(ProtectedWorkspacePreferencesStore.DefaultStoreFiles(localApplicationData), () => { });
        ProtectedWorkspacePreferencesStore store;
        using (new FileStream(formerFile, FileMode.Open, FileAccess.Read, FileShare.Read))
            store = ProtectedWorkspacePreferencesStore.CreateDefault(localApplicationData, launch!);

        Assert.False((await store.LoadAsync(CancellationToken.None)).Preferences.WasConnected);
        Assert.Equal(formerFile, store.FilePath);
        // Held by this launch (DEC-084), so a launch on the former file cannot write it too.
        Assert.Null(SingleInstance.Acquire(formerFile, () => { }));
    }

    [Fact]
    public async Task A_default_launch_locks_the_former_store_while_it_may_move_it()
    {
        string localApplicationData = CreateLocalApplicationData();
        string formerFile = await SaveDisconnectedAsync(Path.Combine(localApplicationData, "ServiceBusEmulatorExplorer"));

        IReadOnlyList<string> files = ProtectedWorkspacePreferencesStore.DefaultStoreFiles(localApplicationData);
        using var instance = SingleInstance.Acquire(files, () => { });
        var store = ProtectedWorkspacePreferencesStore.CreateDefault(localApplicationData, instance!);

        Assert.Equal([ProtectedWorkspacePreferencesStore.DefaultFilePath(localApplicationData), formerFile], files);
        Assert.NotNull(instance);
        Assert.Equal(ProtectedWorkspacePreferencesStore.DefaultFilePath(localApplicationData), store.FilePath);
        Assert.Null(SingleInstance.Acquire(formerFile, () => { }));
    }

    [Fact]
    public void A_default_launch_without_former_preferences_locks_only_the_current_store_and_creates_no_former_folder()
    {
        string localApplicationData = CreateLocalApplicationData();

        Assert.Equal([ProtectedWorkspacePreferencesStore.DefaultFilePath(localApplicationData)],
            ProtectedWorkspacePreferencesStore.DefaultStoreFiles(localApplicationData));
        Assert.False(Directory.Exists(Path.Combine(localApplicationData, "ServiceBusEmulatorExplorer")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_default_launch_leaves_alone_former_preferences_saved_after_it_chose_its_locks(bool moveBlocked)
    {
        string localApplicationData = CreateLocalApplicationData();
        string formerFile = Path.Combine(localApplicationData, "ServiceBusEmulatorExplorer", "connection-profiles.json");
        using var explicitLaunch = SingleInstance.Acquire(formerFile, () => { });
        IReadOnlyList<string> files = ProtectedWorkspacePreferencesStore.DefaultStoreFiles(localApplicationData);
        using var defaultLaunch = SingleInstance.Acquire(files, () => { });
        // The explicit launch saves between the default launch's lock and its store.
        await SaveDisconnectedAsync(Path.GetDirectoryName(formerFile)!);

        ProtectedWorkspacePreferencesStore store;
        using (moveBlocked ? new FileStream(formerFile, FileMode.Open, FileAccess.Read, FileShare.Read) : null)
            store = ProtectedWorkspacePreferencesStore.CreateDefault(localApplicationData, defaultLaunch!);

        Assert.NotNull(explicitLaunch);
        Assert.NotNull(defaultLaunch);
        Assert.Equal(ProtectedWorkspacePreferencesStore.DefaultFilePath(localApplicationData), store.FilePath);
        Assert.True(File.Exists(formerFile));
        Assert.True((await store.LoadAsync(CancellationToken.None)).Preferences.WasConnected);
    }

    [Fact]
    public async Task A_default_launch_starts_when_the_former_folder_is_a_junction_to_the_current_one_and_holds_both_spellings()
    {
        string localApplicationData = CreateLocalApplicationData();
        string currentFolder = Path.Combine(localApplicationData, "ServiceBusWorkbench");
        Directory.CreateDirectory(currentFolder);
        SingleInstanceTests.CreateJunction(currentFolder, Path.Combine(localApplicationData, "ServiceBusEmulatorExplorer"));
        await SaveDisconnectedAsync(currentFolder);
        IReadOnlyList<string> files = ProtectedWorkspacePreferencesStore.DefaultStoreFiles(localApplicationData);

        using var launch = SingleInstance.Acquire(files, () => { });

        Assert.Equal(2, files.Count);
        Assert.NotNull(launch);
        Assert.Null(SingleInstance.Acquire(files, () => { }));
        Assert.Null(SingleInstance.Acquire(files[0], () => { }));
        Assert.Null(SingleInstance.Acquire(files[1], () => { }));
    }

    /// <summary>Locks the default store files before creating the store, as the app does (DEC-084).</summary>
    private static ProtectedWorkspacePreferencesStore CreateDefaultAsTheAppDoes(string localApplicationData)
    {
        using var launch = SingleInstance.Acquire(ProtectedWorkspacePreferencesStore.DefaultStoreFiles(localApplicationData), () => { });
        return ProtectedWorkspacePreferencesStore.CreateDefault(localApplicationData, launch!);
    }

    private static string CreateLocalApplicationData() => Path.Combine(
        Path.GetTempPath(), "sbw-preferences-tests", Guid.NewGuid().ToString("N"));

    private static async Task<string> SaveDisconnectedAsync(string directory)
    {
        string path = Path.Combine(directory, "connection-profiles.json");
        await new ProtectedWorkspacePreferencesStore(path)
            .SaveAsync(new WorkspacePreferences { WasConnected = false }, CancellationToken.None);
        return path;
    }

    private static string CreatePath() => Path.Combine(
        Path.GetTempPath(), "sbw-preferences-tests", Guid.NewGuid().ToString("N"), "connection-profiles.json");
}
