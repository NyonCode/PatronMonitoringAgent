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
            IServiceProvider provider = ConfigureServices();

            bool isAdmin = IsAdministrator();
            string appName = isAdmin ? "PatronMontiringAgent_Admin" : "PatronMontiringAgent_User";
            //string appName = "PatronMontiringAgent_TrayApp_Mutex";

            _mutex = new Mutex(true, appName, out bool createdNew);

            if (!createdNew)
            {
                MessageBox.Show("Aplikace již běží v této úrovni oprávnění.", "Info",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            using (var tray = new TrayApplicationContext(provider))
            {
                Application.Run(tray);
            }
        }

        static bool IsAdministrator()
        {
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
            {
                WindowsPrincipal principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        public static IServiceProvider ConfigureServices()
        {
            ServiceCollection services = new ServiceCollection();

            services.AddSingleton<ISessionProvider, Services.SessionMonitor>();
            services.AddSingleton<SessionPipeServer>();

            services.AddSingleton<ILoggerService, SerilogLoggerService>();

            return services.BuildServiceProvider();
        }
    }
}