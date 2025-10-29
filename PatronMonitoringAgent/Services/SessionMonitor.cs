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
            catch(Exception ex)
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
                foreach (var drive in Environment.GetLogicalDrives())
                {
                    var driveInfo = new System.IO.DriveInfo(drive);

                    if (driveInfo.DriveType == System.IO.DriveType.Network && IsDriveAccessible(driveInfo))
                    {
                        result.Add(new MappedDrive
                        {
                            Letter = drive.Replace("\\", ""),
                            Path = driveInfo.Name
                        });
                    }
                    else
                    {
                        _logger.Warning($"Network drive {drive} is not a network drive or is not accessible.");
                    }

                }
            }
            catch(Exception ex)
            {
               _logger.Error("Failed to retrieve network drives for current user.", ex);
            }

            return result;

        }

        private bool IsDriveAccessible(System.IO.DriveInfo driveInfo)
        {
            try
            {
                return System.IO.Directory.Exists(driveInfo.RootDirectory.FullName);
            }
            catch(Exception ex)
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