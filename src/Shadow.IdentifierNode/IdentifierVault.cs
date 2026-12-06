using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Shadow.IdentifierNode;

/// <summary>
/// AES-256-GCM file for the identifier database.
/// The passphrase is stretched with PBKDF2-SHA256 and is never written down.
/// The file stores the salt, the nonce, and the tag beside the ciphertext.
/// </summary>
public static class IdentifierVault
{
    public const int Iterations = 200_000;
    private const byte Version = 1;

    public static byte[] Seal(byte[] plaintext, string passphrase)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var key = Derive(passphrase, salt, Iterations);
        var cipher = new byte[plaintext.Length];
        var tag = new byte[16];
        try
        {
            using var aes = new AesGcm(key, tag.Length);
            aes.Encrypt(nonce, plaintext, cipher, tag);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        using var output = new MemoryStream();
        output.Write("SDID"u8);
        output.WriteByte(Version);
        Span<byte> iterations = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(iterations, Iterations);
        output.Write(iterations);
        output.Write(salt);
        output.Write(nonce);
        output.Write(tag);
        output.Write(cipher);
        return output.ToArray();
    }

    public static byte[] Open(byte[] file, string passphrase)
    {
        if (file.Length < 53 || Encoding.ASCII.GetString(file, 0, 4) != "SDID")
            throw new CryptographicException("This file is not a Shadow identifier node.");
        if (file[4] != Version)
            throw new CryptographicException("This identifier node uses an unsupported version.");

        int iterations = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(5, 4));
        if (iterations is < 100_000 or > 5_000_000)
            throw new CryptographicException("This identifier node key setup is not valid.");

        var salt = file.AsSpan(9, 16).ToArray();
        var nonce = file.AsSpan(25, 12).ToArray();
        var tag = file.AsSpan(37, 16).ToArray();
        var cipher = file.AsSpan(53).ToArray();
        var key = Derive(passphrase, salt, iterations);
        var plain = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(key, tag.Length);
            aes.Decrypt(nonce, cipher, tag, plain);
            return plain;
        }
        catch (AuthenticationTagMismatchException)
        {
            throw new CryptographicException("The passphrase does not open this identifier node.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static byte[] Derive(string passphrase, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, iterations, HashAlgorithmName.SHA256, 32);
}
