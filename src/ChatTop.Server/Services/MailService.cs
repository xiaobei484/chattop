using System.Net.Http.Json;
using System.Text.Json;

namespace ChatTop.Server.Services;

/// <summary>
/// EmailJS REST 发信。凭据只在服务端，客户端一律不持有。
/// 免费档限 1 请求/秒，这里统一排队节流。
/// </summary>
public class MailService
{
    private readonly AppSettings _cfg;
    private readonly ILogger<MailService> _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime _last = DateTime.MinValue;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public MailService(AppSettings cfg, ILogger<MailService> log)
    {
        _cfg = cfg;
        _log = log;
    }

    public async Task<(bool Ok, string Message)> SendAsync(
        string toEmail, string subject, string title, string message, string code,
        int expiryMinutes, string? actionUrl = null)
    {
        if (!_cfg.MailReady)
        {
            if (_cfg.DevMode)
            {
                _log.LogWarning("[DEV] 未配置 EmailJS，验证码只打到服务端日志：收件人 {Email}，验证码 {Code}", toEmail, code);
                return (true, "");
            }
            _log.LogWarning("EmailJS 未配置，跳过发信（收件人 {Email}）", toEmail);
            return (false, "服务端尚未配置邮件通道，请联系管理员");
        }

        await _gate.WaitAsync();
        try
        {
            var wait = 1000 - (int)(DateTime.UtcNow - _last).TotalMilliseconds;
            if (wait > 0) await Task.Delay(wait);

            var payload = new
            {
                service_id = _cfg.EmailJsServiceId,
                template_id = _cfg.EmailJsTemplateId,
                user_id = _cfg.EmailJsPublicKey,
                accessToken = _cfg.EmailJsPrivateKey,
                template_params = new Dictionary<string, string>
                {
                    ["to_email"] = toEmail,
                    ["subject"] = subject,
                    ["title"] = title,
                    ["message"] = message,
                    ["code"] = code,
                    // 模板变量双保险：EmailJS 模板里写 {{code_html}} / {{action_text}} 也能显示，
                    // 照旧版文档建的模板不用改；多发的键对没用到它的模板无副作用。
                    ["code_html"] = CodeHtml(code),
                    ["expiry_minutes"] = expiryMinutes.ToString(),
                    ["action_url"] = actionUrl ?? "",
                    ["action_text"] = "打开安全中心"
                }
            };

            using var resp = await Http.PostAsJsonAsync("https://api.emailjs.com/api/v1.0/email/send", payload);
            _last = DateTime.UtcNow;

            if (resp.IsSuccessStatusCode)
            {
                if (_cfg.DevMode) _log.LogInformation("已发送邮件到 {Email}，验证码 {Code}", toEmail, code);
                return (true, "");
            }

            var body = await resp.Content.ReadAsStringAsync();
            _log.LogError("EmailJS 发信失败 {Status}: {Body}", (int)resp.StatusCode, body);
            return (false, "邮件发送失败，请稍后重试");
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "EmailJS 发信异常");
            return (false, "邮件服务暂时不可用，请稍后重试");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>给模板里 {{code_html}} 用的带样式验证码块（纯内联样式，邮件客户端兼容）。</summary>
    private static string CodeHtml(string code) =>
        "<div style=\"font-size:28px;letter-spacing:6px;padding:12px;background:#f5f5f5;text-align:center\"><b>"
        + System.Net.WebUtility.HtmlEncode(code)
        + "</b></div>";
}
