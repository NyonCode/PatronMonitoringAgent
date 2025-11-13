using PatronMonitoringAgent.Common;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.ServiceProcess;
using System.Threading;
using System.Threading.Tasks;

namespace PatronMonitoringAgent.Services
{
    /// <summary>
    /// Watchdog služba pro monitoring a automatické restartování Agent služby a Tray aplikace.
    /// Tray aplikace je spouštěna v kontextu přihlášeného uživatele.
    /// </summary>
    public class WatchdogService : IWatchdogService
    {
        private readonly ILoggerService _logger;
        private readonly string _agentHeartbeatFile = "watchdog_heartbeat.txt";
        private readonly string _trayHeartbeatFile = "tray_heartbeat.txt";
        private readonly TimeSpan _maxSilence = TimeSpan.FromMinutes(5);
        private readonly TimeSpan _checkInterval = TimeSpan.FromSeconds(30);
        private CancellationTokenSource _cts;
        private Task _watchdogLoop;

        public bool IsRunning { get; private set; }

        public WatchdogService(ILoggerService logger)
        {
            _logger = logger;
        }

        /// <summary>
        /// Volat z hlavní služby pro signalizaci že je naživu
        /// </summary>
        public void ReportAgentAlive()
        {
            try { File.WriteAllText(_agentHeartbeatFile, DateTime.UtcNow.ToString("o")); }
            catch (Exception ex) { _logger.Error("Watchdog: Cannot write agent heartbeat.", ex); }
        }

        /// <summary>
        /// Volat z tray aplikace pro signalizaci že je naživu
        /// </summary>
        public static void ReportTrayAlive()
        {
            try { File.WriteAllText("tray_heartbeat.txt", DateTime.UtcNow.ToString("o")); }
            catch { /* ignore */ }
        }

        public void Start()
        {
            if (IsRunning) return;

            _cts = new CancellationTokenSource();
            _watchdogLoop = Task.Run(() => Loop(_cts.Token));
            IsRunning = true;
            _logger.Info("Watchdog started.");
        }

        public void Stop()
        {
            if (!IsRunning) return;

            _cts?.Cancel();
            _watchdogLoop?.Wait();
            IsRunning = false;
            _logger.Info("Watchdog stopped.");
        }

        private async Task Loop(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    // --- AGENT kontrola ---
                    DateTime lastAgent = ReadTimestamp(_agentHeartbeatFile);
                    var now = DateTime.UtcNow;
                    if (lastAgent == DateTime.MinValue || now - lastAgent > _maxSilence)
                    {
                        _logger.Error($"Watchdog: No agent heartbeat for {(now - lastAgent).TotalMinutes:F1} min! Restarting agent service.");
                        LogIncident(now, lastAgent, "agent");
                        RestartService("PatronMonitoringAgent");
                    }

                    // --- TRAY kontrola ---
                    CheckAndRestartTrayApplications();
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
        }

