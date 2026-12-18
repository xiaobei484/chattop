namespace ChatTop.Server.Data;

/// <summary>账号。注意：这里一行业务聊天数据都没有。</summary>
public sealed class UserAccount
{
    public string UserId { get; set; } = "";
    public string Email { get; set; } = "";
    public string Nickname { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string Salt { get; set; } = "";
    public string Signature { get; set; } = "";
    public string Status { get; set; } = UserStatus.Active;
    public int TokenVersion { get; set; } = 1;
    public List<string> RecoveryCodeHashes { get; set; } = new();
    public string AutoReply { get; set; } = "";
    public long CreatedAt { get; set; }
    public long LastLoginAt { get; set; }
}

public static class UserStatus
{
    public const string Active = "active";
    public const string Frozen = "frozen";
    public const string Pending = "pending";
}

public sealed class DeviceInfo
{
    public string DeviceId { get; set; } = "";
    public string UserId { get; set; } = "";
    public string DeviceName { get; set; } = "";
    public long LastSeen { get; set; }
    public string Ip { get; set; } = "";
}

public sealed class MailTicket
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string Purpose { get; set; } = "";
    public string CodeHash { get; set; } = "";
    public long ExpiresAt { get; set; }
    public int Attempts { get; set; }
    public bool Consumed { get; set; }
    /// <summary>注册流程里要暂存的邮箱/昵称/密码哈希等，JSON 字符串。</summary>
    public string Payload { get; set; } = "";
}

public static class TicketPurpose
{
    public const string Register = "register";
    public const string Reset = "reset";
    public const string Login = "login";
    public const string Security = "security";
    public const string Unfreeze = "unfreeze";
    public const string Rebind = "rebind";
}

public sealed class SecurityEvent
{
    public string Id { get; set; } = "";
    public string UserId { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Text { get; set; } = "";
    public long At { get; set; }
    public string Ip { get; set; } = "";
}

public sealed class StoreConflictException : Exception
{
    public StoreConflictException(string message) : base(message) { }
}
