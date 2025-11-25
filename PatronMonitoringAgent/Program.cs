using Microsoft.Extensions.DependencyInjection;
using PatronMonitoringAgent.Common;
using System;
using System.ServiceProcess;
using PatronMonitoringAgent.Services;
using PatronMonitoringAgent.Communication;

namespace PatronMonitoringAgent
{
    internal static class Program
    {
        /// <summary>
        /// Hlavní vstupní bod aplikace.
        /// </summary>
        static void Main()
        {
            IServiceProvider serviceProvider = ConfigureServices();

            if (Environment.UserInteractive)
            {
                // Konzolová verze pro debug
                Console.WriteLine("===========================================");
                Console.WriteLine("  Patron Monitoring Agent - Console Mode");
                Console.WriteLine("===========================================");
                Console.WriteLine();

                AgentRunner runner = serviceProvider.GetRequiredService<AgentRunner>();
                runner.StartAsync();

                Console.WriteLine("Running... Press Enter to exit.");
                Console.ReadLine();

                runner.Stop();
            }
            else
            {
                ServiceBase.Run(new AgentService(serviceProvider));
            }
        }

        public static IServiceProvider ConfigureServices()
        {
            ServiceCollection services = new ServiceCollection();

            // === LOGGING ===
            // Logger jako první - ostatní služby ho potřebují
            services.AddSingleton<ILoggerService, SerilogLoggerService>();

            // === CONFIGURATION ===
            services.AddSingleton<IConfigurationProvider, RegistryConfigurationProvider>();
            services.AddSingleton<IConfigurationService, ConfigurationService>();

            // === API CLIENTS ===
            services.AddSingleton<IApiClient, LaravelApiClient>();
            services.AddSingleton<ILaravelApiClient, LaravelApiClient>();
            // Registrujeme také konkrétní typ pro použití v AgentRunner.OnShutdown
            services.AddSingleton<LaravelApiClient>();

            // === MONITORS ===
            services.AddSingleton<IDriveMonitor, DriveMonitor>();
            services.AddSingleton<ISystemMonitor, SystemMonitor>();
            services.AddSingleton<ISessionProvider, SessionMonitor>();

            // === COMMAND HANDLERS ===
            services.AddSingleton<IUpdateService, UpdateService>();
            services.AddSingleton<IRemoteCommandHandler>(provider =>
                new RemoteCommandHandler(
                    provider.GetRequiredService<ILoggerService>(),
                    provider.GetRequiredService<IUpdateService>()
                )
            );

            // === WATCHDOG ===
            services.AddSingleton<IWatchdogService>(provider =>
                new WatchdogService(provider.GetRequiredService<ILoggerService>())
            );

            // === PIPE COMMUNICATION ===
            // Pipe client pro komunikaci s tray aplikací
            services.AddSingleton<SessionPipeClient>(provider =>
                new SessionPipeClient(provider.GetRequiredService<ILoggerService>())
            );

            // Session service pro získávání session info s cachingem
            services.AddSingleton<SessionService>(provider =>
                new SessionService(
                    provider.GetRequiredService<SessionPipeClient>(),
                    provider.GetRequiredService<ILoggerService>()
                )
            );

            // === AGENT RUNNER ===
            services.AddSingleton<AgentRunner>();

            return services.BuildServiceProvider();
        }
    }
}