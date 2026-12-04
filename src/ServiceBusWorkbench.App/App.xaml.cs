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

        var store = CreateStore(e.Args);
        // A second launch on the same profile store brings the running instance to the front instead (P1-3).
        _instance = SingleInstance.Acquire(store.FilePath,
            () => Dispatcher.BeginInvoke(() => (MainWindow as InvestigationWindow)?.BringToFront()));
        if (_instance is null)
        {
            Shutdown();
            return;
        }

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

    private static ProtectedWorkspacePreferencesStore CreateStore(string[] args)
    {
        var path = FindOptionValue(args, ProfileStorePathOption);
        return string.IsNullOrWhiteSpace(path) ? ProtectedWorkspacePreferencesStore.CreateDefault()
            : new ProtectedWorkspacePreferencesStore(path);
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
