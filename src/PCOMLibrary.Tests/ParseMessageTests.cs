using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Unitronics.PCOM;
using Unitronics.PCOM.ReadOperations;

namespace PCOMLibrary.Tests
{
    [TestClass]
    public class ParseMessageTests
    {
        // Captured from a Samba PLC: SI103, SB168, SI145 and SDW38 read in one message.
        // Its Ethernet length field (0x3F) counts the whole frame, header included.
        private const string SambaResponse =
            "01 00 66 01 3F 00 2F 5F 4F 50 4C 43 FE 00 01 00 00 00 D0 00 00 00 00 00 00 00 1E 00 57 FC " +
            "00 00 04 00 04 01 67 00 58 02 02 01 A8 00 01 00 04 01 91 00 14 00 24 01 26 00 00 00 00 00 " +
            "95 FD 5C";

        [TestMethod]
        public void ParsesSystemIntegerBitAndDoubleWordOperands()
        {
            var si103 = new SIReadOperation(103, 1);
            var sb168 = new SBReadOperation(168, 1);
            var si145 = new SIReadOperation(145, 1);
            var sdw38 = new SDWReadOperation(38, 1);
            var message = new CommunicationMessage();
            message.AddOperation(si103);
            message.AddOperation(sb168);
            message.AddOperation(si145);
            message.AddOperation(sdw38);

            message.ParseMessage(FromHex(SambaResponse));

            Assert.AreEqual(600, si103.GetValue(0));
            Assert.IsTrue(sb168.GetValue(0));
            Assert.AreEqual(20, si145.GetValue(0));
            Assert.AreEqual(0, sdw38.GetValue(0));
        }

        [TestMethod]
        public void UnrequestedSdwOperandIsCreatedWithTheRightType()
        {
            var message = new CommunicationMessage();
            message.ParseMessage(FromHex(SambaResponse));
            Assert.AreEqual(4, message.CountReadOperations());
        }

        // Captured from the same Samba PLC: three operands each of every type except SF, starting at 0.
        private const string AllTypesResponse =
            "010066011F012F5F4F504C43FE0001000000D000000000000000FE0077FB0000150001030000000000000203000000010000030300000000000000000403000001000100000005030000000000000000000000000000060300000000000000000000000000000703000019C09A9959C09A990000000009030000000000000A030000000000000B030000000000000C0300000000000010030000000000000000000000000000240300000A4E010058210000D3C30B00400300000100000041030000000000000000420300000000000000000000000000004303000000000000000000000000000080030000C8000000000000000000000081030000C80000000F0000000000000090030000000000000000910300000000000000009CF35C";

        [TestMethod]
        public void ParsesEveryOperandType()
        {
            var mb = new MBReadOperation(0, 3); var sb = new SBReadOperation(0, 3);
            var mi = new MIReadOperation(0, 3); var si = new SIReadOperation(0, 3);
            var ml = new MLReadOperation(0, 3); var sl = new SLReadOperation(0, 3);
            var mf = new MFReadOperation(0, 3);
            var input = new InputReadOperation(0, 3); var output = new OutputReadOperation(0, 3);
            var trb = new TRBReadOperation(0, 3); var crb = new CRBReadOperation(0, 3);
            var dw = new DWReadOperation(0, 3); var sdw = new SDWReadOperation(0, 3);
            var xb = new XBReadOperation(0, 3); var xi = new XIReadOperation(0, 3);
            var xl = new XLReadOperation(0, 3); var xdw = new XDWReadOperation(0, 3);
            var tp = new TPReadOperation(0, 3); var tc = new TCReadOperation(0, 3);
            var cp = new CPReadOperation(0, 3); var cc = new CCReadOperation(0, 3);
            var message = new CommunicationMessage();
            foreach (var operation in new AbstractOperation[] { mb, sb, mi, si, ml, sl, mf, input, output, trb, crb, dw, sdw, xb, xi, xl, xdw, tp, tc, cp, cc })
                message.AddOperation(operation);

            message.ParseMessage(FromHex(AllTypesResponse));

            CollectionAssert.AreEqual(new[] { false, false, false }, mb.GetValues().ToArray());
            CollectionAssert.AreEqual(new[] { false, true, false }, sb.GetValues().ToArray());
            CollectionAssert.AreEqual(new short[] { 0, 0, 0 }, mi.GetValues().ToArray());
            CollectionAssert.AreEqual(new short[] { 1, 1, 0 }, si.GetValues().ToArray());
            CollectionAssert.AreEqual(new[] { 0, 0, 0 }, ml.GetValues().ToArray());
            CollectionAssert.AreEqual(new[] { 0, 0, 0 }, sl.GetValues().ToArray());
            // MF0 is 19 C0 9A 99: 0xC019999A (-2.4) with the high word first, each word little-endian.
            CollectionAssert.AreEqual(new[] { -2.4f, -3.4f, 0f }, mf.GetValues().ToArray());
            CollectionAssert.AreEqual(new[] { false, false, false }, input.GetValues().ToArray());
            CollectionAssert.AreEqual(new[] { false, false, false }, output.GetValues().ToArray());
            CollectionAssert.AreEqual(new[] { false, false, false }, trb.GetValues().ToArray());
            CollectionAssert.AreEqual(new[] { false, false, false }, crb.GetValues().ToArray());
            CollectionAssert.AreEqual(new[] { 0, 0, 0 }, dw.GetValues().ToArray());
            CollectionAssert.AreEqual(new[] { 85514, 8536, 771027 }, sdw.GetValues().ToArray());
            CollectionAssert.AreEqual(new[] { true, false, false }, xb.GetValues().ToArray());
            CollectionAssert.AreEqual(new short[] { 0, 0, 0 }, xi.GetValues().ToArray());
            CollectionAssert.AreEqual(new[] { 0, 0, 0 }, xl.GetValues().ToArray());
            CollectionAssert.AreEqual(new[] { 0, 0, 0 }, xdw.GetValues().ToArray());
            CollectionAssert.AreEqual(new[] { 200, 0, 0 }, tp.GetValues().ToArray());
            CollectionAssert.AreEqual(new[] { 200, 15, 0 }, tc.GetValues().ToArray());
            CollectionAssert.AreEqual(new short[] { 0, 0, 0 }, cp.GetValues().ToArray());
            CollectionAssert.AreEqual(new short[] { 0, 0, 0 }, cc.GetValues().ToArray());
        }

        private static byte[] FromHex(string hex)
        {
            hex = hex.Replace(" ", "");
            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return bytes;
        }
    }
}
