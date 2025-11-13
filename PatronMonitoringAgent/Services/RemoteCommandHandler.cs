using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PatronMonitoringAgent.Common;

namespace PatronMonitoringAgent.Services
{
    public class RemoteCommandHandler : IRemoteCommandHandler
    {
        private readonly ILoggerService _logger;
        private readonly IUpdateService _updateService;

        public RemoteCommandHandler(ILoggerService logger, IUpdateService updateService)
        {
            _logger = logger;
            _updateService = updateService;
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
                try
                {
                    _logger.Info($"Processing remote command: Type={cmd.Type}, Command={cmd.Command ?? "N/A"}");

                    switch (cmd.Type?.ToLower())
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

            await Task.CompletedTask;
        }

        #region System Commands

        private async Task HandleRestartAsync(RemoteCommand cmd)
        {
            _logger.Info("Remote restart requested.");

            int delay = 10; // default 10 seconds
            if (!string.IsNullOrEmpty(cmd.Command) && int.TryParse(cmd.Command, out int parsedDelay))
            {
                delay = parsedDelay;
            }

            Process.Start("shutdown", $"/r /t {delay}");
            await Task.CompletedTask;
        }

        private async Task HandleShutdownAsync(RemoteCommand cmd)
        {
            _logger.Info("Remote shutdown requested.");

            int delay = 10; // default 10 seconds
            if (!string.IsNullOrEmpty(cmd.Command) && int.TryParse(cmd.Command, out int parsedDelay))
            {
                delay = parsedDelay;
            }

            Process.Start("shutdown", $"/s /t {delay}");
            await Task.CompletedTask;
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

            _logger.Info($"Remote exec: {cmd.Command}");

            try
            {
                var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = $"/c {cmd.Command}",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    }
                };

                process.Start();

                // Přečteme output
                string output = await process.StandardOutput.ReadToEndAsync();
                string error = await process.StandardError.ReadToEndAsync();

                process.WaitForExit(30000); // max 30s

                if (!string.IsNullOrWhiteSpace(output))
                {
                    _logger.Info($"Command output: {output.Substring(0, Math.Min(output.Length, 500))}");
                }

                if (!string.IsNullOrWhiteSpace(error))
                {
                    _logger.Warning($"Command error: {error.Substring(0, Math.Min(error.Length, 500))}");
                }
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

            _logger.Info($"Remote PowerShell: {cmd.Command}");

            try
            {
                var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = $"-ExecutionPolicy Bypass -NoProfile -Command \"{cmd.Command}\"",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    }
                };

                process.Start();

                string output = await process.StandardOutput.ReadToEndAsync();
                string error = await process.StandardError.ReadToEndAsync();

                process.WaitForExit(60000); // max 60s

                if (!string.IsNullOrWhiteSpace(output))
                {
                    _logger.Info($"PowerShell output: {output.Substring(0, Math.Min(output.Length, 500))}");
                }

                if (!string.IsNullOrWhiteSpace(error))
                {
                    _logger.Warning($"PowerShell error: {error.Substring(0, Math.Min(error.Length, 500))}");
                }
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

            _logger.Info($"Remote script download from: {cmd.Url}");

            try
            {
                string tempFile = Path.Combine(Path.GetTempPath(), $"script_{Guid.NewGuid()}.ps1");

                using (var client = new WebClient())
                {
                    await client.DownloadFileTaskAsync(new Uri(cmd.Url), tempFile);
                }

                _logger.Info($"Script downloaded to: {tempFile}");

                // Spustíme PowerShell script
                var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = $"-ExecutionPolicy Bypass -NoProfile -File \"{tempFile}\"",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    }
                };

                process.Start();

                string output = await process.StandardOutput.ReadToEndAsync();
                string error = await process.StandardError.ReadToEndAsync();

                process.WaitForExit(120000); // max 2 min

                if (!string.IsNullOrWhiteSpace(output))
                {
                    _logger.Info($"Script output: {output.Substring(0, Math.Min(output.Length, 500))}");
                }

                if (!string.IsNullOrWhiteSpace(error))
                {
                    _logger.Warning($"Script error: {error.Substring(0, Math.Min(error.Length, 500))}");
                }

