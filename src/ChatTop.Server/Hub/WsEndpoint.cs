using System.Net.WebSockets;
using System.Text;
using ChatTop.Server.Data;
using ChatTop.Server.Services;

namespace ChatTop.Server.Hub;

/// <summary>
/// /ws：验签 → 查账号状态 → 放进在线表 → 收发转发。
/// 转发逻辑在 MessageDispatcher 里，这里只负责 socket 这一层的收发与限流。
/// </summary>
public class WsEndpoint
{
    private readonly IStore _store;
    private readonly TokenService _tokens;
    private readonly ChatHub _hub;
    private readonly MessageDispatcher _dispatcher;
    private readonly ILogger<WsEndpoint> _log;

    public WsEndpoint(IStore store, TokenService tokens, ChatHub hub, MessageDispatcher dispatcher, ILogger<WsEndpoint> log)
    {
        _store = store;
        _tokens = tokens;
        _hub = hub;
        _dispatcher = dispatcher;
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
        _log.LogInformation("{User} 上线（WebSocket），当前在线 {Count}", conn.UserId, _hub.OnlineCount);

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
                await _dispatcher.DispatchAsync(conn, msg);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "处理消息失败 {Type}", msg.Type);
            }
        }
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
}
