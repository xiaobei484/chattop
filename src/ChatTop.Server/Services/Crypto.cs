using System.Security.Cryptography;
using System.Text;

namespace ChatTop.Server.Services;

public static class Crypto
{
    private const int Iterations = 120_000;

    public static (string Hash, string Salt) HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Derive(password, salt);
        return (B64(hash), B64(salt));
    }

    public static bool VerifyPassword(string password, string hash, string salt)
    {
        try
        {
            return FixedEquals(B64(Derive(password, FromB64(salt))), hash);
        }
        catch
        {
            return false;
        }
    }

    private static byte[] Derive(string password, byte[] salt)
        => Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, Iterations, HashAlgorithmName.SHA256, 32);

    public static string Hmac(string secret, string data)
    {
        using var h = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return B64(h.ComputeHash(Encoding.UTF8.GetBytes(data)));
    }

    public static bool FixedEquals(string a, string b)
    {
        var ba = Encoding.UTF8.GetBytes(a);
        var bb = Encoding.UTF8.GetBytes(b);
        return ba.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ba, bb);
    }

    public static string NewId(string prefix)
        => prefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(9)).ToLowerInvariant();

    /// <summary>验证码：6 位数字。</summary>
    public static string Digits(int n = 6)
    {
        var sb = new StringBuilder(n);
        for (var i = 0; i < n; i++) sb.Append(RandomNumberGenerator.GetInt32(0, 10));
        return sb.ToString();
    }

    private const string RecoveryAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    /// <summary>恢复码：形如 A1B2-C3D4，8 位（去掉了 0/O/1/I 这种会看错的字符）。</summary>
    public static string NewRecoveryCode()
    {
        var chars = new char[8];
        for (var i = 0; i < 8; i++) chars[i] = RecoveryAlphabet[RandomNumberGenerator.GetInt32(0, RecoveryAlphabet.Length)];
        return new string(chars[..4]) + "-" + new string(chars[4..]);
    }

    /// <summary>用户抄错、多了空格横线都能容错。</summary>
    public static string NormalizeCode(string code)
        => new string((code ?? "").ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());

    public static string B64(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] FromB64(string text)
    {
        var s = text.Replace('-', '+').Replace('_', '/');
        switch (s.Length % 4)
        {
            case 2: s += "=="; break;
            case 3: s += "="; break;
        }
        return Convert.FromBase64String(s);
    }
}
