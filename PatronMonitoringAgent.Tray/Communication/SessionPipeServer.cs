using Newtonsoft.Json;
using PatronMonitoringAgent.Common;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PatronMonitoringAgent.Tray.Communication
{
    public class SessionPipeServer
    {
        private const string PipeName = "PatronMonitoringAgentSessionPipe";
        private readonly ISessionProvider _sessionProvider;

        public SessionPipeServer(ISessionProvider sessionProvider)
        {
            _sessionProvider = sessionProvider;
        }

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                using (var server = new NamedPipeServerStream(PipeName, PipeDirection.Out, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
                {
                    await server.WaitForConnectionAsync(cancellationToken);

                    var sessionInfo = _sessionProvider.GetCurrentSession();
                    var json = JsonConvert.SerializeObject(sessionInfo);
                    var buffer = Encoding.UTF8.GetBytes(json);

                    await server.WriteAsync(buffer, 0, buffer.Length, cancellationToken);
                    server.WaitForPipeDrain();
                }
            }
        }
    }
}
