using PatronMonitoringAgent.Common;
using PatronMonitoringAgent.Communication;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace PatronMonitoringAgent.Services
{
    public class SessionService
    {
        private readonly SessionPipeClient _pipeClient;
        private readonly ILoggerService _logger;
        private SessionInfo _cachedSessionInfo;
        private DateTime _lastSuccessfulRead = DateTime.MinValue;
        private readonly TimeSpan _cacheTimeout = TimeSpan.FromSeconds(30);

        public SessionService(SessionPipeClient pipeClient, ILoggerService logger)
        {
            _pipeClient = pipeClient ?? throw new ArgumentNullException(nameof(pipeClient));
            _logger = logger;
        }

        public async Task<SessionInfo> GetSessionInfoAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                // Pokud máme cache a není starý, použijeme ho
                if (_cachedSessionInfo != null &&
                    DateTime.UtcNow - _lastSuccessfulRead < _cacheTimeout)
                {
                    //_logger.Debug("SessionService: Using cached session info");
                    return _cachedSessionInfo;
                }

                //_logger.Debug("SessionService: Requesting fresh session info from tray");

                // Pokusíme se získat info z tray aplikace
                var session = await _pipeClient.RequestSessionInfoAsync(cancellationToken);

                if (session != null && !string.IsNullOrEmpty(session.User) && session.User != "SYSTEM")
                {
                    //_logger.Info($"SessionService: Received session info for user: {session.User}");
                    _cachedSessionInfo = session;
                    _lastSuccessfulRead = DateTime.UtcNow;
                    return session;
                }
                else
                {
                    _logger.Warning("SessionService: Received invalid or SYSTEM session info from tray");
                }
            }
            catch (TimeoutException ex)
            {
                _logger.Warning($"SessionService: Timeout waiting for tray response: {ex.Message}");
            }
            catch (Exception ex)
            {
                _logger.Warning($"SessionService: Failed to get session info from tray: {ex.Message}");
            }

            // Fallback - použijeme cached info pokud existuje
            if (_cachedSessionInfo != null)
            {
                _logger.Debug("SessionService: Using stale cached session info as fallback");
                return _cachedSessionInfo;
            }

            // Úplný fallback - vrátíme prázdné info
            _logger.Warning("SessionService: No session info available, returning empty info");
            return new SessionInfo
            {
                User = "Unknown",
                SessionStart = DateTime.Now,
                MappedDrives = new System.Collections.Generic.List<MappedDrive>(),
                AccessiblePaths = new System.Collections.Generic.List<string>()
            };
        }

        /// <summary>
        /// Vyčistí cache - volat když víme že session info se změnilo
        /// </summary>
        public void ClearCache()
        {
            _cachedSessionInfo = null;
            _lastSuccessfulRead = DateTime.MinValue;
            _logger.Debug("SessionService: Cache cleared");
        }
    }
}