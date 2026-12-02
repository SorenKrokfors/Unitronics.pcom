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
        [DataRow(0, false)]
        [DataRow(33000, false)]
        [DataRow(0, true)]
        [DataRow(30, true)]
        [Timeout(TestTimeout)]
        public Task BinaryResponseIncludesHeaderAndEntirePayload(int dataLength, bool lengthIncludesHeader)
        {
            return WithLoopbackConnection(async (client, peer, cancellation) =>
            {
                var expected = BinaryFrame(dataLength, lengthIncludesHeader);
                var next = BinaryFrame(2, lengthIncludesHeader);

                var response = client.SendAndReceive(Request);
                var stream = peer.GetStream();
                await ReadRequest(stream);
                await stream.WriteAsync(expected, 0, 3);
                await Task.Delay(25);
                await stream.WriteAsync(expected, 3, 3);
                await stream.WriteAsync(expected, 6, 1);
                await Task.Delay(25);
                await stream.WriteAsync(expected, 7, expected.Length - 7);
                CollectionAssert.AreEqual(expected, await response);

                // The frame must end exactly where the next one begins.
                var second = client.SendAndReceive(Request);
                await ReadRequest(stream);
                await stream.WriteAsync(next, 0, next.Length);
                CollectionAssert.AreEqual(next, await second);
            });
        }

        [TestMethod]
        [Timeout(TestTimeout)]
        public Task BinaryResponseWithoutPcomHeaderIsRejected()
        {
            return WithLoopbackConnection(async (client, peer, cancellation) =>
            {
                var junk = BinaryFrame(0);
                junk[6] = 0x41;
                var response = client.SendAndReceive(Request);
                var stream = peer.GetStream();
                await ReadRequest(stream);
                await stream.WriteAsync(junk, 0, junk.Length);

                await Assert.ThrowsExceptionAsync<InvalidDataException>(() => response);
                Assert.IsTrue(client.IsFaulted);
            });
        }

        [TestMethod]
        [Timeout(TestTimeout)]
        public Task UnframedAsciiResponseStopsAtFirstCarriageReturn()
        {
            return WithLoopbackConnection(async (client, peer, cancellation) =>
            {
                var stream = peer.GetStream();
                var firstResponse = client.SendAndReceiveAscii(Request);
                await ReadRequest(stream);
                var replies = new byte[] { 0x2F, 0x41, 0x0D, 0x2F, 0x42, 0x0D };
                await stream.WriteAsync(replies, 0, replies.Length);

                CollectionAssert.AreEqual(new byte[] { 0x2F, 0x41, 0x0D }, await firstResponse);

                var secondResponse = client.SendAndReceiveAscii(Request);
                await ReadRequest(stream);
                CollectionAssert.AreEqual(new byte[] { 0x2F, 0x42, 0x0D }, await secondResponse);
            });
        }

        [DataTestMethod]
        [DataRow(13)] // Length of the payload only (Vision); 0x0D is CR, which the old scan stopped at.
        [DataRow(19)] // Length of the whole frame including the header (e.g. Samba).
        [Timeout(TestTimeout)]
        public Task FramedAsciiResponseIsReadToCarriageReturnAfterTheHeader(int lengthField)
        {
            return WithLoopbackConnection(async (client, peer, cancellation) =>
            {
                var payload = System.Text.Encoding.ASCII.GetBytes("/A00RC123456\r");
                Assert.AreEqual(13, payload.Length);
                var framed = new byte[6 + 13];
                framed[0] = 0x01; framed[2] = 0x65; framed[4] = (byte)lengthField;
                Array.Copy(payload, 0, framed, 6, 13);
                var next = new byte[] { 0x01, 0x00, 0x65, 0x00, 0x02, 0x00, 0x2F, 0x0D };

                var stream = peer.GetStream();
                var first = client.SendAndReceiveAscii(Request);
                await ReadRequest(stream);
                await stream.WriteAsync(framed, 0, 4);
                await Task.Delay(25);
                await stream.WriteAsync(framed, 4, framed.Length - 4);
                CollectionAssert.AreEqual(framed, await first);

                var second = client.SendAndReceiveAscii(Request);
                await ReadRequest(stream);
                await stream.WriteAsync(next, 0, next.Length);
                CollectionAssert.AreEqual(next, await second);
            });
        }

        [TestMethod]
        [Timeout(TestTimeout)]
        public Task UnframedAsciiResponseWithoutCarriageReturnIsRejectedAtMaxLength()
        {
            return WithLoopbackConnection(async (client, peer, cancellation) =>
            {
                var response = client.SendAndReceiveAscii(Request);
                var stream = peer.GetStream();
                await ReadRequest(stream);
                var junk = new byte[2048];
                for (int i = 0; i < junk.Length; i++) junk[i] = 0x2F;
                await stream.WriteAsync(junk, 0, junk.Length);

                await Assert.ThrowsExceptionAsync<InvalidDataException>(() => response);
                Assert.IsTrue(client.IsFaulted);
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
                await stream.WriteAsync(new byte[] { 0x2F, 0x41 }, 0, 2);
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

        [DataTestMethod]
        [DataRow(false)]
        [DataRow(true)]
        [Timeout(TestTimeout)]
        public Task ClientRefusesRequestsAfterATimeoutSoALateReplyIsNeverMisread(bool ascii)
        {
            return WithLoopbackConnection(async (client, peer, cancellation) =>
            {
                client.CommunicationTimeout = 300;
                var stream = peer.GetStream();
                var first = ascii ? client.SendAndReceiveAscii(Request) : client.SendAndReceive(Request);
                await ReadRequest(stream);
                await AssertCanceled(first);
                Assert.IsTrue(client.IsFaulted);

                // The late reply to the first request arrives after the timeout.
                var lateReply = ascii ? new byte[] { 0x41, 0x0D } : new byte[] { 1, 0, 0x66, 0, 0, 0 };
                await stream.WriteAsync(lateReply, 0, lateReply.Length);

                await Assert.ThrowsExceptionAsync<InvalidOperationException>(
                    () => ascii ? client.SendAndReceiveAscii(Request) : client.SendAndReceive(Request));
            });
        }

        [TestMethod]
        [Timeout(TestTimeout)]
        public async Task AssigningANewTcpClientRecoversAFaultedClient()
        {
            // Mirrors AbstractPlc.RetryConnectionAsync: the same PcomTcpClient is reused and only
            // the TcpClient is replaced after a failure.
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var port = ((IPEndPoint)listener.LocalEndpoint).Port;
                using var cancellation = new CancellationTokenSource();
                using var client = new PcomTcpClient(cancellation, new FileLogger(new FileLoggerSettings())) { CommunicationTimeout = 300 };

                await client.TcpClient.ConnectAsync(IPAddress.Loopback, port);
                using (var stalledPeer = await listener.AcceptTcpClientAsync())
                {
                    var stalled = client.SendAndReceive(Request);
                    await ReadRequest(stalledPeer.GetStream());
                    await AssertCanceled(stalled);
                }
                Assert.IsTrue(client.IsFaulted);

                client.TcpClient.Dispose();
                client.TcpClient = new TcpClient();
                Assert.IsFalse(client.IsFaulted);

                await client.TcpClient.ConnectAsync(IPAddress.Loopback, port);
                using var peer = await listener.AcceptTcpClientAsync();
                var response = client.SendAndReceive(Request);
                var stream = peer.GetStream();
                await ReadRequest(stream);
                var reply = BinaryFrame(0);
                await stream.WriteAsync(reply, 0, reply.Length);
                CollectionAssert.AreEqual(reply, await response);
            }
            finally
            {
                listener.Stop();
            }
        }

        [TestMethod]
        [Timeout(TestTimeout)]
        public async Task ConnectAsyncConnectsWithinTimeout()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                using var cancellation = new CancellationTokenSource();
                using var client = new PcomTcpClient(cancellation, new FileLogger(new FileLoggerSettings()));
                await client.ConnectAsync("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port);
                Assert.IsTrue(client.TcpClient.Connected);
            }
            finally
            {
                listener.Stop();
            }
        }

        [TestMethod]
        [Timeout(TestTimeout)]
        public async Task ConnectAsyncGivesUpAndReplacesTheSocketWhenTheHostDoesNotAnswer()
        {
            using var cancellation = new CancellationTokenSource();
            using var client = new PcomTcpClient(cancellation, new FileLogger(new FileLoggerSettings())) { ConnectTimeout = 500 };
            var attempted = client.TcpClient;

            // 10.255.255.1 is non-routable: SYNs are dropped, so the OS would otherwise wait ~21 s.
            // Some networks reject it immediately instead; either way the call must fail quickly.
            var connect = client.ConnectAsync("10.255.255.1", 20258);
            var completed = await Task.WhenAny(connect, Task.Delay(3000));
            Assert.AreSame(connect, completed, "ConnectAsync did not honor ConnectTimeout.");
            await Assert.ThrowsExceptionAsync<Exception>(async () =>
            {
                try { await connect; }
                catch (Exception ex) when (ex is TimeoutException || ex is SocketException) { throw new Exception(ex.Message, ex); }
            });
            Assert.AreNotSame(attempted, client.TcpClient);
            Assert.IsFalse(client.TcpClient.Connected);
        }

        [TestMethod]
        [Timeout(TestTimeout)]
        public Task ClientIsFaultedWhenPeerClosesMidResponse()
        {
            return WithLoopbackConnection(async (client, peer, cancellation) =>
            {
                var response = client.SendAndReceive(Request);
                await ReadRequest(peer.GetStream());
                peer.Client.Shutdown(SocketShutdown.Send);

                await Assert.ThrowsExceptionAsync<EndOfStreamException>(() => response);
                Assert.IsTrue(client.IsFaulted);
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

        /// <summary>A binary PCOM response with <paramref name="dataLength"/> bytes of data.</summary>
        private static byte[] BinaryFrame(int dataLength, bool lengthIncludesHeader = false)
        {
            var frame = new byte[6 + 24 + dataLength + 3];
            int ethernetLength = lengthIncludesHeader ? frame.Length : frame.Length - 6;
            frame[0] = 0x01; frame[2] = 0x66; frame[3] = 0x01;
            frame[4] = (byte)ethernetLength; frame[5] = (byte)(ethernetLength >> 8);
            System.Text.Encoding.ASCII.GetBytes("/_OPLC").CopyTo(frame, 6);
            frame[6 + 20] = (byte)dataLength; frame[6 + 21] = (byte)(dataLength >> 8);
            for (int i = 6 + 24; i < frame.Length - 3; i++)
                frame[i] = (byte)(i % 251);
            frame[frame.Length - 1] = 0x5C;
            return frame;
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
