using Microsoft.Extensions.DependencyInjection;
using System;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using PatronMonitoringAgent.Common;
using PatronMonitoringAgent.Tray.Communication;
using PatronMonitoringAgent.Services;

namespace PatronMonitoringAgent.Tray
{
    static class Program
    {
        private static Mutex _mutex = null;

        [STAThread]
        static void Main()
        {
            // Kontrola že neběží jako SYSTEM (služba)
            if (IsRunningAsSystem())
            {
                // Tray by nikdy neměl běžet jako SYSTEM
                return;
            }

            IServiceProvider provider = ConfigureServices();

            bool isAdmin = IsAdministrator();
            string appName = isAdmin ? "PatronMonitoringAgent_Admin" : "PatronMonitoringAgent_User";

            _mutex = new Mutex(true, appName, out bool createdNew);

            if (!createdNew)
            {
                // Aplikace už běží
                var logger = provider.GetService<ILoggerService>();
                logger?.Info($"Tray application already running for this privilege level ({(isAdmin ? "Admin" : "User")})");
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // Globální exception handler
            Application.ThreadException += (sender, e) =>
            {
                var logger = provider.GetService<ILoggerService>();
                logger?.Error("Unhandled thread exception", e.Exception);
            };

            AppDomain.CurrentDomain.UnhandledException += (sender, e) =>
            {
                var logger = provider.GetService<ILoggerService>();
                logger?.Error("Unhandled domain exception", e.ExceptionObject as Exception);
            };

            try
            {
                using (var tray = new TrayApplicationContext(provider))
                {
                    Application.Run(tray);
                }
            }
            catch (Exception ex)
            {
                var logger = provider.GetService<ILoggerService>();
                logger?.Error("Fatal error in tray application", ex);
                MessageBox.Show($"Kritická chyba: {ex.Message}", "Patron Monitoring Agent",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                _mutex?.ReleaseMutex();
                _mutex?.Dispose();
            }
        }

        static bool IsAdministrator()
        {
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    WindowsPrincipal principal = new WindowsPrincipal(identity);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        static bool IsRunningAsSystem()
        {
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    return identity.IsSystem;
                }
            }
            catch
            {
                return false;
            }
        }

        public static IServiceProvider ConfigureServices()
        {
            ServiceCollection services = new ServiceCollection();

            // Logger
            services.AddSingleton<ILoggerService, SerilogLoggerService>();

            // Session provider pro získávání informací o aktuální session
            services.AddSingleton<ISessionProvider, SessionMonitor>();

            // Pipe server pro komunikaci se službou
            services.AddSingleton<SessionPipeServer>(provider =>
                new SessionPipeServer(
                    provider.GetRequiredService<ISessionProvider>(),
                    provider.GetRequiredService<ILoggerService>()
                )
            );

            return services.BuildServiceProvider();
        }
    }
}