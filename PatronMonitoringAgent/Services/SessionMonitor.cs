using PatronMonitoringAgent.Common;
using Serilog;
using Serilog.Core;
using System;
using System.Collections.Generic;
using System.IO.Pipes;
using System.Linq;
using System.Management;
using System.Security.Principal;

namespace PatronMonitoringAgent.Services
{
    public class SessionMonitor : ISessionProvider
    {
        private readonly ILoggerService _logger;
        public SessionMonitor(ILoggerService logger)
        {
            _logger = logger;
        }

        public SessionInfo GetCurrentSession()
        {
            string user = Environment.UserName;
            DateTime sessionStart = GetUserLogonTime();
            List<MappedDrive> mappedDrives = NetworkDriveMonitorForCurrentUser();
            List<string> accessiblePaths = GetAccessiblePaths();

            return new SessionInfo
            {
                User = user,
                SessionStart = sessionStart,
                MappedDrives = mappedDrives,
                AccessiblePaths = accessiblePaths
            };
        }

        private DateTime GetUserLogonTime()
        {
            try
            {
                using (var searcher = new ManagementObjectSearcher(
                    "SELECT * FROM Win32_LogonSession WHERE LogonType = 2 OR LogonType = 10"))
                {
                    foreach (ManagementObject session in searcher.Get().Cast<ManagementObject>())
                    {
                        var logonId = session["LogonId"].ToString();
                        var startTime = ManagementDateTimeConverter.ToDateTime(session["StartTime"].ToString());

                        // Najdi session, která patří aktuálnímu uživateli
                        using (var relSearcher = new ManagementObjectSearcher(
                            $"ASSOCIATORS OF {{Win32_LogonSession.LogonId={logonId}}} WHERE AssocClass=Win32_LoggedOnUser Role=Dependent"))
                        {
                            foreach (ManagementObject rel in relSearcher.Get().Cast<ManagementObject>())
                            {
                                var account = (string)rel["Name"];
                                var domain = (string)rel["Domain"];
                                var currentUser = WindowsIdentity.GetCurrent();
                                if (string.Equals(account, currentUser.Name.Split('\\').Last(), StringComparison.OrdinalIgnoreCase))
                                {
                                    return startTime;
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Error("Failed to retrieve user logon time.", ex);
            }
            // Fallback (pokud nejde zjistit): aktuální čas
            //_logger.Warning("Could not determine user logon time, returning current time instead.");
            return DateTime.Now;
        }

        private List<MappedDrive> NetworkDriveMonitorForCurrentUser()
        {
            var result = new List<MappedDrive>();

            try
            {
                // Primární metoda: Použijeme WMI Win32_NetworkConnection pro získání síťových mapování
                using (var searcher = new ManagementObjectSearcher("SELECT * FROM Win32_NetworkConnection"))
                {
                    foreach (ManagementObject networkDrive in searcher.Get())
                    {
                        try
                        {
                            var localName = networkDrive["LocalName"]?.ToString();
                            var remoteName = networkDrive["RemoteName"]?.ToString();

                            if (!string.IsNullOrEmpty(localName) && !string.IsNullOrEmpty(remoteName))
                            {
                                result.Add(new MappedDrive
                                {
                                    Letter = localName.TrimEnd(':', '\\') + ":",
                                    Path = remoteName
                                });

                                _logger.Debug($"Found network drive via Win32_NetworkConnection: {localName} -> {remoteName}");
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.Warning($"Error processing network drive: {ex.Message}");
                        }
                    }
                }

                // Sekundární metoda: Použijeme Win32_LogicalDisk pro získání síťových disků
                if (result.Count == 0)
                {
                    using (var searcher = new ManagementObjectSearcher(
                        "SELECT DeviceID, ProviderName FROM Win32_LogicalDisk WHERE DriveType = 4"))
                    {
                        foreach (ManagementObject disk in searcher.Get())
                        {
                            try
                            {
                                var deviceId = disk["DeviceID"]?.ToString();
                                var providerName = disk["ProviderName"]?.ToString();

                                if (!string.IsNullOrEmpty(deviceId) && !string.IsNullOrEmpty(providerName))
                                {
                                    result.Add(new MappedDrive
                                    {
                                        Letter = deviceId.TrimEnd(':', '\\') + ":",
                                        Path = providerName
                                    });

                                    _logger.Debug($"Found network drive via Win32_LogicalDisk: {deviceId} -> {providerName}");
                                }
                            }
                            catch (Exception ex)
                            {
                                _logger.Warning($"Error processing logical disk: {ex.Message}");
                            }
                        }
                    }
                }

                // Terciární metoda: DriveInfo s dodatečným získáním UNC cesty
                if (result.Count == 0)
                {
                    foreach (var drive in Environment.GetLogicalDrives())
                    {
                        try
                        {
                            var driveInfo = new System.IO.DriveInfo(drive);

                            if (driveInfo.DriveType == System.IO.DriveType.Network)
                            {
                                // Pokusíme se získat UNC cestu přes WMI pro konkrétní disk
                                string uncPath = GetUNCPath(drive.TrimEnd('\\'));

                                if (!string.IsNullOrEmpty(uncPath))
                                {
                                    result.Add(new MappedDrive
                                    {
                                        Letter = drive.TrimEnd('\\', ':'),
                                        Path = uncPath
                                    });

                                    _logger.Debug($"Found network drive via DriveInfo: {drive} -> {uncPath}");
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.Debug($"Error checking drive {drive}: {ex.Message}");
                        }
                    }
                }

                // Odstranění duplicit (pokud by nějaké byly)
                result = result.GroupBy(d => d.Letter)
                              .Select(g => g.First())
                              .ToList();

                _logger.Info($"Total network drives found: {result.Count}");
                foreach (var drive in result)
                {
                    _logger.Info($"Network drive: {drive.Letter}: -> {drive.Path}");
                }
            }
            catch (Exception ex)
            {
                _logger.Error("Failed to retrieve network drives for current user.", ex);
            }

            return result;
        }

        private string GetUNCPath(string driveLetter)
        {
            try
            {
                // Očistíme vstup - chceme jen písmeno s dvojtečkou, např. "Z:"
                if (!driveLetter.EndsWith(":"))
                {
                    driveLetter = driveLetter.TrimEnd('\\', ':') + ":";
                }

                using (var searcher = new ManagementObjectSearcher(
                    $"SELECT ProviderName FROM Win32_LogicalDisk WHERE DeviceID='{driveLetter}'"))
                {
                    foreach (ManagementObject disk in searcher.Get())
                    {
                        var providerName = disk["ProviderName"]?.ToString();
                        if (!string.IsNullOrEmpty(providerName))
                        {
                            return providerName;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Debug($"Failed to get UNC path for {driveLetter}: {ex.Message}");
            }

            return null;
        }

        private bool IsDriveAccessible(System.IO.DriveInfo driveInfo)
        {
            try
            {
                return System.IO.Directory.Exists(driveInfo.RootDirectory.FullName);
            }
            catch (Exception ex)
            {
                _logger.Error($"Error checking accessibility for drive {driveInfo.Name}", ex);
                return false;
            }
        }

        private List<string> GetAccessiblePaths()
        {
            var paths = new List<string>
            {
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            };
            return paths;
        }

        public void OnSessionConnected(NamedPipeServerStream pipeServer)
        {
            throw new NotImplementedException();
        }
    }
}