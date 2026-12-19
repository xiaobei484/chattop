using System.Security.Cryptography;
using System.Text;

namespace ChatTop.Client.Services;

/// <summary>
/// 云端备份用的本地加密：密码 + 用户 ID 派生密钥（PBKDF2-SHA256），再用 AES-256-GCM 加密整段会话。
/// 服务端只拿到 Base64 密文，没有密码就无法还原。
/// 密文格式：版本号(1) + IV(12) + Tag(16) + 密文。
/// </summary>
public static class BlobCrypto
{
    private const int Iterations = 600_000;
    private const int IvSize = 12;
    private const int TagSize = 16;
    private const byte Version = 1;

    /// <summary>派生 32 字节密钥。盐固定绑定用户 ID，换设备输同一个密码能得到同一把钥匙。</summary>
    public static byte[] DeriveKey(string password, string userId)
    {
        var salt = Encoding.UTF8.GetBytes("chattop-sync-v1|" + userId);
        return Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password), salt, Iterations, HashAlgorithmName.SHA256, 32);
    }

    public static string Encrypt(byte[] key, string plain)
    {
        var data = Encoding.UTF8.GetBytes(plain);
        var iv = RandomNumberGenerator.GetBytes(IvSize);
        var cipher = new byte[data.Length];
        var tag = new byte[TagSize];

        using (var aes = new AesGcm(key, TagSize))
            aes.Encrypt(iv, data, cipher, tag);

        var buffer = new byte[1 + IvSize + TagSize + cipher.Length];
        buffer[0] = Version;
        Buffer.BlockCopy(iv, 0, buffer, 1, IvSize);
        Buffer.BlockCopy(tag, 0, buffer, 1 + IvSize, TagSize);
        Buffer.BlockCopy(cipher, 0, buffer, 1 + IvSize + TagSize, cipher.Length);
        return Convert.ToBase64String(buffer);
    }

    /// <summary>解密失败（换了密码、数据损坏）返回 null，调用方跳过即可，不能覆盖本地记录。</summary>
    public static string? TryDecrypt(byte[] key, string base64)
    {
        try
        {
            var buffer = Convert.FromBase64String(base64);
            if (buffer.Length <= 1 + IvSize + TagSize || buffer[0] != Version) return null;

            var iv = buffer.AsSpan(1, IvSize).ToArray();
            var tag = buffer.AsSpan(1 + IvSize, TagSize).ToArray();
            var cipher = buffer.AsSpan(1 + IvSize + TagSize).ToArray();
            var plain = new byte[cipher.Length];

            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(iv, cipher, tag, plain);
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            return null;
        }
    }
}
