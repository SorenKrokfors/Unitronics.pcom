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

        public TcpClient TcpClient { get; set; }=new TcpClient();

        public PcomTcpClient(CancellationTokenSource cancellationTokenSource,FileLogger logger)
        {
            _cancellationTokenSource = cancellationTokenSource;
            _logger = logger;
        }
        public async Task<byte[]> SendAndReceive(byte[] message)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_cancellationTokenSource.Token);
            timeoutCts.CancelAfter(CommunicationTimeout);
            var token = timeoutCts.Token;
            var stream = TcpClient.GetStream();
            _logger.Log(message, "From PC");
            await stream.WriteAsync(message, 0, message.Length, token).ConfigureAwait(false);

            var header = new byte[6];
            await ReadExactlyAsync(stream, header, 0, header.Length, token).ConfigureAwait(false);
            int payloadLength = header[4] | (header[5] << 8);
            var response = new byte[header.Length + payloadLength];
            Array.Copy(header, response, header.Length);
            await ReadExactlyAsync(stream, response, header.Length, payloadLength, token).ConfigureAwait(false);
            _logger.Log(response, "FROM PLC (" + PlcName + ")");
            return response;
        }

        private static async Task ReadExactlyAsync(Stream stream, byte[] buffer,
            int offset, int count, CancellationToken token)
        {
            while (count > 0)
            {
                int received = await stream.ReadAsync(buffer, offset, count, token).ConfigureAwait(false);
                if (received == 0)
                    throw new EndOfStreamException("PLC closed the connection before the complete response was received.");
                offset += received;
                count -= received;
            }
        }

        public async Task<byte[]> SendAndReceiveAscii(byte[] message)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_cancellationTokenSource.Token);
            timeoutCts.CancelAfter(CommunicationTimeout);
            var token = timeoutCts.Token;
            var stream = TcpClient.GetStream();
            _logger.Log(message, "From PC");
            await stream.WriteAsync(message, 0, message.Length, token).ConfigureAwait(false);
            var data = new byte[1];
            using var response = new MemoryStream();
            do
            {
                await ReadExactlyAsync(stream, data, 0, 1, token).ConfigureAwait(false);
                response.WriteByte(data[0]);
            } while (data[0] != 0x0D);
            var responseData = response.ToArray();
            _logger.Log(responseData, "FROM PLC (" + PlcName + ")");
            return responseData;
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
