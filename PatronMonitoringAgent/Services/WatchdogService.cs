using PatronMonitoringAgent.Common;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Threading;
using System.Threading.Tasks;

namespace PatronMonitoringAgent.Services
{
    /// <summary>
    /// Watchdog služba pro monitoring a automatické restartování Agent služby a Tray aplikace.
    /// Tray aplikace je spouštěna v kontextu přihlášeného uživatele pomocí Windows API.
    /// </summary>
    public class WatchdogService : IWatchdogService
    {
        private readonly ILoggerService _logger;
        private readonly string _agentHeartbeatFile = "watchdog_heartbeat.txt";
        private readonly TimeSpan _maxSilence = TimeSpan.FromMinutes(5);
        private readonly TimeSpan _checkInterval = TimeSpan.FromSeconds(30);
        private CancellationTokenSource _cts;
        private Task _watchdogLoop;

        public bool IsRunning { get; private set; }

        #region Native API Declarations

        [DllImport("wtsapi32.dll", SetLastError = true)]
        private static extern bool WTSEnumerateSessions(
            IntPtr hServer,
            int Reserved,
            int Version,
            ref IntPtr ppSessionInfo,
            ref int pCount);

        [DllImport("wtsapi32.dll")]
        private static extern void WTSFreeMemory(IntPtr pMemory);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        private static extern bool WTSQueryUserToken(uint sessionId, ref IntPtr phToken);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateProcessAsUser(
            IntPtr hToken,
            string lpApplicationName,
            string lpCommandLine,
            IntPtr lpProcessAttributes,
            IntPtr lpThreadAttributes,
            bool bInheritHandles,
            uint dwCreationFlags,
            IntPtr lpEnvironment,
            string lpCurrentDirectory,
            ref STARTUPINFO lpStartupInfo,
            out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool DuplicateTokenEx(
            IntPtr hExistingToken,
            uint dwDesiredAccess,
            IntPtr lpTokenAttributes,
            int ImpersonationLevel,
            int TokenType,
            ref IntPtr phNewToken);

        [DllImport("userenv.dll", SetLastError = true)]
        private static extern bool CreateEnvironmentBlock(
            ref IntPtr lpEnvironment,
            IntPtr hToken,
            bool bInherit);

        [DllImport("userenv.dll", SetLastError = true)]
        private static extern bool DestroyEnvironmentBlock(IntPtr lpEnvironment);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll")]
        private static extern uint WTSGetActiveConsoleSessionId();

        [StructLayout(LayoutKind.Sequential)]
        private struct WTS_SESSION_INFO
        {
            public uint SessionId;
            [MarshalAs(UnmanagedType.LPStr)]
            public string pWinStationName;
            public WTS_CONNECTSTATE_CLASS State;
        }

        private enum WTS_CONNECTSTATE_CLASS
        {
            WTSActive,
            WTSConnected,
            WTSConnectQuery,
            WTSShadow,
            WTSDisconnected,
            WTSIdle,
            WTSListen,
            WTSReset,
            WTSDown,
            WTSInit
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX;
            public int dwY;
            public int dwXSize;
            public int dwYSize;
            public int dwXCountChars;
            public int dwYCountChars;
            public int dwFillAttribute;
            public int dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput;
            public IntPtr hStdOutput;
            public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public int dwProcessId;
            public int dwThreadId;
        }

        private const uint MAXIMUM_ALLOWED = 0x2000000;
        private const int SecurityImpersonation = 2;
        private const int TokenPrimary = 1;
        private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
        private const uint CREATE_NO_WINDOW = 0x08000000;
        private const int STARTF_USESHOWWINDOW = 0x00000001;
        private const short SW_SHOW = 5;

        #endregion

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
            try
            {
                _watchdogLoop?.Wait(TimeSpan.FromSeconds(10));
            }
            catch (AggregateException) { }
            IsRunning = false;
            _logger.Info("Watchdog stopped.");
        }

