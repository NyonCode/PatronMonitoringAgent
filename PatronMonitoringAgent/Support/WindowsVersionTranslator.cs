using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace PatronMonitoringAgent.Support
{
    /// <summary>
    /// Provides comprehensive Windows version detection and translation with caching support.
    /// Detects Windows client versions, Server versions, Insider builds, and LTSC/LTSB editions.
    /// </summary>
    public class WindowsVersionTranslator
    {
        private static WindowsVersionInfo _cachedVersionInfo;
        private static DateTime _cacheTimestamp = DateTime.MinValue;
        private static readonly TimeSpan CacheExpiration = TimeSpan.FromHours(1);
        private static readonly object _cacheLock = new object();

        #region P/Invoke Declarations

        [DllImport("ntdll.dll", SetLastError = true)]
        private static extern int RtlGetVersion(ref OSVERSIONINFOEX versionInfo);

        [StructLayout(LayoutKind.Sequential)]
        private struct OSVERSIONINFOEX
        {
            public int dwOSVersionInfoSize;
            public int dwMajorVersion;
            public int dwMinorVersion;
            public int dwBuildNumber;
            public int dwPlatformId;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szCSDVersion;
            public ushort wServicePackMajor;
            public ushort wServicePackMinor;
            public ushort wSuiteMask;
            public byte wProductType;
            public byte wReserved;
        }

        private const byte VER_NT_WORKSTATION = 0x0000001;
        private const byte VER_NT_DOMAIN_CONTROLLER = 0x0000002;
        private const byte VER_NT_SERVER = 0x0000003;

        #endregion

        /// <summary>
        /// Gets the current Windows version information with caching.
        /// </summary>
        public static WindowsVersionInfo GetWindowsVersion()
        {
            lock (_cacheLock)
            {
                if (_cachedVersionInfo != null &&
                    DateTime.UtcNow - _cacheTimestamp < CacheExpiration)
                {
                    return _cachedVersionInfo;
                }

                _cachedVersionInfo = DetectWindowsVersion();
                _cacheTimestamp = DateTime.UtcNow;
                return _cachedVersionInfo;
            }
        }

        /// <summary>
        /// Asynchronously gets the current Windows version information.
        /// </summary>
        public static Task<WindowsVersionInfo> GetWindowsVersionAsync()
        {
            return Task.Run(() => GetWindowsVersion());
        }

        /// <summary>
        /// Clears the cached version information, forcing a fresh detection on next call.
        /// </summary>
        public static void ClearCache()
        {
            lock (_cacheLock)
            {
                _cachedVersionInfo = null;
                _cacheTimestamp = DateTime.MinValue;
            }
        }

        /// <summary>
        /// Gets a friendly display name for the current Windows version.
        /// </summary>
        public static string GetFriendlyName()
        {
            var version = GetWindowsVersion();
            return version.FriendlyName;
        }

        /// <summary>
        /// Asynchronously gets a friendly display name for the current Windows version.
        /// </summary>
        public static async Task<string> GetFriendlyNameAsync()
        {
            var version = await GetWindowsVersionAsync();
            return version.FriendlyName;
        }

        /// <summary>
        /// Checks if the current Windows version is a Server edition.
        /// </summary>
        public static bool IsWindowsServer()
        {
            var version = GetWindowsVersion();
            return version.IsServer;
        }

        /// <summary>
        /// Checks if the current Windows version is an LTSC/LTSB edition.
        /// </summary>
        public static bool IsLTSC()
        {
            var version = GetWindowsVersion();
            return version.IsLTSC;
        }

        /// <summary>
        /// Checks if the current Windows is running an Insider build.
        /// </summary>
        public static bool IsInsiderBuild()
        {
            var version = GetWindowsVersion();
            return version.IsInsiderBuild;
        }

        private static WindowsVersionInfo DetectWindowsVersion()
        {
            var versionInfo = new WindowsVersionInfo();

            // Get accurate version info using RtlGetVersion
            var osVersionInfo = new OSVERSIONINFOEX
            {
                dwOSVersionInfoSize = Marshal.SizeOf(typeof(OSVERSIONINFOEX))
            };

            if (RtlGetVersion(ref osVersionInfo) == 0)
            {
                versionInfo.MajorVersion = osVersionInfo.dwMajorVersion;
                versionInfo.MinorVersion = osVersionInfo.dwMinorVersion;
                versionInfo.BuildNumber = osVersionInfo.dwBuildNumber;
                // VER_NT_WORKSTATION (1) = Client/Workstation
                // VER_NT_DOMAIN_CONTROLLER (2) = Domain Controller
                // VER_NT_SERVER (3) = Server
                versionInfo.IsServer = osVersionInfo.wProductType == VER_NT_SERVER ||
                                      osVersionInfo.wProductType == VER_NT_DOMAIN_CONTROLLER;
            }
            else
            {
                // Fallback to Environment if RtlGetVersion fails
                var version = Environment.OSVersion.Version;
                versionInfo.MajorVersion = version.Major;
                versionInfo.MinorVersion = version.Minor;
                versionInfo.BuildNumber = version.Build;
                versionInfo.IsServer = false; // Default to workstation if detection fails
            }

            // Get additional information from Registry
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (key != null)
                    {
                        versionInfo.ProductName = key.GetValue("ProductName")?.ToString() ?? "Unknown";
                        versionInfo.DisplayVersion = key.GetValue("DisplayVersion")?.ToString();
                        versionInfo.ReleaseId = key.GetValue("ReleaseId")?.ToString();
                        versionInfo.CurrentBuild = key.GetValue("CurrentBuild")?.ToString();
                        versionInfo.UBR = Convert.ToInt32(key.GetValue("UBR") ?? 0);
                        versionInfo.EditionID = key.GetValue("EditionID")?.ToString();
                        versionInfo.CompositionEditionID = key.GetValue("CompositionEditionID")?.ToString();

                        // Check for Insider build
                        var flightSigning = key.GetValue("FlightSigning");
                        versionInfo.IsInsiderBuild = flightSigning != null && flightSigning.ToString() == "1";

                        // Double-check server detection from ProductName if RtlGetVersion might be wrong
                        if (!versionInfo.IsServer && !string.IsNullOrEmpty(versionInfo.ProductName))
                        {
                            var productLower = versionInfo.ProductName.ToLowerInvariant();
                            versionInfo.IsServer = productLower.Contains("server");
                        }
                        // Also check if wrongly detected as server on client OS
                        else if (versionInfo.IsServer && !string.IsNullOrEmpty(versionInfo.ProductName))
                        {
                            var productLower = versionInfo.ProductName.ToLowerInvariant();
                            // If ProductName clearly indicates client OS, override server detection
                            if (!productLower.Contains("server") &&
                                (productLower.Contains("windows 10") ||
                                 productLower.Contains("windows 11") ||
                                 productLower.Contains("windows 8") ||
                                 productLower.Contains("windows 7")))
                            {
                                versionInfo.IsServer = false;
                            }
                        }
                    }
                }
            }
            catch { /* Ignore registry read errors */ }

            // Detect LTSC/LTSB
            versionInfo.IsLTSC = DetectLTSC(versionInfo.EditionID, versionInfo.ProductName);

            // Build friendly name
            versionInfo.FriendlyName = BuildFriendlyName(versionInfo);

            // Get detailed version string
            versionInfo.FullVersion = $"{versionInfo.MajorVersion}.{versionInfo.MinorVersion}.{versionInfo.BuildNumber}.{versionInfo.UBR}";

            return versionInfo;
        }

        private static bool DetectLTSC(string editionId, string productName)
        {
            if (string.IsNullOrEmpty(editionId) && string.IsNullOrEmpty(productName))
                return false;

            var editionLower = editionId?.ToLowerInvariant() ?? "";
            var productLower = productName?.ToLowerInvariant() ?? "";

            return editionLower.Contains("ltsc") ||
                   editionLower.Contains("ltsb") ||
                   productLower.Contains("ltsc") ||
                   productLower.Contains("ltsb");
        }

        private static string BuildFriendlyName(WindowsVersionInfo info)
        {
            if (info.IsServer)
            {
                return GetServerFriendlyName(info);
            }
            else
            {
                return GetClientFriendlyName(info);
            }
        }

        private static string GetClientFriendlyName(WindowsVersionInfo info)
        {
            string baseName = "Windows";

            // Determine Windows version
            if (info.MajorVersion == 10 && info.BuildNumber >= 22000)
            {
                baseName = "Windows 11";
            }
            else if (info.MajorVersion == 10)
            {
                baseName = "Windows 10";
            }
            else if (info.MajorVersion == 6)
            {
                switch (info.MinorVersion)
                {
                    case 3: baseName = "Windows 8.1"; break;
                    case 2: baseName = "Windows 8"; break;
                    case 1: baseName = "Windows 7"; break;
                    case 0: baseName = "Windows Vista"; break;
                }
            }
            else if (info.MajorVersion == 5 && info.MinorVersion == 1)
            {
                baseName = "Windows XP";
            }

            // Add version/build info
            var parts = new List<string> { baseName };

            if (!string.IsNullOrEmpty(info.DisplayVersion))
            {
                parts.Add(info.DisplayVersion);
            }
            else if (!string.IsNullOrEmpty(info.ReleaseId) && info.ReleaseId != "2009")
            {
                parts.Add($"Version {info.ReleaseId}");
            }

            // Add edition
            if (!string.IsNullOrEmpty(info.EditionID))
            {
                var edition = info.EditionID;
                if (edition.Equals("Core", StringComparison.OrdinalIgnoreCase))
                    edition = "Home";
                else if (edition.Equals("Professional", StringComparison.OrdinalIgnoreCase))
                    edition = "Pro";

                parts.Add(edition);
            }

            // Add LTSC marker
            if (info.IsLTSC)
            {
                parts.Add("LTSC");
            }

            // Add Insider marker
            if (info.IsInsiderBuild)
            {
                parts.Add("Insider Preview");
            }

            // Add build number
            parts.Add($"(Build {info.BuildNumber}.{info.UBR})");

            return string.Join(" ", parts);
        }

        private static string GetServerFriendlyName(WindowsVersionInfo info)
        {
            string baseName = "Windows Server";

            // Determine Server version
            if (info.MajorVersion == 10)
            {
                if (info.BuildNumber >= 20348)
                    baseName = "Windows Server 2022";
                else if (info.BuildNumber >= 17763)
                    baseName = "Windows Server 2019";
                else if (info.BuildNumber >= 14393)
                    baseName = "Windows Server 2016";
            }
            else if (info.MajorVersion == 6)
            {
                switch (info.MinorVersion)
                {
                    case 3: baseName = "Windows Server 2012 R2"; break;
                    case 2: baseName = "Windows Server 2012"; break;
                    case 1: baseName = "Windows Server 2008 R2"; break;
                    case 0: baseName = "Windows Server 2008"; break;
                }
            }
            else if (info.MajorVersion == 5 && info.MinorVersion == 2)
            {
                baseName = "Windows Server 2003";
            }

            var parts = new List<string> { baseName };

            // Add edition for Server
            if (!string.IsNullOrEmpty(info.EditionID))
            {
                var edition = info.EditionID;
                if (!edition.Equals("ServerStandard", StringComparison.OrdinalIgnoreCase) &&
                    !edition.Equals("ServerDatacenter", StringComparison.OrdinalIgnoreCase))
                {
                    parts.Add(edition);
                }
                else
                {
                    // Simplify common editions
                    if (edition.Equals("ServerStandard", StringComparison.OrdinalIgnoreCase))
                        parts.Add("Standard");
                    else if (edition.Equals("ServerDatacenter", StringComparison.OrdinalIgnoreCase))
                        parts.Add("Datacenter");
                }
            }

            // Add LTSC marker for Server
            if (info.IsLTSC)
            {
                parts.Add("LTSC");
            }

            // Add build number
            parts.Add($"(Build {info.BuildNumber}.{info.UBR})");

            return string.Join(" ", parts);
        }
    }

    /// <summary>
    /// Contains detailed information about the Windows version.
    /// </summary>
    public class WindowsVersionInfo
    {
        public int MajorVersion { get; set; }
        public int MinorVersion { get; set; }
        public int BuildNumber { get; set; }
        public int UBR { get; set; }
        public string ProductName { get; set; }
        public string EditionID { get; set; }
        public string CompositionEditionID { get; set; }
        public string DisplayVersion { get; set; }
        public string ReleaseId { get; set; }
        public string CurrentBuild { get; set; }
        public string FriendlyName { get; set; }
        public string FullVersion { get; set; }
        public bool IsServer { get; set; }
        public bool IsLTSC { get; set; }
        public bool IsInsiderBuild { get; set; }

        public override string ToString()
        {
            return FriendlyName;
        }
    }
}
