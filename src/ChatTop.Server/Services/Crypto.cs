using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ChatTop.Server.Services;

public static class Crypto
{
    private const int Iterations = 120_000;

    public static string HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"{Iterations}.{B64(salt)}.{B64(hash)}";
    }

    public static bool VerifyPassword(string password, string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return false;
        var parts = stored.Split('.');
        if (parts.Length != 3 || !int.TryParse(parts[0], out var iter)) return false;
        try
        {
            var salt = FromB64(parts[1]);
            var expected = FromB64(parts[2]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iter, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(expected, actual);
        }
        catch { return false; }
    }

    public static string RandomCode(int digits = 6)
    {
        var max = (int)Math.Pow(10, digits);
        return RandomNumberGenerator.GetInt32(0, max).ToString(new string('0', digits));
    }

    /// <summary>生成形如 A1B2-C3D4 的一次性恢复码。</summary>
    public static string RandomRecoveryCode()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var chars = new char[8];
        for (var i = 0; i < chars.Length; i++) chars[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        return $"{new string(chars, 0, 4)}-{new string(chars, 4, 4)}";
    }

    public static string Hmac(string secret, string data)
    {
        using var h = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return Convert.ToHexString(h.ComputeHash(Encoding.UTF8.GetBytes(data)));
    }

    public static bool FixedEquals(string a, string b)
    {
        var ba = Encoding.UTF8.GetBytes(a);
        var bb = Encoding.UTF8.GetBytes(b);
        return ba.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ba, bb);
    }

    public static string B64(byte[] data) => Convert.ToBase64String(data);
    public static byte[] FromB64(string s) => Convert.FromBase64String(s);

    public static string Base64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] FromBase64Url(string s)
    {
        var v = s.Replace('-', '+').Replace('_', '/');
        switch (v.Length % 4)
        {
            case 2: v += "=="; break;
            case 3: v += "="; break;
        }
        return Convert.FromBase64String(v);
    }
}

/// <summary>HMAC 签名的轻量 token（不引第三方 JWT 包）。</summary>
public class TokenService
{
    private readonly string _secret;
    private readonly AppSettings _cfg;

    public TokenService(AppSettings cfg)
    {
        _cfg = cfg;
        _secret = cfg.Secret;
    }

    public record TokenPayload(string UserId, string DeviceId, int Version, long Exp, string Kind);

    public string Issue(string userId, string deviceId, int version, TimeSpan life, string kind = "ws")
    {
        var payload = new TokenPayload(userId, deviceId, version,
            DateTimeOffset.UtcNow.Add(life).ToUnixTimeSeconds(), kind);
        var json = JsonSerializer.SerializeToUtf8Bytes(payload, ChatJson.Options);
        var body = Crypto.Base64Url(json);
        var sig = Crypto.Base64Url(Encoding.UTF8.GetBytes(Crypto.Hmac(_secret, body)));
        return $"{body}.{sig}";
    }

    public TokenPayload? Verify(string? token, string kind)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var parts = token.Split('.');
        if (parts.Length != 2) return null;
        var expected = Crypto.Base64Url(Encoding.UTF8.GetBytes(Crypto.Hmac(_secret, parts[0])));
        if (!Crypto.FixedEquals(expected, parts[1])) return null;
        try
        {
            var payload = JsonSerializer.Deserialize<TokenPayload>(Crypto.FromBase64Url(parts[0]), ChatJson.Options);
            if (payload is null) return null;
            if (payload.Kind != kind) return null;
            if (payload.Exp < DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return null;
            return payload;
        }
        catch { return null; }
    }

    public string IssueWs(string userId, string deviceId, int version) =>
        Issue(userId, deviceId, version, TimeSpan.FromHours(_cfg.TokenHours), "ws");

    public string IssueSecurity(string userId) =>
        Issue(userId, "", 0, TimeSpan.FromMinutes(20), "sec");

    /// <summary>邮件里"一键冻结"链接的短时效签名。</summary>
    public string QuickFreezeSig(string userId, long exp) => Crypto.Hmac(_secret, $"qf|{userId}|{exp}");

    public bool QuickFreezeValid(string userId, long exp, string sig)
    {
        if (exp < DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return false;
        return Crypto.FixedEquals(Crypto.Hmac(_secret, $"qf|{userId}|{exp}"), sig);
    }
}
