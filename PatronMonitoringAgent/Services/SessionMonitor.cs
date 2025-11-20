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
                // PRIMÁRNÍ metoda: Přímý dotaz na Win32_NetworkConnection pro aktuálního uživatele
                // Toto vrací pouze síťové disky namapované pro tento user context
                using (var searcher = new ManagementObjectSearcher(
                    "SELECT LocalName, RemotePath, Status FROM Win32_NetworkConnection"))
                {
                    foreach (ManagementObject share in searcher.Get())
                    {
                        try
                        {
                            string localName = share["LocalName"]?.ToString();
                            string remotePath = share["RemotePath"]?.ToString();
                            string status = share["Status"]?.ToString();

                            if (!string.IsNullOrEmpty(localName) && !string.IsNullOrEmpty(remotePath))
                            {
                                // Přidáme pouze disky, které jsou v OK stavu nebo bez uvedeného stavu
                                if (string.IsNullOrEmpty(status) || status.Equals("OK", StringComparison.OrdinalIgnoreCase))
                                {
                                    result.Add(new MappedDrive
                                    {
                                        Letter = localName,
                                        Path = remotePath
                                    });

                                    _logger.Debug($"Found network drive: {localName} -> {remotePath}");
                                }
                                else
                                {
                                    _logger.Debug($"Skipping drive {localName} (status: {status})");
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.Debug($"Error processing network connection: {ex.Message}");
                        }
                    }
                }

                // SEKUNDÁRNÍ metoda: Fallback přes Environment.GetLogicalDrives()
                // Použije se, pokud WMI selže nebo nevrátí žádné výsledky
                if (result.Count == 0)
                {
                    _logger.Debug("WMI returned no drives, using fallback method");
                    result = GetNetworkDrivesViaEnvironment();
                }

                _logger.Info($"Found {result.Count} network drive(s) for user {Environment.UserName}");
            }
            catch (Exception ex)
            {
                _logger.Error("Failed to retrieve network drives for current user.", ex);

                // Fallback v případě totální chyby
                try
                {
                    result = GetNetworkDrivesViaEnvironment();
                }
                catch (Exception fallbackEx)
                {
                    _logger.Error("Fallback method also failed.", fallbackEx);
                }
            }

            return result;
        }

        /// <summary>
        /// Fallback metoda pro získání síťových disků pomocí Environment.GetLogicalDrives()
        /// </summary>
        private List<MappedDrive> GetNetworkDrivesViaEnvironment()
        {
            var result = new List<MappedDrive>();

            foreach (var drive in Environment.GetLogicalDrives())
            {
                try
                {
                    var driveInfo = new System.IO.DriveInfo(drive);

                    if (driveInfo.DriveType == System.IO.DriveType.Network)
                    {
                        string uncPath = GetUNCPath(drive);

                        result.Add(new MappedDrive
                        {
                            Letter = drive.TrimEnd('\\'),
                            Path = !string.IsNullOrEmpty(uncPath) ? uncPath : driveInfo.Name
                        });

                        _logger.Debug($"Detected network drive (fallback): {drive} -> {uncPath ?? driveInfo.Name}");
                    }
                }
                catch (Exception ex)
                {
                    _logger.Debug($"Error processing drive {drive} in fallback: {ex.Message}");
                }
            }

            return result;
        }

        /// <summary>
        /// Získá UNC cestu pro síťový disk pomocí WMI
        /// </summary>
        private string GetUNCPath(string driveLetter)
        {
            try
            {
                driveLetter = driveLetter.TrimEnd('\\').Replace(":", "");

                using (var searcher = new ManagementObjectSearcher(
                    $"SELECT RemotePath FROM Win32_NetworkConnection WHERE LocalName = '{driveLetter}:'"))
                {
                    foreach (ManagementObject share in searcher.Get())
                    {
                        string remotePath = share["RemotePath"]?.ToString();
                        if (!string.IsNullOrEmpty(remotePath))
                        {
                            return remotePath;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Debug($"Could not retrieve UNC path for {driveLetter}: {ex.Message}");
            }

            return null;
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