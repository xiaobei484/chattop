namespace ChatTop.Server.Data;

public class Account
{
    public string UserId { get; set; } = "";
    public string Nickname { get; set; } = "";
    public string Email { get; set; } = "";
    /// <summary>PBKDF2："迭代次数.saltBase64.hashBase64"</summary>
    public string PwdHash { get; set; } = "";
    /// <summary>pending / active / frozen / deleted</summary>
    public string Status { get; set; } = "pending";
    public string Signature { get; set; } = "";
    /// <summary>头像：Base64 的 256×256 JPEG/PNG，空表示用昵称首字色块。</summary>
    public string Avatar { get; set; } = "";
    public bool AutoReplyEnabled { get; set; }
    public string AutoReplyText { get; set; } = "";
    /// <summary>一次性恢复码的哈希（注册时下发，明文只显示一次）。</summary>
    public List<string> RecoveryHashes { get; set; } = new();
    /// <summary>踢下线/冻结时自增，旧 token 立刻失效。</summary>
    public int TokenVersion { get; set; } = 1;
    public long CreatedAt { get; set; }
    public long LastSeen { get; set; }

    public AccountDto ToDto() => new()
    {
        UserId = UserId,
        Nickname = Nickname,
        Email = Email,
        Signature = Signature,
        Avatar = Avatar,
        Status = Status,
        AutoReplyEnabled = AutoReplyEnabled,
        AutoReplyText = AutoReplyText,
        LastSeen = LastSeen
    };
}

public class Device
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string Name { get; set; } = "";
    public long LastLogin { get; set; }
    public string LastIp { get; set; } = "";

    public DeviceDto ToDto() => new() { DeviceId = DeviceId, Name = Name, LastLogin = LastLogin, LastIp = LastIp };
}

public class MailTicket
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string Purpose { get; set; } = "";
    public string CodeHash { get; set; } = "";
    public long ExpiresAt { get; set; }
    public int Attempts { get; set; }
    public bool Consumed { get; set; }
    /// <summary>rebind 用：目标新邮箱。</summary>
    public string Target { get; set; } = "";
}

public class SecurityEvent
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Detail { get; set; } = "";
    public long CreatedAt { get; set; }

    public SecurityEventDto ToDto() => new() { Kind = Kind, Detail = Detail, CreatedAt = CreatedAt };
}

/// <summary>
/// 会话密文块：客户端加密后的整段会话记录，服务端只负责保存与分发，解不开内容。
/// </summary>
public class ConversationBlob
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string ConvKey { get; set; } = "";
    public long UpdatedAt { get; set; }
    /// <summary>Base64：版本号(1) + IV(12) + Tag(16) + 密文。</summary>
    public string Cipher { get; set; } = "";
}

/// <summary>
/// 一条好友分享动态。图片是客户端压过的 JPEG Base64（单张 45KB 以内），服务端只存不解析。
/// 可见范围存在 audience 里：发布那一刻客户端通讯录里的好友，含作者自己。
/// </summary>
public class SpacePost
{
    public string Id { get; set; } = "";
    public string AuthorId { get; set; } = "";
    public string AuthorName { get; set; } = "";
    public string Text { get; set; } = "";
    public List<string> Images { get; set; } = new();
    public long Ts { get; set; }
    public List<string> Audience { get; set; } = new();
    public List<string> Likes { get; set; } = new();
    public List<SpaceComment> Comments { get; set; } = new();

    public SpacePostDto ToDto() => new()
    {
        Id = Id,
        AuthorId = AuthorId,
        AuthorName = AuthorName,
        Text = Text,
        Images = new List<string>(Images),
        Ts = Ts,
        Audience = new List<string>(Audience),
        Likes = new List<string>(Likes),
        Comments = Comments.Select(c => c.ToDto()).ToList()
    };
}

public class SpaceComment
{    public string UserId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Text { get; set; } = "";
    public long Ts { get; set; }

    public SpaceCommentDto ToDto() => new() { UserId = UserId, Name = Name, Text = Text, Ts = Ts };
}

public interface IStore
{
    Task<Account?> GetAccountAsync(string userId);
    Task<Account?> FindByEmailAsync(string email);
    Task<bool> CreateAccountAsync(Account a);
    Task UpdateAccountAsync(Account a);

    Task<List<Device>> ListDevicesAsync(string userId);
    Task UpsertDeviceAsync(Device d);

    Task CreateTicketAsync(MailTicket t);
    Task<MailTicket?> GetTicketAsync(string id);
    Task UpdateTicketAsync(MailTicket t);

    Task AddEventAsync(SecurityEvent e);
    Task<List<SecurityEvent>> ListEventsAsync(string userId, int limit);

    // 会话密文（云端备份）
    Task<ConversationBlob?> GetBlobAsync(string userId, string convKey);
    Task<List<ConversationBlob>> ListBlobsAsync(string userId);
    Task UpsertBlobAsync(ConversationBlob blob);
    Task DeleteBlobAsync(string userId, string convKey);

    // 好友分享（空间）
    Task<SpacePost?> GetSpacePostAsync(string id);
    Task<List<SpacePost>> ListSpaceFeedAsync(string userId, int limit);
    Task UpsertSpacePostAsync(SpacePost post);
    Task DeleteSpacePostAsync(string id);

    // 离线暂存：对方不在线时先存着，下次连上来投递完就删
    Task AddOfflineAsync(OfflineMessage m);
    Task<List<OfflineMessage>> TakeOfflineAsync(string userId, int limit);
}

/// <summary>一条离线暂存的消息：整帧 JSON 原样存，服务端不解析正文。</summary>
public class OfflineMessage
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string Payload { get; set; } = "";
    public long CreatedAt { get; set; }
}
