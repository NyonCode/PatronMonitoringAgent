// PatronMonitoringAgent/Services/RemoteCommandHandler.cs

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PatronMonitoringAgent.Common;

namespace PatronMonitoringAgent.Services
{
    /// <summary>
    /// Handler pro vzdálené příkazy z API serveru.
    /// Implementuje vzdálenou správu endpointů s bezpečnostními omezeními.
    /// </summary>
    public class RemoteCommandHandler : IRemoteCommandHandler
    {
        private readonly ILoggerService _logger;
        private readonly IUpdateService _updateService;
        private readonly IConfigurationProvider _config;

        // Adresáře kam je povoleno stahovat/zapisovat
        private static readonly string SafeDownloadDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "PatronMonitoringAgent", "Downloads");

        private static readonly string SafeScriptDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "PatronMonitoringAgent", "Scripts");

        // Whitelistované domény pro stahování
        private static readonly string[] TrustedDomains = {
            "patronmonitoring.cz",
            "nyoncode.cz"
        };

        public RemoteCommandHandler(ILoggerService logger, IUpdateService updateService)
        {
            _logger = logger;
            _updateService = updateService;

            // Vytvoř bezpečné adresáře
            EnsureDirectoryExists(SafeDownloadDir);
            EnsureDirectoryExists(SafeScriptDir);
        }

        private void EnsureDirectoryExists(string path)
        {
            try
            {
                if (!Directory.Exists(path))
                {
                    Directory.CreateDirectory(path);
                }
            }
            catch (Exception ex)
            {
                _logger.Warning($"Cannot create directory {path}: {ex.Message}");
            }
        }

        public async Task HandleCommandsAsync(IEnumerable<RemoteCommand> commands, CancellationToken ct = default)
        {
            if (commands == null || !commands.Any())
            {
                return;
            }

            _logger.Info($"Received {commands.Count()} remote command(s)");

            foreach (var cmd in commands)
            {
                if (ct.IsCancellationRequested) break;

                try
                {
                    _logger.Info($"Processing remote command: Type={cmd.Type}, Command={TruncateForLog(cmd.Command)}");

                    switch (cmd.Type?.ToLowerInvariant())
                    {
                        case "restart":
                            await HandleRestartAsync(cmd);
                            break;

                        case "shutdown":
                            await HandleShutdownAsync(cmd);
                            break;

                        case "exec":
                        case "execute":
                            await HandleExecAsync(cmd);
                            break;

                        case "powershell":
                        case "ps":
                            await HandlePowerShellAsync(cmd);
                            break;

                        case "update":
                            await HandleUpdateAsync(cmd);
                            break;

                        case "restart_service":
                        case "service_restart":
                            await HandleServiceRestartAsync(cmd);
                            break;

                        case "stop_service":
                        case "service_stop":
                            await HandleServiceStopAsync(cmd);
                            break;

                        case "start_service":
                        case "service_start":
                            await HandleServiceStartAsync(cmd);
                            break;

                        case "kill_process":
                        case "process_kill":
                            await HandleKillProcessAsync(cmd);
                            break;

                        case "download":
                            await HandleDownloadAsync(cmd);
                            break;

                        case "get_file":
                        case "read_file":
                            await HandleGetFileAsync(cmd);
                            break;

                        case "delete_file":
                            await HandleDeleteFileAsync(cmd);
                            break;

                        case "create_file":
                        case "write_file":
                            await HandleCreateFileAsync(cmd);
                            break;

                        case "get_processes":
                        case "list_processes":
                            await HandleGetProcessesAsync(cmd);
                            break;

                        case "get_services":
                        case "list_services":
                            await HandleGetServicesAsync(cmd);
                            break;

                        case "run_script":
                        case "script":
                            await HandleRunScriptAsync(cmd);
                            break;

                        default:
                            _logger.Warning($"Unknown remote command type: {cmd.Type}");
                            break;
                    }
                }
                catch (Exception ex)
                {
                    _logger.Error($"Error executing remote command '{cmd.Type}': {ex.Message}", ex);
                }
            }
        }

        private string TruncateForLog(string value, int maxLength = 100)
        {
            if (string.IsNullOrEmpty(value)) return "N/A";
            return value.Length <= maxLength ? value : value.Substring(0, maxLength) + "...";
        }

        #region System Commands

        private Task HandleRestartAsync(RemoteCommand cmd)
        {
            _logger.Info("Remote restart requested.");

            int delay = 30;
            if (!string.IsNullOrEmpty(cmd.Command) && int.TryParse(cmd.Command, out int parsedDelay))
            {
                delay = Math.Max(10, parsedDelay);
            }

            ExecuteSystemCommand("shutdown.exe", $"/r /t {delay} /c \"Patron Monitoring Agent: Scheduled restart\"");
            return Task.CompletedTask;
        }

        private Task HandleShutdownAsync(RemoteCommand cmd)
        {
            _logger.Info("Remote shutdown requested.");

            int delay = 30;
            if (!string.IsNullOrEmpty(cmd.Command) && int.TryParse(cmd.Command, out int parsedDelay))
            {
                delay = Math.Max(10, parsedDelay);
            }

            ExecuteSystemCommand("shutdown.exe", $"/s /t {delay} /c \"Patron Monitoring Agent: Scheduled shutdown\"");
            return Task.CompletedTask;
        }

        /// <summary>
        /// Spustí systémový příkaz z System32 adresáře.
        /// </summary>
        private void ExecuteSystemCommand(string executable, string arguments)
        {
            try
            {
                var fullPath = Path.Combine(Environment.SystemDirectory, executable);

                var startInfo = new ProcessStartInfo
                {
                    FileName = fullPath,
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = false,
                    RedirectStandardError = false
                };

                using (var process = Process.Start(startInfo))
                {
                    process?.WaitForExit(5000);
                }
            }
            catch (Exception ex)
            {
                _logger.Error($"Failed to execute {executable}: {ex.Message}", ex);
            }
        }

        #endregion

        #region Execution Commands

        private async Task HandleExecAsync(RemoteCommand cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd.Command))
            {
                _logger.Warning("Exec command received but Command is empty");
                return;
            }

            _logger.Info($"Remote exec: {TruncateForLog(cmd.Command)}");

            try
            {
                var result = await ExecuteCommandAsync(
                    Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                    $"/c {cmd.Command}",
                    TimeSpan.FromSeconds(60));

                LogCommandResult(result);
            }
            catch (Exception ex)
            {
                _logger.Error($"Exec failed: {ex.Message}", ex);
            }
        }

        private async Task HandlePowerShellAsync(RemoteCommand cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd.Command))
            {
                _logger.Warning("PowerShell command received but Command is empty");
                return;
            }

            _logger.Info($"Remote PowerShell: {TruncateForLog(cmd.Command)}");

            try
            {
                // Najdi PowerShell - preferuj pwsh.exe (PowerShell Core), fallback na powershell.exe
                string psPath = FindPowerShellPath();

                var result = await ExecuteCommandAsync(
                    psPath,
                    $"-ExecutionPolicy Bypass -NoProfile -NonInteractive -Command \"{EscapePowerShellCommand(cmd.Command)}\"",
                    TimeSpan.FromSeconds(120));

                LogCommandResult(result);
            }
            catch (Exception ex)
            {
                _logger.Error($"PowerShell execution failed: {ex.Message}", ex);
            }
        }

        private async Task HandleRunScriptAsync(RemoteCommand cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd.Url))
            {
                _logger.Warning("Script command received but Url is empty");
                return;
            }

            // Validace URL
            if (!IsUrlFromTrustedDomain(cmd.Url))
            {
                _logger.Error($"Script URL not from trusted domain: {cmd.Url}");
                return;
            }

            _logger.Info($"Remote script from: {cmd.Url}");

            string scriptFile = null;

            try
            {
                // Stáhni skript do bezpečného adresáře
                var fileName = $"script_{DateTime.Now:yyyyMMddHHmmss}_{Guid.NewGuid():N}.ps1";
                scriptFile = Path.Combine(SafeScriptDir, fileName);

                await DownloadFileAsync(cmd.Url, scriptFile);

                if (!File.Exists(scriptFile))
                {
                    _logger.Error("Script download failed");
                    return;
                }

                _logger.Info($"Script downloaded to: {scriptFile}");

                // Spusť skript
                string psPath = FindPowerShellPath();

                var result = await ExecuteCommandAsync(
                    psPath,
                    $"-ExecutionPolicy Bypass -NoProfile -NonInteractive -File \"{scriptFile}\"",
                    TimeSpan.FromMinutes(5));

                LogCommandResult(result);
            }
            catch (Exception ex)
            {
                _logger.Error($"Script execution failed: {ex.Message}", ex);
            }
            finally
            {
                // Cleanup
                TryDeleteFile(scriptFile);
            }
        }

        private string FindPowerShellPath()
        {
            // PowerShell Core (pwsh.exe)
            var pwshPaths = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "6", "pwsh.exe"),
            };

            foreach (var path in pwshPaths)
            {
                if (File.Exists(path)) return path;
            }

            // Windows PowerShell (fallback)
            return Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        }

        private string EscapePowerShellCommand(string command)
        {
            // Escape double quotes pro PowerShell
            return command.Replace("\"", "`\"");
        }

        private async Task<CommandExecutionResult> ExecuteCommandAsync(string fileName, string arguments, TimeSpan timeout)
        {
            var result = new CommandExecutionResult();

            using (var process = new Process())
            {
                process.StartInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };

                var outputBuilder = new StringBuilder();
                var errorBuilder = new StringBuilder();

                process.OutputDataReceived += (s, e) =>
                {
                    if (e.Data != null) outputBuilder.AppendLine(e.Data);
                };

                process.ErrorDataReceived += (s, e) =>
                {
                    if (e.Data != null) errorBuilder.AppendLine(e.Data);
                };

                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                var completed = await Task.Run(() => process.WaitForExit((int)timeout.TotalMilliseconds));

                if (!completed)
                {
                    try { process.Kill(); } catch { }
                    result.TimedOut = true;
                }

                result.Output = outputBuilder.ToString();
                result.Error = errorBuilder.ToString();
                result.ExitCode = completed ? process.ExitCode : -1;
            }

            return result;
        }

        private void LogCommandResult(CommandExecutionResult result)
        {
            if (result.TimedOut)
            {
                _logger.Warning("Command timed out");
                return;
            }

            if (!string.IsNullOrWhiteSpace(result.Output))
            {
                _logger.Info($"Command output: {TruncateForLog(result.Output, 500)}");
            }

            if (!string.IsNullOrWhiteSpace(result.Error))
            {
                _logger.Warning($"Command error: {TruncateForLog(result.Error, 500)}");
            }

            _logger.Debug($"Command exit code: {result.ExitCode}");
        }

        private class CommandExecutionResult
        {
            public string Output { get; set; }
            public string Error { get; set; }
            public int ExitCode { get; set; }
            public bool TimedOut { get; set; }
        }

        #endregion

        #region Service Management

        private Task HandleServiceRestartAsync(RemoteCommand cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd.Command))
            {
                _logger.Warning("Service restart command received but service name is empty");
                return Task.CompletedTask;
            }

            _logger.Info($"Restarting service: {cmd.Command}");

            try
            {
                using (var sc = new ServiceController(cmd.Command))
                {
                    var timeout = TimeSpan.FromSeconds(30);

                    if (sc.Status != ServiceControllerStatus.Stopped &&
                        sc.Status != ServiceControllerStatus.StopPending)
                    {
                        sc.Stop();
                        sc.WaitForStatus(ServiceControllerStatus.Stopped, timeout);
                    }

                    sc.Start();
                    sc.WaitForStatus(ServiceControllerStatus.Running, timeout);

                    _logger.Info($"Service {cmd.Command} restarted successfully");
                }
            }
            catch (Exception ex)
            {
                _logger.Error($"Failed to restart service {cmd.Command}: {ex.Message}", ex);
            }

            return Task.CompletedTask;
        }

        private Task HandleServiceStopAsync(RemoteCommand cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd.Command))
            {
                _logger.Warning("Service stop command received but service name is empty");
                return Task.CompletedTask;
            }

            _logger.Info($"Stopping service: {cmd.Command}");

            try
            {
                using (var sc = new ServiceController(cmd.Command))
                {
                    if (sc.Status != ServiceControllerStatus.Stopped)
                    {
                        sc.Stop();
                        sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
                        _logger.Info($"Service {cmd.Command} stopped successfully");
                    }
                    else
                    {
                        _logger.Info($"Service {cmd.Command} is already stopped");
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Error($"Failed to stop service {cmd.Command}: {ex.Message}", ex);
            }

            return Task.CompletedTask;
        }

        private Task HandleServiceStartAsync(RemoteCommand cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd.Command))
            {
                _logger.Warning("Service start command received but service name is empty");
                return Task.CompletedTask;
            }

            _logger.Info($"Starting service: {cmd.Command}");

            try
            {
                using (var sc = new ServiceController(cmd.Command))
                {
                    if (sc.Status == ServiceControllerStatus.Stopped)
                    {
                        sc.Start();
                        sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
                        _logger.Info($"Service {cmd.Command} started successfully");
                    }
                    else
                    {
                        _logger.Info($"Service {cmd.Command} is already running (Status: {sc.Status})");
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Error($"Failed to start service {cmd.Command}: {ex.Message}", ex);
            }

            return Task.CompletedTask;
        }

        #endregion

        #region Process Management

        private Task HandleKillProcessAsync(RemoteCommand cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd.Command))
            {
                _logger.Warning("Kill process command received but process name/PID is empty");
                return Task.CompletedTask;
            }

            _logger.Info($"Killing process: {cmd.Command}");

            try
            {
                if (int.TryParse(cmd.Command, out int pid))
                {
                    // Kill by PID
                    using (var process = Process.GetProcessById(pid))
                    {
                        process.Kill();
                        _logger.Info($"Killed process with PID {pid}");
                    }
                }
                else
                {
                    // Kill by name
                    var processes = Process.GetProcessesByName(cmd.Command);

                    if (processes.Length == 0)
                    {
                        _logger.Warning($"No processes found with name: {cmd.Command}");
                        return Task.CompletedTask;
                    }

                    foreach (var proc in processes)
                    {
                        try
                        {
                            proc.Kill();
                            _logger.Info($"Killed process: {proc.ProcessName} (PID: {proc.Id})");
                        }
                        finally
                        {
                            proc.Dispose();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Error($"Failed to kill process {cmd.Command}: {ex.Message}", ex);
            }

            return Task.CompletedTask;
        }

        private Task HandleGetProcessesAsync(RemoteCommand cmd)
        {
            _logger.Info("Getting process list");

            try
            {
                var processes = Process.GetProcesses()
                    .Select(p =>
                    {
                        try
                        {
                            return new
                            {
                                Name = p.ProcessName,
                                PID = p.Id,
                                MemoryMB = p.WorkingSet64 / (1024 * 1024),
                                Process = p
                            };
                        }
                        catch
                        {
                            p.Dispose();
                            return null;
                        }
                    })
                    .Where(p => p != null)
                    .OrderByDescending(p => p.MemoryMB)
                    .Take(50)
                    .ToList();

                foreach (var proc in processes.Take(10))
                {
                    _logger.Info($"Process: {proc.Name} (PID: {proc.PID}, Memory: {proc.MemoryMB}MB)");
                }

                _logger.Info($"Total top 50 processes logged");

                // Cleanup
                foreach (var proc in processes)
                {
                    proc.Process.Dispose();
                }
            }
            catch (Exception ex)
            {
                _logger.Error($"Failed to get processes: {ex.Message}", ex);
            }

            return Task.CompletedTask;
        }

        #endregion

        #region Service Enumeration

        private Task HandleGetServicesAsync(RemoteCommand cmd)
        {
            _logger.Info("Getting service list");

            try
            {
                var services = ServiceController.GetServices()
                    .OrderBy(s => s.DisplayName)
                    .Select(s => new
                    {
                        Name = s.ServiceName,
                        DisplayName = s.DisplayName,
                        Status = s.Status.ToString()
                    })
                    .ToList();

                foreach (var svc in services.Take(20))
                {
                    _logger.Info($"Service: {svc.DisplayName} ({svc.Name}) - {svc.Status}");
                }

                _logger.Info($"Total {services.Count} services available");
            }
            catch (Exception ex)
            {
                _logger.Error($"Failed to get services: {ex.Message}", ex);
            }

            return Task.CompletedTask;
        }

        #endregion

        #region File Operations

        private async Task HandleDownloadAsync(RemoteCommand cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd.Url))
            {
                _logger.Warning("Download command received but Url is empty");
                return;
            }

            // Určení cílové cesty
            string destination;
            if (!string.IsNullOrWhiteSpace(cmd.Command))
            {
                destination = cmd.Command;
            }
            else
            {
                // Bezpečná cesta
                var fileName = GetSafeFileName(cmd.Url);
                destination = Path.Combine(SafeDownloadDir, fileName);
            }

            _logger.Info($"Downloading file from {cmd.Url} to {destination}");

            try
            {
                await DownloadFileAsync(cmd.Url, destination);
                _logger.Info($"File downloaded successfully to: {destination}");
            }
            catch (Exception ex)
            {
                _logger.Error($"Download failed: {ex.Message}", ex);
            }
        }

        private Task HandleGetFileAsync(RemoteCommand cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd.Command))
            {
                _logger.Warning("Get file command received but file path is empty");
                return Task.CompletedTask;
            }

            _logger.Info($"Reading file: {cmd.Command}");

            try
            {
                if (!File.Exists(cmd.Command))
                {
                    _logger.Warning($"File not found: {cmd.Command}");
                    return Task.CompletedTask;
                }

                var fileInfo = new FileInfo(cmd.Command);

                // Omezení velikosti pro čtení
                if (fileInfo.Length > 10 * 1024 * 1024) // 10MB
                {
                    _logger.Warning($"File too large to read: {fileInfo.Length} bytes");
                    return Task.CompletedTask;
                }

                string content = File.ReadAllText(cmd.Command);
                _logger.Info($"File content ({content.Length} chars): {TruncateForLog(content, 500)}");
            }
            catch (Exception ex)
            {
                _logger.Error($"Failed to read file: {ex.Message}", ex);
            }

            return Task.CompletedTask;
        }

        private Task HandleDeleteFileAsync(RemoteCommand cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd.Command))
            {
                _logger.Warning("Delete file command received but file path is empty");
                return Task.CompletedTask;
            }

            _logger.Info($"Deleting file: {cmd.Command}");

            try
            {
                if (File.Exists(cmd.Command))
                {
                    File.Delete(cmd.Command);
                    _logger.Info($"File deleted: {cmd.Command}");
                }
                else
                {
                    _logger.Warning($"File not found: {cmd.Command}");
                }
            }
            catch (Exception ex)
            {
                _logger.Error($"Failed to delete file: {ex.Message}", ex);
            }

            return Task.CompletedTask;
        }

        private Task HandleCreateFileAsync(RemoteCommand cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd.Command))
            {
                _logger.Warning("Create file command received but file path is empty");
                return Task.CompletedTask;
            }

            if (string.IsNullOrWhiteSpace(cmd.Url))
            {
                _logger.Warning("Create file command received but content (Url) is empty");
                return Task.CompletedTask;
            }

            _logger.Info($"Creating file: {cmd.Command}");

            try
            {
                // Vytvoř adresář pokud neexistuje
                var directory = Path.GetDirectoryName(cmd.Command);
                if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                // cmd.Url obsahuje obsah souboru (Base64 encoded)
                byte[] content = Convert.FromBase64String(cmd.Url);
                File.WriteAllBytes(cmd.Command, content);

                _logger.Info($"File created: {cmd.Command} ({content.Length} bytes)");
            }
            catch (FormatException)
            {
                // Není Base64, zkus jako plain text
                try
                {
                    File.WriteAllText(cmd.Command, cmd.Url);
                    _logger.Info($"File created as text: {cmd.Command}");
                }
                catch (Exception ex)
                {
                    _logger.Error($"Failed to create file: {ex.Message}", ex);
                }
            }
            catch (Exception ex)
            {
                _logger.Error($"Failed to create file: {ex.Message}", ex);
            }

            return Task.CompletedTask;
        }

        #endregion

        #region Update

        private async Task HandleUpdateAsync(RemoteCommand cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd.Url))
            {
                _logger.Warning("Update command received but Url is empty");
                return;
            }

            _logger.Info($"Remote update: {cmd.Url}");
            await _updateService.DownloadAndInstallAsync(cmd.Url);
        }

        #endregion

        #region Helper Methods

        private bool IsUrlFromTrustedDomain(string url)
        {
            try
            {
                var uri = new Uri(url);

                // Preferuj HTTPS, ale povol i HTTP pro lokální testování
                if (uri.Scheme != "https" && uri.Scheme != "http")
                {
                    return false;
                }

                foreach (var domain in TrustedDomains)
                {
                    if (uri.Host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
                        uri.Host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }

                // Povol i localhost pro testování
                if (uri.Host == "localhost" || uri.Host == "127.0.0.1")
                {
                    return true;
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        private async Task DownloadFileAsync(string url, string destination)
        {
            // Vytvoř adresář pokud neexistuje
            var directory = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;

            using (var client = new WebClient())
            {
                await client.DownloadFileTaskAsync(new Uri(url), destination);
            }
        }

        private string GetSafeFileName(string url)
        {
            try
            {
                var uri = new Uri(url);
                var fileName = Path.GetFileName(uri.LocalPath);

                if (string.IsNullOrWhiteSpace(fileName))
                {
                    fileName = $"download_{DateTime.Now:yyyyMMddHHmmss}";
                }

                // Odstraň neplatné znaky
                foreach (var c in Path.GetInvalidFileNameChars())
                {
                    fileName = fileName.Replace(c, '_');
                }

                return fileName;
            }
            catch
            {
                return $"download_{DateTime.Now:yyyyMMddHHmmss}";
            }
        }

        private void TryDeleteFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return;

            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch { }
        }

        #endregion
    }
}