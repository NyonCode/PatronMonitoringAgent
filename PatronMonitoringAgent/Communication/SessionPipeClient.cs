using Newtonsoft.Json;
using PatronMonitoringAgent.Common;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PatronMonitoringAgent.Communication
{
    public class SessionPipeClient
    {
        private const string PipeName = "PatronMonitoringAgentSessionPipe";
        public async Task<SessionInfo> RequestSessionInfoAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                using (var client = new NamedPipeClientStream(".", PipeName, PipeDirection.In))
                {
                    await client.ConnectAsync(3000, cancellationToken); // timeout 3s

                    using (var ms = new MemoryStream())
                    {
                        var buffer = new byte[81920]; // 80 KB buffer
                        int bytesRead;

                        while ((bytesRead = await client.ReadAsync(buffer, 0, buffer.Length, cancellationToken)) > 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            await ms.WriteAsync(buffer, 0, bytesRead, cancellationToken);
                        }

                        var json = Encoding.UTF8.GetString(ms.ToArray());
                        var session = JsonConvert.DeserializeObject<SessionInfo>(json);
                        return session ?? new SessionInfo(); // fallback
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Volitelné: loguj zrušení operace
                throw;
            }
            catch (Exception)
            {
                // Loguj chybu dle potřeby
                return new SessionInfo(); // fallback
            }
        }
    }
}
