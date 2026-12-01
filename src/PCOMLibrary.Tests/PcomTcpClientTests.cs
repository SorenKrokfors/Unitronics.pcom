using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Unitronics.PCOM;
using Unitronics.Utils;

namespace PCOMLibrary.Tests
{
    [TestClass]
    public class PcomTcpClientTests
    {
        private static readonly byte[] Request = { 0x42 };
        private const int TestTimeout = 10000;

        [DataTestMethod]
        [DataRow(0)]
        [DataRow(33000)]
        [Timeout(TestTimeout)]
        public Task BinaryResponseIncludesHeaderAndEntirePayload(int payloadLength)
        {
            return WithLoopbackConnection(async (client, peer, cancellation) =>
            {
                var expected = new byte[6 + payloadLength];
                expected[4] = (byte)(payloadLength & 0xFF);
                expected[5] = (byte)(payloadLength >> 8);
                for (int i = 6; i < expected.Length; i++)
                    expected[i] = (byte)(i % 251);

                var response = client.SendAndReceive(Request);
                var stream = peer.GetStream();
                await ReadRequest(stream);
                await stream.WriteAsync(expected, 0, 3);
                await Task.Delay(25);
                await stream.WriteAsync(expected, 3, 3);
                if (payloadLength > 0)
                {
                    await stream.WriteAsync(expected, 6, 1);
                    await Task.Delay(25);
                    await stream.WriteAsync(expected, 7, payloadLength - 1);
                }

                CollectionAssert.AreEqual(expected, await response);
            });
        }

        [TestMethod]
        [Timeout(TestTimeout)]
        public Task AsciiResponseStopsAtFirstCarriageReturn()
        {
            return WithLoopbackConnection(async (client, peer, cancellation) =>
            {
                var stream = peer.GetStream();
                var firstResponse = client.SendAndReceiveAscii(Request);
                await ReadRequest(stream);
                var replies = new byte[] { 0x41, 0x0D, 0x42, 0x0D };
                await stream.WriteAsync(replies, 0, replies.Length);

                CollectionAssert.AreEqual(new byte[] { 0x41, 0x0D }, await firstResponse);

                var secondResponse = client.SendAndReceiveAscii(Request);
                await ReadRequest(stream);
                CollectionAssert.AreEqual(new byte[] { 0x42, 0x0D }, await secondResponse);
            });
        }

        [DataTestMethod]
        [DataRow(3)]
        [DataRow(7)]
        [Timeout(TestTimeout)]
        public Task BinaryResponseThrowsWhenPeerClosesBeforeCompleteFrame(int bytesSent)
        {
            return WithLoopbackConnection(async (client, peer, cancellation) =>
            {
                var partialResponse = new byte[] { 0, 0, 0, 0, 2, 0, 0x41 };
                var response = client.SendAndReceive(Request);
                var stream = peer.GetStream();
                await ReadRequest(stream);
                await stream.WriteAsync(partialResponse, 0, bytesSent);
                peer.Client.Shutdown(SocketShutdown.Send);

                await Assert.ThrowsExceptionAsync<EndOfStreamException>(() => response);
            });
        }

        [TestMethod]
        [Timeout(TestTimeout)]
        public Task AsciiResponseThrowsWhenPeerClosesWithoutCarriageReturn()
        {
            return WithLoopbackConnection(async (client, peer, cancellation) =>
            {
                var response = client.SendAndReceiveAscii(Request);
                var stream = peer.GetStream();
                await ReadRequest(stream);
                await stream.WriteAsync(new byte[] { 0x41 }, 0, 1);
                peer.Client.Shutdown(SocketShutdown.Send);

                await Assert.ThrowsExceptionAsync<EndOfStreamException>(() => response);
            });
        }

        [DataTestMethod]
        [DataRow(false)]
        [DataRow(true)]
        [Timeout(TestTimeout)]
        public Task CommunicationTimeoutCancelsAStalledResponse(bool ascii)
        {
            return WithLoopbackConnection(async (client, peer, cancellation) =>
            {
                Assert.AreEqual(3000, client.CommunicationTimeout);
                client.CommunicationTimeout = 500;
                var response = ascii ? client.SendAndReceiveAscii(Request) : client.SendAndReceive(Request);
                await ReadRequest(peer.GetStream());

                await AssertCanceled(response);
                Assert.IsFalse(cancellation.IsCancellationRequested);
            });
        }

        [DataTestMethod]
        [DataRow(false)]
        [DataRow(true)]
        [Timeout(TestTimeout)]
        public Task ExternalCancellationCancelsAStalledResponseEvenWithNoTimeout(bool ascii)
        {
            return WithLoopbackConnection(async (client, peer, cancellation) =>
            {
                client.CommunicationTimeout = Timeout.Infinite;
                var response = ascii ? client.SendAndReceiveAscii(Request) : client.SendAndReceive(Request);
                await ReadRequest(peer.GetStream());
                cancellation.Cancel();

                await AssertCanceled(response);
            });
        }

        private static async Task AssertCanceled(Task response)
        {
            var completed = await Task.WhenAny(response, Task.Delay(2500));
            Assert.AreSame(response, completed, "The request did not complete after cancellation.");
            try
            {
                await response;
                Assert.Fail("Expected the request to be canceled.");
            }
            catch (OperationCanceledException)
            {
                Assert.IsTrue(response.IsCanceled);
            }
        }

        private static async Task ReadRequest(NetworkStream stream)
        {
            var buffer = new byte[1];
            Assert.AreEqual(buffer.Length, await stream.ReadAsync(buffer, 0, buffer.Length));
            CollectionAssert.AreEqual(Request, buffer);
        }

        private static async Task WithLoopbackConnection(
            Func<PcomTcpClient, TcpClient, CancellationTokenSource, Task> test)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                using var cancellation = new CancellationTokenSource();
                using var client = new PcomTcpClient(cancellation, new FileLogger(new FileLoggerSettings()));
                await client.TcpClient.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                using var peer = await listener.AcceptTcpClientAsync();
                await test(client, peer, cancellation);
            }
            finally
            {
                listener.Stop();
            }
        }
    }
}
