using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace PatronMonitoringAgent.Support
{
    /// <summary>
    /// Překladač Windows verzí z technických identifikátorů na uživatelsky přívětivé názvy.
    /// </summary>
    public static class WindowsVersionTranslator
    {
        /// <summary>
        /// Převede technický název OS (např. "Microsoft Windows NT 6.2.9200.0") na přívětivý název (např. "Windows 8").
        /// </summary>
        /// <param name="technicalVersion">Technická verze OS z Environment.OSVersion.ToString()</param>
        /// <returns>Uživatelsky přívětivý název OS</returns>
        public static string GetFriendlyOSName(string technicalVersion = null)
        {
            if (string.IsNullOrEmpty(technicalVersion))
            {
                technicalVersion = Environment.OSVersion.ToString();
            }

            // Extrahujeme číslo verze z řetězce
            var version = ExtractVersion(technicalVersion);

            if (version == null)
            {
                return GetDetailedOSName(); // Fallback na WMI
            }

            // Mapování verzí Windows
            string osName = MapVersionToName(version);

            // Pokud se nepodařilo určit z verze, použijeme WMI
            if (osName.StartsWith("Windows NT") || osName.StartsWith("Unknown"))
            {
                return GetDetailedOSName();
            }

            // Přidáme informaci o architektuře
            string architecture = Environment.Is64BitOperatingSystem ? " (64-bit)" : " (32-bit)";

            return osName + architecture;
        }

        /// <summary>
        /// Extrahuje Version objekt z technického řetězce.
        /// </summary>
        private static Version ExtractVersion(string technicalVersion)
        {
            try
            {
                // Hledáme vzor čísla verze: X.Y.Z.W
                var match = Regex.Match(technicalVersion, @"(\d+)\.(\d+)\.(\d+)\.?(\d+)?");

                if (match.Success)
                {
                    int major = int.Parse(match.Groups[1].Value);
                    int minor = int.Parse(match.Groups[2].Value);
                    int build = int.Parse(match.Groups[3].Value);
                    int revision = match.Groups[4].Success ? int.Parse(match.Groups[4].Value) : 0;

                    return new Version(major, minor, build, revision);
                }

                // Pokusíme se použít Environment.OSVersion.Version
                return Environment.OSVersion.Version;
            }
            catch
            {
                return Environment.OSVersion.Version;
            }
        }

        /// <summary>
        /// Mapuje číslo verze Windows na přívětivý název.
        /// </summary>
        private static string MapVersionToName(Version version)
        {
            int major = version.Major;
            int minor = version.Minor;
            int build = version.Build;

            // Windows 11 (Build 22000+)
            if (major == 10 && minor == 0 && build >= 22000)
            {
                return GetWindows11Edition(build);
            }

            // Windows 10 (Build 10240 - 21999)
            if (major == 10 && minor == 0 && build < 22000)
            {
                return GetWindows10Version(build);
            }

            // Windows 8.1
            if (major == 6 && minor == 3)
            {   
                return "Windows 8.1";
            }

            // Windows 8
            if (major == 6 && minor == 2)
            {
                return "Windows 8";
            }

            // Windows 7
            if (major == 6 && minor == 1)
            {
                return GetWindows7Edition();
            }

            // Windows Vista
            if (major == 6 && minor == 0)
            {
                return GetWindowsVistaEdition();
            }

            // Windows XP
            if (major == 5 && minor == 1)
            {
                return "Windows XP";
            }

            // Windows XP 64-bit / Windows Server 2003
            if (major == 5 && minor == 2)
            {
                return Environment.Is64BitOperatingSystem ? "Windows XP Professional x64" : "Windows Server 2003";
            }

            // Windows 2000
            if (major == 5 && minor == 0)
            {
                return "Windows 2000";
            }

            // Pokud neznáme verzi
            return $"Windows NT {major}.{minor}.{build}";
        }

        /// <summary>
        /// Určí edici Windows 11 na základě build čísla.
        /// </summary>
        private static string GetWindows11Edition(int build)
        {
            string baseName = "Windows 11";

            // Windows 11 verze
            if (build >= 26100) return baseName + " 24H2";      // Version 24H2 (2024)
            if (build >= 22631) return baseName + " 23H2";      // Version 23H2 (2023)
            if (build >= 22621) return baseName + " 22H2";      // Version 22H2 (2022)
            if (build >= 22000) return baseName + " 21H2";      // Original release (2021)

            return baseName;
        }

        /// <summary>
        /// Určí verzi Windows 10 na základě build čísla.
        /// </summary>
        private static string GetWindows10Version(int build)
        {
            string baseName = "Windows 10";

            // Windows 10 verze (od nejnovější)
            if (build >= 19045) return baseName + " 22H2";      // Version 22H2
            if (build >= 19044) return baseName + " 21H2";      // Version 21H2
            if (build >= 19043) return baseName + " 21H1";      // Version 21H1
            if (build >= 19042) return baseName + " 20H2";      // Version 20H2
            if (build >= 19041) return baseName + " 2004";      // Version 2004
            if (build >= 18363) return baseName + " 1909";      // Version 1909
            if (build >= 18362) return baseName + " 1903";      // Version 1903
            if (build >= 17763) return baseName + " 1809";      // Version 1809
            if (build >= 17134) return baseName + " 1803";      // Version 1803
            if (build >= 16299) return baseName + " 1709";      // Version 1709
            if (build >= 15063) return baseName + " 1703";      // Version 1703
            if (build >= 14393) return baseName + " 1607";      // Version 1607
            if (build >= 10586) return baseName + " 1511";      // Version 1511
            if (build >= 10240) return baseName + " 1507";      // Original release

            return baseName;
        }

        /// <summary>
        /// Určí edici Windows 7 pomocí WMI.
        /// </summary>
        private static string GetWindows7Edition()
        {
            try
            {
                string edition = GetProductName();
                if (!string.IsNullOrEmpty(edition) && edition.Contains("Windows 7"))
                {
                    return edition;
                }
                return "Windows 7";
            }
            catch
            {
                return "Windows 7";
            }
        }

        /// <summary>
        /// Určí edici Windows Vista pomocí WMI.
        /// </summary>
        private static string GetWindowsVistaEdition()
        {
            try
            {
                string edition = GetProductName();
                if (!string.IsNullOrEmpty(edition) && edition.Contains("Vista"))
                {
                    return edition;
                }
                return "Windows Vista";
            }
            catch
            {
                return "Windows Vista";
            }
        }

        /// <summary>
        /// Získá detailní název OS pomocí WMI (Windows Management Instrumentation).
        /// Toto je nejspolehlivější metoda pro moderní systémy.
        /// </summary>
        private static string GetDetailedOSName()
        {
            try
            {
                string productName = GetProductName();

                if (!string.IsNullOrEmpty(productName))
                {
                    // Přidáme architekturu
                    string architecture = Environment.Is64BitOperatingSystem ? " (64-bit)" : " (32-bit)";

                    // Odstraníme duplicitní zmínky o architektuře, pokud už jsou v názvu
                    productName = productName.Replace(" x64", "").Replace(" (64-bit)", "");

                    return productName.Trim() + architecture;
                }

                // Fallback
                return Environment.OSVersion.VersionString;
            }
            catch
            {
                return Environment.OSVersion.VersionString;
            }
        }

        /// <summary>
        /// Získá název produktu z registru nebo WMI.
        /// </summary>
        private static string GetProductName()
        {
            try
            {
                // Pokus o čtení z registru (rychlejší)
                using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (key != null)
                    {
                        var productName = key.GetValue("ProductName")?.ToString();
                        var displayVersion = key.GetValue("DisplayVersion")?.ToString();
                        var currentBuild = key.GetValue("CurrentBuild")?.ToString();

                        if (!string.IsNullOrEmpty(productName))
                        {
                            // Pro Windows 10/11 přidáme verzi pokud je k dispozici
                            if (productName.StartsWith("Windows 10") || productName.StartsWith("Windows 11"))
                            {
                                if (!string.IsNullOrEmpty(displayVersion))
                                {
                                    return $"{productName} {displayVersion}";
                                }
                                else if (!string.IsNullOrEmpty(currentBuild))
                                {
                                    int build;
                                    if (int.TryParse(currentBuild, out build))
                                    {
                                        if (productName.StartsWith("Windows 11"))
                                        {
                                            return GetWindows11Edition(build);
                                        }
                                        else
                                        {
                                            return GetWindows10Version(build);
                                        }
                                    }
                                }
                            }

                            return productName;
                        }
                    }
                }

                // Fallback na WMI (pomalejší, ale funguje vždy)
                using (var searcher = new ManagementObjectSearcher("SELECT Caption FROM Win32_OperatingSystem"))
                {
                    foreach (var os in searcher.Get())
                    {
                        return os["Caption"]?.ToString();
                    }
                }
            }
            catch
            {
                // Ignorujeme chyby a vrátíme null
            }

            return null;
        }

        /// <summary>
        /// Získá kompletní informace o OS včetně Service Pack, architektury a build čísla.
        /// </summary>
        public static string GetDetailedOSInfo()
        {
            try
            {
                string osName = GetFriendlyOSName();
                var version = Environment.OSVersion.Version;
                string servicePack = Environment.OSVersion.ServicePack;

                string result = osName;

                // Přidáme Service Pack pokud existuje
                if (!string.IsNullOrEmpty(servicePack))
                {
                    result += $" {servicePack}";
                }

                // Přidáme build číslo
                result += $" (Build {version.Build})";

                return result;
            }
            catch
            {
                return GetFriendlyOSName();
            }
        }

        /// <summary>
        /// Zjistí, zda běží Windows Server.
        /// </summary>
        public static bool IsWindowsServer()
        {
            try
            {
                string productName = GetProductName();
                return productName != null && productName.Contains("Server");
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Vrací zkrácenou verzi názvu OS (bez architektury a build čísla).
        /// </summary>
        public static string GetShortOSName()
        {
            string fullName = GetFriendlyOSName();

            // Odstraníme architekturu
            fullName = fullName.Replace(" (64-bit)", "").Replace(" (32-bit)", "");

            return fullName.Trim();
        }
    }
}
