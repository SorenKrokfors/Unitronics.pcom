using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace Unitronics.PCOM.Security
{
    public sealed class PcomAuthenticator
    {
        private readonly Func<byte[], Task<byte[]>> exchange;
        private readonly IPcomPasswordEncryption encryption;
        private ushort transaction;

        public PcomAuthenticator(Func<byte[], Task<byte[]>> exchange, IPcomPasswordEncryption encryption)
        {
            this.exchange = exchange ?? throw new ArgumentNullException(nameof(exchange));
            this.encryption = encryption ?? throw new ArgumentNullException(nameof(encryption));
        }

        // Call exclusively on a newly connected socket, before normal polling.
        public async Task AuthenticateAsync(string password)
        {
            const string body = "00GS013301";
            var ascii = Encoding.ASCII.GetBytes("/" + body + AsciiSum(Encoding.ASCII.GetBytes(body), 0, body.Length).ToString("X2") + "\r");
            var reply = await ExchangeAsync(101, ascii).ConfigureAwait(false);
            string text = Encoding.ASCII.GetString(reply);
            // The reply is "/A" + "00GS" + status('0'/'1') + 2-hex checksum + CR. The checksum covers the
            // bytes after the "/A" acknowledgement, i.e. "00GS" + status (reply[2]..reply[6]).
            if (text.Length != 10 || !text.StartsWith("/A00GS", StringComparison.Ordinal) || text[9] != '\r' ||
                !string.Equals(text.Substring(7, 2), AsciiSum(reply, 2, 5).ToString("X2"), StringComparison.OrdinalIgnoreCase) ||
                (text[6] != '0' && text[6] != '1'))
                throw new InvalidDataException("Invalid SB307 response.");
            if (text[6] == '0') return;
            if (!RequiresPassword(await CommandAsync(0x3A).ConfigureAwait(false))) return;
            if (string.IsNullOrEmpty(password)) throw new UnauthorizedAccessException("PLC requires a password.");
            if (password.Length < 8 || password.Length > 16) throw new ArgumentException("Password must contain 8–16 characters.", nameof(password));
            foreach (char c in password) if (c > 127) throw new ArgumentException("Password must be ASCII.", nameof(password));
            var key = await CommandAsync(0x38).ConfigureAwait(false);
            if (key.Length != 24) throw new InvalidDataException("Invalid PLC public key length.");
            var encrypted = encryption.Encrypt(key, password);
            await CommandAsync(0x39, encrypted).ConfigureAwait(false);
            if (RequiresPassword(await CommandAsync(0x3A).ConfigureAwait(false)))
                throw new UnauthorizedAccessException("PLC authentication failed.");
        }

        private static bool RequiresPassword(byte[] data)
        {
            if ((data.Length != 1 && data.Length != 16) || data[0] > 1) throw new InvalidDataException("Invalid channel status.");
            return data[0] == 1;
        }

        private async Task<byte[]> CommandAsync(byte command, byte[] data = null)
        {
            data = data ?? Array.Empty<byte>();
            var packet = new byte[27 + data.Length];
            Encoding.ASCII.GetBytes("/_OPLC").CopyTo(packet, 0);
            packet[7] = 0xFE; packet[8] = 1; packet[12] = command;
            Put16(packet, 20, data.Length);
            Put16(packet, 22, Checksum(packet, 0, 22));
            data.CopyTo(packet, 24);
            Put16(packet, 24 + data.Length, Checksum(data, 0, data.Length));
            packet[packet.Length - 1] = 0x5C;
            var reply = await ExchangeAsync(102, packet).ConfigureAwait(false);
            if (reply.Length < 27 || Encoding.ASCII.GetString(reply, 0, 6) != "/_OPLC" || reply[6] != 0xFE || reply[7] != 0 || reply[reply.Length - 1] != 0x5C)
                throw new InvalidDataException("Invalid binary response.");
            int length = Get16(reply, 20);
            if (reply.Length != length + 27 || Get16(reply, 22) != Checksum(reply, 0, 22) || Get16(reply, 24 + length) != Checksum(reply, 24, length))
                throw new InvalidDataException("Invalid binary length or checksum.");
            if (reply[12] == 0xFF) throw new IOException("PLC error: " + reply[13]);
            if (reply[12] != command + 128) throw new InvalidDataException("Unexpected binary command.");
            var result = new byte[length]; Array.Copy(reply, 24, result, 0, length); return result;
        }

        private async Task<byte[]> ExchangeAsync(byte protocol, byte[] payload)
        {
            var request = new byte[6 + payload.Length];
            Put16(request, 0, unchecked(++transaction)); request[2] = protocol;
            Put16(request, 4, payload.Length); payload.CopyTo(request, 6);
            var response = await exchange(request).ConfigureAwait(false);
            // Some PLCs (e.g. Samba) count the Ethernet header in the length field, others do not.
            if (response == null || response.Length < 6 || (Get16(response, 4) != response.Length - 6 && Get16(response, 4) != response.Length))
                throw new InvalidDataException("Invalid Ethernet frame.");
            for (int i = 0; i < 4; i++) if (response[i] != request[i]) throw new InvalidDataException("Unexpected Ethernet response identifier.");
            var result = new byte[response.Length - 6]; Array.Copy(response, 6, result, 0, result.Length); return result;
        }
        private static int Get16(byte[] b, int i) => b[i] | (b[i+1] << 8);
        private static void Put16(byte[] b, int i, int n) { b[i] = (byte)n; b[i+1] = (byte)(n >> 8); }
        private static int AsciiSum(byte[] b, int offset, int count) { int sum = 0; for (int i = 0; i < count; i++) sum += b[offset+i]; return sum & 255; }
        private static int Checksum(byte[] b, int offset, int count) { int sum = 0; for (int i = 0; i < count; i++) sum += b[offset+i]; return (-sum) & 65535; }
    }
}
