using System;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Unitronics.PCOM.Security;
using Unitronics.Utils;

namespace Unitronics.PCOM
{
    public class PcomTcpClient : IDisposable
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

        public PcomTcpClient(CancellationTokenSource cancellationTokenSource, FileLogger logger)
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
        public async Task ConnectAsync(string host, int port, string password = "")
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_cancellationTokenSource.Token);
            timeoutCts.CancelAfter(ConnectTimeout);
            var client = TcpClient;
            try
            {
                await WithCancellation(client.ConnectAsync(host, port), timeoutCts.Token).ConfigureAwait(false);


                if (!string.IsNullOrEmpty(password))
                {
                    // Authenticate the newly established connection. The handshake mixes an ASCII reply
                    // (SB307) with binary ones (/_OPLC), so it needs the protocol-agnostic frame reader,
                    // not the binary-only SendAndReceive.
                    var authenticator = new PcomAuthenticator(SendAndReceiveHandshakeFrame, new UnitronicsPasswordEncryption());
                    await WithCancellation(authenticator.AuthenticateAsync(password), timeoutCts.Token).ConfigureAwait(false);
                }

            }
            catch (OperationCanceledException) when (!_cancellationTokenSource.IsCancellationRequested)
            {
                client.Dispose();
                TcpClient = new TcpClient();
                throw new TimeoutException($"Connecting or authenticating to {host}:{port} " + $"timed out after {ConnectTimeout} ms.");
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
        private const int BinaryHeaderLength = 24;
        private const int BinaryFooterLength = 3;
        private static readonly byte[] BinaryStart = { 0x2F, 0x5F, 0x4F, 0x50, 0x4C, 0x43 }; // "/_OPLC"

        /// <summary>
        /// Reads a binary response: the 6-byte Ethernet header, the 24-byte PCOM header, then the
        /// data and the 3-byte footer. The data length is taken from the PCOM header (bytes 20-21),
        /// not from the Ethernet header, because PLCs disagree on that field: Vision counts only the
        /// bytes after it, while e.g. Samba counts the whole frame including the Ethernet header.
        /// </summary>
        public Task<byte[]> SendAndReceive(byte[] message) =>
            Exchange(message, async (stream, token) =>
            {
                var frame = new byte[EthernetHeaderLength + BinaryHeaderLength];
                await ReadExactlyAsync(stream, frame, 0, frame.Length, token).ConfigureAwait(false);
                for (int i = 0; i < BinaryStart.Length; i++)
                    if (frame[EthernetHeaderLength + i] != BinaryStart[i])
                        throw new InvalidDataException("Response is not a binary PCOM frame.");

                int dataLength = frame[EthernetHeaderLength + 20] | (frame[EthernetHeaderLength + 21] << 8);
                var response = new byte[frame.Length + dataLength + BinaryFooterLength];
                Array.Copy(frame, response, frame.Length);
                await ReadExactlyAsync(stream, response, frame.Length, dataLength + BinaryFooterLength, token).ConfigureAwait(false);
                return response;
            });

        /// <summary>
        /// Reads an ASCII response up to its terminating CR. Normally it is framed by the 6-byte
        /// Ethernet header, which is read first (it may itself contain 0x0D). Its length field is not
        /// used, because PLCs disagree on whether it includes the header. A response that starts
        /// directly with '/' has no header.
        /// </summary>
        public Task<byte[]> SendAndReceiveAscii(byte[] message) =>
            Exchange(message, async (stream, token) =>
            {
                var first = new byte[1];
                await ReadExactlyAsync(stream, first, 0, 1, token).ConfigureAwait(false);
                if (first[0] == AsciiStart)
                    return await ReadUntilCarriageReturnAsync(stream, first, token).ConfigureAwait(false);

                var header = new byte[EthernetHeaderLength];
                header[0] = first[0];
                await ReadExactlyAsync(stream, header, 1, header.Length - 1, token).ConfigureAwait(false);
                return await ReadUntilCarriageReturnAsync(stream, header, token).ConfigureAwait(false);
            });

        /// <summary>Reads after <paramref name="prefix"/> up to and including the first CR.</summary>
        private static async Task<byte[]> ReadUntilCarriageReturnAsync(Stream stream, byte[] prefix, CancellationToken token)
        {
            using var response = new MemoryStream();
            response.Write(prefix, 0, prefix.Length);
            var data = new byte[1];
            long limit = prefix.Length + MaxAsciiLength;
            while (data[0] != AsciiEnd)
            {
                if (response.Length >= limit)
                    throw new InvalidDataException($"ASCII response exceeded {MaxAsciiLength} bytes without a terminating CR.");
                await ReadExactlyAsync(stream, data, 0, 1, token).ConfigureAwait(false);
                response.WriteByte(data[0]);
            }
            return response.ToArray();
        }

        /// <summary>
        /// Reads a single authentication-handshake reply, which the authenticator frames itself with a
        /// 6-byte Ethernet header and then does its own validation on. The reply is either an ASCII frame
        /// ("/A..CR", e.g. SB307) or a binary one ("/_OPLC.."), told apart by the second body byte
        /// ('A' vs '_'). Binary replies are measured by the PCOM header's own data length and ASCII ones
        /// by their terminating CR, so this does not depend on how the PLC fills the Ethernet length field.
        /// </summary>
        public Task<byte[]> SendAndReceiveHandshakeFrame(byte[] message) =>
            Exchange(message, async (stream, token) =>
            {
                // The 6-byte Ethernet header is always present on handshake replies.
                var header = new byte[EthernetHeaderLength];
                await ReadExactlyAsync(stream, header, 0, header.Length, token).ConfigureAwait(false);

                // Peek the first two body bytes: both start with '/', ASCII continues with 'A', binary with '_'.
                var start = new byte[2];
                await ReadExactlyAsync(stream, start, 0, 2, token).ConfigureAwait(false);
                if (start[0] != AsciiStart)
                    throw new InvalidDataException("Handshake response does not start with '/'.");

                if (start[1] == BinaryStart[1]) // '_' -> binary /_OPLC frame
                {
                    var frame = new byte[EthernetHeaderLength + BinaryHeaderLength];
                    Array.Copy(header, frame, EthernetHeaderLength);
                    frame[EthernetHeaderLength] = start[0];
                    frame[EthernetHeaderLength + 1] = start[1];
                    await ReadExactlyAsync(stream, frame, EthernetHeaderLength + 2, BinaryHeaderLength - 2, token).ConfigureAwait(false);

                    int dataLength = frame[EthernetHeaderLength + 20] | (frame[EthernetHeaderLength + 21] << 8);
                    var response = new byte[frame.Length + dataLength + BinaryFooterLength];
                    Array.Copy(frame, response, frame.Length);
                    await ReadExactlyAsync(stream, response, frame.Length, dataLength + BinaryFooterLength, token).ConfigureAwait(false);
                    return response;
                }

                // ASCII frame: Ethernet header + "/" + the byte already read + the rest up to CR.
                var prefix = new byte[EthernetHeaderLength + 2];
                Array.Copy(header, prefix, EthernetHeaderLength);
                prefix[EthernetHeaderLength] = start[0];
                prefix[EthernetHeaderLength + 1] = start[1];
                return await ReadUntilCarriageReturnAsync(stream, prefix, token).ConfigureAwait(false);
            });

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
