using System.Collections.Concurrent;

namespace ChatTop.Server.Hub;

/// <summary>
/// 在线表 + 转发。内存里只有"谁在线"，不存任何聊天内容。
/// 连接可以是 WebSocket，也可以是长轮询，这里一视同仁。
/// </summary>
public class ChatHub
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, IConn>> _online =
        new(StringComparer.OrdinalIgnoreCase);

    public int OnlineCount => _online.Values.Sum(v => v.Count);

    public bool IsOnline(string userId) =>
        _online.TryGetValue(userId, out var set) && set.Any(kv => kv.Value.IsOpen);

    public List<string> OnlineUsers() => _online.Keys.Where(IsOnline).ToList();

    public async Task RegisterAsync(IConn conn)
    {
        var set = _online.GetOrAdd(conn.UserId, _ => new ConcurrentDictionary<string, IConn>());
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

    public async Task UnregisterAsync(IConn conn)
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
            if (!conn.IsOpen) continue;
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
            try { conn.Abort(); } catch { }
        }
        _online.TryRemove(userId, out _);
        await BroadcastPresenceAsync(userId, false);
    }
}
