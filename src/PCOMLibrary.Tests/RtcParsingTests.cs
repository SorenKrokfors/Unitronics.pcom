using System;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Unitronics.PCOM;

namespace PCOMLibrary.Tests
{
    [TestClass]
    public class RtcParsingTests
    {
        // 2026-12-01 13:45:07, day of week 03. Checksum bytes are not validated by the parser.
        private const string Response = "/A00RC07451303011226XX\r";
        private static readonly DateTime Expected = new DateTime(2026, 12, 1, 13, 45, 7);

        [TestMethod]
        public void ParsesResponseWithoutEthernetHeader()
        {
            Assert.IsTrue(CommunicationMessage.TryGetRtc(Encoding.ASCII.GetBytes(Response), out var clock));
            Assert.AreEqual(Expected, clock);
        }

        [TestMethod]
        public void ParsesResponseWithEthernetHeader()
        {
            var payload = Encoding.ASCII.GetBytes(Response);
            var header = new byte[] { 0x01, 0x00, 0x65, 0x00, (byte)payload.Length, 0x00 };
            var message = header.Concat(payload).ToArray();

            Assert.IsTrue(CommunicationMessage.TryGetRtc(message, out var clock));
            Assert.AreEqual(Expected, clock);
            Assert.AreEqual(Expected, new CommunicationMessage().GetRtc(message));
        }

        [DataTestMethod]
        [DataRow("/A00RE07451303011226XX\r")] // wrong command
        [DataRow("/A00RC07451303321226XX\r")] // day 32
        [DataRow("/A00RC0745\r")]             // truncated
        [DataRow("")]
        public void RejectsInvalidResponses(string response)
        {
            Assert.IsFalse(CommunicationMessage.TryGetRtc(Encoding.ASCII.GetBytes(response), out _));
        }
    }
}
