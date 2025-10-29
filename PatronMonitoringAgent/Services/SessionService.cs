using PatronMonitoringAgent.Common;
using PatronMonitoringAgent.Communication;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PatronMonitoringAgent.Services
{
    public class SessionService
    {
        private readonly SessionPipeClient _pipeClient;

        public SessionService(SessionPipeClient pipeClient)
        {
            _pipeClient = pipeClient ?? throw new ArgumentNullException(nameof(pipeClient));
        }

        public async Task<SessionInfo> GetSessionInfoAsync(CancellationToken cancellationToken = default)
        {
            var session = await _pipeClient.RequestSessionInfoAsync(cancellationToken);
            if (session == null)
            {
                // fallback nebo logování
                return new SessionInfo();
            }
            return session;
        }
    }
}
