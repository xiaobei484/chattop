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
}
