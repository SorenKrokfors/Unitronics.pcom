namespace Unitronics.PCOM.Security
{
    public sealed class UnitronicsPasswordEncryption : IPcomPasswordEncryption
    {
        public byte[] Encrypt(byte[] publicKey, string password) =>
            new global::Unitronics.ComDriver.Security.Encryption().Encrypt(publicKey, password);
    }
}
