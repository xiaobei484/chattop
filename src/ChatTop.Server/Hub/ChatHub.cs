using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;

namespace ChatTop.Server.Hub;

public class ClientConn
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string UserId { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string Nickname { get; set; } = "";
    public WebSocket Socket { get; }
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    public ClientConn(WebSocket socket) => Socket = socket;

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
}

/// <summary>
/// 在线表 + 转发。内存里只有"谁在线"，不存任何聊天内容。
/// </summary>
public class ChatHub
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, ClientConn>> _online =
        new(StringComparer.OrdinalIgnoreCase);

    public int OnlineCount => _online.Values.Sum(v => v.Count);

    public bool IsOnline(string userId) =>
        _online.TryGetValue(userId, out var set) && set.Any(kv => kv.Value.Socket.State == WebSocketState.Open);

    public List<string> OnlineUsers() => _online.Keys.Where(IsOnline).ToList();

    public async Task RegisterAsync(ClientConn conn)
    {
        var set = _online.GetOrAdd(conn.UserId, _ => new ConcurrentDictionary<string, ClientConn>());
        set[conn.Id] = conn;

        // 上线时给本人一份当前在线快照，重连后状态立刻重建
        await conn.SendAsync(new ChatMessage
        {
            Type = MsgType.Hello,
            UserId = conn.UserId,
            OnlineUsers = OnlineUsers(),
            Ts = ChatMessage.Now()
        }.ToJson());

        await BroadcastPresenceAsync(conn.UserId, true);
    }

    public async Task UnregisterAsync(ClientConn conn)
    {
        if (_online.TryGetValue(conn.UserId, out var set))
        {
            set.TryRemove(conn.Id, out _);
            if (set.IsEmpty) _online.TryRemove(conn.UserId, out _);
        }
        if (!IsOnline(conn.UserId))
            await BroadcastPresenceAsync(conn.UserId, false);
    }

    public async Task BroadcastPresenceAsync(string userId, bool online)
    {
        var json = new ChatMessage { Type = MsgType.Presence, UserId = userId, Online = online, Ts = ChatMessage.Now() }.ToJson();
        await BroadcastAsync(json);
    }

    public async Task BroadcastAsync(string json)
    {
        foreach (var set in _online.Values)
            foreach (var conn in set.Values)
                await conn.SendAsync(json);
    }

    public async Task<int> SendToUserAsync(string? userId, string json)
    {
        if (string.IsNullOrWhiteSpace(userId)) return 0;
        if (!_online.TryGetValue(userId, out var set)) return 0;
        var count = 0;
        foreach (var conn in set.Values)
        {
            if (conn.Socket.State != WebSocketState.Open) continue;
            await conn.SendAsync(json);
            count++;
        }
        return count;
    }

    public async Task KickAsync(string userId, string reason)
    {
        if (!_online.TryGetValue(userId, out var set)) return;
        foreach (var conn in set.Values.ToList())
        {
            await conn.CloseAsync(reason);
            try { conn.Socket.Abort(); } catch { }
        }
        _online.TryRemove(userId, out _);
        await BroadcastPresenceAsync(userId, false);
    }
}
