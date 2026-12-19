using System.Net.Http;
using System.Text;
using System.Text.Json;
using ChatTop.Shared;

namespace ChatTop.Client.Services;

/// <summary>
/// 聊天通道：HTTP 长轮询。
/// 有的免费主机（比如不给 WebSocket 的）握手直接 403，所以客户端不再依赖 wss，
/// 改用「挂起 25 秒等新消息」的轮询：服务端一有帧就立刻返回，没有就超时空回。
/// 对外的事件和 SendAsync 跟原来一样，界面层不用改。
/// </summary>
public class ImClient
{
    // 长轮询要挂 25 秒，HttpClient 超时必须比它长，否则每轮都自己把自己掐断
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(45) };

    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private CancellationTokenSource? _cts;
    private string _base = "";
    private string _token = "";
    private string _sid = "";

    public event Action<ChatMessage>? MessageReceived;
    public event Action<bool>? StateChanged;

    public bool Connected { get; private set; }

    public void Start(string baseUrl, string token)
    {
        Stop();
        _base = baseUrl.TrimEnd('/');
        _token = token;
        _sid = Guid.NewGuid().ToString("N");
        _cts = new CancellationTokenSource();
        _ = Task.Run(() => LoopAsync(_cts.Token));
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        _cts = null;
        SetState(false);
    }

    private void SetState(bool connected)
    {
        if (Connected == connected) return;
        Connected = connected;
        try { StateChanged?.Invoke(connected); } catch { }
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        var delay = 1000;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var startedAt = DateTime.UtcNow;
                var url = $"{_base}/api/im/poll?token={Uri.EscapeDataString(_token)}&sid={_sid}&wait=25";
                using var resp = await Http.GetAsync(url, ct);
                var text = await resp.Content.ReadAsStringAsync(ct);

                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;

                if (!IsOk(root))
                {
                    var error = root.TryGetProperty("error", out var e) ? e.GetString() ?? "" : "";
                    // 这几种是"别再试了"：被管理员下线、账号冻结、token 失效
                    if (error is "kicked" or "account frozen" or "account unavailable" or "token invalid")
                    {
                        SetState(false);
                        return;
                    }
                    throw new HttpRequestException("poll failed: " + error);
                }

                delay = 1000;
                SetState(true);   // 服务端已经把我登记进在线表了
                var got = RaiseFrames(root);
                // 服务端没消息时应该挂够 25 秒；如果秒回空，说明链路异常，别空转打满 CPU
                if (got == 0 && (DateTime.UtcNow - startedAt).TotalSeconds < 2)
                    await Task.Delay(500, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch
            {
                // 网络断了、主机休眠冷启动（几十秒）都会落到这里，退避重试
                SetState(false);
                try { await Task.Delay(delay, ct); }
                catch (OperationCanceledException) { return; }
                delay = Math.Min(delay * 2, 8000);
            }
        }
    }

    public async Task<bool> SendAsync(ChatMessage msg)
    {
        if (string.IsNullOrEmpty(_token)) return false;

        await _sendLock.WaitAsync();
        try
        {
            using var content = new StringContent(msg.ToJson(), Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync($"{_base}/api/im/send?token={Uri.EscapeDataString(_token)}", content);
            var text = await resp.Content.ReadAsStringAsync();

            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (!IsOk(root)) return false;

            RaiseFrames(root);   // 系统提示、离线自动回复跟着这次响应回来
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private static bool IsOk(JsonElement root) =>
        root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True;

    private int RaiseFrames(JsonElement root)
    {
        if (!root.TryGetProperty("frames", out var frames) || frames.ValueKind != JsonValueKind.Array) return 0;
        var count = 0;
        foreach (var item in frames.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) continue;
            var msg = ChatMessage.Parse(item.GetString() ?? "");
            if (msg is null) continue;
            count++;
            try { MessageReceived?.Invoke(msg); } catch { }
        }
        return count;
    }
}
