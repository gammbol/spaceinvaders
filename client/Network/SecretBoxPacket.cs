using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace SpaceInvadersClient.Network;

// Формат v2: raw id(8) + nonce(24) + MAC(16) и шифротекст.
// Криптографию выполняет официальная native-библиотека libsodium, не самописный алгоритм.
public static class SecretBoxPacket
{
    public const int IdBytes = 8, NonceBytes = 24, MacBytes = 16, KeyBytes = 32;
    public const int Overhead = IdBytes + NonceBytes + MacBytes, MaxPacket = 1200;
    private static readonly Lazy<bool> initialized = new(() =>
        sodium_init() >= 0 ? true : throw new InvalidOperationException("Не удалось инициализировать libsodium."));

    [DllImport("libsodium", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sodium_init();
    [DllImport("libsodium", CallingConvention = CallingConvention.Cdecl)]
    private static extern int crypto_secretbox_easy([Out] byte[] c, byte[] m, ulong mlen, byte[] n, byte[] k);
    [DllImport("libsodium", CallingConvention = CallingConvention.Cdecl)]
    private static extern int crypto_secretbox_open_easy([Out] byte[] m, byte[] c, ulong clen, byte[] n, byte[] k);

    public static byte[] Encrypt(byte[] id, byte[] key, byte[] plaintext)
    {
        if (id.Length != IdBytes || key.Length != KeyBytes || plaintext.Length + Overhead > MaxPacket)
            throw new ArgumentException("Некорректные размеры UDP-пакета.");
        _ = initialized.Value;
        byte[] nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        byte[] encrypted = new byte[MacBytes + plaintext.Length];
        if (crypto_secretbox_easy(encrypted, plaintext, (ulong)plaintext.Length, nonce, key) != 0)
            throw new CryptographicException("Ошибка шифрования UDP.");
        byte[] packet = new byte[Overhead + plaintext.Length];
        id.CopyTo(packet, 0);
        nonce.CopyTo(packet, IdBytes);
        encrypted.CopyTo(packet, IdBytes + NonceBytes);
        return packet;
    }

    public static bool TryDecrypt(ReadOnlySpan<byte> packet, byte[] id, byte[] key, out byte[] plaintext)
    {
        plaintext = Array.Empty<byte>();
        if (packet.Length < Overhead || packet.Length > MaxPacket || id.Length != IdBytes ||
            key.Length != KeyBytes || !CryptographicOperations.FixedTimeEquals(packet[..IdBytes], id)) return false;
        _ = initialized.Value;
        byte[] nonce = packet.Slice(IdBytes, NonceBytes).ToArray();
        byte[] cipher = packet[(IdBytes + NonceBytes)..].ToArray();
        byte[] clear = new byte[cipher.Length - MacBytes];
        if (crypto_secretbox_open_easy(clear, cipher, (ulong)cipher.Length, nonce, key) != 0)
        {
            CryptographicOperations.ZeroMemory(clear);
            return false;
        }
        plaintext = clear;
        return true;
    }
}
