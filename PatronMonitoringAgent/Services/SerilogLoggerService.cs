using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PatronMonitoringAgent.Common;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;
using System;
using System.Collections.Generic;
using System.IO;

namespace PatronMonitoringAgent.Services
{
    public class SerilogLoggerService : ILoggerService
    {
        const string logDirectory = "logs";
        const string logFile = "PatronLog.json";

        static SerilogLoggerService()
        {
           
            var logFilePath = Path.Combine(logDirectory, logFile);
            var fullPath = Path.GetFullPath(logFilePath);

            System.IO.Directory.CreateDirectory(logDirectory);

            if (Directory.Exists(logDirectory))
            {
                Console.WriteLine($"Složka '{logDirectory}' byla úspěšně vytvořena nebo už existuje.");
                Console.WriteLine($"📁 Logovací soubor bude zde: {fullPath}");
                Log.Information($"📁 Logovací soubor bude zde: {fullPath}");
            }
            else
            {
                Console.WriteLine($"❌ Složku '{logDirectory}' se nepodařilo vytvořit.");
                Log.Error($"❌ Složku '{logDirectory}' se nepodařilo vytvořit.");
            }

            

            Log.Logger = new LoggerConfiguration()
                .WriteTo.Console()
                .WriteTo.File(
                    formatter: new CompactJsonFormatter(),
                    path: logFilePath
                )
                .WriteTo.EventLog("PatronMonitoringAgent", restrictedToMinimumLevel: LogEventLevel.Error)
                .CreateLogger();
        }

        public void Info(string message) => Log.Information(message);
        public void Error(string message, Exception ex = null) => Log.Error(ex, message);
        public void Warning(string message) => Log.Warning(message);
        public void Debug(string message) => Log.Debug(message);

        // Collect structured logs for upload
        public static List<object> CollectLogs()
        {
            var logList = new List<object>();

            try
            {
                if (!Directory.Exists(logDirectory))
                    return logList;

                var logFiles = Directory.GetFiles(logDirectory, logFile);

                foreach (var file in logFiles)
                {
                    try
                    {
                        using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        using (var sr = new StreamReader(fs))
                        {
                            string line;
                            while ((line = sr.ReadLine()) != null)
                            {
                                if (string.IsNullOrWhiteSpace(line)) continue;

                                try
                                {
                                    // Převedeme řádek na čitelný JSON objekt
                                    var logObject = JObject.Parse(line);

                                    var logLine = new LogEntry
                                    {
                                        Time = DateTime
                                            .Parse(logObject["@t"].ToString()),
                                        Message = logObject["@mt"]?.ToString() ?? "",
                                        EntryType = logObject["@l"]?.ToString() ?? "Info"
                                    };
                                    logList.Add(logLine);
                                }
                                catch
                                {
                                    Log.Information($"Nepodařilo se naparsovat řádek logu: {line}");
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, $"Nepodařilo se načíst log file: {file}");
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Chyba při načítání logů.");
            }

            return logList;
        }
    }
}