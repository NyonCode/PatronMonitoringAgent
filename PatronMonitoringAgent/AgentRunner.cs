using Microsoft.Extensions.DependencyInjection;
using PatronMonitoringAgent.Common;
using System;
using System.Threading;
using System.Threading.Tasks;
using PatronMonitoringAgent.Services;
using LibreHardwareMonitor.Hardware;

namespace PatronMonitoringAgent
{

    /// <summary>
    /// Manages the main operational loop of the Patron Monitoring Agent, including initialization,
    /// </summary>
    public class AgentRunner
    {
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private ILoggerService logger;
        private WatchdogService _watchdog;
        private Task _mainLoop;
        private readonly IServiceProvider provider;

        /// <summary>
        /// Initializes a new instance of the <see cref="AgentRunner"/> class with the specified service provider.
        /// </summary>
        /// <param name="provider"></param>
        public AgentRunner(IServiceProvider provider)
        {
            this.provider = provider;
            this.logger = provider.GetRequiredService<ILoggerService>();
        }

        /// <summary>
        /// Starts the agent's main operational loop and the watchdog service asynchronously.
        /// </summary>
        public void StartAsync()
        {
            logger.Info("");
            logger.Info("Starting Patron Monitoring Agent...");

            _watchdog = new WatchdogService(logger);

            logger.Info("Starting Watchdog service...");
            _watchdog.Start();


            _mainLoop = Task.Run(async () => await MainLoop(_cts.Token));
        }

        /// <summary>
        /// Stops the agent's main operational loop and the watchdog service gracefully. 
        /// </summary>
        public void Stop()
        {
            _cts.Cancel();
            _mainLoop.Wait();
            _watchdog.Stop();
        }

        /// <summary>
        /// Executes the main operational loop of the service, performing periodic tasks such as sending  heartbeat
        /// data, handling remote commands, and uploading logs. The loop continues until the  provided <see
        /// cref="CancellationToken"/> signals cancellation.
        /// </summary>
        /// <remarks>This method initializes and utilizes various services, including configuration,
        /// system monitoring,  drive monitoring, Laravel API client, and session management, to perform its operations.
        /// It ensures  the client is registered with the server, periodically sends heartbeat data, handles remote
        /// commands,  and uploads logs. The method also includes retry logic for handling API unavailability, with an 
        /// exponential backoff mechanism for delays between retries.  The loop is designed to be resilient to transient
        /// errors, logging warnings and errors as appropriate.  If the API becomes unavailable for an extended period,
        /// the method logs the issue and continues retrying  until cancellation is requested.</remarks>
        /// <param name="ct">A <see cref="CancellationToken"/> used to signal when the loop should terminate. The loop  will exit
        /// gracefully when cancellation is requested.</param>
        /// <returns></returns>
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

        /// <summary>
        /// Sends a shutdown notification to the server.
        /// </summary>
        public void OnShutdown()
        {
            try
            {
                var config = provider.GetRequiredService<IConfigurationProvider>();
                var laravelApiClient = provider.GetRequiredService<ILaravelApiClient>();

                // Synchronní volání s timeout
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
                {
                    var task = laravelApiClient.SendShutdownAsync(config.GetUUID(), new { status = "shutdown" }, cts.Token);
                    task.GetAwaiter().GetResult();  // Blokující čekání
                    logger.Info("Shutdown notification sent successfully.");
                }
            }
            catch (OperationCanceledException)
            {
                logger.Warning("Shutdown notification timed out.");
            }
            catch (Exception ex)
            {
                logger.Error("Failed to send shutdown notification.", ex);
            }
        }
    }
}