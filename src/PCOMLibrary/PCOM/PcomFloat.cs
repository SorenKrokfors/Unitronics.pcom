using System;

namespace Unitronics.PCOM
{
    /// <summary>
    /// Unitronics floats (MF, SF) are IEEE 754 singles sent with the high 16-bit word first,
    /// each word little-endian: -2.4f (0xC019999A) is sent as 19 C0 9A 99.
    /// </summary>
    internal static class PcomFloat
    {
        public static float Read(byte[] data, int offset)
        {
            var bytes = new[] { data[offset + 2], data[offset + 3], data[offset], data[offset + 1] };
            return BitConverter.ToSingle(bytes, 0);
        }

        public static byte[] GetBytes(float value)
        {
            var bytes = BitConverter.GetBytes(value);
            return new[] { bytes[2], bytes[3], bytes[0], bytes[1] };
        }
    }
}
