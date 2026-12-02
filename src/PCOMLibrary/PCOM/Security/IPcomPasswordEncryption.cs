namespace Unitronics.PCOM.Security
{
    public interface IPcomPasswordEncryption
    {
        byte[] Encrypt(byte[] publicKey, string password);
    }
}