                // Smažeme dočasný soubor
                try { File.Delete(tempFile); } catch { }
            }
            catch (Exception ex)
            {
                _logger.Error($"Script execution failed: {ex.Message}", ex);
            }
        }

        #endregion

        #region Service Management

        private async Task HandleServiceRestartAsync(RemoteCommand cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd.Command))
            {
                _logger.Warning("Service restart command received but Command (service name) is empty");
                return;
            }

            _logger.Info($"Restarting service: {cmd.Command}");

            try
            {
                using (var sc = new ServiceController(cmd.Command))
                {
                    if (sc.Status != ServiceControllerStatus.Stopped && sc.Status != ServiceControllerStatus.StopPending)
                    {
                        sc.Stop();
                        sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
                    }

                    sc.Start();
                    sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));

                    _logger.Info($"Service {cmd.Command} restarted successfully");
                }
            }
            catch (Exception ex)
            {
                _logger.Error($"Failed to restart service {cmd.Command}: {ex.Message}", ex);
            }

            await Task.CompletedTask;
        }

        private async Task HandleServiceStopAsync(RemoteCommand cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd.Command))
            {
                _logger.Warning("Service stop command received but Command (service name) is empty");
                return;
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

            await Task.CompletedTask;
        }

        private async Task HandleServiceStartAsync(RemoteCommand cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd.Command))
            {
                _logger.Warning("Service start command received but Command (service name) is empty");
                return;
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

            await Task.CompletedTask;
        }

        #endregion

        #region Process Management

        private async Task HandleKillProcessAsync(RemoteCommand cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd.Command))
            {
                _logger.Warning("Kill process command received but Command (process name or PID) is empty");
                return;
            }

            _logger.Info($"Killing process: {cmd.Command}");

            try
            {
                // Try as PID first
                if (int.TryParse(cmd.Command, out int pid))
                {
                    var process = Process.GetProcessById(pid);
                    process.Kill();
                    _logger.Info($"Killed process with PID {pid}");
                }
                else
                {
                    // Try as process name
                    var processes = Process.GetProcessesByName(cmd.Command);

                    if (processes.Length == 0)
                    {
                        _logger.Warning($"No processes found with name: {cmd.Command}");
                        return;
                    }

                    foreach (var proc in processes)
                    {
                        proc.Kill();
                        _logger.Info($"Killed process: {proc.ProcessName} (PID: {proc.Id})");
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Error($"Failed to kill process {cmd.Command}: {ex.Message}", ex);
            }

            await Task.CompletedTask;
        }

        private async Task HandleGetProcessesAsync(RemoteCommand cmd)
        {
            _logger.Info("Getting process list");

            try
            {
                var processes = Process.GetProcesses()
                    .OrderByDescending(p => p.WorkingSet64)
                    .Take(50)
                    .Select(p => new
                    {
                        Name = p.ProcessName,
                        PID = p.Id,
                        MemoryMB = p.WorkingSet64 / (1024 * 1024),
                        StartTime = GetProcessStartTime(p)
                    })
                    .ToList();

                // Log first 10 for visibility
                foreach (var proc in processes.Take(10))
                {
                    _logger.Info($"Process: {proc.Name} (PID: {proc.PID}, Memory: {proc.MemoryMB}MB)");
                }

                _logger.Info($"Total top 50 processes logged");
            }
            catch (Exception ex)
            {
                _logger.Error($"Failed to get processes: {ex.Message}", ex);
            }

            await Task.CompletedTask;
        }

        private string GetProcessStartTime(Process proc)
        {
            try
            {
                return proc.StartTime.ToString("yyyy-MM-dd HH:mm:ss");
            }
            catch
            {
                return "N/A";
            }
        }

        #endregion

        #region Service Enumeration

        private async Task HandleGetServicesAsync(RemoteCommand cmd)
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

                // Log first 20 for visibility
                foreach (var svc in services.Take(20))
                {
                    _logger.Info($"Service: {svc.DisplayName} ({svc.Name}) - Status: {svc.Status}");
                }

                _logger.Info($"Total {services.Count} services available");
            }
            catch (Exception ex)
            {
                _logger.Error($"Failed to get services: {ex.Message}", ex);
            }

            await Task.CompletedTask;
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

            string destination = cmd.Command ?? Path.Combine(Path.GetTempPath(), Path.GetFileName(cmd.Url));

            _logger.Info($"Downloading file from {cmd.Url} to {destination}");

            try
            {
                using (var client = new WebClient())
                {
                    await client.DownloadFileTaskAsync(new Uri(cmd.Url), destination);
                }

                _logger.Info($"File downloaded successfully to: {destination}");
            }
            catch (Exception ex)
            {
                _logger.Error($"Download failed: {ex.Message}", ex);
            }
        }

        private async Task HandleGetFileAsync(RemoteCommand cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd.Command))
            {
                _logger.Warning("Get file command received but Command (file path) is empty");
                return;
            }

            _logger.Info($"Reading file: {cmd.Command}");

            try
            {
                if (!File.Exists(cmd.Command))
                {
                    _logger.Warning($"File not found: {cmd.Command}");
                    return;
                }

                // .NET Framework 4.7.2 nemá ReadAllTextAsync
                string content = await Task.Run(() => File.ReadAllText(cmd.Command));

                // Log only first 500 chars
                int maxLength = Math.Min(content.Length, 500);
                _logger.Info($"File content ({content.Length} chars): {content.Substring(0, maxLength)}");
            }
            catch (Exception ex)
            {
                _logger.Error($"Failed to read file: {ex.Message}", ex);
            }
        }

        private async Task HandleDeleteFileAsync(RemoteCommand cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd.Command))
            {
                _logger.Warning("Delete file command received but Command (file path) is empty");
                return;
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

            await Task.CompletedTask;
        }

        private async Task HandleCreateFileAsync(RemoteCommand cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd.Command))
            {
                _logger.Warning("Create file command received but Command (file path) is empty");
                return;
            }

            if (string.IsNullOrWhiteSpace(cmd.Url))
            {
                _logger.Warning("Create file command received but Url (file content) is empty");
                return;
            }

            _logger.Info($"Creating file: {cmd.Command}");

            try
            {
                // cmd.Url obsahuje obsah souboru (Base64 encoded)
                byte[] content = Convert.FromBase64String(cmd.Url);

                // .NET Framework 4.7.2 nemá WriteAllBytesAsync, použijeme synchronní verzi
                await Task.Run(() => File.WriteAllBytes(cmd.Command, content));

                _logger.Info($"File created: {cmd.Command} ({content.Length} bytes)");
            }
            catch (Exception ex)
            {
                _logger.Error($"Failed to create file: {ex.Message}", ex);
            }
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
    }
}