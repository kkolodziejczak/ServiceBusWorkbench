using System.IO;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using ServiceBusWorkbench.Core.ServiceBus;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.App.Investigation;
using ServiceBusWorkbench.App.Investigation.Settings;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App;

public partial class App : Application
{
    private const string ProfileStorePathOption = "--profile-store-path";
    private const string MessageWorkbenchPrototypeOption = "--message-workbench-prototype";
    private ServiceProvider? _serviceProvider;
    private SingleInstance? _instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        string? requestedStorePath = FindOptionValue(e.Args, ProfileStorePathOption);
        if (string.IsNullOrWhiteSpace(requestedStorePath)) requestedStorePath = null;
        IReadOnlyList<string> storePaths = requestedStorePath is null ? ProtectedWorkspacePreferencesStore.DefaultStoreFiles()
            : [requestedStorePath];
        // One instance per profile store (DEC-084), taken before the store is read, written or moved from its
        // former folder; a second launch on the same store brings the running instance to the front instead.
        try
        {
            _instance = SingleInstance.Acquire(storePaths,
                () => Dispatcher.BeginInvoke(() => (MainWindow as InvestigationWindow)?.BringToFront()));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            MessageBox.Show($"The profile store {storePaths[0]} could not be opened, so Service Bus Workbench did not start.{Environment.NewLine}{Environment.NewLine}{exception.Message}",
                "Service Bus Workbench", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }
        if (_instance is null)
        {
            Shutdown();
            return;
        }

        var store = requestedStorePath is null ? ProtectedWorkspacePreferencesStore.CreateDefault(_instance)
            : new ProtectedWorkspacePreferencesStore(requestedStorePath);
        _serviceProvider = CreateServices(store);
        var window = _serviceProvider.GetRequiredService<InvestigationWindow>();
        MainWindow = window;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        window.InitializeSystemTray();
        window.Show();
        // The Workbench is unfinished, so a release shows it only when asked (Release 72).
        if (e.Args.Contains(MessageWorkbenchPrototypeOption, StringComparer.OrdinalIgnoreCase))
            window.OpenMessageWorkbenchPrototype();
        else
            window.HideMessageWorkbench();
    }

    private static ServiceProvider CreateServices(ProtectedWorkspacePreferencesStore store)
    {
        var services = new ServiceCollection();
        ConfigureServices(services, store);

        return services.BuildServiceProvider();
    }

    private static void ConfigureServices(IServiceCollection services, ProtectedWorkspacePreferencesStore store)
    {
        services.AddSingleton<IWorkspacePreferencesStore>(store);
        services.AddSingleton(_ => new BrokerConnectionWorkflow(() => new DirectServiceBusClientFactory(),
            factory => new InvestigationEntityBrowser(factory), factory => new ServiceBusMessageService(factory)));
        services.AddSingleton<InvestigationWorkspace>();
        services.AddSingleton<InvestigationWindow>();
    }

    private static string? FindOptionValue(string[] args, string optionName)
    {
        for (int index = 0; index < args.Length; index++)
        {
            string arg = args[index];
            if (string.Equals(arg, optionName, StringComparison.Ordinal) && index + 1 < args.Length)
            {
                return args[index + 1];
            }

            string prefix = optionName + "=";
            if (arg.StartsWith(prefix, StringComparison.Ordinal))
            {
                return arg[prefix.Length..];
            }
        }

        return null;
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_serviceProvider is not null)
        {
            await _serviceProvider.DisposeAsync();
        }

        _instance?.Dispose();
        base.OnExit(e);
    }
}
