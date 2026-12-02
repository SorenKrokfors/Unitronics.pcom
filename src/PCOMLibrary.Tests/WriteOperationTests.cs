using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Unitronics.PCOM;
using Unitronics.PCOM.ReadOperations;
using Unitronics.PCOM.WriteOperations;

namespace PCOMLibrary.Tests
{
    [TestClass]
    public class WriteOperationTests
    {
        // Each operation message is: type, count, start address (LE), then the values.

        [TestMethod]
        public void MfIsWrittenInTheSameFormatThePlcReadsItIn()
        {
            // A Samba PLC returned MF0 = -2.4 and MF1 = -3.4 as 19 C0 9A 99 59 C0 9A 99.
            var mf = new MFWriteOperation(0, 2);
            mf.AddValue(-2.4f);
            mf.AddValue(-3.4f);
            CollectionAssert.AreEqual(
                new byte[] { 7, 2, 0, 0, 0x19, 0xC0, 0x9A, 0x99, 0x59, 0xC0, 0x9A, 0x99 }, mf.GetMessage());
        }

        [TestMethod]
        public void SfUsesTheSameFloatFormatAsMf()
        {
            var sf = new SFWriteOperation(5, 1);
            sf.AddValue(-2.4f);
            CollectionAssert.AreEqual(new byte[] { 8, 1, 5, 0, 0x19, 0xC0, 0x9A, 0x99 }, sf.GetMessage());
        }

        [TestMethod]
        public void TimerValuesAreFourBytes()
        {
            // TP0 = 200 (2 s in 10 ms units) was read back as C8 00 00 00.
            var tp = new TPWriteOperation(0, 1);
            tp.AddValue(200);
            var tc = new TCWriteOperation(1, 1);
            tc.AddValue(100000);
            CollectionAssert.AreEqual(new byte[] { 128, 1, 0, 0, 0xC8, 0, 0, 0 }, tp.GetMessage());
            CollectionAssert.AreEqual(new byte[] { 129, 1, 1, 0, 0xA0, 0x86, 0x01, 0 }, tc.GetMessage());
            Assert.AreEqual(4, tp.NumberOfBytes);
            Assert.AreEqual(4, tc.NumberOfBytes);
        }

        [TestMethod]
        public void ShortStringIsPaddedToEveryRegister()
        {
            var str = new STRWriteOperation(20, 4);
            str.AddValue("ABC");
            CollectionAssert.AreEqual(
                new byte[] { 65, 4, 20, 0, 0x41, 0x42, 0x43, 0, 0, 0, 0, 0 }, str.GetMessage());
        }

        [TestMethod]
        public void MessageWithStringAndXiOperationsIsUnchanged()
        {
            // The request HellensPLC's OperationWriteXi test expects; a full-length string needs no padding.
            var request = new CommunicationMessage();
            var xiWrite = new XIWriteOperation(1, 8);
            for (short i = 0; i < 8; i++) xiWrite.AddValue(i);
            var xbWrite = new XBWriteOperation(40, 1);
            xbWrite.AddValue(true);
            var strWrite = new STRWriteOperation(20, 8);
            strWrite.AddValue("1234567890123456");
            request.AddOperation(xbWrite);
            request.AddOperation(strWrite);
            request.AddOperation(new STRReadOperation(10, 8));
            request.AddOperation(xiWrite);
            request.AddOperation(new XIReadOperation(1, 2));

            var expected = new byte[]
            {
                0x01, 0x00, 0x66, 0x01, 0x55, 0x00, 0x2F, 0x5F, 0x4F, 0x50, 0x4C, 0x43, 0x00, 0xFE, 0x01, 0x00, 0x00, 0x00, 0x50, 0x00,
                0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x3A, 0x00, 0xBB, 0xFC, 0x02, 0x00, 0x03, 0x00, 0x41, 0x08, 0x0A, 0x00, 0x41, 0x02,
                0x01, 0x00, 0x40, 0x01, 0x28, 0x00, 0x01, 0x00, 0x41, 0x08, 0x14, 0x00, 0x31, 0x32, 0x33, 0x34, 0x35, 0x36, 0x37, 0x38,
                0x39, 0x30, 0x31, 0x32, 0x33, 0x34, 0x35, 0x36, 0x41, 0x08, 0x01, 0x00, 0x00, 0x00, 0x01, 0x00, 0x02, 0x00, 0x03, 0x00,
                0x04, 0x00, 0x05, 0x00, 0x06, 0x00, 0x07, 0x00, 0xF5, 0xFA, 0x5C
            };
            CollectionAssert.AreEqual(expected, request.GetMessage());
        }

        [TestMethod]
        public void StringAndXiReadsOfTheSameAddressGetTheirOwnValues()
        {
            var str = new STRReadOperation(10, 2);
            var xi = new XIReadOperation(10, 1);
            var message = new CommunicationMessage();
            message.AddOperation(str);
            message.AddOperation(xi);

            // Two XI blocks at address 10: "ABCD" for the string, then 7 for the integer.
            var details = new byte[] { 0, 0, 2, 0, 65, 2, 10, 0, 0x41, 0x42, 0x43, 0x44, 65, 1, 10, 0, 7, 0 };
            message.ParseMessage(Response(details));

            CollectionAssert.AreEqual(new byte[] { 0x41, 0x42, 0x43, 0x44 }, str.GetValues().ToArray());
            CollectionAssert.AreEqual(new short[] { 7 }, xi.GetValues().ToArray());
        }

        /// <summary>A binary response frame around <paramref name="details"/>, with valid checksums.</summary>
        private static byte[] Response(byte[] details)
        {
            var frame = new byte[6 + 24 + details.Length + 3];
            int length = frame.Length - 6;
            frame[0] = 1; frame[2] = 0x66; frame[3] = 1; frame[4] = (byte)length; frame[5] = (byte)(length >> 8);
            System.Text.Encoding.ASCII.GetBytes("/_OPLC").CopyTo(frame, 6);
            frame[6 + 7] = 0xFE; frame[6 + 8] = 1; frame[6 + 12] = 0xD0;
            frame[6 + 20] = (byte)details.Length;
            details.CopyTo(frame, 30);
            int sum = details.Sum(b => b);
            var checksum = (ushort)(~(sum % 0x10000) + 1);
            frame[frame.Length - 3] = (byte)checksum;
            frame[frame.Length - 2] = (byte)(checksum >> 8);
            frame[frame.Length - 1] = 0x5C;
            return frame;
        }
    }
}
