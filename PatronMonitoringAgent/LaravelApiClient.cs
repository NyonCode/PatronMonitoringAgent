using PatronMonitoringAgent.Common;
using Polly;
using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace PatronMonitoringAgent
{


    public class LaravelApiClient : ApiClient, ILaravelApiClient
    {

        private readonly ILoggerService _logger;
        private readonly IConfigurationProvider _config;

        public static class Endpoints
        {
            public const string HealthCheck = "/api/health";
            public const string Register = "/api/clients/register";
            public static string Heartbeat(string uuid) => $"/api/clients/{uuid}/heartbeat";
            public static string Logs(string uuid) => $"/api/clients/{uuid}/logs";
            public static string Shutdown(string uuid) => $"/api/clients/{uuid}/shutdown";
        }



        public LaravelApiClient(IConfigurationProvider config, ILoggerService logger)
           : base(config, logger)
        {
            _logger = logger;
            _config = config;
        }

        public async Task<bool> IsApiAvailableAsync(CancellationToken ct)
        {
            try
            {
                var response = await GetAsync(Endpoints.HealthCheck, ct);
                return response?.Status == "ok";
            }
            catch (Exception ex)
            {
                _logger.Error("Failed to reach API health endpoint.", ex);
                return false;
            }
        }

        public Task<ApiResponse> RegisterAsync(object data, CancellationToken ct = default)
            => PostAsync(Endpoints.Register, data, ct);

        public Task<ApiResponse> SendHeartbeatAsync(string uuid, object data, CancellationToken ct = default)
            => PostAsync(Endpoints.Heartbeat(uuid), data, ct);

        public Task<ApiResponse> SendLogsAsync(string uuid, object data, CancellationToken ct = default)
            => PostAsync(Endpoints.Logs(uuid), data, ct);

        public Task<ApiResponse> SendShutdownAsync(string uuid, object data, CancellationToken ct = default)
            => PostAsync(Endpoints.Shutdown(uuid), data, ct);


        public async Task WaitForApiAsync(CancellationToken ct)
        {
            int failureCount = 0;
            int delay = 30_000; // 30 sekund
            const int maxDelay = 900_000; // 15 minut (v milisekundách)

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (await IsApiAvailableAsync(ct))
                    {
                        _logger.Info("API server is now available.");
                        break;
                    }
                }
                catch (Exception ex)
                {
                    _logger.Error("Exception during API availability check.", ex);
                }

                failureCount++;

                _logger.Warning($"API server is unavailable. Retry attempt #{failureCount}. Waiting {delay / 1000} seconds.");

                if (failureCount == 5 || failureCount == 9)
                {
                    _logger.Error("API server is still unavailable after multiple attempts.");
                }

                try
                {
                    await Task.Delay(delay, ct);
                }
                catch (TaskCanceledException)
                {
                    _logger.Info("API availability check was canceled.");
                    break;
                }

                delay = Math.Min(delay * 2, maxDelay); // zvyšuj zpoždění až do 15 minut
            }
        }
    }
}
