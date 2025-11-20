using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using PatronMonitoringAgent.Common;

namespace PatronMonitoringAgent.Services
{
    public class DriveMonitor : IDriveMonitor
    {
        public IEnumerable<MappedDrive> GetMappedDrives()
        {
            var drives = new List<MappedDrive>();

            try
            {
                // Primární metoda - použití WMI pro získání síťových připojení s UNC cestami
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
                                drives.Add(new MappedDrive
                                {
                                    Letter = localName.Replace(":", "").Replace("\\", ""),
                                    Path = remoteName
                                });
                            }
                        }
                        catch
                        {
                            // Ignorovat chyby pro jednotlivé jednotky
                        }
                    }
                }
            }
            catch
            {
                // Pokud WMI selže, použijeme záložní metodu
            }

            // Záložní metoda - použití DriveInfo a WMI pro získání UNC cesty
            if (drives.Count == 0)
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    if (d.DriveType == DriveType.Network)
                    {
                        try
                        {
                            var driveLetter = d.Name.Replace("\\", "").Replace(":", "");
                            var uncPath = GetUNCPath(driveLetter);

                            if (!string.IsNullOrEmpty(uncPath))
                            {
                                drives.Add(new MappedDrive
                                {
                                    Letter = driveLetter,
                                    Path = uncPath
                                });
                            }
                            else
                            {
                                // Pokud nemůžeme získat UNC cestu, použijeme alespoň lokální cestu
                                drives.Add(new MappedDrive
                                {
                                    Letter = driveLetter,
                                    Path = d.RootDirectory.FullName
                                });
                            }
                        }
                        catch
                        {
                            // Ignorovat chyby pro jednotlivé jednotky
                        }
                    }
                }
            }

            // Odstranění duplicit (pokud existují)
            return drives.GroupBy(d => d.Letter)
                        .Select(g => g.First())
                        .ToList();
        }

        private string GetUNCPath(string driveLetter)
        {
            try
            {
                // Zajistíme, že driveLetter je ve formátu "X:"
                if (!driveLetter.EndsWith(":"))
                {
                    driveLetter = driveLetter + ":";
                }

                // Metoda 1: Win32_NetworkConnection
                using (var searcher = new ManagementObjectSearcher(
                    $"SELECT * FROM Win32_NetworkConnection WHERE LocalName = '{driveLetter}'"))
                {
                    foreach (ManagementObject networkDrive in searcher.Get())
                    {
                        var remoteName = networkDrive["RemoteName"]?.ToString();
                        if (!string.IsNullOrEmpty(remoteName))
                        {
                            return remoteName;
                        }
                    }
                }

                // Metoda 2: Win32_LogicalDisk (DriveType 4 = Network Drive)
                using (var searcher = new ManagementObjectSearcher(
                    $"SELECT * FROM Win32_LogicalDisk WHERE DeviceID = '{driveLetter}' AND DriveType = 4"))
                {
                    foreach (ManagementObject logicalDisk in searcher.Get())
                    {
                        var providerName = logicalDisk["ProviderName"]?.ToString();
                        if (!string.IsNullOrEmpty(providerName))
                        {
                            return providerName;
                        }
                    }
                }

                // Metoda 3: Win32_MappedLogicalDisk
                using (var searcher = new ManagementObjectSearcher(
                    $"SELECT * FROM Win32_MappedLogicalDisk WHERE DeviceID = '{driveLetter}'"))
                {
                    foreach (ManagementObject mappedDisk in searcher.Get())
                    {
                        var providerName = mappedDisk["ProviderName"]?.ToString();
                        if (!string.IsNullOrEmpty(providerName))
                        {
                            return providerName;
                        }
                    }
                }
            }
            catch
            {
                // Pokud všechny metody selžou, vrátíme null
            }

            return null;
        }
    }
}