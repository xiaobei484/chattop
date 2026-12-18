using System.Collections.Concurrent;

namespace ChatTop.Server.Data;

/// <summary>没配 Supabase 时的内存兜底，重启就清空。</summary>
public sealed class MemoryStore : IStore
{
    public string Kind => "memory";

    private readonly ConcurrentDictionary<string, UserAccount> _users = new();
    private readonly ConcurrentDictionary<string, DeviceInfo> _devices = new();
    private readonly ConcurrentDictionary<string, MailTicket> _tickets = new();
    private readonly ConcurrentQueue<SecurityEvent> _events = new();
    private readonly object _gate = new();

    public Task<UserAccount?> GetByEmailAsync(string email)
    {
        var hit = _users.Values.FirstOrDefault(u => string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase));
        return Task.FromResult(hit);
    }

    public Task<UserAccount?> GetByIdAsync(string userId)
        => Task.FromResult(_users.TryGetValue(userId, out var u) ? u : null);

    public Task CreateUserAsync(UserAccount user)
    {
        lock (_gate)
        {
            if (_users.Values.Any(u => string.Equals(u.Email, user.Email, StringComparison.OrdinalIgnoreCase)))
                throw new StoreConflictException("邮箱已存在");
            _users[user.UserId] = user;
        }
        return Task.CompletedTask;
    }

    public Task UpdateUserAsync(UserAccount user)
    {
        _users[user.UserId] = user;
        return Task.CompletedTask;
    }

    public Task<List<UserAccount>> SearchUsersAsync(string keyword, int limit)
    {
        var kw = keyword.Trim();
        var list = _users.Values
            .Where(u => u.Status != UserStatus.Pending)
            .Where(u => u.Email.Contains(kw, StringComparison.OrdinalIgnoreCase) || u.Nickname.Contains(kw, StringComparison.OrdinalIgnoreCase))
            .Take(limit)
            .ToList();
        return Task.FromResult(list);
    }

    public Task<DeviceInfo?> GetDeviceAsync(string deviceId)
        => Task.FromResult(_devices.TryGetValue(deviceId, out var d) ? d : null);

    public Task SaveDeviceAsync(DeviceInfo device)
    {
        _devices[device.DeviceId] = device;
        return Task.CompletedTask;
    }

    public Task<List<DeviceInfo>> ListDevicesAsync(string userId)
        => Task.FromResult(_devices.Values.Where(d => d.UserId == userId).OrderByDescending(d => d.LastSeen).ToList());

    public Task SaveTicketAsync(MailTicket ticket)
    {
        _tickets[ticket.Id] = ticket;
        return Task.CompletedTask;
    }

    public Task<MailTicket?> GetTicketAsync(string id)
        => Task.FromResult(_tickets.TryGetValue(id, out var t) ? t : null);

    public Task UpdateTicketAsync(MailTicket ticket)
    {
        _tickets[ticket.Id] = ticket;
        return Task.CompletedTask;
    }

    public Task AddEventAsync(SecurityEvent evt)
    {
        _events.Enqueue(evt);
        while (_events.Count > 5000) _events.TryDequeue(out _);
        return Task.CompletedTask;
    }

    public Task<List<SecurityEvent>> ListEventsAsync(string userId, int limit)
        => Task.FromResult(_events.Where(e => e.UserId == userId)
            .OrderByDescending(e => e.At).Take(limit).ToList());
}
