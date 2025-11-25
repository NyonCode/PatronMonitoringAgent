using Newtonsoft.Json;
using PatronMonitoringAgent.Common;
using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PatronMonitoringAgent.Tray.Communication
{
    /// <summary>
    /// Named pipe server pro odesílání session informací službě.
    /// Běží v tray aplikaci a odpovídá na požadavky od Windows služby.
    /// </summary>
    public class SessionPipeServer : IDisposable
    {
        private const string PipeName = "PatronMonitoringAgentSessionPipe";
        private const int MaxServerInstances = 5; // Povolíme více instancí pro souběžné požadavky
        private readonly ISessionProvider _sessionProvider;
        private readonly ILoggerService _logger;
        private bool _isDisposed;

        public SessionPipeServer(ISessionProvider sessionProvider, ILoggerService logger = null)
        {
            _sessionProvider = sessionProvider ?? throw new ArgumentNullException(nameof(sessionProvider));
            _logger = logger;
        }

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            Log("SessionPipeServer starting...");

            while (!cancellationToken.IsCancellationRequested && !_isDisposed)
            {
                NamedPipeServerStream server = null;

                try
                {
                    // Vytvoříme nový server pro každé připojení
                    // PipeDirection.InOut umožňuje obousměrnou komunikaci (i když ji nepoužíváme)
                    server = new NamedPipeServerStream(
                        PipeName,
                        PipeDirection.InOut,  // Změna z Out na InOut pro lepší kompatibilitu
                        MaxServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.WriteThrough);

                    Log("Waiting for client connection...");

                    // Čekáme na připojení klienta
                    await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);

                    Log("Client connected, sending session info...");

                    // Získáme session info
                    SessionInfo sessionInfo;
                    try
                    {
                        sessionInfo = _sessionProvider.GetCurrentSession();
                    }
                    catch (Exception ex)
                    {
                        Log($"Error getting session info: {ex.Message}");
                        sessionInfo = CreateFallbackSessionInfo();
                    }

                    // Serializujeme a odešleme
                    var json = JsonConvert.SerializeObject(sessionInfo);
                    var buffer = Encoding.UTF8.GetBytes(json);

                    // Zapíšeme délku dat jako první 4 bajty (length-prefixed protocol)
                    var lengthBuffer = BitConverter.GetBytes(buffer.Length);
                    await server.WriteAsync(lengthBuffer, 0, 4, cancellationToken).ConfigureAwait(false);

                    // Zapíšeme data
                    await server.WriteAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
                    await server.FlushAsync(cancellationToken).ConfigureAwait(false);

                    // Počkáme až klient přečte data
                    server.WaitForPipeDrain();

                    Log($"Session info sent successfully ({buffer.Length} bytes)");
                }
                catch (OperationCanceledException)
                {
                    Log("Pipe server operation cancelled");
                    break;
                }
                catch (IOException ex)
                {
                    // Pipe byl přerušen - normální situace při disconnectu
                    Log($"Pipe IO error (client disconnected?): {ex.Message}");
                }
                catch (Exception ex)
                {
                    Log($"Pipe server error: {ex.Message}");

                    // Krátká pauza před dalším pokusem
                    try
                    {
                        await Task.Delay(1000, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
                finally
                {
                    // Vždy uzavřeme server
                    if (server != null)
                    {
                        try
                        {
                            if (server.IsConnected)
                            {
                                server.Disconnect();
                            }
                        }
                        catch { }

                        server.Dispose();
                    }
                }
            }

            Log("SessionPipeServer stopped");
        }

        /// <summary>
        /// Vytvoří fallback session info pokud nelze získat skutečné údaje
        /// </summary>
        private SessionInfo CreateFallbackSessionInfo()
        {
            return new SessionInfo
            {
                User = Environment.UserName,
                SessionStart = DateTime.Now,
                MappedDrives = new System.Collections.Generic.List<MappedDrive>(),
                AccessiblePaths = new System.Collections.Generic.List<string>
                {
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    Environment.GetFolderPath(Environment.SpecialFolder.Desktop)
                }
            };
        }

        private void Log(string message)
        {
            var logMessage = $"[SessionPipeServer] {message}";
            _logger?.Debug(logMessage);
            Console.WriteLine(logMessage);
        }

        public void Dispose()
        {
            _isDisposed = true;
        }
    }
}