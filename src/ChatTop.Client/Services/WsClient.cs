using System.IO;
using System.Net.WebSockets;
using System.Text;
using ChatTop.Shared;

namespace ChatTop.Client.Services;

/// <summary>WebSocket 客户端：断线自动重连，界面只拿"连接中 / 已连接"两个状态。</summary>
public class WsClient
{
    private ClientWebSocket? _socket;
    private CancellationTokenSource? _cts;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private string _url = "";

    public event Action<ChatMessage>? MessageReceived;
    public event Action<bool>? StateChanged;

    public bool Connected { get; private set; }

    public void Start(string url)
    {
        Stop();
        _url = url;
        _cts = new CancellationTokenSource();
        _ = Task.Run(() => LoopAsync(_cts.Token));
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _socket?.Abort(); _socket?.Dispose(); } catch { }
        _socket = null;
        Connected = false;
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        var delay = 1000;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                StateChanged?.Invoke(false);
                var socket = new ClientWebSocket();
                socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                _socket = socket;
                await socket.ConnectAsync(new Uri(_url), ct);
                if (ct.IsCancellationRequested) return;

                Connected = true;
                delay = 1000;
                StateChanged?.Invoke(true);

                await ReceiveLoopAsync(socket, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                // 网络抖动、服务端休眠冷启动都会走到这里，安静重连
            }

            Connected = false;
            StateChanged?.Invoke(false);

            try { await Task.Delay(delay, ct); }
            catch (OperationCanceledException) { return; }
            delay = Math.Min(delay * 2, 8000);
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[8 * 1024];
        var ms = new MemoryStream();

        while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            ms.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close) return;
                ms.Write(buffer, 0, result.Count);
                if (ms.Length > 256 * 1024) return;
            } while (!result.EndOfMessage);

            var json = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            var msg = ChatMessage.Parse(json);
            if (msg is null) continue;

            try { MessageReceived?.Invoke(msg); }
            catch { }
        }
    }

    public async Task<bool> SendAsync(ChatMessage msg)
    {
        var socket = _socket;
        if (socket is null || socket.State != WebSocketState.Open) return false;

        await _sendLock.WaitAsync();
        try
        {
            var bytes = Encoding.UTF8.GetBytes(msg.ToJson());
            await socket.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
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
}
