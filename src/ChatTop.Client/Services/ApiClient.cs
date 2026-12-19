using System.Net.Http;
using System.Text;
using System.Text.Json;
using ChatTop.Shared;

namespace ChatTop.Client.Services;

/// <summary>账号、资料、安全相关都走 HTTP；聊天走长轮询。</summary>
public class ApiClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };

    /// <summary>唤醒请求用短超时：它只是叫一下平台，不等容器起来。</summary>
    private static readonly HttpClient WakeHttp = new() { Timeout = TimeSpan.FromSeconds(10) };

    public string BaseUrl { get; set; } = "https://chattop-25ff9.containers.snapdeploy.app";
    public string DeviceId { get; set; } = "";
    public string DeviceName { get; set; } = "";

    /// <summary>服务端因为空闲休眠时，平台网关会返回一张 HTML「Waking up…」页，客户端要能认出来。</summary>
    private static bool LooksLikeHtml(string? text) =>
        !string.IsNullOrWhiteSpace(text) && text.TrimStart().StartsWith("<", StringComparison.Ordinal);

    /// <summary>SnapDeploy 的容器名：chattop-25ff9.containers.snapdeploy.app → chattop-25ff9。</summary>
    private string? WakeUrl()
    {
        const string suffix = ".containers.snapdeploy.app";
        var host = BaseUrl.Trim().Replace("https://", "").Replace("http://", "").TrimEnd('/');
        if (!host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return null;
        var name = host[..^suffix.Length];
        return name.Length == 0 ? null : "https://snapdeploy.dev/api/public/wake/" + name;
    }

    /// <summary>顺手打一下平台唤醒接口，别让用户干等 90 秒还不知道发生了什么。</summary>
    private void TryWakeInBackground()
    {
        var url = WakeUrl();
        if (url is null) return;
        _ = Task.Run(async () =>
        {
            try { using var _r = await WakeHttp.PostAsync(url, null); } catch { }
        });
    }

    private const string SleepHint = "服务端正在从休眠中唤醒（免费档空闲 15 分钟会自动休眠）。唤醒大约需要 40~90 秒，稍等一下再点一次就好，不需要重装或改设置。";

    private string Url(string path) => BaseUrl.TrimEnd('/') + path;

    public async Task<ApiResult> PostAsync(string path, object body)
    {
        try
        {
            var json = JsonSerializer.Serialize(body, ChatJson.Options);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync(Url(path), content);
            var text = await resp.Content.ReadAsStringAsync();
            if (LooksLikeHtml(text))
            {
                TryWakeInBackground();
                return ApiResult.Fail(SleepHint);
            }
            return Deserialize(text);
        }
        catch (TaskCanceledException)
        {
            TryWakeInBackground();
            return ApiResult.Fail("连接服务器超时。" + SleepHint);
        }
        catch (Exception ex)
        {
            return ApiResult.Fail("无法连接服务器：" + ex.Message);
        }
    }

    public async Task<ApiResult> GetAsync(string path)
    {
        try
        {
            using var resp = await Http.GetAsync(Url(path));
            var text = await resp.Content.ReadAsStringAsync();
            if (LooksLikeHtml(text))
            {
                TryWakeInBackground();
                return ApiResult.Fail(SleepHint);
            }
            return Deserialize(text);
        }
        catch (TaskCanceledException)
        {
            TryWakeInBackground();
            return ApiResult.Fail("连接服务器超时。" + SleepHint);
        }
        catch (Exception ex)
        {
            return ApiResult.Fail("无法连接服务器：" + ex.Message);
        }
    }

    private static ApiResult Deserialize(string text)
    {
        try
        {
            return JsonSerializer.Deserialize<ApiResult>(text, ChatJson.Options)
                   ?? ApiResult.Fail("服务器返回了无法识别的内容");
        }
        catch
        {
            return ApiResult.Fail($"服务器返回异常：{text[..Math.Min(120, text.Length)]}");
        }
    }

    /// <summary>用 token 换一次账号信息，顺便验证 token 还有效（自动登录用）。</summary>
    public async Task<ApiResult> GetInfoAsync(string token) =>
        await GetAsync("/api/account/info?token=" + Uri.EscapeDataString(token));

    public async Task<ApiResult> GetProfileAsync(string userId, string token) =>
        await GetAsync($"/api/profile?userId={Uri.EscapeDataString(userId)}&token={Uri.EscapeDataString(token)}");
}
