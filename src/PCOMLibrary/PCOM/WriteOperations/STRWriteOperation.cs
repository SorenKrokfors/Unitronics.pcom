using System;
using System.IO;
using System.Linq;
using System.Text;

namespace Unitronics.PCOM.WriteOperations
{
    public class STRWriteOperation : WriteOperation<string>
    {
        public STRWriteOperation(ushort startAddress, byte numberOfOperands)
        {
            OperationType = OperationType.XI;
            NumberOfBytes = 2;
            StartAddress = startAddress;
            NumberOfOperands = numberOfOperands;
        }

        /// <summary>
        /// Writes the string into <see cref="AbstractOperation.NumberOfOperands"/> XI registers, two
        /// characters each. A shorter string is padded with zero bytes so that every register the
        /// header announces is sent (and stale characters in the PLC are cleared).
        /// </summary>
        public override byte[] GetMessage()
        {
            using (var data = new MemoryStream())
            {
                FillHeader(data);
                var strBytes = new byte[NumberOfBytes * NumberOfOperands];
                Encoding.ASCII.GetBytes(Values.First(), 0, Values.First().Length, strBytes, 0);
                data.Write(strBytes, 0, strBytes.Length);
                return data.ToArray();
            }
        }

        public override void AddValue(string value)
        {
            if (value.Length > NumberOfBytes * NumberOfOperands) throw new ArgumentException("String too long");
            Values.Add(value);
        }
    }
}