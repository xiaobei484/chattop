using System.Collections.Concurrent;
using System.Text;
using ChatTop.Server.Data;
using ChatTop.Server.Hub;
using ChatTop.Server.Services;

namespace ChatTop.Server.Web;

/// <summary>
/// HTTP 长轮询传输层。给那种"不给 WebSocket"的免费主机用：
///   GET  /api/im/poll?token=&amp;sid=&amp;wait=25   挂起等新消息，一次带回一批
///   POST /api/im/send?token=   body 是一条 ChatMessage JSON，返回即时回执
/// 和 /ws 走同一份在线表、同一套转发逻辑，两边可以并存。
/// </summary>
public static class ImApi
{
    private static readonly ConcurrentDictionary<string, PollSession> Sessions = new(StringComparer.Ordinal);

    // 超过这么久没来 poll，就认为客户端已经走了，摘掉在线状态
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(120);

    private sealed class PollSession
    {
        public PollConn Conn { get; } = new();
        public bool Registered;
        public long LastSeen;
    }

    public static void MapImApi(this WebApplication app)
    {
        app.MapGet("/api/im/poll", async (HttpContext ctx, TokenService tokens, IStore store, ChatHub hub) =>
        {
            var payload = tokens.Verify(ctx.Request.Query["token"].ToString(), "ws");
            if (payload is null) return Results.Json(new { ok = false, error = "token invalid" });

            var account = await store.GetAccountAsync(payload.UserId);
            if (account is null || account.Status != "active" || account.TokenVersion != payload.Version)
                return Results.Json(new
                {
                    ok = false,
                    error = account?.Status == "frozen" ? "account frozen" : "account unavailable"
                });

            await SweepAsync(hub);

            var sid = ctx.Request.Query["sid"].ToString();
            if (sid.Length is < 8 or > 64) sid = Guid.NewGuid().ToString("N");
            var waitSec = int.TryParse(ctx.Request.Query["wait"], out var w) ? Math.Clamp(w, 1, 25) : 25;

            var sess = Sessions.GetOrAdd(sid, _ => new PollSession());

            // sid 被另一个账号复用：旧会话直接扔掉，绝不把别人的消息发出去
            if (sess.Conn.UserId.Length > 0 && sess.Conn.UserId != account.UserId)
            {
                if (Sessions.TryRemove(sid, out var stale)) await hub.UnregisterAsync(stale.Conn);
                sess = Sessions.GetOrAdd(sid, _ => new PollSession());
            }

            sess.LastSeen = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            if (!sess.Registered)
            {
                sess.Conn.UserId = account.UserId;
                sess.Conn.DeviceId = payload.DeviceId;
                sess.Conn.Nickname = account.Nickname;
                await hub.RegisterAsync(sess.Conn);   // 会把 Hello + 在线快照塞进队列
                sess.Registered = true;
            }

            List<string> frames;
            try
            {
                frames = await sess.Conn.DrainAsync(60, TimeSpan.FromSeconds(waitSec), ctx.RequestAborted);
            }
            catch (OperationCanceledException)
            {
                frames = new List<string>();
            }

            // 被踢下线 / 改密作废：告诉客户端，并把这个会话清掉
            if (!sess.Conn.IsOpen)
            {
                Sessions.TryRemove(sid, out _);
                await hub.UnregisterAsync(sess.Conn);
                var reason = string.IsNullOrEmpty(sess.Conn.CloseReason) ? "kicked" : sess.Conn.CloseReason;
                return Results.Json(new { ok = false, error = reason });
            }

            return Results.Json(new { ok = true, frames });
        });

        app.MapPost("/api/im/send", async (HttpContext ctx, TokenService tokens, IStore store, MessageDispatcher dispatcher) =>
        {
            var payload = tokens.Verify(ctx.Request.Query["token"].ToString(), "ws");
            if (payload is null) return Results.Json(new { ok = false, error = "token invalid" });

            var account = await store.GetAccountAsync(payload.UserId);
            if (account is null || account.Status != "active" || account.TokenVersion != payload.Version)
                return Results.Json(new
                {
                    ok = false,
                    error = account?.Status == "frozen" ? "account frozen" : "account unavailable"
                });

            // 限流和 /ws 保持一致：10 秒内最多 60 条
            if (!RateLimit.Allow("im:send:" + account.UserId, 60, TimeSpan.FromSeconds(10)))
                return Results.Json(new { ok = false, error = "发送过于频繁，请稍后再试" });

            string body;
            using (var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8))
                body = await reader.ReadToEndAsync();
            // 带图片的消息会长一些：Base64 60KB 左右，留够余量
            if (body.Length > 128 * 1024) return Results.Json(new { ok = false, error = "消息过大" });

            var msg = ChatMessage.Parse(body);
            if (msg is null) return Results.Json(new { ok = false, error = "bad json" });

            var collector = new CollectConn
            {
                UserId = account.UserId,
                DeviceId = payload.DeviceId,
                Nickname = account.Nickname
            };
            await dispatcher.DispatchAsync(collector, msg);

            // 系统提示 / 离线自动回复这类"原路返回"的帧，跟着这次请求一起带回去
            return Results.Json(new { ok = true, frames = collector.Frames });
        });
    }

    private static async Task SweepAsync(ChatHub hub)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var kv in Sessions)
        {
            if (kv.Value.LastSeen == 0) continue;                    // 刚建、还没走完一轮
            if (now - kv.Value.LastSeen < IdleTimeout.TotalMilliseconds) continue;
            if (!Sessions.TryRemove(kv.Key, out var gone)) continue;
            await hub.UnregisterAsync(gone.Conn);
            gone.Conn.Abort();
        }
    }

    /// <summary>只为"这一条发送"收集原路返回的帧，不登记在线。</summary>
    private sealed class CollectConn : IConn
    {
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public string UserId { get; set; } = "";
        public string DeviceId { get; set; } = "";
        public string Nickname { get; set; } = "";
        public List<string> Frames { get; } = new();

        public bool IsOpen => false;

        public Task SendAsync(string json)
        {
            Frames.Add(json);
            return Task.CompletedTask;
        }

        public Task CloseAsync(string reason) => Task.CompletedTask;
        public void Abort() { }
    }
}
