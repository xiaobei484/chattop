using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace ChatTop.Server.Data;

/// <summary>
/// 直接打 Supabase 的 PostgREST（REST 接口），所以不需要 Npgsql 驱动。
/// 表结构见 deploy/supabase_schema.sql：几列真字段 + 一个 data jsonb。
/// </summary>
public sealed class SupabaseStore : IStore
{
    public string Kind => "supabase";

    private readonly HttpClient _http;
    private readonly JsonSerializerOptions _json = Json.Options;

    public SupabaseStore(AppSettings cfg)
    {
        _http = new HttpClient { BaseAddress = new Uri(cfg.SupabaseUrl + "/rest/v1/"), Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.Add("apikey", cfg.SupabaseServiceKey);
        _http.DefaultRequestHeaders.Add("Authorization", "Bearer " + cfg.SupabaseServiceKey);
    }

    // ---------- accounts ----------

    public async Task<UserAccount?> GetByEmailAsync(string email)
    {
        var rows = await GetRowsAsync($"accounts?select=*&email=eq.{Uri.EscapeDataString(email)}&limit=1");
        return rows.Count > 0 ? ToAccount(rows[0]) : null;
    }

    public async Task<UserAccount?> GetByIdAsync(string userId)
    {
        var rows = await GetRowsAsync($"accounts?select=*&user_id=eq.{Uri.EscapeDataString(userId)}&limit=1");
        return rows.Count > 0 ? ToAccount(rows[0]) : null;
    }

    public async Task CreateUserAsync(UserAccount user)
    {
        var body = new Dictionary<string, object?>
        {
            ["user_id"] = user.UserId,
            ["email"] = user.Email,
            ["status"] = user.Status,
            ["token_version"] = user.TokenVersion,
            ["data"] = user
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, "accounts");
        req.Headers.Add("Prefer", "return=minimal");
        req.Content = new StringContent(JsonSerializer.Serialize(new[] { body }, _json), Encoding.UTF8, "application/json");

        using var res = await _http.SendAsync(req);
        if (res.StatusCode == HttpStatusCode.Conflict)
            throw new StoreConflictException("邮箱已存在");
        if (!res.IsSuccessStatusCode)
            throw new InvalidOperationException("Supabase 建账号失败：" + (int)res.StatusCode + " " + await res.Content.ReadAsStringAsync());
    }

    public async Task UpdateUserAsync(UserAccount user)
    {
        var body = new Dictionary<string, object?>
        {
            ["status"] = user.Status,
            ["token_version"] = user.TokenVersion,
            ["data"] = user
        };
        await PatchAsync($"accounts?user_id=eq.{Uri.EscapeDataString(user.UserId)}", body);
    }

    public async Task<List<UserAccount>> SearchUsersAsync(string keyword, int limit)
    {
        var kw = keyword.Replace(",", " ").Replace("*", " ").Trim();
        if (kw.Length == 0) return new List<UserAccount>();

        var q = $"accounts?select=*&status=eq.active&or=(email.ilike.*{Uri.EscapeDataString(kw)}*,data->>Nickname.ilike.*{Uri.EscapeDataString(kw)}*,data->>nickname.ilike.*{Uri.EscapeDataString(kw)}*)&limit={limit}";
        var rows = await GetRowsAsync(q);
        return rows.Select(ToAccount).Where(a => a.UserId.Length > 0).ToList();
    }

    // ---------- devices ----------

    public async Task<DeviceInfo?> GetDeviceAsync(string deviceId)
    {
        var rows = await GetRowsAsync($"devices?select=*&id=eq.{Uri.EscapeDataString(deviceId)}&limit=1");
        if (rows.Count == 0) return null;
        var d = JsonSerializer.Deserialize<DeviceInfo>(rows[0].GetProperty("data").GetRawText(), _json);
        return d;
    }

    public async Task SaveDeviceAsync(DeviceInfo device)
    {
        var body = new Dictionary<string, object?>
        {
            ["id"] = device.DeviceId,
            ["user_id"] = device.UserId,
            ["data"] = device
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, "devices");
        req.Headers.Add("Prefer", "resolution=merge-duplicates,return=minimal");
        req.Content = new StringContent(JsonSerializer.Serialize(new[] { body }, _json), Encoding.UTF8, "application/json");
        using var res = await _http.SendAsync(req);
        if (!res.IsSuccessStatusCode)
            throw new InvalidOperationException("Supabase 存设备失败：" + (int)res.StatusCode);
    }

    public async Task<List<DeviceInfo>> ListDevicesAsync(string userId)
    {
        var rows = await GetRowsAsync($"devices?select=*&user_id=eq.{Uri.EscapeDataString(userId)}");
        return rows.Select(r => JsonSerializer.Deserialize<DeviceInfo>(r.GetProperty("data").GetRawText(), _json)!)
                   .Where(d => d is not null)
                   .OrderByDescending(d => d.LastSeen)
                   .ToList();
    }

    // ---------- mail_tickets ----------

    public async Task SaveTicketAsync(MailTicket ticket)
    {
        var body = new Dictionary<string, object?>
        {
            ["id"] = ticket.Id,
            ["user_id"] = ticket.UserId,
            ["purpose"] = ticket.Purpose,
            ["consumed"] = ticket.Consumed,
            ["expires_at"] = DateTimeOffset.FromUnixTimeMilliseconds(ticket.ExpiresAt).UtcDateTime,
            ["data"] = ticket
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, "mail_tickets");
        req.Headers.Add("Prefer", "return=minimal");
        req.Content = new StringContent(JsonSerializer.Serialize(new[] { body }, _json), Encoding.UTF8, "application/json");
        using var res = await _http.SendAsync(req);
        if (!res.IsSuccessStatusCode)
            throw new InvalidOperationException("Supabase 存票据失败：" + (int)res.StatusCode);
    }

    public async Task<MailTicket?> GetTicketAsync(string id)
    {
        var rows = await GetRowsAsync($"mail_tickets?select=*&id=eq.{Uri.EscapeDataString(id)}&limit=1");
        if (rows.Count == 0) return null;
        return JsonSerializer.Deserialize<MailTicket>(rows[0].GetProperty("data").GetRawText(), _json);
    }

    public async Task UpdateTicketAsync(MailTicket ticket)
    {
        var body = new Dictionary<string, object?>
        {
            ["consumed"] = ticket.Consumed,
            ["data"] = ticket
        };
        await PatchAsync($"mail_tickets?id=eq.{Uri.EscapeDataString(ticket.Id)}", body);
    }

    // ---------- security_events ----------

    public async Task AddEventAsync(SecurityEvent evt)
    {
        var body = new Dictionary<string, object?>
        {
            ["id"] = evt.Id,
            ["user_id"] = evt.UserId,
            ["created_at"] = DateTimeOffset.FromUnixTimeMilliseconds(evt.At).UtcDateTime,
            ["data"] = evt
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, "security_events");
        req.Headers.Add("Prefer", "return=minimal");
        req.Content = new StringContent(JsonSerializer.Serialize(new[] { body }, _json), Encoding.UTF8, "application/json");
        using var res = await _http.SendAsync(req);
        if (!res.IsSuccessStatusCode)
            throw new InvalidOperationException("Supabase 记事件失败：" + (int)res.StatusCode);
    }

    public async Task<List<SecurityEvent>> ListEventsAsync(string userId, int limit)
    {
        var rows = await GetRowsAsync($"security_events?select=*&user_id=eq.{Uri.EscapeDataString(userId)}&order=created_at.desc&limit={limit}");
        return rows.Select(r => JsonSerializer.Deserialize<SecurityEvent>(r.GetProperty("data").GetRawText(), _json)!)
                   .Where(e => e is not null)
                   .ToList();
    }

    // ---------- 小工具 ----------

    private static UserAccount ToAccount(JsonElement row)
    {
        var acc = JsonSerializer.Deserialize<UserAccount>(row.GetProperty("data").GetRawText(), Json.Options) ?? new UserAccount();
        if (row.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.String) acc.Status = st.GetString() ?? acc.Status;
        if (row.TryGetProperty("token_version", out var tv) && tv.ValueKind == JsonValueKind.Number) acc.TokenVersion = tv.GetInt32();
        return acc;
    }

    private async Task<List<JsonElement>> GetRowsAsync(string relativeUrl)
    {
        using var res = await _http.GetAsync(relativeUrl);
        var text = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode)
            throw new InvalidOperationException("Supabase 查询失败：" + (int)res.StatusCode + " " + text);

        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.EnumerateArray().Select(e => e.Clone()).ToList();
    }

    private async Task PatchAsync(string relativeUrl, object body)
    {
        using var req = new HttpRequestMessage(HttpMethod.Patch, relativeUrl);
        req.Headers.Add("Prefer", "return=minimal");
        req.Content = new StringContent(JsonSerializer.Serialize(body, _json), Encoding.UTF8, "application/json");
        using var res = await _http.SendAsync(req);
        if (!res.IsSuccessStatusCode)
            throw new InvalidOperationException("Supabase 更新失败：" + (int)res.StatusCode + " " + await res.Content.ReadAsStringAsync());
    }
}