        /// <summary>
        /// Zkontroluje a restartuje tray aplikace pro všechny přihlášené uživatele
        /// </summary>
        private void CheckAndRestartTrayApplications()
        {
            try
            {
                // Získá všechny aktivní uživatelské session
                var activeSessions = GetActiveUserSessions();

                if (activeSessions.Count == 0)
                {
                    _logger.Debug("Watchdog: No active user sessions found.");
                    return;
                }

                foreach (var session in activeSessions)
                {
                    // Zkontroluj jestli tray proces běží pro tento session
                    bool trayRunning = IsTrayRunningForSession(session.SessionId);

                    if (!trayRunning)
                    {
                        _logger.Warning($"Watchdog: Tray not running for session {session.SessionId} (user: {session.Username}). Starting tray...");
                        LogIncident(DateTime.UtcNow, DateTime.MinValue, $"tray-session-{session.SessionId}");
                        StartTrayForUser(session.SessionId, session.Username);
                    }
                    else
                    {
                        _logger.Debug($"Watchdog: Tray is running for session {session.SessionId} (user: {session.Username})");
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Error("Watchdog: Error checking tray applications.", ex);
            }
        }

        /// <summary>
        /// Získá seznam aktivních uživatelských session
        /// </summary>
        private System.Collections.Generic.List<UserSession> GetActiveUserSessions()
        {
            var sessions = new System.Collections.Generic.List<UserSession>();

            try
            {
                // Získáme session ID z běžících explorer procesů (spolehlivější než WMI LogonSession)
                var explorerProcesses = Process.GetProcessesByName("explorer");

                foreach (var proc in explorerProcesses)
                {
                    try
                    {
                        int sessionId = proc.SessionId;
                        string owner = GetProcessOwner(proc.Id);

                        // Session 0 je system session, přeskočíme
                        if (sessionId == 0 || string.IsNullOrEmpty(owner))
                            continue;

                        // Přidáme pouze pokud už není v seznamu
                        if (!sessions.Any(s => s.SessionId == sessionId))
                        {
                            sessions.Add(new UserSession
                            {
                                SessionId = sessionId,
                                Username = owner,
                                LogonId = sessionId.ToString()
                            });
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.Debug($"Watchdog: Error getting session info from explorer process: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Error("Watchdog: Error getting active sessions.", ex);
            }

            return sessions;
        }

        /// <summary>
        /// Zkontroluje jestli tray aplikace běží pro daný session
        /// </summary>
        private bool IsTrayRunningForSession(int sessionId)
        {
            try
            {
                var trayProcesses = Process.GetProcessesByName("PatronMonitoringAgent.Tray");
                bool isRunning = trayProcesses.Any(p => p.SessionId == sessionId);

                // Uvolníme resources
                foreach (var proc in trayProcesses)
                {
                    proc.Dispose();
                }

                return isRunning;
            }
            catch (Exception ex)
            {
                _logger.Debug($"Watchdog: Error checking tray for session {sessionId}: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Spustí tray aplikaci pro konkrétního uživatele v jeho session
        /// </summary>
        private void StartTrayForUser(int sessionId, string username)
        {
            try
            {
                string trayPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PatronMonitoringAgent.Tray.exe");

                if (!File.Exists(trayPath))
                {
                    _logger.Error($"Watchdog: Tray exe not found at {trayPath}");
                    return;
                }

                // Pro spuštění v user session použijeme psexec nebo scheduled task
                // Nejjednodušší je použít schtasks.exe s /RU pro běžícího uživatele
                CreateAndRunScheduledTaskForUser(sessionId, username, trayPath);

                _logger.Info($"Watchdog: Started tray application for session {sessionId} (user: {username})");
            }
            catch (Exception ex)
            {
                _logger.Error($"Watchdog: Failed to start tray for session {sessionId}: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Vytvoří a spustí scheduled task pro spuštění tray aplikace jako uživatel
        /// </summary>
        private void CreateAndRunScheduledTaskForUser(int sessionId, string username, string executablePath)
        {
            try
            {
                string taskName = $"PatronTrayStart_{sessionId}_{DateTime.Now.Ticks}";

                // Vytvoříme dočasný task
                var createProcess = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "schtasks.exe",
                        Arguments = $"/Create /TN \"{taskName}\" /TR \"\\\"{executablePath}\\\"\" /SC ONCE /ST 00:00 /RU \"{username}\" /RL HIGHEST /F",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    }
                };

                createProcess.Start();
                createProcess.WaitForExit(5000);

                if (createProcess.ExitCode == 0)
                {
                    // Spustíme task okamžitě
                    var runProcess = new Process
                    {
                        StartInfo = new ProcessStartInfo
                        {
                            FileName = "schtasks.exe",
                            Arguments = $"/Run /TN \"{taskName}\"",
                            UseShellExecute = false,
                            CreateNoWindow = true
                        }
                    };

                    runProcess.Start();
                    runProcess.WaitForExit(5000);

                    // Počkáme chvíli a smažeme task
                    Task.Delay(2000).ContinueWith(_ => DeleteScheduledTask(taskName));
                }
                else
                {
                    _logger.Warning($"Watchdog: Failed to create scheduled task. Exit code: {createProcess.ExitCode}");
                }
            }
            catch (Exception ex)
            {
                _logger.Error("Watchdog: Error creating scheduled task", ex);
            }
        }

        /// <summary>
        /// Smaže scheduled task
        /// </summary>
        private void DeleteScheduledTask(string taskName)
        {
            try
            {
                var deleteProcess = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "schtasks.exe",
                        Arguments = $"/Delete /TN \"{taskName}\" /F",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    }
                };

                deleteProcess.Start();
                deleteProcess.WaitForExit(5000);
            }
            catch { }
        }

        /// <summary>
        /// Získá vlastníka procesu
        /// </summary>
        private string GetProcessOwner(int processId)
        {
            try
            {
                using (var searcher = new ManagementObjectSearcher(
                    $"SELECT * FROM Win32_Process WHERE ProcessId = {processId}"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        string[] ownerInfo = new string[2];
                        obj.InvokeMethod("GetOwner", ownerInfo);

                        if (!string.IsNullOrEmpty(ownerInfo[1]) && !string.IsNullOrEmpty(ownerInfo[0]))
                        {
                            return $"{ownerInfo[1]}\\{ownerInfo[0]}"; // domain\username
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        private DateTime ReadTimestamp(string file)
        {
            try
            {
                if (File.Exists(file))
                {
                    var content = File.ReadAllText(file);
                    if (DateTime.TryParse(content, out var ts))
                        return ts;
                }
            }
            catch { }
            return DateTime.MinValue;
        }

        private void LogIncident(DateTime now, DateTime lastTick, string what)
        {
            try
            {
                string logMessage = lastTick == DateTime.MinValue
                    ? $"{now:o} | {what} not running\r\n"
                    : $"{now:o} | {what} missed heartbeat since {lastTick:o}\r\n";

                File.AppendAllText("watchdog_incidents.log", logMessage);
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
                    if (sc.Status != ServiceControllerStatus.Stopped && sc.Status != ServiceControllerStatus.StopPending)
                    {
                        sc.Stop();
                        sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
                    }
                    sc.Start();
                    sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
                }
                _logger.Info($"Watchdog: Successfully restarted service {serviceName}");
            }
            catch (Exception ex)
            {
                _logger.Error($"Watchdog: Service restart failed for {serviceName}.", ex);
            }
        }

        /// <summary>
        /// Pomocná třída pro uchování informací o uživatelském session
        /// </summary>
        private class UserSession
        {
            public int SessionId { get; set; }
            public string Username { get; set; }
            public string LogonId { get; set; }
        }
    }
}