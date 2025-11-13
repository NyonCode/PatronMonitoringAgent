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

            // Registrace provideru konfigurace (čte z registru)
            services.AddSingleton<IConfigurationProvider, RegistryConfigurationProvider>();
            services.AddSingleton<IConfigurationService, ConfigurationService>();

            // Registrace dalších služeb
            services.AddSingleton<ILoggerService, SerilogLoggerService>();
            services.AddSingleton<IApiClient, LaravelApiClient>();
            services.AddSingleton<ILaravelApiClient, LaravelApiClient>();
            services.AddSingleton<IDriveMonitor, DriveMonitor>();
            services.AddSingleton<ISystemMonitor, SystemMonitor>();
            services.AddSingleton<ISessionProvider, SessionMonitor>();
            services.AddSingleton<IRemoteCommandHandler>(provider =>
                new RemoteCommandHandler(
                    provider.GetRequiredService<ILoggerService>(),
                    provider.GetRequiredService<IUpdateService>()
                )
            ); 
            services.AddSingleton<IUpdateService, UpdateService>();

            // Watchdog service 
            services.AddSingleton<IWatchdogService, WatchdogService>();

            // Pipe server pro komunikaci s tray aplikací
            services.AddSingleton<SessionPipeClient>();
            services.AddSingleton<SessionService>();

            // Registrace AgentRunner
            services.AddSingleton<AgentRunner>();

            return services.BuildServiceProvider();
        }

    }
}


