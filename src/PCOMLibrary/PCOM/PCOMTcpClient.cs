using System;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Unitronics.Utils;

namespace Unitronics.PCOM
{
    public class PcomTcpClient:IDisposable
    {
        public int Port { get; set; } = 20258;
        public int CommunicationTimeout { get; set; } = 3000;

        private readonly CancellationTokenSource _cancellationTokenSource;
        private readonly FileLogger _logger;
        public string PlcName { get; set; }

        private TcpClient _tcpClient = new TcpClient();

        /// <summary>
        /// The underlying connection. Assigning a new TcpClient starts a fresh connection and
        /// clears <see cref="IsFaulted"/>.
        /// </summary>
        public TcpClient TcpClient
        {
            get => _tcpClient;
            set
            {
                _tcpClient = value;
                IsFaulted = false;
            }
        }

        /// <summary>
        /// True after a request has failed, timed out or been canceled. The stream position is then
        /// unknown (a late reply may still arrive), so the connection must not be reused: assign a
        /// new <see cref="TcpClient"/> or create a new PcomTcpClient.
        /// </summary>
        public bool IsFaulted { get; private set; }

        public PcomTcpClient(CancellationTokenSource cancellationTokenSource,FileLogger logger)
        {
            _cancellationTokenSource = cancellationTokenSource;
            _logger = logger;
        }

        /// <summary>Maximum time in milliseconds for <see cref="ConnectAsync"/>.</summary>
        public int ConnectTimeout { get; set; } = 5000;

        /// <summary>
        /// Connects <see cref="TcpClient"/> within <see cref="ConnectTimeout"/>. On failure or timeout the
        /// attempted TcpClient is disposed (which aborts a pending connect) and replaced with a fresh one,
        /// so a late-completing connect can never leave a connected but uninitialized socket behind.
        /// </summary>
        public async Task ConnectAsync(string host, int port)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_cancellationTokenSource.Token);
            timeoutCts.CancelAfter(ConnectTimeout);
            var client = TcpClient;
            try
            {
                await WithCancellation(client.ConnectAsync(host, port), timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!_cancellationTokenSource.IsCancellationRequested)
            {
                client.Dispose();
                TcpClient = new TcpClient();
                throw new TimeoutException($"Connecting to {host}:{port} timed out after {ConnectTimeout} ms.");
            }
            catch
            {
                client.Dispose();
                TcpClient = new TcpClient();
                throw;
            }
        }

        private const int EthernetHeaderLength = 6;
        private const byte AsciiStart = 0x2F; // '/'
        private const byte AsciiEnd = 0x0D;   // CR
        private const int MaxAsciiLength = 1024;

        public Task<byte[]> SendAndReceive(byte[] message) =>
            Exchange(message, async (stream, token) =>
            {
                var header = new byte[EthernetHeaderLength];
                await ReadExactlyAsync(stream, header, 0, header.Length, token).ConfigureAwait(false);
                return await ReadFramedPayloadAsync(stream, header, token).ConfigureAwait(false);
            });

        /// <summary>
        /// Reads an ASCII response. Normally it is framed by the 6-byte Ethernet header, whose length
        /// field is used to read the exact response (the header itself may contain 0x0D, so scanning
        /// for CR is not safe). A response that starts directly with '/' has no header and is read up
        /// to its terminating CR.
        /// </summary>
        public Task<byte[]> SendAndReceiveAscii(byte[] message) =>
            Exchange(message, async (stream, token) =>
            {
                var first = new byte[1];
                await ReadExactlyAsync(stream, first, 0, 1, token).ConfigureAwait(false);
                if (first[0] == AsciiStart)
                    return await ReadUntilCarriageReturnAsync(stream, first[0], token).ConfigureAwait(false);

                var header = new byte[EthernetHeaderLength];
                header[0] = first[0];
                await ReadExactlyAsync(stream, header, 1, header.Length - 1, token).ConfigureAwait(false);
                return await ReadFramedPayloadAsync(stream, header, token).ConfigureAwait(false);
            });

