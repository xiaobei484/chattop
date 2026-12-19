using System.Net.WebSockets;
using System.Text;

namespace ChatTop.Server.Hub;

/// <summary>WebSocket 连接：一帧一条 JSON，直接往 socket 写。</summary>
public class ClientConn : IConn
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string UserId { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string Nickname { get; set; } = "";
    public WebSocket Socket { get; }

    private readonly SemaphoreSlim _sendLock = new(1, 1);

    public ClientConn(WebSocket socket) => Socket = socket;

    public bool IsOpen => Socket.State == WebSocketState.Open;

    public async Task SendAsync(string json)
    {
        if (Socket.State != WebSocketState.Open) return;
        var bytes = Encoding.UTF8.GetBytes(json);
        await _sendLock.WaitAsync();
        try
        {
            if (Socket.State == WebSocketState.Open)
                await Socket.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
        }
        catch { /* 连接已断，交给接收循环收尾 */ }
        finally { _sendLock.Release(); }
    }

    public async Task CloseAsync(string reason)
    {
        try
        {
            if (Socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                await Socket.CloseAsync(WebSocketCloseStatus.NormalClosure, reason, CancellationToken.None);
        }
        catch { }
    }

    public void Abort()
    {
        try { Socket.Abort(); } catch { }
    }
}
