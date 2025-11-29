using Microsoft.Extensions.DependencyInjection;
using PatronMonitoringAgent.Common;
using PatronMonitoringAgent.Services;
using PatronMonitoringAgent.Tray.Communication;
using System;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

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
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // Globální exception handler
            Application.ThreadException += (sender, e) =>
            {
                // Log to console only - no file access
                Console.WriteLine($"[ERROR] Unhandled thread exception: {e.Exception.Message}");
            };

            AppDomain.CurrentDomain.UnhandledException += (sender, e) =>
            {
                Console.WriteLine($"[ERROR] Unhandled domain exception: {(e.ExceptionObject as Exception)?.Message}");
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
                Console.WriteLine($"[FATAL] Fatal error in tray application: {ex.Message}");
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

            // Logger - použij NullLoggerService místo SerilogLoggerService
            // Tray nepotřebuje logovat do souborů a vyhneme se problémům s oprávněními
            services.AddSingleton<ILoggerService, NullLoggerService>();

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