namespace ChatTop.Server.Services;

public sealed record TokenPayload(string UserId, string DeviceId, int Version, long Exp, string Kind);

/// <summary>
/// 自己签的极简 token：payload.signature，HMAC-SHA256。
/// payload 里的 Version 对着账号的 token_version，改密/冻结/踢下线时 +1，旧票据当场作废。
/// </summary>
public sealed class TokenService
{
    public const string KindSession = "ws";
    public const string KindSecurity = "sec";
    public const string KindQuickFreeze = "qf";

    private readonly AppSettings _cfg;

    public TokenService(AppSettings cfg) => _cfg = cfg;

    public string Issue(string userId, string deviceId, int version, string kind, TimeSpan? life = null)
    {
        var exp = DateTimeOffset.UtcNow.Add(life ?? TimeSpan.FromHours(_cfg.TokenHours)).ToUnixTimeSeconds();
        var payload = Json.To(new TokenPayload(userId, deviceId, version, exp, kind));
        return Crypto.B64(System.Text.Encoding.UTF8.GetBytes(payload)) + "." + Crypto.Hmac(_cfg.Secret, payload);
    }

    public TokenPayload? Verify(string? token, string kind)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var parts = token.Split('.');
        if (parts.Length != 2) return null;

        string payload;
        try { payload = System.Text.Encoding.UTF8.GetString(Crypto.FromB64(parts[0])); }
        catch { return null; }

        if (!Crypto.FixedEquals(Crypto.Hmac(_cfg.Secret, payload), parts[1])) return null;

        var data = Json.From<TokenPayload>(payload);
        if (data is null) return null;
        if (!string.Equals(data.Kind, kind, StringComparison.Ordinal)) return null;
        if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() > data.Exp) return null;
        return data;
    }
}
