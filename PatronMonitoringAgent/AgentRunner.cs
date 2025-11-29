using Microsoft.Extensions.DependencyInjection;
using PatronMonitoringAgent.Common;
using PatronMonitoringAgent.Services;
using System;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace PatronMonitoringAgent
{
    public class AgentRunner
    {
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly ILoggerService _logger;
        private readonly IServiceProvider _provider;
        private WatchdogService _watchdog;
        private Task _mainLoop;
        private int _shutdownNotificationSent = 0;

        public AgentRunner(IServiceProvider provider)
        {
            _provider = provider ?? throw new ArgumentNullException(nameof(provider));
            _logger = provider.GetRequiredService<ILoggerService>();
        }

        public void StartAsync()
        {
            _logger.Info("Starting Patron Monitoring Agent...");

            _watchdog = new WatchdogService(_logger);
            _logger.Info("Starting Watchdog service...");
            _watchdog.Start();

            _mainLoop = Task.Run(async () => await MainLoop(_cts.Token));
        }

        public void Stop()
        {
            _cts.Cancel();

            try
            {
                _mainLoop?.Wait(TimeSpan.FromSeconds(5));
            }
            catch { }

            _watchdog?.Stop();
        }

        private async Task MainLoop(CancellationToken ct)
        {
            IConfigurationProvider config = _provider.GetRequiredService<IConfigurationProvider>();
            IRemoteCommandHandler remoteCmd = _provider.GetRequiredService<IRemoteCommandHandler>();
            ISystemMonitor systemMonitor = _provider.GetRequiredService<ISystemMonitor>();
            IDriveMonitor driveMonitor = _provider.GetRequiredService<IDriveMonitor>();
            ILaravelApiClient laravelApiClient = _provider.GetRequiredService<ILaravelApiClient>();
            SessionService sessionService = _provider.GetRequiredService<SessionService>();

            _logger.Info("Patron Monitoring Agent service starting...");

            await laravelApiClient.WaitForApiAsync(ct);

            _logger.Info("Registering client to server...");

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
                _logger.Error("Failed to register client.");
                return;
            }

            config.SaveToken(regResponse.Token);
            config.SaveInterval(regResponse.Interval ?? 60);

            int apiFailureCount = 0;
            int retryDelay = 30_000;
            const int maxRetryDelay = 900_000;

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    _watchdog?.ReportAgentAlive();

                    if (!await laravelApiClient.IsApiAvailableAsync(ct))
                        throw new Exception("API unavailable");

                    var heartbeatData = new
                    {
                        status = "online",
                        drives = driveMonitor.GetMappedDrives(),
                        system_info = systemMonitor.GetSystemInfo(),
                        system_monitor = systemMonitor.GetCurrentUsage(),
                        network_info = systemMonitor.GetNetworkInfo(),
                        session_info = await sessionService.GetSessionInfoAsync(),
                    };

                    var hbResponse = await laravelApiClient.SendHeartbeatAsync(config.GetUUID(), heartbeatData, ct);

                    if (hbResponse.Interval.HasValue && hbResponse.Interval != config.GetInterval())
                        config.SaveInterval(hbResponse.Interval.Value);

                    if (hbResponse.RemoteCommands != null)
                        await remoteCmd.HandleCommandsAsync(hbResponse.RemoteCommands, ct);

                    var logs = SerilogLoggerService.CollectLogs();
                    var syslogs = systemMonitor.GetSystemLogs();

                    await laravelApiClient.SendLogsAsync(config.GetUUID(), new { logs, system_logs = syslogs }, ct);

                    apiFailureCount = 0;
                    retryDelay = 30_000;
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    apiFailureCount++;
                    _logger.Warning($"Main loop error: {ex.Message}");

                    if (apiFailureCount == 5 || apiFailureCount == 10)
                        _logger.Error("API unavailable after multiple failures.");

                    try
                    {
                        await Task.Delay(retryDelay, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }

                    retryDelay = Math.Min(retryDelay * 2, maxRetryDelay);
                }

                try
                {
                    await Task.Delay(config.GetInterval() * 1000, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            _logger.Info("Main loop ended.");
        }

        public void OnShutdown()
        {
            // Atomic check - zajistí že se pošle pouze jednou
            if (Interlocked.Exchange(ref _shutdownNotificationSent, 1) == 1)
            {
                return;
            }

            try
            {
                _logger?.Info("Sending shutdown notification...");

                var config = _provider.GetRequiredService<IConfigurationProvider>();
                var uuid = config.GetUUID();
                var token = config.GetToken();

                if (string.IsNullOrEmpty(uuid))
                {
                    _logger?.Warning("Cannot send shutdown - no UUID");
                    return;
                }

                // WebRequest - rychlejší inicializace než HttpClient
                var url = $"https://patronmonitoring.cz/api/clients/{uuid}/shutdown";
                var request = WebRequest.CreateHttp(url);
                request.Method = "POST";
                request.ContentType = "application/json";
                request.Timeout = 2000;
                request.ReadWriteTimeout = 2000;

                // Ignoruj SSL chyby při shutdown
                request.ServerCertificateValidationCallback = (sender, cert, chain, errors) => true;

                if (!string.IsNullOrEmpty(token))
                {
                    request.Headers.Add("Authorization", $"Bearer {token}");
                }

                var payload = JsonConvert.SerializeObject(new
                {
                    status = "shutdown",
                    timestamp = DateTime.UtcNow.ToString("o"),
                    hostname = Environment.MachineName
                });

                var bytes = Encoding.UTF8.GetBytes(payload);
                request.ContentLength = bytes.Length;

                using (var stream = request.GetRequestStream())
                {
                    stream.Write(bytes, 0, bytes.Length);
                }

                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    _logger?.Info($"Shutdown notification sent: {response.StatusCode}");
                }
            }
            catch (WebException ex)
            {
                _logger?.Warning($"Shutdown notification failed: {ex.Status}");
            }
            catch (Exception ex)
            {
                _logger?.Warning($"Shutdown notification error: {ex.Message}");
            }
        }
    }
}