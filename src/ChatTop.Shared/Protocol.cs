using System.Text.Json;
using System.Text.Json.Serialization;

namespace ChatTop.Shared;

/// <summary>线上协议里的 type 取值。服务端转发层只认类型，不解析业务。</summary>
public static class MsgType
{
    public const string Hello = "hello";
    public const string Chat = "chat";
    public const string File = "file";
    public const string GroupChat = "group_chat";
    public const string FriendRequest = "friend_request";
    public const string FriendAccept = "friend_accept";
    public const string FriendReject = "friend_reject";
    public const string GroupInvite = "group_invite";
    public const string GroupAccept = "group_accept";
    public const string GroupReject = "group_reject";
    public const string GroupJoin = "group_join";
    /// <summary>撤回：发送方声明「这条是我发的，撤掉」，服务端只转发，改的还是双方本地记录。</summary>
    public const string Recall = "recall";
    /// <summary>已读回执：单聊专用，「我读到你第 readTs 毫秒之前的消息了」。</summary>
    public const string Read = "read";
    /// <summary>删除好友：单向通知，服务端只转发，双方各自改本地通讯录。</summary>
    public const string FriendDelete = "friend_delete";
    /// <summary>退出群聊：通知群里其他人「我走了」。</summary>
    public const string GroupLeave = "group_leave";
    /// <summary>群名单同步：名单变了（有人被拉进来 / 有人退群），把最新的成员表广播给全群。</summary>
    public const string GroupRoster = "group_roster";
    /// <summary>资料变更（昵称 / 头像 / 签名）：发给好友，让对面列表里的我立刻刷新。</summary>
    public const string Profile = "profile";
    public const string Presence = "presence";
    public const string AutoReply = "auto_reply";
    public const string System = "system";
    public const string Ping = "ping";
    public const string Pong = "pong";
    public const string Error = "error";
}

/// <summary>统一消息体：{type,to,toList,from,groupId,content,ts,msgId} 加上少量可选字段。</summary>
public class ChatMessage
{
    public string Type { get; set; } = "";
    public string? To { get; set; }
    public List<string>? ToList { get; set; }
    /// <summary>群成员全名单。群邀请要用它：ToList 是"发给谁"，Members 才是"这个群有哪些人"。</summary>
    public List<string>? Members { get; set; }
    public string? From { get; set; }
    public string? FromName { get; set; }
    public string? GroupId { get; set; }
    public string? GroupName { get; set; }
    public string? Content { get; set; }
    /// <summary>聊天图片：压缩后的 JPEG 的 Base64（不带 data: 前缀）。有值就表示这条是图片消息，Content 只当配文。</summary>
    public string? Image { get; set; }
    /// <summary>文件消息：存储路径，形如 user_id/f&lt;32位小写&gt;.bin。</summary>
    public string? FileId { get; set; }
    public string? FileName { get; set; }
    public long? FileSize { get; set; }
    /// <summary>base64(32 字节 AES 密钥 + 12 字节起始 IV)。服务端只转发，不解析、不落库，存储桶里只有密文。</summary>
    public string? FileKey { get; set; }
    public long Ts { get; set; }
    public string? MsgId { get; set; }
    /// <summary>撤回专用：被撤回那条消息的 msgId。</summary>
    public string? TargetMsgId { get; set; }
    /// <summary>已读回执专用：我一共读到了这个时间点（毫秒），前面我发的消息都算已读。</summary>
    public long? ReadTs { get; set; }
    /// <summary>引用回复：被引用那条是谁发的（昵称），以及引用摘要（只存一句，不存整条原文）。</summary>
    public string? QuoteFrom { get; set; }
    public string? QuoteText { get; set; }
    public bool? IsAuto { get; set; }
    /// <summary>presence 专用：被广播的账号。</summary>
    public string? UserId { get; set; }
    public bool? Online { get; set; }
    public string? Signature { get; set; }
    /// <summary>profile 专用：新头像 Base64（空字符串表示已经恢复默认头像）。</summary>
    public string? Avatar { get; set; }
    public List<string>? OnlineUsers { get; set; }

