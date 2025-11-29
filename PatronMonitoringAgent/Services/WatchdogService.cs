using PatronMonitoringAgent.Common;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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
        private readonly string _agentHeartbeatFile;
        private readonly TimeSpan _maxSilence = TimeSpan.FromMinutes(5);
        private readonly TimeSpan _checkInterval = TimeSpan.FromSeconds(30);
        private readonly TimeSpan _trayStartWaitTime = TimeSpan.FromSeconds(15);
        private readonly TimeSpan _trayVerifyWaitTime = TimeSpan.FromSeconds(3);
        private readonly string _trayExeName;
        private readonly string _baseDirectory;

        private CancellationTokenSource _cts;
        private Task _watchdogLoop;

        // Cache pro tray path - neměnné za běhu
        private readonly Lazy<string> _trayPath;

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
        private const int STARTF_USESHOWWINDOW = 0x00000001;
        private const short SW_SHOW = 5;

        #endregion

        public WatchdogService(ILoggerService logger)
        {
            _logger = logger;
            _baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
            _agentHeartbeatFile = Path.Combine(_baseDirectory, "watchdog_heartbeat.txt");
            _trayExeName = "PatronMonitoringAgent.Tray";
            _trayPath = new Lazy<string>(() => Path.Combine(_baseDirectory, $"{_trayExeName}.exe"));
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

        public static void ReportTrayAlive()
        {
            try
            {
                File.WriteAllText("tray_heartbeat.txt", DateTime.UtcNow.ToString("o"));
            }
            catch { /* ignore */ }
        }

        public void Start()
        {
            if (IsRunning) return;

            _cts = new CancellationTokenSource();
            _watchdogLoop = LoopAsync(_cts.Token);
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

        private async Task LoopAsync(CancellationToken token)
        {
            // Počkáme chvíli po startu služby
            await Task.Delay(TimeSpan.FromSeconds(20), token).ConfigureAwait(false);

            while (!token.IsCancellationRequested)
            {
                try
                {
                    // Paralelní kontrola agent heartbeatu a tray aplikací
                    var agentTask = CheckAgentHeartbeatAsync(token);
                    var trayTask = CheckAndRestartTrayApplicationsAsync(token);

                    await Task.WhenAll(agentTask, trayTask).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.Error("Watchdog: Error in monitoring loop.", ex);
                }

                try
                {
                    await Task.Delay(_checkInterval, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        private async Task CheckAgentHeartbeatAsync(CancellationToken token)
        {
            var lastAgent = await Task.Run(() => ReadTimestamp(_agentHeartbeatFile), token).ConfigureAwait(false);
            var now = DateTime.UtcNow;

            if (lastAgent == DateTime.MinValue || now - lastAgent > _maxSilence)
            {
                _logger.Error($"Watchdog: No agent heartbeat for {(now - lastAgent).TotalMinutes:F1} min! Restarting agent service.");
                await Task.Run(() => LogIncident(now, lastAgent, "agent"), token).ConfigureAwait(false);
                await RestartServiceAsync("PatronMonitoringAgent", token).ConfigureAwait(false);
            }
        }

        private async Task CheckAndRestartTrayApplicationsAsync(CancellationToken token)
        {
            try
            {
                var activeSessions = await Task.Run(GetActiveUserSessions, token).ConfigureAwait(false);

                if (activeSessions.Count == 0)
                {
                    _logger.Debug("Watchdog: No active user sessions found.");
                    return;
                }

                // Paralelní zpracování všech session
                var tasks = activeSessions.Select(session => ProcessSessionAsync(session, token));
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.Error("Watchdog: Error checking tray applications.", ex);
            }
        }

        private async Task ProcessSessionAsync(UserSession session, CancellationToken token)
        {
            try
            {
                bool trayRunning = IsTrayRunningForSession(session.SessionId);

                if (trayRunning)
                {
                    _logger.Debug($"Watchdog: Tray is running for session {session.SessionId} (user: {session.Username})");
                    return;
                }

                // Tray neběží - počkáme a zkusíme znovu
                _logger.Warning($"Watchdog: Tray not detected for session {session.SessionId}. Waiting before restart attempt...");

                await Task.Delay(_trayStartWaitTime, token).ConfigureAwait(false);

                if (IsTrayRunningForSession(session.SessionId))
                {
                    _logger.Info($"Watchdog: Tray now running for session {session.SessionId} after wait.");
                    return;
                }

                // Stále neběží - spustíme
                _logger.Warning($"Watchdog: Starting tray for session {session.SessionId} (user: {session.Username})");

                await Task.Run(() => LogIncident(DateTime.UtcNow, DateTime.MinValue, $"tray-session-{session.SessionId}"), token)
                    .ConfigureAwait(false);

                await Task.Run(() => StartTrayInUserSession(session.SessionId), token).ConfigureAwait(false);

                // Ověření
                await Task.Delay(_trayVerifyWaitTime, token).ConfigureAwait(false);

                if (IsTrayRunningForSession(session.SessionId))
                {
                    _logger.Info($"Watchdog: Tray successfully started for session {session.SessionId}");
                }
                else
                {
                    _logger.Error($"Watchdog: Tray failed to start for session {session.SessionId}");
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.Error($"Watchdog: Error processing session {session.SessionId}.", ex);
            }
        }

        private List<UserSession> GetActiveUserSessions()
        {
            var sessions = new List<UserSession>();
            IntPtr pSessionInfo = IntPtr.Zero;
            int sessionCount = 0;

            try
            {
                if (WTSEnumerateSessions(IntPtr.Zero, 0, 1, ref pSessionInfo, ref sessionCount))
                {
                    int dataSize = Marshal.SizeOf(typeof(WTS_SESSION_INFO));
                    IntPtr current = pSessionInfo;

                    for (int i = 0; i < sessionCount; i++)
                    {
                        var sessionInfo = (WTS_SESSION_INFO)Marshal.PtrToStructure(current, typeof(WTS_SESSION_INFO));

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
                    return GetActiveSessionsViaExplorer();
                }
            }
            catch (Exception ex)
            {
                _logger.Error("Watchdog: Error enumerating sessions.", ex);
                return GetActiveSessionsViaExplorer();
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

        private List<UserSession> GetActiveSessionsViaExplorer()
        {
            var sessions = new List<UserSession>();
            var seenSessionIds = new HashSet<int>();

            try
            {
                foreach (var proc in Process.GetProcessesByName("explorer"))
                {
                    try
                    {
                        int sessionId = proc.SessionId;
                        if (sessionId == 0 || seenSessionIds.Contains(sessionId))
                            continue;

                        string owner = GetProcessOwner(proc.Id);
                        if (!string.IsNullOrEmpty(owner))
                        {
                            sessions.Add(new UserSession
                            {
                                SessionId = sessionId,
                                Username = owner
                            });
                            seenSessionIds.Add(sessionId);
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

        private string GetSessionUsername(uint sessionId)
        {
            // Přímá metoda přes explorer proces - rychlejší a spolehlivější
            try
            {
                foreach (var proc in Process.GetProcessesByName("explorer"))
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

        private bool IsTrayRunningForSession(int sessionId)
        {
            try
            {
                foreach (var proc in Process.GetProcessesByName(_trayExeName))
                {
                    try
                    {
                        if (proc.SessionId == sessionId)
                            return true;
                    }
                    finally
                    {
                        proc.Dispose();
                    }
                }
                return false;
            }
            catch (Exception ex)
            {
                _logger.Debug($"Watchdog: Error checking tray for session {sessionId}: {ex.Message}");
                return false;
            }
        }

        private void StartTrayInUserSession(int sessionId)
        {
            IntPtr userToken = IntPtr.Zero;
            IntPtr duplicateToken = IntPtr.Zero;
            IntPtr environment = IntPtr.Zero;

            try
            {
                string trayPath = _trayPath.Value;

                if (!File.Exists(trayPath))
                {
                    _logger.Error($"Watchdog: Tray exe not found at {trayPath}");
                    return;
                }

                if (!WTSQueryUserToken((uint)sessionId, ref userToken))
                {
                    int error = Marshal.GetLastWin32Error();
                    _logger.Warning($"Watchdog: WTSQueryUserToken failed for session {sessionId}, error: {error}. Trying fallback...");
                    StartTrayViaScheduledTask(sessionId);
                    return;
                }

                if (!DuplicateTokenEx(userToken, MAXIMUM_ALLOWED, IntPtr.Zero,
                    SecurityImpersonation, TokenPrimary, ref duplicateToken))
                {
                    int error = Marshal.GetLastWin32Error();
                    _logger.Error($"Watchdog: DuplicateTokenEx failed, error: {error}");
                    StartTrayViaScheduledTask(sessionId);
                    return;
                }

                CreateEnvironmentBlock(ref environment, duplicateToken, false);

                var startupInfo = new STARTUPINFO
                {
                    cb = Marshal.SizeOf(typeof(STARTUPINFO)),
                    lpDesktop = @"winsta0\default",
                    dwFlags = STARTF_USESHOWWINDOW,
                    wShowWindow = SW_SHOW
                };

                if (!CreateProcessAsUser(
                    duplicateToken,
                    trayPath,
                    null,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    false,
                    CREATE_UNICODE_ENVIRONMENT,
                    environment,
                    Path.GetDirectoryName(trayPath),
                    ref startupInfo,
                    out PROCESS_INFORMATION processInfo))
                {
                    int error = Marshal.GetLastWin32Error();
                    _logger.Error($"Watchdog: CreateProcessAsUser failed, error: {error}");
                    StartTrayViaScheduledTask(sessionId);
                    return;
                }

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

                string trayPath = _trayPath.Value;
                string taskName = $"PatronTrayStart_{sessionId}_{Environment.TickCount}";

                // Vytvoření a spuštění v jednom procesu
                var psi = new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = $"/Create /TN \"{taskName}\" /TR \"\\\"{trayPath}\\\"\" /SC ONCE /ST 00:00 /RU \"{username}\" /F",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true
                };

                using (var createProcess = Process.Start(psi))
                {
                    createProcess?.WaitForExit(10000);

                    if (createProcess?.ExitCode != 0)
                    {
                        string error = createProcess?.StandardError.ReadToEnd();
                        _logger.Warning($"Watchdog: schtasks create failed: {error}");
                        return;
                    }
                }

                psi.Arguments = $"/Run /TN \"{taskName}\"";
                psi.RedirectStandardError = false;

                using (var runProcess = Process.Start(psi))
                {
                    runProcess?.WaitForExit(5000);
                }

                _logger.Info($"Watchdog: Started tray via scheduled task for session {sessionId}");

                // Async cleanup
                _ = Task.Run(async () =>
                {
                    await Task.Delay(3000).ConfigureAwait(false);
                    try
                    {
                        using (var deleteProcess = Process.Start(new ProcessStartInfo
                        {
                            FileName = "schtasks.exe",
                            Arguments = $"/Delete /TN \"{taskName}\" /F",
                            UseShellExecute = false,
                            CreateNoWindow = true
                        }))
                        {
                            deleteProcess?.WaitForExit(5000);
                        }
                    }
                    catch { }
                });
            }
            catch (Exception ex)
            {
                _logger.Error($"Watchdog: Scheduled task fallback failed: {ex.Message}", ex);
            }
        }

        private string GetProcessOwner(int processId)
        {
            try
            {
                using (var searcher = new ManagementObjectSearcher(
                    $"SELECT * FROM Win32_Process WHERE ProcessId = {processId}"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        using (obj)
                        {
                            var ownerInfo = new string[2];
                            obj.InvokeMethod("GetOwner", ownerInfo);

                            if (!string.IsNullOrEmpty(ownerInfo[0]))
                            {
                                return string.IsNullOrEmpty(ownerInfo[1])
                                    ? ownerInfo[0]
                                    : $"{ownerInfo[1]}\\{ownerInfo[0]}";
                            }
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
                if (File.Exists(file) && DateTime.TryParse(File.ReadAllText(file), out var ts))
                    return ts;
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

                string logPath = Path.Combine(_baseDirectory, "watchdog_incidents.log");
                File.AppendAllText(logPath, logMessage);
            }
            catch (Exception ex)
            {
                _logger.Error("Watchdog: Cannot write incident log.", ex);
            }
        }

        private async Task RestartServiceAsync(string serviceName, CancellationToken token)
        {
            await Task.Run(async () =>
            {
                try
                {
                    using (var sc = new ServiceController(serviceName))
                    {
                        if (sc.Status != ServiceControllerStatus.Stopped &&
                            sc.Status != ServiceControllerStatus.StopPending)
                        {
                            sc.Stop();

                            // Async čekání na zastavení
                            while (sc.Status != ServiceControllerStatus.Stopped)
                            {
                                token.ThrowIfCancellationRequested();
                                await Task.Delay(500, token).ConfigureAwait(false);
                                sc.Refresh();
                            }
                        }

                        sc.Start();

                        // Async čekání na spuštění
                        while (sc.Status != ServiceControllerStatus.Running)
                        {
                            token.ThrowIfCancellationRequested();
                            await Task.Delay(500, token).ConfigureAwait(false);
                            sc.Refresh();
                        }

                        _logger.Info($"Watchdog: Successfully restarted service {serviceName}");
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.Error($"Watchdog: Service restart failed for {serviceName}.", ex);
                }
            }, token).ConfigureAwait(false);
        }

        private class UserSession
        {
            public int SessionId { get; set; }
            public string Username { get; set; }
            public string StationName { get; set; }
        }
    }
}