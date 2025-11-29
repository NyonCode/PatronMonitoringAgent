using PatronMonitoringAgent.Common;
using System;

namespace PatronMonitoringAgent.Tray
{
    /// <summary>
    /// Null logger implementation for Tray application.
    /// Does not log anything - avoids file system access issues when running as user.
    /// </summary>
    public class NullLoggerService : ILoggerService
    {
        public void Info(string message) { }
        public void Error(string message, Exception ex = null) { }
        public void Warning(string message) { }
        public void Debug(string message) { }
    }
}