    public static string NewId() => Guid.NewGuid().ToString("N")[..12];

    public static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public string ToJson() => JsonSerializer.Serialize(this, ChatJson.Options);

    public static ChatMessage? Parse(string json)
    {
        try { return JsonSerializer.Deserialize<ChatMessage>(json, ChatJson.Options); }
        catch { return null; }
    }
}

public static class ChatJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}

// ---------- 账号相关 DTO（客户端与服务端共用） ----------

public class RegisterRequest
{
    public string UserId { get; set; } = "";
    public string Nickname { get; set; } = "";
    public string Email { get; set; } = "";
    public string Password { get; set; } = "";
}

public class LoginRequest
{
    public string Login { get; set; } = "";          // userId 或邮箱
    public string Password { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string DeviceName { get; set; } = "";
}

public class VerifyRequest
{
    public string TicketId { get; set; } = "";
    public string Code { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string DeviceName { get; set; } = "";
}

public class LoginVerifyRequest
{
    public string TicketId { get; set; } = "";
    public string Code { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string DeviceName { get; set; } = "";
}

public class ForgotStartRequest
{
    public string Email { get; set; } = "";
}

public class ForgotVerifyRequest
{
    public string TicketId { get; set; } = "";
    public string Code { get; set; } = "";
    public string NewPassword { get; set; } = "";
}

public class TokenRequest
{
    public string Token { get; set; } = "";
}

// ---------- 聊天记录云端备份（客户端加密后上传） ----------

public class SyncPutRequest
{
    public string Token { get; set; } = "";
    /// <summary>会话标识，如 u_zhangsan / g_123，最多 64 字符。</summary>
    public string ConvKey { get; set; } = "";
    /// <summary>Base64 密文：版本号(1) + IV(12) + Tag(16) + 密文。</summary>
    public string Cipher { get; set; } = "";
    /// <summary>本地写入时间（毫秒），服务端据此判断新旧。</summary>
    public long UpdatedAt { get; set; }
}

public class SyncDeleteRequest
{
    public string Token { get; set; } = "";
    public string ConvKey { get; set; } = "";
}

public class BlobInfoDto
{
    public string ConvKey { get; set; } = "";
    public long UpdatedAt { get; set; }
    /// <summary>密文长度（字符），用于估算占用。</summary>
    public int Size { get; set; }
}

public class ConversationBlobDto
{
    public string ConvKey { get; set; } = "";
    public long UpdatedAt { get; set; }
    public string Cipher { get; set; } = "";
}

public class SignatureRequest
{
    public string Token { get; set; } = "";
    public string Signature { get; set; } = "";
}

public class AvatarRequest
{
    public string Token { get; set; } = "";
    /// <summary>Base64 图片数据（不含 data: 前缀），空字符串表示清除头像。</summary>
    public string Avatar { get; set; } = "";
}

public class NicknameRequest
{
    public string Token { get; set; } = "";
    public string Nickname { get; set; } = "";
}

public class AutoReplyRequest
{
    public string Token { get; set; } = "";
    public bool Enabled { get; set; }
    public string Text { get; set; } = "";
}

public class FreezeRequest
{
    public string UserId { get; set; } = "";
    public string Reason { get; set; } = "";
}

public class UnfreezeStartRequest
{
    public string UserId { get; set; } = "";
    public string Email { get; set; } = "";
}

public class UnfreezeVerifyRequest
{
    public string TicketId { get; set; } = "";
    public string Code { get; set; } = "";
    public string RecoveryCode { get; set; } = "";
    public string NewPassword { get; set; } = "";
}

public class SecLoginRequest
{
    public string UserId { get; set; } = "";
    public string Email { get; set; } = "";
}

public class SecVerifyRequest
{
    public string TicketId { get; set; } = "";
    public string Code { get; set; } = "";
}

public class SecActionRequest
{
    public string SecToken { get; set; } = "";
    public string Action { get; set; } = "";
    public string? Value { get; set; }
    public string? TicketId { get; set; }
    public string? NewEmail { get; set; }
    public string? OldEmailCode { get; set; }
    public string? NewEmailCode { get; set; }
    public string? RecoveryCode { get; set; }
    public string? NewPassword { get; set; }
}

public class SecSendCodeRequest
{
    public string SecToken { get; set; } = "";
    public string NewEmail { get; set; } = "";
}

// ---------- 好友分享（空间） ----------

public class SpaceCommentDto
{
    public string UserId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Text { get; set; } = "";
    public long Ts { get; set; }
}

/// <summary>一条动态。图片是压缩后的 JPEG Base64（跟聊天图一样，单张 45KB 以内）。</summary>
public class SpacePostDto
{
    public string Id { get; set; } = "";
    public string AuthorId { get; set; } = "";
    public string AuthorName { get; set; } = "";
    public string Text { get; set; } = "";
    public List<string> Images { get; set; } = new();
    public long Ts { get; set; }
    /// <summary>可见范围：发布那一刻通讯录里的好友，不含自己。</summary>
    public List<string> Audience { get; set; } = new();
    public List<string> Likes { get; set; } = new();
    public List<SpaceCommentDto> Comments { get; set; } = new();
}

public class SpacePostRequest
{
    public string Token { get; set; } = "";
    public string Text { get; set; } = "";
    public List<string> Images { get; set; } = new();
    public List<string> Audience { get; set; } = new();
}

public class SpaceIdRequest
{
    public string Token { get; set; } = "";
    public string PostId { get; set; } = "";
}

public class SpaceCommentRequest
{
    public string Token { get; set; } = "";
    public string PostId { get; set; } = "";
    public string Text { get; set; } = "";
}

public class AccountDto
{
    public string UserId { get; set; } = "";
    public string Nickname { get; set; } = "";
    public string Email { get; set; } = "";
    public string Signature { get; set; } = "";
    /// <summary>头像 Base64；空表示没有头像，界面用昵称首字色块。</summary>
    public string Avatar { get; set; } = "";
    public string Status { get; set; } = "active";
    public bool AutoReplyEnabled { get; set; }
    public string AutoReplyText { get; set; } = "";
    public bool Online { get; set; }
    public long LastSeen { get; set; }
}

public class DeviceDto
{
    public string DeviceId { get; set; } = "";
    public string Name { get; set; } = "";
    public long LastLogin { get; set; }
    public string LastIp { get; set; } = "";
}

public class SecurityEventDto
{
    public string Kind { get; set; } = "";
    public string Detail { get; set; } = "";
    public long CreatedAt { get; set; }
}

public class ApiResult
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    /// <summary>登录/注册成功后签发的连接 token。</summary>
    public string? Token { get; set; }
    /// <summary>需要邮箱验证码时为 true，并把票据带回客户端。</summary>
    public bool NeedCode { get; set; }
    public string? TicketId { get; set; }
    public string? MaskedEmail { get; set; }
    public AccountDto? Account { get; set; }
    public List<string>? RecoveryCodes { get; set; }
    public List<DeviceDto>? Devices { get; set; }
    public List<SecurityEventDto>? Events { get; set; }
    public string? SecToken { get; set; }
    public int RetryAfter { get; set; }
    /// <summary>云端备份列表。</summary>
    public List<BlobInfoDto>? Backups { get; set; }
    /// <summary>拉取到的单个会话密文。</summary>
    public ConversationBlobDto? Conversation { get; set; }
    /// <summary>好友分享时间线。</summary>
    public List<SpacePostDto>? Posts { get; set; }
    /// <summary>发布 / 点赞 / 评论之后返回的最新一条。</summary>
    public SpacePostDto? Post { get; set; }

    public static ApiResult Fail(string msg) => new() { Ok = false, Message = msg };
    public static ApiResult Success(string msg = "") => new() { Ok = true, Message = msg };
}
