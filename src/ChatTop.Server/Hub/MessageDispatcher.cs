using System.Collections.Concurrent;
using ChatTop.Server.Data;
using ChatTop.Server.Services;

namespace ChatTop.Server.Hub;

/// <summary>
/// 消息转发逻辑本体：校验/补全字段、按 to 与 toList 转发、离线自动回复。
/// WebSocket 和长轮询共用这一份，传输层只管把帧送到客户端手上。
/// </summary>
public class MessageDispatcher
{
    private readonly IStore _store;
    private readonly ChatHub _hub;
    private readonly ILogger<MessageDispatcher> _log;

    // 离线自动回复：同一发送方对同一离线目标 30 秒内只回一条，避免刷屏
    private static readonly ConcurrentDictionary<string, long> AutoReplyGate = new();

    public MessageDispatcher(IStore store, ChatHub hub, ILogger<MessageDispatcher> log)
    {
        _store = store;
        _hub = hub;
        _log = log;
    }

    public async Task DispatchAsync(IConn conn, ChatMessage msg)
    {
        // 身份与昵称一律以服务端为准，客户端自报不可信
        msg.From = conn.UserId;
        msg.FromName = conn.Nickname;
        if (msg.Ts <= 0) msg.Ts = ChatMessage.Now();
        msg.MsgId ??= ChatMessage.NewId();
        if (msg.Content is { Length: > 4000 }) msg.Content = msg.Content[..4000];
        msg.To = msg.To?.Trim().ToLowerInvariant();

        // 图片只接受客户端压过的小图：Base64 超过 90KB（约 66KB 原图）直接退回，别把通道撑爆
        if (msg.Image is not null)
        {
            msg.Image = msg.Image.Trim();
            if (msg.Image.Length == 0) msg.Image = null;
            else if (msg.Image.Length > 90_000)
            {
                await conn.SendAsync(new ChatMessage
                {
                    Type = MsgType.Error,
                    Content = "图片太大，没发出去（上限约 45KB，请换小一点的图）",
                    Ts = ChatMessage.Now()
                }.ToJson());
                return;
            }
        }

        // 文件消息：只校验元数据，字节在 Supabase 上，这里什么都不碰
        if (msg.Type == MsgType.File)
        {
            msg.FileName = (msg.FileName ?? "").Trim();
            if (msg.FileName.Length > 200) msg.FileName = msg.FileName[..200];
            if (string.IsNullOrWhiteSpace(msg.FileId) || !StorageService.IsValidPath(msg.FileId))
            {
                await conn.SendAsync(new ChatMessage
                {
                    Type = MsgType.Error,
                    Content = "文件标识不对，没发出去",
                    Ts = ChatMessage.Now()
                }.ToJson());
                return;
            }
            // 只能发自己网盘目录下的文件，别拿别人的路径瞎试
            if (!msg.FileId.StartsWith(conn.UserId + "/", StringComparison.Ordinal))
            {
                await conn.SendAsync(new ChatMessage
                {
                    Type = MsgType.Error,
                    Content = "这个文件不属于你，发不出去",
                    Ts = ChatMessage.Now()
                }.ToJson());
                return;
            }
            if (string.IsNullOrWhiteSpace(msg.FileKey) || msg.FileKey.Length > 400 || msg.FileName.Length == 0)
            {
                await conn.SendAsync(new ChatMessage
                {
                    Type = MsgType.Error,
                    Content = "文件信息不完整，没发出去",
                    Ts = ChatMessage.Now()
                }.ToJson());
                return;
            }
        }

        switch (msg.Type)
        {
            case MsgType.File:
            {
                var json = msg.ToJson();
                if (!string.IsNullOrWhiteSpace(msg.GroupId) && msg.ToList is { Count: > 0 })
                {
                    foreach (var user in msg.ToList.Where(u => !string.IsNullOrWhiteSpace(u))
                                                   .Select(u => u.Trim().ToLowerInvariant())
                                                   .Distinct()
                                                   .Where(u => u != conn.UserId))
                    {
                        await _hub.SendToUserAsync(user, json);
                    }
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(msg.To) || msg.To == conn.UserId) return;
                    if (await _hub.SendToUserAsync(msg.To, json) == 0)
                    {
                        await QueueOfflineAsync(msg.To, json);
                        await conn.SendAsync(new ChatMessage
                        {
                            Type = MsgType.System,
                            Content = $"对方 {msg.To} 现在不在线，文件消息先存着，他上线就能收到（文件本身在云端）",
                            Ts = ChatMessage.Now()
                        }.ToJson());
                    }
                }
                break;
            }
            case MsgType.Chat:
            {
                if (string.IsNullOrWhiteSpace(msg.To)) return;
                if (msg.To == conn.UserId) return;
                var json = msg.ToJson();
                var delivered = await _hub.SendToUserAsync(msg.To, json);
                if (delivered == 0)
                {
                    await QueueOfflineAsync(msg.To, json);
                    await TryAutoReplyAsync(conn, msg);
                }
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
                    if (await _hub.SendToUserAsync(user, json) == 0)
                        await QueueOfflineAsync(user, json);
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
                var json = msg.ToJson();
                if (await _hub.SendToUserAsync(msg.To, json) == 0)
                {
                    await QueueOfflineAsync(msg.To, json);
                    await conn.SendAsync(new ChatMessage
                    {
                        Type = MsgType.System,
                        Content = $"对方 {msg.To} 现在不在线，这条{TypeName(msg.Type)}先存着，他一上线就能看到",
                        Ts = ChatMessage.Now()
                    }.ToJson());
                }
                break;
            }
            case MsgType.GroupRoster:
            {
                // 名单同步帧：谁被拉进来了、谁走了，交给全群各自更新本地成员表，不落库
                msg.Content = null;
                var json = msg.ToJson();
                if (msg.ToList is { Count: > 0 })
                {
                    foreach (var user in msg.ToList.Where(u => !string.IsNullOrWhiteSpace(u))
                                                   .Select(u => u.Trim().ToLowerInvariant())
                                                   .Distinct()
                                                   .Take(500))
                    {
                        await _hub.SendToUserAsync(user, json);
                    }
                }
                break;
            }
            case MsgType.GroupInvite:
            {
                // 老客户端只带 ToList：补一份全名单，新客户端才知道群里有谁
                if (msg.Members is null || msg.Members.Count == 0) msg.Members = msg.ToList;
                var targets = msg.ToList is { Count: > 0 }
                    ? msg.ToList
                    : msg.To is null ? new List<string>() : new List<string> { msg.To };
                var queued = new List<string>();
                var json = msg.ToJson();
                foreach (var user in targets.Select(u => u.Trim().ToLowerInvariant()).Distinct())
                {
                    if (user == conn.UserId) continue;
                    if (await _hub.SendToUserAsync(user, json) == 0)
                    {
                        await QueueOfflineAsync(user, json);
                        queued.Add(user);
                    }
                }
                if (queued.Count > 0)
                {
                    await conn.SendAsync(new ChatMessage
                    {
                        Type = MsgType.System,
                        Content = $"这几个人现在不在线，邀请先存着，他们上线就能收到：{string.Join("、", queued)}",
                        Ts = ChatMessage.Now()
                    }.ToJson());
                }
                break;
            }
            case MsgType.Profile:
            {
                // 资料变更广播：昵称 / 签名 / 头像（Base64）。只按 toList 逐个转发，不落库。
                msg.UserId = conn.UserId;
                msg.FromName = conn.Nickname;
                var json = msg.ToJson();
                if (msg.ToList is { Count: > 0 })
                {
                    foreach (var user in msg.ToList.Where(u => !string.IsNullOrWhiteSpace(u))
                                                   .Select(u => u.Trim().ToLowerInvariant())
                                                   .Distinct()
                                                   .Where(u => u != conn.UserId)
                                                   .Take(200))
                    {
                        await _hub.SendToUserAsync(user, json);
                    }
                }
                break;
            }
            case MsgType.FriendDelete:
            {
                // 删好友是单向动作：只把这个通知推给对方，让对面也把联系人去掉
                if (string.IsNullOrWhiteSpace(msg.To) || msg.To == conn.UserId) return;
                msg.Content = null;
                msg.ToList = null;
                var json = msg.ToJson();
                if (await _hub.SendToUserAsync(msg.To, json) == 0)
                {
                    await QueueOfflineAsync(msg.To, json);
                    await conn.SendAsync(new ChatMessage
                    {
                        Type = MsgType.System,
                        Content = $"对方 {msg.To} 当前不在线：你这边已经删掉了，他上线后会自动收到通知",
                        Ts = ChatMessage.Now()
                    }.ToJson());
                }
                break;
            }
            case MsgType.GroupLeave:
            {
                // 退群：通知群里其他人，各自把成员列表里的我划掉
                msg.Content = null;
                var json = msg.ToJson();
                if (msg.ToList is { Count: > 0 })
                {
                    foreach (var user in msg.ToList.Where(u => !string.IsNullOrWhiteSpace(u))
                                                   .Select(u => u.Trim().ToLowerInvariant())
                                                   .Distinct()
                                                   .Where(u => u != conn.UserId))
                    {
                        await _hub.SendToUserAsync(user, json);
                    }
                }
                break;
            }
            case MsgType.Recall:
            {
                // 撤回只是个通知帧：不落库、不带正文，客户端收到后按 msgId 改自己那份记录
                if (string.IsNullOrWhiteSpace(msg.TargetMsgId)) return;
                msg.Content = null;
                msg.Image = null;
                msg.FileId = null;
                msg.FileName = null;
                msg.FileKey = null;
                msg.FileSize = null;
                msg.ReadTs = null;

                var json = msg.ToJson();
                if (!string.IsNullOrWhiteSpace(msg.GroupId) && msg.ToList is { Count: > 0 })
                {
                    foreach (var user in msg.ToList.Where(u => !string.IsNullOrWhiteSpace(u))
                                                   .Select(u => u.Trim().ToLowerInvariant())
                                                   .Distinct()
                                                   .Where(u => u != conn.UserId))
                    {
                        await _hub.SendToUserAsync(user, json);
                    }
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(msg.To) || msg.To == conn.UserId) return;
                    if (await _hub.SendToUserAsync(msg.To, json) == 0)
                    {
                        await conn.SendAsync(new ChatMessage
                        {
                            Type = MsgType.System,
                            Content = $"对方 {msg.To} 当前不在线，撤回只在你本机生效",
                            Ts = ChatMessage.Now()
                        }.ToJson());
                    }
                }
                break;
            }
            case MsgType.Read:
            {
                // 已读回执：单聊专用，静默转发。对方不在线直接丢掉，不值得为它排队，也不该触发自动回复
                if (string.IsNullOrWhiteSpace(msg.To) || msg.To == conn.UserId) return;
                if (msg.ReadTs is null or <= 0) return;
                msg.Content = null;
                msg.Image = null;
                msg.FileId = null;
                msg.FileName = null;
                msg.FileKey = null;
                msg.FileSize = null;
                await _hub.SendToUserAsync(msg.To, msg.ToJson());
                break;
            }
            case MsgType.Ping:
                await conn.SendAsync(new ChatMessage { Type = MsgType.Pong, Ts = ChatMessage.Now() }.ToJson());
                break;
        }
    }

    /// <summary>对方不在线：把整帧原样存下来，等他连上来补发（最多留 7 天，投递即删）。</summary>
    private async Task QueueOfflineAsync(string? userId, string json)
    {
        if (string.IsNullOrWhiteSpace(userId)) return;
        try
        {
            await _store.AddOfflineAsync(new OfflineMessage
            {
                Id = ChatMessage.NewId(),
                UserId = userId,
                Payload = json,
                CreatedAt = ChatMessage.Now()
            });
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "离线暂存失败 user={User}", userId);
        }
    }

    /// <summary>单聊目标不在线：先离线暂存，再读账号表 auto_reply 回一条即时回执。</summary>
    private async Task TryAutoReplyAsync(IConn conn, ChatMessage original)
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

    private static string TypeName(string type) => type switch
    {
        MsgType.FriendRequest => "好友申请",
        MsgType.FriendAccept => "同意好友",
        MsgType.FriendReject => "拒绝好友",
        MsgType.GroupJoin => "加群请求",
        _ => "消息"
    };
}
