using System.Collections.Concurrent;

namespace ChatTop.Server.Data;

/// <summary>
/// 没配 Supabase 时的兜底存储：进程内内存，重启即清空。
/// 只用于本机调试 / 演示，公网必须配 Supabase，否则账号会在 Render 休眠重启后丢失。
/// </summary>
public class MemoryStore : IStore
{
    private readonly ConcurrentDictionary<string, Account> _accounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Device> _devices = new();
    private readonly ConcurrentDictionary<string, MailTicket> _tickets = new();
    private readonly ConcurrentDictionary<string, SecurityEvent> _events = new();
    private readonly ConcurrentDictionary<string, ConversationBlob> _blobs = new();
    private readonly ConcurrentDictionary<string, SpacePost> _posts = new();
    private readonly ConcurrentDictionary<string, OfflineMessage> _offline = new();

    // ---------- 离线暂存 ----------

    public Task AddOfflineAsync(OfflineMessage m)
    {
        _offline[m.Id] = m;
        return Task.CompletedTask;
    }

    public Task<List<OfflineMessage>> TakeOfflineAsync(string userId, int limit)
    {
        var list = _offline.Values.Where(m => m.UserId == userId)
            .OrderBy(m => m.CreatedAt).Take(limit).ToList();
        foreach (var m in list) _offline.TryRemove(m.Id, out _);
        return Task.FromResult(list);
    }

    // ---------- 好友分享 ----------

    public Task<SpacePost?> GetSpacePostAsync(string id) =>
        Task.FromResult(_posts.TryGetValue(id, out var p) ? Clone(p) : null);

    public Task<List<SpacePost>> ListSpaceFeedAsync(string userId, int limit) =>
        Task.FromResult(_posts.Values
            .Where(p => p.AuthorId == userId || p.Audience.Contains(userId, StringComparer.OrdinalIgnoreCase))
            .OrderByDescending(p => p.Ts).Take(limit).Select(Clone).ToList());

    public Task UpsertSpacePostAsync(SpacePost post)
    {
        _posts[post.Id] = Clone(post);
        return Task.CompletedTask;
    }

    public Task DeleteSpacePostAsync(string id)
    {
        _posts.TryRemove(id, out _);
        return Task.CompletedTask;
    }

    // ---------- 会话密文 ----------

    private static string BlobId(string userId, string convKey) => userId + "|" + convKey;

    public Task<ConversationBlob?> GetBlobAsync(string userId, string convKey) =>
        Task.FromResult(_blobs.TryGetValue(BlobId(userId, convKey), out var b) ? Clone(b) : null);

    public Task<List<ConversationBlob>> ListBlobsAsync(string userId) =>
        Task.FromResult(_blobs.Values.Where(b => b.UserId == userId)
            .OrderBy(b => b.ConvKey).Select(Clone).ToList());

    public Task UpsertBlobAsync(ConversationBlob blob)
    {
        _blobs[BlobId(blob.UserId, blob.ConvKey)] = Clone(blob);
        return Task.CompletedTask;
    }

    public Task DeleteBlobAsync(string userId, string convKey)
    {
        _blobs.TryRemove(BlobId(userId, convKey), out _);
        return Task.CompletedTask;
    }

    public Task<Account?> GetAccountAsync(string userId) =>
        Task.FromResult(_accounts.TryGetValue(userId, out var a) ? Clone(a) : null);

    public Task<Account?> FindByEmailAsync(string email) =>
        Task.FromResult(_accounts.Values.FirstOrDefault(a => string.Equals(a.Email, email, StringComparison.OrdinalIgnoreCase)) is { } a ? Clone(a) : null);

    public Task<bool> CreateAccountAsync(Account a)
    {
        if (!_accounts.TryAdd(a.UserId, Clone(a))) return Task.FromResult(false);
        return Task.FromResult(true);
    }

    public Task UpdateAccountAsync(Account a)
    {
        _accounts[a.UserId] = Clone(a);
        return Task.CompletedTask;
    }

    public Task<List<Device>> ListDevicesAsync(string userId) =>
        Task.FromResult(_devices.Values.Where(d => d.UserId == userId).Select(Clone).ToList());

    public Task UpsertDeviceAsync(Device d)
    {
        _devices[d.Id] = Clone(d);
        return Task.CompletedTask;
    }

    public Task CreateTicketAsync(MailTicket t) { _tickets[t.Id] = Clone(t); return Task.CompletedTask; }

    public Task<MailTicket?> GetTicketAsync(string id) =>
        Task.FromResult(_tickets.TryGetValue(id, out var t) ? Clone(t) : null);

    public Task UpdateTicketAsync(MailTicket t) { _tickets[t.Id] = Clone(t); return Task.CompletedTask; }

    public Task AddEventAsync(SecurityEvent e) { _events[e.Id] = Clone(e); return Task.CompletedTask; }

    public Task<List<SecurityEvent>> ListEventsAsync(string userId, int limit) =>
        Task.FromResult(_events.Values.Where(e => e.UserId == userId)
            .OrderByDescending(e => e.CreatedAt).Take(limit).Select(Clone).ToList());

    private static Account Clone(Account a) => new()
    {
        UserId = a.UserId, Nickname = a.Nickname, Email = a.Email, PwdHash = a.PwdHash, Status = a.Status,
        Signature = a.Signature, Avatar = a.Avatar, AutoReplyEnabled = a.AutoReplyEnabled, AutoReplyText = a.AutoReplyText,
        RecoveryHashes = new List<string>(a.RecoveryHashes), TokenVersion = a.TokenVersion,
        CreatedAt = a.CreatedAt, LastSeen = a.LastSeen
    };

    private static Device Clone(Device d) => new()
    { Id = d.Id, UserId = d.UserId, DeviceId = d.DeviceId, Name = d.Name, LastLogin = d.LastLogin, LastIp = d.LastIp };

    private static MailTicket Clone(MailTicket t) => new()
    {
        Id = t.Id, UserId = t.UserId, Purpose = t.Purpose, CodeHash = t.CodeHash,
        ExpiresAt = t.ExpiresAt, Attempts = t.Attempts, Consumed = t.Consumed, Target = t.Target
    };

    private static SecurityEvent Clone(SecurityEvent e) => new()
    { Id = e.Id, UserId = e.UserId, Kind = e.Kind, Detail = e.Detail, CreatedAt = e.CreatedAt };

    private static ConversationBlob Clone(ConversationBlob b) => new()
    { Id = b.Id, UserId = b.UserId, ConvKey = b.ConvKey, UpdatedAt = b.UpdatedAt, Cipher = b.Cipher };

    private static SpacePost Clone(SpacePost p) => new()
    {
        Id = p.Id, AuthorId = p.AuthorId, AuthorName = p.AuthorName, Text = p.Text,
        Images = new List<string>(p.Images), Ts = p.Ts,
        Audience = new List<string>(p.Audience), Likes = new List<string>(p.Likes),
        Comments = p.Comments.Select(c => new SpaceComment
        { UserId = c.UserId, Name = c.Name, Text = c.Text, Ts = c.Ts }).ToList()
    };
}
