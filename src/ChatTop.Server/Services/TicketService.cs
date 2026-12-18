using ChatTop.Server.Data;

namespace ChatTop.Server.Services;

/// <summary>
/// 验证码票据：服务端生成短码 → 存票据（哈希、用途、过期、尝试次数）→ 发信 → 客户端回填核验。
/// 票据落在云数据库，Render 重启不丢。
/// </summary>
public class TicketService
{
    public const string PurposeRegister = "register";
    public const string PurposeReset = "reset";
    public const string PurposeLogin = "login";
    public const string PurposeSecurity = "security";
    public const string PurposeUnfreeze = "unfreeze";
    public const string PurposeRebind = "rebind";

    private const int MaxAttempts = 5;

    private readonly IStore _store;
    private readonly AppSettings _cfg;
    private readonly MailService _mail;
    private readonly ILogger<TicketService> _log;

    public TicketService(IStore store, AppSettings cfg, MailService mail, ILogger<TicketService> log)
    {
        _store = store;
        _cfg = cfg;
        _mail = mail;
        _log = log;
    }

    public async Task<(bool Ok, string Message, string? TicketId)> IssueAsync(
        Account account, string purpose, string toEmail, string target = "")
    {
        var minutes = _cfg.CodeMinutes;
        var code = Crypto.RandomCode();
        var ticket = new MailTicket
        {
            Id = Guid.NewGuid().ToString("N"),
            UserId = account.UserId,
            Purpose = purpose,
            CodeHash = Crypto.Hmac(_cfg.Secret, $"{account.UserId}|{purpose}|{code}"),
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(minutes).ToUnixTimeMilliseconds(),
            Target = target
        };
        await _store.CreateTicketAsync(ticket);

        var (subject, title, message) = Text(purpose, minutes);
        var actionUrl = purpose == PurposeReset
            ? $"{_cfg.PublicBaseUrl}/security"
            : $"{_cfg.PublicBaseUrl}/security";

        var (sent, error) = await _mail.SendAsync(toEmail, subject, title, message, code, minutes, actionUrl);
        if (!sent)
        {
            ticket.Consumed = true;
            await _store.UpdateTicketAsync(ticket);
            return (false, error, null);
        }

        await _store.AddEventAsync(new SecurityEvent
        {
            Id = Guid.NewGuid().ToString("N"),
            UserId = account.UserId,
            Kind = "邮件已发送",
            Detail = $"用途：{PurposeName(purpose)}，收件人：{Mask(toEmail)}",
            CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        });

        return (true, "", ticket.Id);
    }

    public async Task<(bool Ok, string Message, MailTicket? Ticket)> VerifyAsync(
        string? ticketId, string purpose, string? code)
    {
        if (string.IsNullOrWhiteSpace(ticketId) || string.IsNullOrWhiteSpace(code))
            return (false, "请填写验证码", null);

        var ticket = await _store.GetTicketAsync(ticketId);
        if (ticket is null || ticket.Purpose != purpose)
            return (false, "验证码无效，请重新获取", null);
        if (ticket.Consumed)
            return (false, "验证码已使用，请重新获取", null);
        if (ticket.ExpiresAt < DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
            return (false, "验证码已过期，请重新获取", null);
        if (ticket.Attempts >= MaxAttempts)
            return (false, "尝试次数过多，请重新获取验证码", null);

        ticket.Attempts++;
        var expected = Crypto.Hmac(_cfg.Secret, $"{ticket.UserId}|{purpose}|{code.Trim()}");
        if (!Crypto.FixedEquals(expected, ticket.CodeHash))
        {
            await _store.UpdateTicketAsync(ticket);
            return (false, $"验证码不正确，还可尝试 {MaxAttempts - ticket.Attempts} 次", null);
        }

        ticket.Consumed = true;
        await _store.UpdateTicketAsync(ticket);
        return (true, "", ticket);
    }

    public static string Mask(string email)
    {
        var at = email.IndexOf('@');
        if (at <= 0) return "***";
        var name = email[..at];
        var head = name.Length <= 2 ? name[..1] : name[..2];
        return $"{head}***{email[at..]}";
    }

    private static string PurposeName(string purpose) => purpose switch
    {
        PurposeRegister => "注册",
        PurposeReset => "重置密码",
        PurposeLogin => "新设备登录",
        PurposeSecurity => "安全中心",
        PurposeUnfreeze => "解除冻结",
        PurposeRebind => "更换绑定邮箱",
        _ => purpose
    };

    private static (string Subject, string Title, string Message) Text(string purpose, int minutes) => purpose switch
    {
        PurposeRegister => ("【chattop】注册验证码",
            "激活你的 chattop 账号",
            $"你正在注册 chattop，请在客户端填写下面的验证码完成激活。验证码 {minutes} 分钟内有效。若非本人操作，请忽略此邮件，账号不会被激活。"),
        PurposeReset => ("【chattop】重置密码验证码",
            "重置你的 chattop 密码",
            $"你正在重置 chattop 账号密码，请填写下面的验证码并设置新密码。若非本人操作，说明有人可能拿到了你的邮箱，请立即打开安全中心冻结账号。"),
        PurposeLogin => ("【chattop】新设备登录验证码",
            "有一台新设备登录你的 chattop",
            $"你的 chattop 账号正在一台新设备上登录，请填写下面的验证码确认是本人。若这不是你，请立刻打开安全中心冻结账号并修改密码。"),
        PurposeSecurity => ("【chattop】安全中心验证码",
            "进入 chattop 安全中心",
            $"你正在进入 chattop 安全中心，请填写下面的验证码。若不是本人操作，请忽略，并考虑尽快修改密码。"),
        PurposeUnfreeze => ("【chattop】账号解冻验证码",
            "解除 chattop 账号冻结",
            $"你的 chattop 账号正在申请解冻。解冻还需要你注册时保存的一次性恢复码，并必须设置新密码。若不是本人操作，请忽略此邮件。"),
        PurposeRebind => ("【chattop】更换绑定邮箱验证码",
            "更换 chattop 绑定邮箱",
            $"你正在把 chattop 账号的绑定邮箱改成新地址，请填写下面的验证码。更换邮箱还需要一次性恢复码。若不是本人操作，请立即冻结账号。"),
        _ => ("【chattop】验证码", "chattop 验证码", $"请填写下面的验证码，{minutes} 分钟内有效。")
    };
}
