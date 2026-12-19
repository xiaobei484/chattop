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
    /// <summary>头像：Base64 的 256×256 JPEG/PNG，空表示用昵称首字色块。上限 512KB。</summary>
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
}
