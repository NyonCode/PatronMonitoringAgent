using PatronMonitoringAgent.Common;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Threading;
using System.Threading.Tasks;

namespace PatronMonitoringAgent.Services
{
    public class WatchdogService : IWatchdogService
    {
        private readonly ILoggerService _logger;
        private readonly string _agentHeartbeatFile = "watchdog_heartbeat.txt";
        private readonly string _trayHeartbeatFile = "tray_heartbeat.txt";
        private readonly TimeSpan _maxSilence = TimeSpan.FromMinutes(5);
        private readonly TimeSpan _checkInterval = TimeSpan.FromSeconds(30);
        private readonly TimeSpan _trayRestartDelay = TimeSpan.FromSeconds(10);
        private readonly TimeSpan _trayRestartCooldown = TimeSpan.FromMinutes(1);
        private CancellationTokenSource _cts;
        private Task _watchdogLoop;
        private DateTime _lastTrayRestart = DateTime.MinValue;
        private bool _isRunning = false;

        public bool IsRunning => _isRunning;

        public WatchdogService(ILoggerService logger)
        {
            _logger = logger;
        }

        public void ReportAgentAlive()
        {
            try
            {
                File.WriteAllText(_agentHeartbeatFile, DateTime.UtcNow.ToString("o"));
            }
            catch (Exception ex)
            {
                _logger.Error("Watchdog: Cannot write agent heartbeat.", ex);
            }
        }

        public void Start()
        {
            if (_isRunning)
            {
                _logger.Warning("Watchdog: Already running.");
                return;
            }

            _cts = new CancellationTokenSource();
            _watchdogLoop = Task.Run(() => Loop(_cts.Token));
            _isRunning = true;
            _logger.Info("Watchdog: Started successfully.");
        }

        public void Stop()
        {
            if (!_isRunning)
            {
                return;
            }

            _logger.Info("Watchdog: Stopping...");
            _cts?.Cancel();

            try
            {
                _watchdogLoop?.Wait(TimeSpan.FromSeconds(10));
            }
            catch (Exception ex)
            {
                _logger.Error("Watchdog: Error during stop.", ex);
            }

            _isRunning = false;
            _logger.Info("Watchdog: Stopped.");
        }

        private async Task Loop(CancellationToken token)
        {
            _logger.Info("Watchdog: Monitoring loop started.");

            await Task.Delay(TimeSpan.FromSeconds(30), token);

            while (!token.IsCancellationRequested)
            {
                try
                {
                    await MonitorAgent(token);
                    await MonitorTray(token);
                }
                catch (Exception ex)
                {
                    _logger.Error("Watchdog: Error in monitoring loop.", ex);
                }

                try
                {
                    await Task.Delay(_checkInterval, token);
                }
                catch (TaskCanceledException)
                {
                    break;
                }
            }

            _logger.Info("Watchdog: Monitoring loop stopped.");
        }

        private async Task MonitorAgent(CancellationToken token)
        {
            DateTime lastAgent = ReadTimestamp(_agentHeartbeatFile);
            var now = DateTime.UtcNow;

            if (lastAgent == DateTime.MinValue || now - lastAgent > _maxSilence)
            {
                _logger.Error($"Watchdog: No agent heartbeat for {(now - lastAgent).TotalMinutes:F1} min! Restarting agent service.");
                LogIncident(now, lastAgent, "agent");
                RestartService("PatronMonitoringAgent");
            }
        }

        private async Task MonitorTray(CancellationToken token)
        {
            var now = DateTime.UtcNow;
            var trayProcesses = Process.GetProcessesByName("PatronMonitoringAgent.Tray");

            if (trayProcesses.Length == 0)
            {
                if (now - _lastTrayRestart > _trayRestartCooldown)
                {
                    _logger.Warning("Watchdog: Tray application not running. Starting...");
                    LogIncident(now, DateTime.MinValue, "tray_not_running");
                    await StartTrayApplication();
                    _lastTrayRestart = now;
                }
            }
            else
            {
                DateTime lastTray = ReadTimestamp(_trayHeartbeatFile);

                if (lastTray == DateTime.MinValue || now - lastTray > _maxSilence)
                {
                    if (now - _lastTrayRestart > _trayRestartCooldown)
                    {
                        _logger.Error($"Watchdog: Tray frozen! Last heartbeat: {(now - lastTray).TotalMinutes:F1} min ago.");
                        LogIncident(now, lastTray, "tray_frozen");
                        KillTrayProcesses();
                        await Task.Delay(_trayRestartDelay, token);
                        await StartTrayApplication();
                        _lastTrayRestart = now;
                    }
                }
            }

            foreach (var process in trayProcesses)
            {
                process.Dispose();
            }
        }

        private DateTime ReadTimestamp(string file)
        {
            try
            {
                if (File.Exists(file))
                {
                    var content = File.ReadAllText(file);
                    if (DateTime.TryParse(content, out var ts))
                    {
                        return ts;
                    }
                }
            }
            catch { }
            return DateTime.MinValue;
        }

        private void LogIncident(DateTime now, DateTime lastTick, string what)
        {
            try
            {
                var logEntry = lastTick == DateTime.MinValue
                    ? $"{now:o} | {what} - no heartbeat found\r\n"
                    : $"{now:o} | {what} - last heartbeat: {lastTick:o}\r\n";

                File.AppendAllText("watchdog_incidents.log", logEntry);
            }
            catch (Exception ex)
            {
                _logger.Error("Watchdog: Cannot write incident log.", ex);
            }
        }

        private void RestartService(string serviceName)
        {
            try
            {
                using (var sc = new ServiceController(serviceName))
                {
                    if (sc.Status != ServiceControllerStatus.Stopped)
                    {
                        sc.Stop();
                        sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
                    }
                    sc.Start();
                    sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
                }
                _logger.Info($"Watchdog: Service {serviceName} restarted.");
            }
            catch (Exception ex)
            {
                _logger.Error($"Watchdog: Service restart failed.", ex);
            }
        }

        private async Task StartTrayApplication()
        {
            try
            {
                var trayPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PatronMonitoringAgent.Tray.exe");

                if (!File.Exists(trayPath))
                {
                    _logger.Error($"Watchdog: Tray exe not found: {trayPath}");
                    return;
                }

                var startInfo = new ProcessStartInfo
                {
                    FileName = trayPath,
                    UseShellExecute = true,
                    WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
                    WindowStyle = ProcessWindowStyle.Hidden
                };

                var process = Process.Start(startInfo);
                if (process != null)
                {
                    _logger.Info($"Watchdog: Tray started with PID {process.Id}");
                    process.Dispose();
                }

                await Task.Delay(TimeSpan.FromSeconds(2));
            }
            catch (Exception ex)
            {
                _logger.Error("Watchdog: Failed to start tray.", ex);
            }
        }

        private void KillTrayProcesses()
        {
            try
            {
                var processes = Process.GetProcessesByName("PatronMonitoringAgent.Tray");
                foreach (var process in processes)
                {
                    try
                    {
                        process.Kill();
                        process.WaitForExit(5000);
                    }
                    finally
                    {
                        process.Dispose();
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Error("Watchdog: Error killing tray.", ex);
            }
        }
    }
}