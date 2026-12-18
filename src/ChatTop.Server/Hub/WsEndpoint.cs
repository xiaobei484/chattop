using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;

namespace ChatTop.Server.Hub;

/// <summary>
/// /ws?token=... 的入口。验签 + 查状态 + 比对 token 版本，三步都过了才接管连接。
/// </summary>
public static class WsEndpoint
{
    private const int MaxMessageBytes = 32 * 1024;
    private const int RateLimitCount = 60;
    private static readonly TimeSpan RateLimitWindow = TimeSpan.FromSeconds(10);

    public static async Task HandleAsync(HttpContext ctx, ChatHub hub, IStore store, TokenService tokens, AppSettings cfg)
    {
        if (!ctx.WebSockets.IsWebSocketRequest)
        {
            ctx.Response.StatusCode = 400;
            await ctx.Response.WriteAsync("websocket only");
            return;
        }

        var payload = tokens.Verify(ctx.Request.Query["token"], TokenService.KindSession);
        if (payload is null)
        {
            ctx.Response.StatusCode = 401;
            await ctx.Response.WriteAsync("bad token");
            return;
        }

        var account = await store.GetByIdAsync(payload.UserId);
        if (account is null)
        {
            ctx.Response.StatusCode = 401;
            await ctx.Response.WriteAsync("no user");
            return;
        }
        if (account.Status == UserStatus.Frozen)
        {
            ctx.Response.StatusCode = 403;
            await ctx.Response.WriteAsync("frozen");
            return;
        }
        if (payload.Version != account.TokenVersion)
        {
            ctx.Response.StatusCode = 401;
            await ctx.Response.WriteAsync("token revoked");
            return;
        }

        using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
        var connId = Crypto.NewId("c_");
        hub.Add(account.UserId, connId, ws);

        await hub.SendToUserAsync(account.UserId, new Envelope
        {
            Type = MsgType.Welcome,
            Id = account.UserId,
            FromName = account.Nickname,
            Online = hub.Snapshot(),
            Time = Clock.NowMs()
        });

        await hub.BroadcastAsync(new Envelope
        {
            Type = MsgType.Presence,
            Id = account.UserId,
            Text = "online",
            Time = Clock.NowMs()
        }, exceptUserId: account.UserId);

        var buffer = new byte[MaxMessageBytes];
        var stamps = new ConcurrentQueue<long>();
        var live = true;

        try
        {
            while (live && ws.State == WebSocketState.Open)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(buffer, ctx.RequestAborted);
                    if (result.MessageType == WebSocketMessageType.Close) { live = false; break; }
                    ms.Write(buffer, 0, result.Count);
                    if (ms.Length > MaxMessageBytes)
                    {
                        await ws.CloseAsync(WebSocketCloseStatus.MessageTooBig, "too big", CancellationToken.None);
                        live = false;
                        break;
                    }
                }
                while (!result.EndOfMessage);

                if (!live) break;

                // 简单限流：10 秒内最多 60 条
                var now = Stopwatch.GetTimestamp();
                stamps.Enqueue(now);
                while (stamps.TryPeek(out var old) && Stopwatch.GetElapsedTime(old, now) > RateLimitWindow) stamps.TryDequeue(out _);
                if (stamps.Count > RateLimitCount)
                {
                    await hub.KickAsync(account.UserId, "消息太频繁，请稍后再试");
                    live = false;
                    break;
                }

                var text = Encoding.UTF8.GetString(ms.ToArray());
                Envelope? env = null;
                try { env = Json.From<Envelope>(text); } catch { }
                if (env is null) continue;

                await DispatchAsync(env, account, hub, store);
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        finally
        {
            hub.Remove(account.UserId, connId);
            if (!hub.IsOnline(account.UserId))
            {
                await hub.BroadcastAsync(new Envelope
                {
                    Type = MsgType.Presence,
                    Id = account.UserId,
                    Text = "offline",
                    Time = Clock.NowMs()
                });
            }
        }
    }

    private static async Task DispatchAsync(Envelope env, UserAccount me, ChatHub hub, IStore store)
    {
        // 发件人一律以服务端为准，客户端传什么都不信
        env.From = me.UserId;
        env.FromName = me.Nickname;
        env.Time = Clock.NowMs();
        env.Id ??= Crypto.NewId("m_");

        switch (env.Type)
        {
            case "ping":
                await hub.SendToUserAsync(me.UserId, new Envelope { Type = "pong", Time = Clock.NowMs() });
                break;

            case MsgType.Chat:
            case MsgType.FriendRequest:
            case MsgType.FriendAccept:
            case MsgType.GroupInvite:
                if (string.IsNullOrWhiteSpace(env.To)) break;
                await hub.SendToUserAsync(env.To, env);
                await hub.SendToUserAsync(me.UserId, new Envelope { Type = MsgType.Ack, Id = env.Id, To = env.To, Ok = true, Time = Clock.NowMs() });

                if (env.Type == MsgType.Chat && !hub.IsOnline(env.To))
                {
                    // 对方不在线：如果设了自动回复，就回一条即时回执（同一对好友 30 秒内只回一次）
                    var target = await store.GetByIdAsync(env.To);
                    if (target is not null && !string.IsNullOrWhiteSpace(target.AutoReply) && AutoReplyLimiter.Allow(env.To, me.UserId))
                    {
                        await hub.SendToUserAsync(me.UserId, new Envelope
                        {
                            Type = MsgType.AutoReply,
                            From = target.UserId,
                            FromName = target.Nickname,
                            To = me.UserId,
                            Text = target.AutoReply,
                            Time = Clock.NowMs()
                        });
                    }
                }
                break;

            case MsgType.GroupChat:
                foreach (var member in (env.Members ?? new List<string>()).Distinct())
                {
                    if (member == me.UserId) continue;
                    await hub.SendToUserAsync(member, env);
                }
                await hub.SendToUserAsync(me.UserId, new Envelope { Type = MsgType.Ack, Id = env.Id, GroupId = env.GroupId, Ok = true, Time = Clock.NowMs() });
                break;

            default:
                await hub.SendToUserAsync(me.UserId, new Envelope { Type = MsgType.Error, Text = "未知消息类型", Time = Clock.NowMs() });
                break;
        }
    }
}

/// <summary>自动回复节流：同一对用户 30 秒内只回一次。</summary>
internal static class AutoReplyLimiter
{
    private static readonly ConcurrentDictionary<string, long> Last = new();
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(30);

    public static bool Allow(string fromUserId, string toUserId)
    {
        var key = fromUserId + ">" + toUserId;
        var now = Clock.NowMs();
        var ok = false;
        Last.AddOrUpdate(key, _ => { ok = true; return now; }, (_, old) =>
        {
            if (now - old < (long)Window.TotalMilliseconds) return old;
            ok = true;
            return now;
        });

        if (Last.Count > 10_000)
        {
            foreach (var kv in Last)
                if (now - kv.Value > (long)Window.TotalMilliseconds) Last.TryRemove(kv.Key, out _);
        }

        return ok;
    }
}
