using System.Text;

namespace ChatTop.Server.Services;

/// <summary>EmailJS REST，免费档 200 封/月，所以这里做 1 封/秒的节流。</summary>
public sealed class MailService
{
    private readonly AppSettings _cfg;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime _lastSent = DateTime.MinValue;

    public MailService(AppSettings cfg) => _cfg = cfg;

    public bool Enabled => _cfg.HasEmail;

    public async Task SendCodeAsync(string toEmail, string code, string purpose, string? actionUrl = null)
    {
        var (title, message) = purpose switch
        {
            TicketPurpose.Register => ("注册验证码", "你正在注册 chattop 账号，验证码如下。如果这不是你本人的操作，请忽略本邮件。"),
            TicketPurpose.Login => ("新设备登录验证", "有人在新设备上尝试登录你的 chattop 账号，验证码如下。如果这不是你本人，请立即修改密码。"),
            TicketPurpose.Reset => ("重置密码", "你申请了重置 chattop 密码，验证码如下。"),
            TicketPurpose.Security => ("安全中心验证", "你正在进入 chattop 安全中心的“本人区”，验证码如下。"),
            TicketPurpose.Unfreeze => ("账号解冻验证", "你申请解冻 chattop 账号，验证码如下。"),
            TicketPurpose.Rebind => ("身份确认", "你正在更换设备或找回账号，验证码如下。"),
            _ => ("chattop 验证码", "验证码如下。")
        };

        if (!Enabled)
        {
            Console.WriteLine($"[DEV] 未配置 EmailJS，验证码只打到服务端日志：收件人 {toEmail}，验证码 {code}");
            return;
        }

        // EmailJS 免费档对频率比较敏感，串行 + 1 秒间隔
        await _gate.WaitAsync();
        try
        {
            var wait = _lastSent.AddSeconds(1) - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait);

            var body = new Dictionary<string, object?>
            {
                ["service_id"] = _cfg.EmailJsServiceId,
                ["template_id"] = _cfg.EmailJsTemplateId,
                ["user_id"] = _cfg.EmailJsPublicKey,
                ["accessToken"] = _cfg.EmailJsPrivateKey,
                ["template_params"] = new Dictionary<string, object?>
                {
                    ["to_email"] = toEmail,
                    ["subject"] = $"chattop：{title}",
                    ["title"] = title,
                    ["message"] = message,
                    ["code"] = code,
                    ["expiry_minutes"] = _cfg.CodeMinutes,
                    ["action_url"] = actionUrl ?? ""
                }
            };

            using var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using var res = await _http.PostAsync("https://api.emailjs.com/api/v1.0/email/send", content);
            _lastSent = DateTime.UtcNow;

            if (!res.IsSuccessStatusCode)
            {
                var text = await res.Content.ReadAsStringAsync();
                throw new InvalidOperationException($"EmailJS 发送失败：{(int)res.StatusCode} {text}");
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
