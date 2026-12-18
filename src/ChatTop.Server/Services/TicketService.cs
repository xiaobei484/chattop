using ChatTop.Server.Data;

namespace ChatTop.Server.Services;

/// <summary>
/// 验证码票据：只把哈希存仓库，5 次试错上限，过期作废。
/// 注册、登录二验、重置密码、安全中心、解冻全都走这一套。
/// </summary>
public sealed class TicketService
{
    private readonly IStore _store;
    private readonly MailService _mail;
    private readonly AppSettings _cfg;

    public TicketService(IStore store, MailService mail, AppSettings cfg)
    {
        _store = store;
        _mail = mail;
        _cfg = cfg;
    }

    public async Task<string> CreateAsync(string userId, string purpose, string email, string payload = "")
    {
        var code = Crypto.Digits(6);
        var ticket = new MailTicket
        {
            Id = Crypto.NewId("t_"),
            UserId = userId,
            Purpose = purpose,
            CodeHash = Crypto.Hmac(_cfg.Secret, ticketSeed(purpose, code)),
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(_cfg.CodeMinutes).ToUnixTimeMilliseconds(),
            Payload = payload
        };

        await _store.SaveTicketAsync(ticket);
        await _mail.SendCodeAsync(email, code, purpose, _cfg.PublicBaseUrl.Length > 0 ? _cfg.PublicBaseUrl + "/security" : null);
        return ticket.Id;

        string ticketSeed(string p, string c) => p + "|" + c;
    }

    /// <summary>校验并消耗票据。返回 (ok, 错误文案, 票据)。</summary>
    public async Task<(bool Ok, string Error, MailTicket? Ticket)> VerifyAsync(string ticketId, string code, string purpose)
    {
        var ticket = await _store.GetTicketAsync(ticketId);
        if (ticket is null) return (false, "验证码已失效，请重新获取", null);
        if (ticket.Consumed) return (false, "验证码已使用过，请重新获取", null);
        if (ticket.Purpose != purpose) return (false, "验证码用途不匹配", null);
        if (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() > ticket.ExpiresAt) return (false, "验证码已过期，请重新获取", null);

        if (ticket.Attempts >= 5)
            return (false, "错误次数过多，请重新获取验证码", null);

        var expect = Crypto.Hmac(_cfg.Secret, ticket.Purpose + "|" + code);
        if (!Crypto.FixedEquals(expect, ticket.CodeHash))
        {
            ticket.Attempts++;
            await _store.UpdateTicketAsync(ticket);
            return (false, $"验证码不正确（还可试 {Math.Max(0, 5 - ticket.Attempts)} 次）", null);
        }

        ticket.Consumed = true;
        await _store.UpdateTicketAsync(ticket);
        return (true, "", ticket);
    }
}
