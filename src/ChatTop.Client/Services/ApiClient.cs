using System.Net.Http;
using System.Text;
using System.Text.Json;
using ChatTop.Shared;

namespace ChatTop.Client.Services;

/// <summary>账号、资料、安全相关都走 HTTP；聊天走 WebSocket。</summary>
public class ApiClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };

    public string BaseUrl { get; set; } = "https://chattop-25ff9.containers.snapdeploy.app";
    public string DeviceId { get; set; } = "";
    public string DeviceName { get; set; } = "";

    private string Url(string path) => BaseUrl.TrimEnd('/') + path;

    public async Task<ApiResult> PostAsync(string path, object body)
    {
        try
        {
            var json = JsonSerializer.Serialize(body, ChatJson.Options);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync(Url(path), content);
            var text = await resp.Content.ReadAsStringAsync();
            return Deserialize(text);
        }
        catch (TaskCanceledException)
        {
            return ApiResult.Fail("连接服务器超时，请检查网络或服务器地址");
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
            return Deserialize(text);
        }
        catch (TaskCanceledException)
        {
            return ApiResult.Fail("连接服务器超时，请检查网络或服务器地址");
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

    public string WsUrl(string token)
    {
        var baseWs = BaseUrl.TrimEnd('/')
            .Replace("https://", "wss://")
            .Replace("http://", "ws://");
        return $"{baseWs}/ws?token={Uri.EscapeDataString(token)}";
    }

    /// <summary>用 token 换一次账号信息，顺便验证 token 还有效（自动登录用）。</summary>
    public async Task<ApiResult> GetInfoAsync(string token) =>
        await GetAsync("/api/account/info?token=" + Uri.EscapeDataString(token));

    public async Task<ApiResult> GetProfileAsync(string userId, string token) =>
        await GetAsync($"/api/profile?userId={Uri.EscapeDataString(userId)}&token={Uri.EscapeDataString(token)}");
}
