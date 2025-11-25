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
    /// <summary>
    /// Named pipe client pro získávání session informací z tray aplikace.
    /// Běží ve Windows službě a dotazuje se tray aplikace.
    /// </summary>
    public class SessionPipeClient
    {
        private const string PipeName = "PatronMonitoringAgentSessionPipe";
        private const int ConnectTimeoutMs = 5000;  // 5 sekund
        private const int ReadTimeoutMs = 10000;    // 10 sekund
        private const int MaxRetries = 3;
        private readonly ILoggerService _logger;

        public SessionPipeClient(ILoggerService logger = null)
        {
            _logger = logger;
        }

        public async Task<SessionInfo> RequestSessionInfoAsync(CancellationToken cancellationToken = default)
        {
            Exception lastException = null;

            for (int attempt = 1; attempt <= MaxRetries; attempt++)
            {
                try
                {
                    var result = await RequestSessionInfoInternalAsync(cancellationToken).ConfigureAwait(false);
                    if (result != null)
                    {
                        return result;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastException = ex;
                    Log($"Attempt {attempt}/{MaxRetries} failed: {ex.Message}");

                    if (attempt < MaxRetries)
                    {
                        // Počkáme před dalším pokusem
                        try
                        {
                            await Task.Delay(500 * attempt, cancellationToken).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                    }
                }
            }

            // Všechny pokusy selhaly
            if (lastException != null)
            {
                throw new InvalidOperationException(
                    $"Failed to get session info after {MaxRetries} attempts. Last error: {lastException.Message}",
                    lastException);
            }

            return null;
        }

        private async Task<SessionInfo> RequestSessionInfoInternalAsync(CancellationToken cancellationToken)
        {
            using (var client = new NamedPipeClientStream(
                ".",
                PipeName,
                PipeDirection.InOut,  // Změna z In na InOut pro kompatibilitu
                PipeOptions.Asynchronous))
            {
                // Timeout pro připojení
                using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    connectCts.CancelAfter(ConnectTimeoutMs);

                    try
                    {
                        Log("Connecting to pipe server...");
                        await client.ConnectAsync(connectCts.Token).ConfigureAwait(false);
                        Log("Connected to pipe server");
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        throw new TimeoutException(
                            $"Failed to connect to pipe '{PipeName}' within {ConnectTimeoutMs}ms. " +
                            "Tray application may not be running.");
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

                    try
                    {
                        // Čteme délku dat (4 bajty)
                        var lengthBuffer = new byte[4];
                        int bytesRead = await ReadExactlyAsync(client, lengthBuffer, 4, readCts.Token).ConfigureAwait(false);

                        if (bytesRead < 4)
                        {
                            // Fallback na starý protokol bez length-prefix
                            Log("Length prefix not found, using legacy protocol");
                            return await ReadLegacyProtocolAsync(client, lengthBuffer, bytesRead, readCts.Token).ConfigureAwait(false);
                        }

                        int dataLength = BitConverter.ToInt32(lengthBuffer, 0);

                        // Validace délky
                        if (dataLength <= 0 || dataLength > 1024 * 1024) // Max 1 MB
                        {
                            Log($"Invalid data length: {dataLength}, using legacy protocol");
                            return await ReadLegacyProtocolAsync(client, lengthBuffer, bytesRead, readCts.Token).ConfigureAwait(false);
                        }

                        Log($"Reading {dataLength} bytes of session data...");

                        // Čteme data
                        var dataBuffer = new byte[dataLength];
                        bytesRead = await ReadExactlyAsync(client, dataBuffer, dataLength, readCts.Token).ConfigureAwait(false);

                        if (bytesRead < dataLength)
                        {
                            throw new InvalidDataException($"Expected {dataLength} bytes but received only {bytesRead}");
                        }

                        var json = Encoding.UTF8.GetString(dataBuffer);
                        Log($"Received JSON: {json.Substring(0, Math.Min(json.Length, 100))}...");

                        var session = JsonConvert.DeserializeObject<SessionInfo>(json);

                        if (session == null)
                        {
                            throw new InvalidDataException("Failed to deserialize session info");
                        }

                        Log($"Session info received for user: {session.User}");
                        return session;
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        throw new TimeoutException($"Read operation timed out after {ReadTimeoutMs}ms");
                    }
                }
            }
        }

        /// <summary>
        /// Čte přesně zadaný počet bajtů z pipe
        /// </summary>
        private async Task<int> ReadExactlyAsync(NamedPipeClientStream pipe, byte[] buffer, int count, CancellationToken ct)
        {
            int totalRead = 0;

            while (totalRead < count)
            {
                int bytesRead = await pipe.ReadAsync(buffer, totalRead, count - totalRead, ct).ConfigureAwait(false);

                if (bytesRead == 0)
                {
                    // Konec streamu
                    break;
                }

                totalRead += bytesRead;
            }

            return totalRead;
        }

        /// <summary>
        /// Fallback pro starý protokol bez length-prefix
        /// </summary>
        private async Task<SessionInfo> ReadLegacyProtocolAsync(
            NamedPipeClientStream client,
            byte[] initialBytes,
            int initialCount,
            CancellationToken ct)
        {
            using (var ms = new MemoryStream())
            {
                // Zapíšeme už přečtené bajty
                if (initialCount > 0)
                {
                    await ms.WriteAsync(initialBytes, 0, initialCount, ct).ConfigureAwait(false);
                }

                // Čteme zbytek
                var buffer = new byte[4096];
                int bytesRead;
                int totalBytesRead = initialCount;
                const int maxBytes = 1024 * 1024; // 1 MB limit

                while ((bytesRead = await client.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0)
                {
                    totalBytesRead += bytesRead;

                    if (totalBytesRead > maxBytes)
                    {
                        throw new InvalidDataException($"Data exceeds maximum size of {maxBytes} bytes");
                    }

                    await ms.WriteAsync(buffer, 0, bytesRead, ct).ConfigureAwait(false);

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

                // Zkusíme najít začátek JSON objektu (v případě že jsou tam nějaké extra bajty)
                int jsonStart = json.IndexOf('{');
                if (jsonStart > 0)
                {
                    json = json.Substring(jsonStart);
                }

                var session = JsonConvert.DeserializeObject<SessionInfo>(json);

                if (session == null)
                {
                    throw new InvalidDataException("Failed to deserialize session info from legacy protocol");
                }

                return session;
            }
        }

        private void Log(string message)
        {
            var logMessage = $"[SessionPipeClient] {message}";
            _logger?.Debug(logMessage);
            System.Diagnostics.Debug.WriteLine(logMessage);
        }
    }
}