        private static async Task<byte[]> ReadFramedPayloadAsync(Stream stream, byte[] header, CancellationToken token)
        {
            int payloadLength = header[4] | (header[5] << 8);
            var response = new byte[header.Length + payloadLength];
            Array.Copy(header, response, header.Length);
            await ReadExactlyAsync(stream, response, header.Length, payloadLength, token).ConfigureAwait(false);
            return response;
        }

        private static async Task<byte[]> ReadUntilCarriageReturnAsync(Stream stream, byte first, CancellationToken token)
        {
            using var response = new MemoryStream();
            var data = new byte[] { first };
            response.WriteByte(first);
            while (data[0] != AsciiEnd)
            {
                if (response.Length >= MaxAsciiLength)
                    throw new InvalidDataException($"ASCII response exceeded {MaxAsciiLength} bytes without a terminating CR.");
                await ReadExactlyAsync(stream, data, 0, 1, token).ConfigureAwait(false);
                response.WriteByte(data[0]);
            }
            return response.ToArray();
        }

        private async Task<byte[]> Exchange(byte[] message, Func<Stream, CancellationToken, Task<byte[]>> readResponse)
        {
            if (IsFaulted)
                throw new InvalidOperationException(
                    "A previous request on this connection failed; the stream may contain a stale response. Assign a new TcpClient or create a new PcomTcpClient.");

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_cancellationTokenSource.Token);
            timeoutCts.CancelAfter(CommunicationTimeout);
            var token = timeoutCts.Token;
            try
            {
                var stream = TcpClient.GetStream();
                _logger.Log(message, "From PC");
                await WithCancellation(stream.WriteAsync(message, 0, message.Length, token), token).ConfigureAwait(false);
                var response = await readResponse(stream, token).ConfigureAwait(false);
                _logger.Log(response, "FROM PLC (" + PlcName + ")");
                return response;
            }
            catch
            {
                IsFaulted = true;
                throw;
            }
        }

        private static async Task ReadExactlyAsync(Stream stream, byte[] buffer,
            int offset, int count, CancellationToken token)
        {
            while (count > 0)
            {
                int received = await WithCancellation(stream.ReadAsync(buffer, offset, count, token), token).ConfigureAwait(false);
                if (received == 0)
                    throw new EndOfStreamException("PLC closed the connection before the complete response was received.");
                offset += received;
                count -= received;
            }
        }

        /// <summary>
        /// Stops waiting for <paramref name="operation"/> when <paramref name="token"/> is canceled.
        /// On .NET Framework, NetworkStream ignores the token once a read has started, so a
        /// half-open connection would otherwise hang forever. The abandoned operation is left to
        /// finish (or fail) when the socket is disposed; the socket is deliberately not closed here.
        /// </summary>
        private static async Task WithCancellation(Task operation, CancellationToken token)
        {
            if (!operation.IsCompleted && token.CanBeCanceled)
                await WaitOrCancel(operation, token).ConfigureAwait(false);
            await operation.ConfigureAwait(false);
        }

        private static async Task<T> WithCancellation<T>(Task<T> operation, CancellationToken token)
        {
            if (!operation.IsCompleted && token.CanBeCanceled)
                await WaitOrCancel(operation, token).ConfigureAwait(false);
            return await operation.ConfigureAwait(false);
        }

        private static async Task WaitOrCancel(Task operation, CancellationToken token)
        {
            var canceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (token.Register(() => canceled.TrySetResult(true)))
            {
                if (await Task.WhenAny(operation, canceled.Task).ConfigureAwait(false) == operation)
                    return;
            }
            // Observe the abandoned operation's eventual exception so it is not reported as unobserved.
            _ = operation.ContinueWith(t => _ = t.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            token.ThrowIfCancellationRequested();
        }
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }
        protected virtual void Dispose(bool disposing)
        {
            if (disposing)
            {
                TcpClient?.Dispose();
            }
        }

    }
}
