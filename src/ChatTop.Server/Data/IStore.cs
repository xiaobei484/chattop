namespace ChatTop.Server.Data;

public interface IStore
{
    string Kind { get; }

    Task<UserAccount?> GetByEmailAsync(string email);
    Task<UserAccount?> GetByIdAsync(string userId);
    Task CreateUserAsync(UserAccount user);
    Task UpdateUserAsync(UserAccount user);
    Task<List<UserAccount>> SearchUsersAsync(string keyword, int limit);

    Task<DeviceInfo?> GetDeviceAsync(string deviceId);
    Task SaveDeviceAsync(DeviceInfo device);
    Task<List<DeviceInfo>> ListDevicesAsync(string userId);

    Task SaveTicketAsync(MailTicket ticket);
    Task<MailTicket?> GetTicketAsync(string id);
    Task UpdateTicketAsync(MailTicket ticket);

    Task AddEventAsync(SecurityEvent evt);
    Task<List<SecurityEvent>> ListEventsAsync(string userId, int limit);
}
