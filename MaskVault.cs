using System.Security.Cryptography;

namespace KinakoShell;

internal record SealedMasks(byte[] Salt, byte[] Nonce, byte[] Body, byte[] Tag);

internal static class MaskVault
{
    static readonly byte[] Context = "KinakoShell masks v1"u8.ToArray();
    public static byte[] Derive(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, 600000, HashAlgorithmName.SHA256, 32);

    public static SealedMasks Seal(byte[] key, byte[] salt, byte[] data)
    {
        var blob = new SealedMasks(salt, RandomNumberGenerator.GetBytes(12), new byte[data.Length], new byte[16]);
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(blob.Nonce, data, blob.Body, blob.Tag, Context);
        return blob;
    }

    public static byte[] Open(byte[] key, SealedMasks blob)
    {
        using var aes = new AesGcm(key, 16);
        byte[] data = new byte[blob.Body.Length];
        aes.Decrypt(blob.Nonce, blob.Body, blob.Tag, data, Context);
        return data;
    }
}
