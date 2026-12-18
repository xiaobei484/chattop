using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;

namespace ChatTop.Server.Hub;

/// <summary>
/// 在线表：userId -> 多个连接。
/// 服务端不存任何聊天内容，只负责把包从一个连接推到另一个连接。
/// </summary>
public sealed class ChatHub
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, WebSocket>> _online = new();
    private readonly SemaphoreSlim _sendGate = new(1, 1);

    public void Add(string userId, string connId, WebSocket socket)
    {
        var bucket = _online.GetOrAdd(userId, _ => new ConcurrentDictionary<string, WebSocket>());
        bucket[connId] = socket;
    }

    public void Remove(string userId, string connId)
    {
        if (!_online.TryGetValue(userId, out var bucket)) return;
        bucket.TryRemove(connId, out _);
        if (bucket.IsEmpty) _online.TryRemove(userId, out _);
    }

    public bool IsOnline(string userId) => _online.TryGetValue(userId, out var b) && !b.IsEmpty;

    public List<string> Snapshot() => _online.Where(kv => !kv.Value.IsEmpty).Select(kv => kv.Key).ToList();

    public async Task SendToUserAsync(string userId, Envelope env)
    {
        if (!_online.TryGetValue(userId, out var bucket)) return;
        var payload = Encoding.UTF8.GetBytes(Json.To(env));
        foreach (var ws in bucket.Values)
        {
            if (ws.State != WebSocketState.Open) continue;
            try
            {
                await _sendGate.WaitAsync();
                try { await ws.SendAsync(payload, WebSocketMessageType.Text, true, CancellationToken.None); }
                finally { _sendGate.Release(); }
            }
            catch { /* 对端刚好断了，忽略 */ }
        }
    }

    public async Task BroadcastAsync(Envelope env, string? exceptUserId = null)
    {
        foreach (var userId in Snapshot())
        {
            if (exceptUserId is not null && userId == exceptUserId) continue;
            await SendToUserAsync(userId, env);
        }
    }

    /// <summary>踢下线：先告知原因，再关连接。</summary>
    public async Task KickAsync(string userId, string reason)
    {
        if (!_online.TryRemove(userId, out var bucket)) return;
        var payload = Encoding.UTF8.GetBytes(Json.To(new Envelope { Type = MsgType.Kick, Reason = reason, Time = Clock.NowMs() }));
        foreach (var ws in bucket.Values)
        {
            try
            {
                if (ws.State == WebSocketState.Open)
                {
                    await ws.SendAsync(payload, WebSocketMessageType.Text, true, CancellationToken.None);
                    await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, reason, CancellationToken.None);
                }
            }
            catch { }
        }
    }
}
