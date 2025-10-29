using System;
using System.Threading.Tasks;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace PatronMonitoringAgent.Services
{
    public class IntelGpuMonitor : IDisposable
    {
        private const string SessionName = "IntelGpuMonitorSession";

        private TraceEventSession _session;
        private Task _processingTask;

        private int _latestGpuUsagePercent = 0;
        private readonly object _lock = new object();

        // Intel Graphics Diagnostics provider GUID
        private static readonly Guid IntelGpuProviderGuid = new Guid("12e0866a-f4a8-48d3-b8d3-47f6c60222c9");

        public IntelGpuMonitor()
        {
            Start();
        }

        private void Start()
        {
            if (TraceEventSession.IsElevated() != true)
                throw new InvalidOperationException("This program musí být spuštěn jako Administrator.");

            // Pokud už session běží, zastavíme ji
            if (TraceEventSession.GetActiveSessionNames().Contains(SessionName))
            { 
                using (var oldSession = new TraceEventSession(SessionName))
                {
                    oldSession.Stop();
                }
            }

            _session = new TraceEventSession(SessionName);

            _session.EnableProvider(IntelGpuProviderGuid);

            var source = _session.Source;

            source.Dynamic.All += (TraceEvent data) =>
            {
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] Provider: {data.ProviderName}, Event: {data.EventName}");
 
                if (data.ProviderName == "Microsoft-Windows-Intel-Graphics" || data.ProviderName == "IntelGraphics")
                {
                    if (data.PayloadNames != null)
                    {
                        foreach (var name in data.PayloadNames)
                        {
                            if (string.Equals(name, "GpuBusy", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(name, "GpuUsage", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(name, "GpuUtilization", StringComparison.OrdinalIgnoreCase))
                            {
                                var value = data.PayloadByName(name);
                                int usage = 0;

                                if (value is int intVal)
                                    usage = intVal;
                                else if (value is double doubleVal)
                                    usage = (int)Math.Round(doubleVal);

                                lock (_lock)
                                {
                                    _latestGpuUsagePercent = usage;
                                }
                            }
                        }
                    }
                }
            };

            _processingTask = Task.Factory.StartNew(() => source.Process(), TaskCreationOptions.LongRunning);
        }

        public int GetLatestUtilization()
        {
            lock (_lock)
            {
                return _latestGpuUsagePercent;
            }
        }

        public void Dispose()
        {
            try
            {
                if (_session != null)
                {
                    // Stop session -> ukončí i Process()
                    _session.Stop();
                    _session.Dispose();
                }
            }
            catch
            {
                // Ignoruj chyby při ukončování
            }

            if (_processingTask != null)
            {
                try
                {
                    _processingTask.Wait(2000);
                }
                catch
                {
                    // Ignoruj chyby při čekání
                }
            }
        }
    }
}
