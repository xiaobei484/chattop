using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using ChatTop.Server.Data;
using ChatTop.Server.Services;

namespace ChatTop.Server.Hub;

/// <summary>
/// /ws：验签 → 查账号状态 → 放进在线表 → 收发转发。
/// 转发层不落库、不解析业务，只做"看 to / toList 转发"。
/// </summary>
public class WsEndpoint
{
    private readonly IStore _store;
    private readonly TokenService _tokens;
    private readonly ChatHub _hub;
    private readonly ILogger<WsEndpoint> _log;

    // 离线自动回复：同一发送方对同一离线目标 30 秒内只回一条，避免刷屏
    private static readonly ConcurrentDictionary<string, long> AutoReplyGate = new();

    public WsEndpoint(IStore store, TokenService tokens, ChatHub hub, ILogger<WsEndpoint> log)
    {
        _store = store;
        _tokens = tokens;
        _hub = hub;
        _log = log;
    }

    public async Task HandleAsync(HttpContext ctx)
    {
        if (!ctx.WebSockets.IsWebSocketRequest)
        {
            ctx.Response.StatusCode = 400;
            await ctx.Response.WriteAsync("WebSocket only");
            return;
        }

        var token = ctx.Request.Query["token"].ToString();
        var payload = _tokens.Verify(token, "ws");
        if (payload is null)
        {
            ctx.Response.StatusCode = 401;
            await ctx.Response.WriteAsync("token invalid");
            return;
        }

        var account = await _store.GetAccountAsync(payload.UserId);
        if (account is null || account.Status != "active" || account.TokenVersion != payload.Version)
        {
            ctx.Response.StatusCode = 401;
            await ctx.Response.WriteAsync(account?.Status == "frozen" ? "account frozen" : "account unavailable");
            return;
        }

        var socket = await ctx.WebSockets.AcceptWebSocketAsync();
        var conn = new ClientConn(socket)
        {
            UserId = account.UserId,
            DeviceId = payload.DeviceId,
            Nickname = account.Nickname
        };

        await _hub.RegisterAsync(conn);
        _log.LogInformation("{User} 上线，当前在线 {Count}", conn.UserId, _hub.OnlineCount);

        try
        {
            await ReceiveLoopAsync(conn);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            // 客户端掉线、网络切换，正常收尾
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "{User} 连接异常", conn.UserId);
        }
        finally
        {
            await _hub.UnregisterAsync(conn);
            try { socket.Dispose(); } catch { }
            _ = TouchAsync(account.UserId);
            _log.LogInformation("{User} 下线，当前在线 {Count}", conn.UserId, _hub.OnlineCount);
        }
    }

    private async Task ReceiveLoopAsync(ClientConn conn)
    {
        var buffer = new byte[8 * 1024];
        using var ms = new MemoryStream();
        var windowStart = DateTime.UtcNow;
        var count = 0;

        while (conn.Socket.State == WebSocketState.Open)
        {
            ms.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await conn.Socket.ReceiveAsync(buffer, CancellationToken.None);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await conn.CloseAsync("bye");
                    return;
                }
                ms.Write(buffer, 0, result.Count);
                if (ms.Length > 64 * 1024) { await conn.CloseAsync("message too large"); return; }
            } while (!result.EndOfMessage);

            // 简易限流：10 秒内最多 60 条
            if ((DateTime.UtcNow - windowStart).TotalSeconds > 10) { windowStart = DateTime.UtcNow; count = 0; }
            if (++count > 60)
            {
                await conn.SendAsync(new ChatMessage { Type = MsgType.Error, Content = "发送过于频繁，请稍后再试", Ts = ChatMessage.Now() }.ToJson());
                continue;
            }

            var json = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            var msg = ChatMessage.Parse(json);
            if (msg is null) continue;

            try
            {
                await DispatchAsync(conn, msg);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "处理消息失败 {Type}", msg.Type);
            }
        }
    }

    private async Task DispatchAsync(ClientConn conn, ChatMessage msg)
    {
        // 身份与昵称一律以服务端为准，客户端自报不可信
        msg.From = conn.UserId;
        msg.FromName = conn.Nickname;
        if (msg.Ts <= 0) msg.Ts = ChatMessage.Now();
        msg.MsgId ??= ChatMessage.NewId();
        if (msg.Content is { Length: > 4000 }) msg.Content = msg.Content[..4000];
        msg.To = msg.To?.Trim().ToLowerInvariant();

        switch (msg.Type)
        {
            case MsgType.Chat:
            {
                if (string.IsNullOrWhiteSpace(msg.To)) return;
                if (msg.To == conn.UserId) return;
                var delivered = await _hub.SendToUserAsync(msg.To, msg.ToJson());
                if (delivered == 0) await TryAutoReplyAsync(conn, msg);
                break;
            }
            case MsgType.GroupChat:
            {
                if (msg.ToList is null || msg.ToList.Count == 0) return;
                if (string.IsNullOrWhiteSpace(msg.GroupId)) return;
                var json = msg.ToJson();
                foreach (var user in msg.ToList.Where(u => !string.IsNullOrWhiteSpace(u))
                                               .Select(u => u.Trim().ToLowerInvariant())
                                               .Distinct()
                                               .Where(u => u != conn.UserId))
                {
                    await _hub.SendToUserAsync(user, json);
                }
                break;
            }
            case MsgType.FriendRequest:
            case MsgType.FriendAccept:
            case MsgType.FriendReject:
            case MsgType.GroupAccept:
            case MsgType.GroupReject:
            case MsgType.GroupJoin:
            {
                var delivered = await _hub.SendToUserAsync(msg.To, msg.ToJson());
                if (delivered == 0)
                {
                    await conn.SendAsync(new ChatMessage
                    {
                        Type = MsgType.System,
                        Content = $"对方 {msg.To} 当前不在线，这条{TypeName(msg.Type)}没有送达",
                        Ts = ChatMessage.Now()
                    }.ToJson());
                }
                break;
            }
            case MsgType.GroupInvite:
            {
                var targets = msg.ToList is { Count: > 0 }
                    ? msg.ToList
                    : msg.To is null ? new List<string>() : new List<string> { msg.To };
                var failed = new List<string>();
                foreach (var user in targets.Select(u => u.Trim().ToLowerInvariant()).Distinct())
                {
                    if (user == conn.UserId) continue;
                    if (await _hub.SendToUserAsync(user, msg.ToJson()) == 0) failed.Add(user);
                }
                if (failed.Count > 0)
                {
                    await conn.SendAsync(new ChatMessage
                    {
                        Type = MsgType.System,
                        Content = $"邀请未送达（不在线）：{string.Join("、", failed)}",
                        Ts = ChatMessage.Now()
                    }.ToJson());
                }
                break;
            }
            case MsgType.Ping:
                await conn.SendAsync(new ChatMessage { Type = MsgType.Pong, Ts = ChatMessage.Now() }.ToJson());
                break;
        }
    }

    /// <summary>单聊目标不在线：读账号表 auto_reply，回一条即时回执（不落库、原消息仍丢）。</summary>
    private async Task TryAutoReplyAsync(ClientConn conn, ChatMessage original)
    {
        if (original.To is null) return;
        var key = $"{conn.UserId}|{original.To}";
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (AutoReplyGate.TryGetValue(key, out var last) && now - last < 30_000) return;

        var target = await _store.GetAccountAsync(original.To);
        if (target is null || !target.AutoReplyEnabled || string.IsNullOrWhiteSpace(target.AutoReplyText)) return;

        AutoReplyGate[key] = now;
        await conn.SendAsync(new ChatMessage
        {
            Type = MsgType.AutoReply,
            From = target.UserId,
            FromName = target.Nickname,
            To = conn.UserId,
            Content = target.AutoReplyText,
            IsAuto = true,
            Ts = now
        }.ToJson());
    }

    private async Task TouchAsync(string userId)
    {
        try
        {
            var acc = await _store.GetAccountAsync(userId);
            if (acc is null) return;
            acc.LastSeen = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await _store.UpdateAccountAsync(acc);
        }
        catch { }
    }

    private static string TypeName(string type) => type switch
    {
        MsgType.FriendRequest => "好友申请",
        MsgType.FriendAccept => "同意好友",
        MsgType.FriendReject => "拒绝好友",
        MsgType.GroupJoin => "加群请求",
        _ => "消息"
    };
}
