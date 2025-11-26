using Microsoft.Extensions.DependencyInjection;
using PatronMonitoringAgent.Common;
using System;
using System.Threading;
using System.Threading.Tasks;
using PatronMonitoringAgent.Services;
using LibreHardwareMonitor.Hardware;

namespace PatronMonitoringAgent
{
    
    public class AgentRunner
    {
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private ILoggerService logger;
        private WatchdogService _watchdog;
        private Task _mainLoop;
        private readonly IServiceProvider provider;

        public AgentRunner(IServiceProvider provider)
        {
            this.provider = provider;
            this.logger = provider.GetRequiredService<ILoggerService>();
        }

        public void StartAsync()
        {
            logger.Info("");
            logger.Info("Starting Patron Monitoring Agent...");

            _watchdog = new WatchdogService(logger);

            logger.Info("Starting Watchdog service...");
            _watchdog.Start();


            _mainLoop = Task.Run(async () => await MainLoop(_cts.Token));
        }

        public void Stop()
        {
            _cts.Cancel();
            _mainLoop.Wait();
            _watchdog.Stop();
        }

        private async Task MainLoop(CancellationToken ct)
        {
            logger.Info("Starting main loop...");

            IConfigurationProvider config = provider.GetRequiredService<IConfigurationProvider>();
            logger.Info("Configuration provider loaded.");


            IRemoteCommandHandler remoteCmd = provider.GetRequiredService<IRemoteCommandHandler>();
            //IUpdateService update = provider.GetRequiredService<IUpdateService>();
            
            ISystemMonitor systemMonitor = provider.GetRequiredService<ISystemMonitor>();
            logger.Info("System monitor loaded.");

            IDriveMonitor driveMonitor = provider.GetRequiredService<IDriveMonitor>();
            logger.Info("Drive monitor loaded.");

            ILaravelApiClient laravelApiClient = provider.GetRequiredService<ILaravelApiClient>();
            logger.Info("Laravel API client loaded.");

            SessionService sessionService = provider.GetRequiredService<SessionService>();
            logger.Info("Session service loaded.");

            logger.Info("Patron Monitoring Agent service starting...");

            // Waiting for API availability
            await laravelApiClient.WaitForApiAsync(ct);

            logger.Info("Registering client to server...");

            var registrationData = new
            {
                uuid = config.GetUUID(),
                hostname = Environment.MachineName,
                ip_address = systemMonitor.GetNetworkInfo().Address,
                system = systemMonitor.GetSystemInfo()
            };

            var regResponse = await laravelApiClient.RegisterAsync(registrationData, ct);

            if (regResponse.Status != "ok")
            {
                logger.Error("Failed to register client.");
                return;
            }

            config.SaveToken(regResponse.Token);
            config.SaveInterval(regResponse.Interval ?? 60);

            int apiFailureCount = 0;
            int retryDelay = 30_000; // 30s
            const int maxRetryDelay = 900_000; // 15min

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    // Report watchdog heartbeat
                    if (_watchdog != null && _watchdog is WatchdogService watchdog)
                    {
                        watchdog.ReportAgentAlive();
                    }

                    if (laravelApiClient is ILaravelApiClient laravelCheck && !await laravelCheck.IsApiAvailableAsync(ct))
                        throw new Exception("API unavailable");

                    var heartbeatData = new
                    {
                        status = "online",
                        drives = driveMonitor.GetMappedDrives(),
                        system_info = systemMonitor.GetSystemInfo(),
                        system_monitor = systemMonitor.GetCurrentUsage(),
                        network_info = systemMonitor.GetNetworkInfo(),
                        session_info = sessionService.GetSessionInfoAsync().Result,
                    };

                    Console.WriteLine("Send heartbeat info");
                    var hbResponse = await laravelApiClient.SendHeartbeatAsync(config.GetUUID(), heartbeatData, ct);

                    if (hbResponse.Interval != config.GetInterval())
                        config.SaveInterval(hbResponse.Interval.Value);

                    if (hbResponse.RemoteCommands != null)
                        await remoteCmd.HandleCommandsAsync(hbResponse.RemoteCommands);

                    //if (!string.IsNullOrEmpty(hbResponse.UpdateUrl))
                    //    await update.DownloadAndInstallAsync(hbResponse.UpdateUrl);

                    var logs = SerilogLoggerService.CollectLogs();
                    var syslogs = systemMonitor.GetSystemLogs();

                    Console.WriteLine("Send logs");
                    await laravelApiClient.SendLogsAsync(config.GetUUID(), new { logs, system_logs = syslogs }, ct);

                    // Po úspěchu resetuj failovací počítadlo a zpoždění
                    apiFailureCount = 0;
                    retryDelay = 30_000;
                }
                catch (Exception ex)
                {
                    apiFailureCount++;
                    logger.Warning($"Main loop error (API unavailable?): {ex.Message}");

                    if (apiFailureCount == 5 || apiFailureCount == 9)
                        logger.Error("API still unavailable after multiple failures.");

                    try
                    {
                        await Task.Delay(retryDelay, ct);
                    }
                    catch (TaskCanceledException)
                    {
                        logger.Info("Main loop delay canceled.");
                        break;
                    }

                    retryDelay = Math.Min(retryDelay * 2, maxRetryDelay);
                    continue;
                }

                try
                {
                    await Task.Delay(config.GetInterval() * 1000, ct);
                }
                catch (TaskCanceledException)
                {
                    logger.Info("Main loop interval delay canceled.");
                    break;
                }
            }
        }


        public async Task OnShutdown()
        {
            var config = provider.GetRequiredService<IConfigurationProvider>();
            var laravelApiClient = provider.GetRequiredService<LaravelApiClient>();

            await laravelApiClient.SendShutdownAsync(config.GetUUID(), new { status = "shutdown" });
        }
    }
}