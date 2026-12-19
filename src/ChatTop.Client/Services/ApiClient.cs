using System.Net.Http;
using System.Text;
using System.Text.Json;
using ChatTop.Shared;

namespace ChatTop.Client.Services;

/// <summary>账号、资料、安全相关都走 HTTP；聊天走 WebSocket。</summary>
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

    /// <summary>唤醒进度，登录窗拿它更新状态文字。</summary>
    public event Action<string>? WakeStatus;

    /// <summary>SnapDeploy 的容器名：chattop-25ff9.containers.snapdeploy.app → chattop-25ff9。</summary>
    public string? WakeUrl()
    {
        const string suffix = ".containers.snapdeploy.app";
        var host = BaseUrl.Trim().Replace("https://", "").Replace("http://", "").TrimEnd('/');
        if (!host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return null;
        var name = host[..^suffix.Length];
        return name.Length == 0 ? null : "https://snapdeploy.dev/api/public/wake/" + name;
    }

    /// <summary>一次健康检查（3 秒超时）：通了说明容器已经在跑。</summary>
    public async Task<bool> PingAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            using var resp = await Http.GetAsync(Url("/api/health"), cts.Token);
            var text = await resp.Content.ReadAsStringAsync(cts.Token);
            return resp.IsSuccessStatusCode && text.Contains("\"ok\":true", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 启动/登录前先把服务器叫醒：ping 不通就打平台唤醒接口，然后每 3 秒探一次，最多等 maxSeconds。
    /// 免费档空闲 15 分钟休眠、冷启动 40~90 秒，这一整套都自动做完，用户只需要看进度文字。
    /// </summary>
    public async Task<bool> EnsureAwakeAsync(int maxSeconds = 120)
    {
        if (await PingAsync()) return true;

        var wake = WakeUrl();
        if (wake is null) return false;   // 自建服务器没有唤醒接口，只能等它自己起来

        WakeStatus?.Invoke("服务器在休眠，正在唤醒…");
        _ = WakeOnceAsync(wake);

        var deadline = DateTime.UtcNow.AddSeconds(maxSeconds);
        var lastCall = DateTime.UtcNow;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(3000);
            if (await PingAsync())
            {
                WakeStatus?.Invoke("服务器已就绪");
                return true;
            }

            // 唤醒请求偶尔会被平台吞掉，隔 20 秒补一次
            if ((DateTime.UtcNow - lastCall).TotalSeconds >= 20)
            {
                lastCall = DateTime.UtcNow;
                _ = WakeOnceAsync(wake);
            }
            WakeStatus?.Invoke("正在唤醒服务器…冷启动大约要 1 分钟");
        }

        WakeStatus?.Invoke("服务器唤醒超时，稍等一下再试");
        return false;
    }

    private static async Task WakeOnceAsync(string url)
    {
        try { using var _r = await WakeHttp.PostAsync(url, null); } catch { }
    }

    /// <summary>顺手打一下平台唤醒接口，别让用户干等 90 秒还不知道发生了什么。</summary>
    private void TryWakeInBackground()
    {
        var url = WakeUrl();
        if (url is null) return;
        _ = WakeOnceAsync(url);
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
