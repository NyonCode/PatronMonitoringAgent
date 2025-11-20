using Newtonsoft.Json;
using PatronMonitoringAgent.Common;
using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PatronMonitoringAgent.Communication
{
    public class SessionPipeClient
    {
        private const string PipeName = "PatronMonitoringAgentSessionPipe";
        private const int ConnectTimeoutMs = 3000; // 3 sekundy
        private const int ReadTimeoutMs = 5000;    // 5 sekund

        public async Task<SessionInfo> RequestSessionInfoAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                using (var client = new NamedPipeClientStream(".", PipeName, PipeDirection.In))
                {
                    // Timeout pro připojení
                    using (var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    {
                        cts.CancelAfter(ConnectTimeoutMs);

                        try
                        {
                            await client.ConnectAsync(cts.Token);
                        }
                        catch (TimeoutException)
                        {
                            throw new TimeoutException($"Failed to connect to pipe '{PipeName}' within {ConnectTimeoutMs}ms. Tray application may not be running.");
                        }
                        catch (OperationCanceledException) when (cts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                        {
                            throw new TimeoutException($"Failed to connect to pipe '{PipeName}' within {ConnectTimeoutMs}ms. Tray application may not be running.");
                        }
                    }

                    if (!client.IsConnected)
                    {
                        throw new IOException($"Failed to connect to pipe '{PipeName}'");
                    }

                    // Timeout pro čtení
                    using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    {
                        readCts.CancelAfter(ReadTimeoutMs);

                        using (var ms = new MemoryStream())
                        {
                            var buffer = new byte[4096];
                            int bytesRead;
                            int totalBytesRead = 0;
                            const int maxBytes = 1024 * 1024; // 1 MB limit

                            while ((bytesRead = await client.ReadAsync(buffer, 0, buffer.Length, readCts.Token)) > 0)
                            {
                                totalBytesRead += bytesRead;

                                if (totalBytesRead > maxBytes)
                                {
                                    throw new InvalidDataException($"Pipe data exceeds maximum size of {maxBytes} bytes");
                                }

                                await ms.WriteAsync(buffer, 0, bytesRead, readCts.Token);

                                // Pokud je buffer menší než 4096, pravděpodobně jsme na konci
                                if (bytesRead < buffer.Length)
                                {
                                    break;
                                }
                            }

                            if (totalBytesRead == 0)
                            {
                                throw new InvalidDataException("No data received from pipe");
                            }

                            var json = Encoding.UTF8.GetString(ms.ToArray());

                            if (string.IsNullOrWhiteSpace(json))
                            {
                                throw new InvalidDataException("Received empty data from pipe");
                            }

                            var session = JsonConvert.DeserializeObject<SessionInfo>(json);

                            if (session == null)
                            {
                                throw new InvalidDataException("Failed to deserialize session info from pipe data");
                            }

                            return session;
                        }
                    }
                }
            }
            catch (TimeoutException)
            {
                // Rethrow timeout exceptions
                throw;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // User cancelled - rethrow
                throw;
            }
            catch (FileNotFoundException ex)
            {
                throw new InvalidOperationException($"Pipe '{PipeName}' not found. Tray application is not running.", ex);
            }
            catch (IOException ex)
            {
                throw new InvalidOperationException($"IO error communicating with pipe '{PipeName}'. Tray application may have crashed.", ex);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Unexpected error communicating with tray application: {ex.Message}", ex);
            }
        }
    }
}