        private async Task Loop(CancellationToken token)
        {
            // Počkáme chvíli po startu služby
            await Task.Delay(TimeSpan.FromSeconds(60), token);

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
                        // Přidej delay před pokusem o start - možná se tray ještě startuje
                        _logger.Warning($"Watchdog: Tray not detected for session {session.SessionId}. Waiting 5s before restart attempt...");
                        Thread.Sleep(5000);

                        // Zkontroluj znovu
                        trayRunning = IsTrayRunningForSession(session.SessionId);
                        if (trayRunning)
                        {
                            _logger.Info($"Watchdog: Tray now running for session {session.SessionId} after wait.");
                            continue;
                        }

                        _logger.Warning($"Watchdog: Starting tray for session {session.SessionId} (user: {session.Username})");
                        LogIncident(DateTime.UtcNow, DateTime.MinValue, $"tray-session-{session.SessionId}");
                        StartTrayInUserSession(session.SessionId);

                        // Počkej a ověř že se spustila
                        Thread.Sleep(3000);
                        if (IsTrayRunningForSession(session.SessionId))
                        {
                            _logger.Info($"Watchdog: Tray successfully started for session {session.SessionId}");
                        }
                        else
                        {
                            _logger.Error($"Watchdog: Tray failed to start for session {session.SessionId}");
                        }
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
        /// Získá seznam aktivních uživatelských session pomocí WTS API
        /// </summary>
        private List<UserSession> GetActiveUserSessions()
        {
            var sessions = new List<UserSession>();
            IntPtr pSessionInfo = IntPtr.Zero;
            int sessionCount = 0;

            try
            {
                // Enumerate všechny session na tomto serveru (null = lokální)
                if (WTSEnumerateSessions(IntPtr.Zero, 0, 1, ref pSessionInfo, ref sessionCount))
                {
                    int dataSize = Marshal.SizeOf(typeof(WTS_SESSION_INFO));
                    IntPtr current = pSessionInfo;

                    for (int i = 0; i < sessionCount; i++)
                    {
                        var sessionInfo = (WTS_SESSION_INFO)Marshal.PtrToStructure(current, typeof(WTS_SESSION_INFO));

                        // Pouze aktivní session (přihlášený uživatel)
                        if (sessionInfo.State == WTS_CONNECTSTATE_CLASS.WTSActive && sessionInfo.SessionId != 0)
                        {
                            string username = GetSessionUsername(sessionInfo.SessionId);

                            if (!string.IsNullOrEmpty(username) &&
                                !username.Equals("SYSTEM", StringComparison.OrdinalIgnoreCase))
                            {
                                sessions.Add(new UserSession
                                {
                                    SessionId = (int)sessionInfo.SessionId,
                                    Username = username,
                                    StationName = sessionInfo.pWinStationName
                                });

                                _logger.Debug($"Watchdog: Found active session {sessionInfo.SessionId} for user {username}");
                            }
                        }

                        current = IntPtr.Add(current, dataSize);
                    }
                }
                else
                {
                    int error = Marshal.GetLastWin32Error();
                    _logger.Warning($"Watchdog: WTSEnumerateSessions failed with error {error}");

                    // Fallback na explorer process detection
                    sessions = GetActiveSessionsViaExplorer();
                }
            }
            catch (Exception ex)
            {
                _logger.Error("Watchdog: Error enumerating sessions.", ex);
                sessions = GetActiveSessionsViaExplorer();
            }
            finally
            {
                if (pSessionInfo != IntPtr.Zero)
                {
                    WTSFreeMemory(pSessionInfo);
                }
            }

            return sessions;
        }

        /// <summary>
        /// Fallback metoda - získá aktivní session podle explorer procesů
        /// </summary>
        private List<UserSession> GetActiveSessionsViaExplorer()
        {
            var sessions = new List<UserSession>();

            try
            {
                var explorerProcesses = Process.GetProcessesByName("explorer");

                foreach (var proc in explorerProcesses)
                {
                    try
                    {
                        int sessionId = proc.SessionId;
                        if (sessionId == 0) continue;

                        string owner = GetProcessOwner(proc.Id);
                        if (string.IsNullOrEmpty(owner)) continue;

                        if (!sessions.Any(s => s.SessionId == sessionId))
                        {
                            sessions.Add(new UserSession
                            {
                                SessionId = sessionId,
                                Username = owner
                            });
                        }
                    }
                    catch { }
                    finally
                    {
                        proc.Dispose();
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Error("Watchdog: Error in fallback session detection.", ex);
            }

            return sessions;
        }

        /// <summary>
        /// Získá uživatelské jméno pro session pomocí WMI
        /// </summary>
        private string GetSessionUsername(uint sessionId)
        {
            try
            {
                using (var searcher = new ManagementObjectSearcher(
                    $"SELECT * FROM Win32_LogonSession WHERE LogonId LIKE '%'"))
                {
                    foreach (ManagementObject logon in searcher.Get())
                    {
                        try
                        {
                            // Najdeme uživatele asociovaného s touto logon session
                            using (var userSearcher = new ManagementObjectSearcher(
                                $"ASSOCIATORS OF {{Win32_LogonSession.LogonId='{logon["LogonId"]}'}} WHERE AssocClass=Win32_LoggedOnUser"))
                            {
                                foreach (ManagementObject user in userSearcher.Get())
                                {
                                    string domain = user["Domain"]?.ToString();
                                    string name = user["Name"]?.ToString();

                                    if (!string.IsNullOrEmpty(name))
                                    {
                                        // Ověříme že session ID odpovídá
                                        var processes = Process.GetProcessesByName("explorer");
                                        foreach (var proc in processes)
                                        {
                                            try
                                            {
                                                if (proc.SessionId == sessionId)
                                                {
                                                    string owner = GetProcessOwner(proc.Id);
                                                    if (!string.IsNullOrEmpty(owner))
                                                    {
                                                        return owner;
                                                    }
                                                }
                                            }
                                            catch { }
                                            finally
                                            {
                                                proc.Dispose();
                                            }
                                        }
                                    }
                                }
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }

            // Alternativní metoda - přes explorer proces
            try
            {
                var explorers = Process.GetProcessesByName("explorer");
                foreach (var proc in explorers)
                {
                    try
                    {
                        if (proc.SessionId == sessionId)
                        {
                            return GetProcessOwner(proc.Id);
                        }
                    }
                    catch { }
                    finally
                    {
                        proc.Dispose();
                    }
                }
            }
            catch { }

            return null;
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
        /// Spustí tray aplikaci v uživatelské session pomocí CreateProcessAsUser
        /// </summary>
        private void StartTrayInUserSession(int sessionId)
        {
            IntPtr userToken = IntPtr.Zero;
            IntPtr duplicateToken = IntPtr.Zero;
            IntPtr environment = IntPtr.Zero;

            try
            {
                string trayPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PatronMonitoringAgent.Tray.exe");

                if (!File.Exists(trayPath))
                {
                    _logger.Error($"Watchdog: Tray exe not found at {trayPath}");
                    return;
                }

                // Získáme token uživatele pro daný session
                if (!WTSQueryUserToken((uint)sessionId, ref userToken))
                {
                    int error = Marshal.GetLastWin32Error();
                    _logger.Warning($"Watchdog: WTSQueryUserToken failed for session {sessionId}, error: {error}. Trying fallback...");

                    // Fallback na scheduled task
                    StartTrayViaScheduledTask(sessionId);
                    return;
                }

                // Duplikujeme token jako primary token
                if (!DuplicateTokenEx(userToken, MAXIMUM_ALLOWED, IntPtr.Zero,
                    SecurityImpersonation, TokenPrimary, ref duplicateToken))
                {
                    int error = Marshal.GetLastWin32Error();
                    _logger.Error($"Watchdog: DuplicateTokenEx failed, error: {error}");
                    StartTrayViaScheduledTask(sessionId);
                    return;
                }

                // Vytvoříme environment block pro uživatele
                if (!CreateEnvironmentBlock(ref environment, duplicateToken, false))
                {
                    int error = Marshal.GetLastWin32Error();
                    _logger.Warning($"Watchdog: CreateEnvironmentBlock failed, error: {error}");
                    // Pokračujeme bez environment blocku
                }

                // Připravíme STARTUPINFO
                var startupInfo = new STARTUPINFO
                {
                    cb = Marshal.SizeOf(typeof(STARTUPINFO)),
                    lpDesktop = @"winsta0\default",  // Standardní desktop
                    dwFlags = STARTF_USESHOWWINDOW,
                    wShowWindow = SW_SHOW
                };

                // Vytvoříme proces
                uint creationFlags = CREATE_UNICODE_ENVIRONMENT;

                if (!CreateProcessAsUser(
                    duplicateToken,
                    trayPath,
                    null,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    false,
                    creationFlags,
                    environment,
                    Path.GetDirectoryName(trayPath),
                    ref startupInfo,
                    out PROCESS_INFORMATION processInfo))
                {
                    int error = Marshal.GetLastWin32Error();
                    _logger.Error($"Watchdog: CreateProcessAsUser failed, error: {error}");

                    // Fallback
                    StartTrayViaScheduledTask(sessionId);
                    return;
                }

                // Uzavřeme handles procesu
                CloseHandle(processInfo.hProcess);
                CloseHandle(processInfo.hThread);

                _logger.Info($"Watchdog: Successfully started tray in session {sessionId}, PID: {processInfo.dwProcessId}");
            }
            catch (Exception ex)
            {
                _logger.Error($"Watchdog: Failed to start tray for session {sessionId}: {ex.Message}", ex);
                StartTrayViaScheduledTask(sessionId);
            }
            finally
            {
                if (environment != IntPtr.Zero)
                    DestroyEnvironmentBlock(environment);
                if (duplicateToken != IntPtr.Zero)
                    CloseHandle(duplicateToken);
                if (userToken != IntPtr.Zero)
                    CloseHandle(userToken);
            }
        }

        /// <summary>
        /// Fallback metoda - spustí tray přes scheduled task
        /// </summary>
        private void StartTrayViaScheduledTask(int sessionId)
        {
            try
            {
                string username = GetSessionUsername((uint)sessionId);
                if (string.IsNullOrEmpty(username))
                {
                    _logger.Warning($"Watchdog: Cannot determine username for session {sessionId}");
                    return;
                }

                string trayPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PatronMonitoringAgent.Tray.exe");
                string taskName = $"PatronTrayStart_{sessionId}_{DateTime.Now.Ticks}";

                // Vytvoříme scheduled task
                var createArgs = $"/Create /TN \"{taskName}\" /TR \"\\\"{trayPath}\\\"\" /SC ONCE /ST 00:00 /RU \"{username}\" /F";

                var createProcess = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "schtasks.exe",
                        Arguments = createArgs,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    }
                };

                createProcess.Start();
                string output = createProcess.StandardOutput.ReadToEnd();
                string error = createProcess.StandardError.ReadToEnd();
                createProcess.WaitForExit(10000);

                if (createProcess.ExitCode != 0)
                {
                    _logger.Warning($"Watchdog: schtasks create failed: {error}");
                    return;
                }

                // Spustíme task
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

                _logger.Info($"Watchdog: Started tray via scheduled task for session {sessionId}");

                // Cleanup - smažeme task po chvíli
                Task.Delay(3000).ContinueWith(_ =>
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
                });
            }
            catch (Exception ex)
            {
                _logger.Error($"Watchdog: Scheduled task fallback failed: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Získá vlastníka procesu pomocí WMI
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

                        if (!string.IsNullOrEmpty(ownerInfo[0]))
                        {
                            if (!string.IsNullOrEmpty(ownerInfo[1]))
                                return $"{ownerInfo[1]}\\{ownerInfo[0]}";
                            return ownerInfo[0];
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

                string logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "watchdog_incidents.log");
                File.AppendAllText(logPath, logMessage);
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
                    if (sc.Status != ServiceControllerStatus.Stopped &&
                        sc.Status != ServiceControllerStatus.StopPending)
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
            public string StationName { get; set; }
        }
    }
}