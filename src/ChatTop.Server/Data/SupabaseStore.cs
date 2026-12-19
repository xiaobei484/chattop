using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ChatTop.Server.Data;

/// <summary>
/// Supabase（Postgres + PostgREST）存储。走 REST，不引 Npgsql，保持零 NuGet 依赖。
/// 表结构见 deploy/supabase_schema.sql。
/// 每张表只把可变字段放进 data(jsonb)，另留少量真实列用于查询与索引。
/// </summary>
public class SupabaseStore : IStore
{
    private readonly HttpClient _http;
    private readonly string _base;

    public SupabaseStore(string url, string key)
    {
        _base = url.TrimEnd('/') + "/rest/v1";
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        _http.DefaultRequestHeaders.Add("apikey", key);
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
    }

    // ---------- 账号 ----------

    public async Task<Account?> GetAccountAsync(string userId)
    {
        var row = (await SelectAsync("accounts", $"user_id=eq.{Q(userId)}&select=data&limit=1")).FirstOrDefault();
        return row?["data"]?.Deserialize<Account>(ChatJson.Options);
    }

    public async Task<Account?> FindByEmailAsync(string email)
    {
        var row = (await SelectAsync("accounts", $"email=eq.{Q(email.ToLowerInvariant())}&select=data&limit=1")).FirstOrDefault();
        return row?["data"]?.Deserialize<Account>(ChatJson.Options);
    }

    public async Task<bool> CreateAccountAsync(Account a)
    {
        var body = new JsonObject
        {
            ["user_id"] = a.UserId,
            ["email"] = a.Email.ToLowerInvariant(),
            ["status"] = a.Status,
            ["token_version"] = a.TokenVersion,
            ["data"] = ToNode(a)
        };
        try
        {
            await SendAsync(HttpMethod.Post, "accounts", body, "return=minimal");
            return true;
        }
        catch (HttpRequestException ex) when (ex.Message.Contains("23505") || ex.Message.Contains("duplicate"))
        {
            return false;
        }
    }

    public async Task UpdateAccountAsync(Account a)
    {
        var body = new JsonObject
        {
            ["email"] = a.Email.ToLowerInvariant(),
            ["status"] = a.Status,
            ["token_version"] = a.TokenVersion,
            ["data"] = ToNode(a)
        };
        await SendAsync(HttpMethod.Patch, $"accounts?user_id=eq.{Q(a.UserId)}", body, "return=minimal");
    }

    // ---------- 设备 ----------

    public async Task<List<Device>> ListDevicesAsync(string userId)
    {
        var rows = await SelectAsync("devices", $"user_id=eq.{Q(userId)}&select=data");
        return rows.Select(r => r["data"]!.Deserialize<Device>(ChatJson.Options)!).Where(d => d != null).ToList();
    }

    public async Task UpsertDeviceAsync(Device d)
    {
        var body = new JsonObject { ["id"] = d.Id, ["user_id"] = d.UserId, ["data"] = ToNode(d) };
        await SendAsync(HttpMethod.Post, "devices", body, "resolution=merge-duplicates,return=minimal");
    }

    // ---------- 邮件票据 ----------

    public async Task CreateTicketAsync(MailTicket t)
    {
        var body = new JsonObject
        {
            ["id"] = t.Id,
            ["user_id"] = t.UserId,
            ["purpose"] = t.Purpose,
            ["consumed"] = t.Consumed,
            ["expires_at"] = Iso(t.ExpiresAt),
            ["data"] = ToNode(t)
        };
        await SendAsync(HttpMethod.Post, "mail_tickets", body, "return=minimal");
    }

    public async Task<MailTicket?> GetTicketAsync(string id)
    {
        var row = (await SelectAsync("mail_tickets", $"id=eq.{Q(id)}&select=data&limit=1")).FirstOrDefault();
        return row?["data"]?.Deserialize<MailTicket>(ChatJson.Options);
    }

    public async Task UpdateTicketAsync(MailTicket t)
    {
        var body = new JsonObject
        {
            ["consumed"] = t.Consumed,
            ["data"] = ToNode(t)
        };
        await SendAsync(HttpMethod.Patch, $"mail_tickets?id=eq.{Q(t.Id)}", body, "return=minimal");
    }

    // ---------- 安全事件 ----------

    public async Task AddEventAsync(SecurityEvent e)
    {
        var body = new JsonObject
        {
            ["id"] = e.Id,
            ["user_id"] = e.UserId,
            ["created_at"] = Iso(e.CreatedAt),
            ["data"] = ToNode(e)
        };
        await SendAsync(HttpMethod.Post, "security_events", body, "return=minimal");
    }

    public async Task<List<SecurityEvent>> ListEventsAsync(string userId, int limit)
    {
        var rows = await SelectAsync("security_events",
            $"user_id=eq.{Q(userId)}&select=data&order=created_at.desc&limit={limit}");
        return rows.Select(r => r["data"]!.Deserialize<SecurityEvent>(ChatJson.Options)!).Where(e => e != null).ToList();
    }

    // ---------- 会话密文（云端备份） ----------

    public async Task<ConversationBlob?> GetBlobAsync(string userId, string convKey)
    {
        var rows = await SelectAsync("conversation_blobs",
            $"user_id=eq.{Q(userId)}&conv_key=eq.{Q(convKey)}&select=data&limit=1");
        return rows.FirstOrDefault()?["data"]?.Deserialize<ConversationBlob>(ChatJson.Options);
    }

    public async Task<List<ConversationBlob>> ListBlobsAsync(string userId)
    {
        var rows = await SelectAsync("conversation_blobs",
            $"user_id=eq.{Q(userId)}&select=data&order=conv_key.asc");
        return rows.Select(r => r["data"]?.Deserialize<ConversationBlob>(ChatJson.Options))
            .Where(b => b is not null).Select(b => b!).ToList();
    }

    public async Task UpsertBlobAsync(ConversationBlob blob)
    {
        var body = new JsonObject
        {
            ["id"] = blob.Id,
            ["user_id"] = blob.UserId,
            ["conv_key"] = blob.ConvKey,
            ["updated_at"] = Iso(blob.UpdatedAt),
            ["data"] = ToNode(blob)
        };
        await SendAsync(HttpMethod.Post, "conversation_blobs", body, "resolution=merge-duplicates,return=minimal");
    }

    public async Task DeleteBlobAsync(string userId, string convKey) =>
        await SendAsync(HttpMethod.Delete,
            $"conversation_blobs?user_id=eq.{Q(userId)}&conv_key=eq.{Q(convKey)}", null, "return=minimal");

    // ---------- 好友分享 ----------

    public async Task<SpacePost?> GetSpacePostAsync(string id)
    {
        var rows = await SelectAsync("space_posts", $"id=eq.{Q(id)}&select=data&limit=1");
        return rows.FirstOrDefault()?["data"]?.Deserialize<SpacePost>(ChatJson.Options);
    }

    /// <summary>
    /// 时间线：自己发的 + audience 数组里包含我的。audience 是真列（text[]），
    /// 所以能直接用 PostgREST 的 cs（contains）过滤，不用把整表拉回来。
    /// </summary>
    public async Task<List<SpacePost>> ListSpaceFeedAsync(string userId, int limit)
    {
        var uid = Q(userId);
        var rows = await SelectAsync("space_posts",
            $"or=(author.eq.{uid},audience.cs.{{{uid}}})&select=data&order=created_at.desc&limit={limit}");
        return rows.Select(r => r["data"]?.Deserialize<SpacePost>(ChatJson.Options))
            .Where(p => p is not null).Select(p => p!).ToList();
    }

    public async Task UpsertSpacePostAsync(SpacePost post)
    {
        var body = new JsonObject
        {
            ["id"] = post.Id,
            ["author"] = post.AuthorId,
            ["created_at"] = Iso(post.Ts),
            ["updated_at"] = Iso(ChatMessage.Now()),
            ["audience"] = new JsonArray(post.Audience.Select(u => (JsonNode?)JsonValue.Create(u)).ToArray()),
            ["data"] = ToNode(post)
        };
        await SendAsync(HttpMethod.Post, "space_posts", body, "resolution=merge-duplicates,return=minimal");
    }

    public async Task DeleteSpacePostAsync(string id) =>
        await SendAsync(HttpMethod.Delete, $"space_posts?id=eq.{Q(id)}", null, "return=minimal");

    // ---------- 离线暂存 ----------

    /// <summary>存一条待投递的消息；顺手把超过 7 天的老记录清掉，避免表越长越大。</summary>
    public async Task AddOfflineAsync(OfflineMessage m)
    {
        var body = new JsonObject
        {
            ["id"] = m.Id,
            ["user_id"] = m.UserId,
            ["created_at"] = Iso(m.CreatedAt),
            ["data"] = new JsonObject { ["payload"] = m.Payload }
        };
        await SendAsync(HttpMethod.Post, "offline_messages", body, "resolution=merge-duplicates,return=minimal");
        await SendAsync(HttpMethod.Delete,
            $"offline_messages?created_at=lt.{Uri.EscapeDataString(Iso(ChatMessage.Now() - 7L * 24 * 3600 * 1000))}",
            null, "return=minimal");
    }

    /// <summary>取走某人所有待投递消息并按 id 删除；读失败就当没有，别把登录卡住。</summary>
    public async Task<List<OfflineMessage>> TakeOfflineAsync(string userId, int limit)
    {
        var rows = await SelectAsync("offline_messages",
            $"user_id=eq.{Q(userId)}&select=id,data,created_at&order=created_at.asc&limit={limit}");

        var list = new List<OfflineMessage>();
        foreach (var row in rows)
        {
            var id = row["id"]?.GetValue<string>() ?? "";
            var payload = row["data"]?["payload"]?.GetValue<string>() ?? "";
            if (id.Length == 0 || payload.Length == 0) continue;
            list.Add(new OfflineMessage { Id = id, UserId = userId, Payload = payload });
        }
        if (list.Count == 0) return list;

        var ids = string.Join(",", list.Select(m => Q(m.Id)));
        await SendAsync(HttpMethod.Delete, $"offline_messages?id=in.({ids})", null, "return=minimal");
        return list;
    }

    // ---------- 底层 ----------

    private static string Q(string s) => Uri.EscapeDataString(s);

    private static string Iso(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.ToString("O");

    private static JsonNode ToNode<T>(T obj) => JsonNode.Parse(JsonSerializer.Serialize(obj, ChatJson.Options))!;

    private async Task<List<JsonNode>> SelectAsync(string table, string query)
    {
        using var resp = await _http.GetAsync($"{_base}/{table}?{query}");
        var text = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"Supabase {table} 查询失败 {(int)resp.StatusCode}: {text}");
        var node = JsonNode.Parse(text);
        return node is JsonArray arr ? arr.Select(n => n!).ToList() : new List<JsonNode>();
    }

    private async Task SendAsync(HttpMethod method, string path, JsonObject? body, string prefer)
    {
        using var req = new HttpRequestMessage(method, $"{_base}/{path}");
        if (body is not null)
            req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        req.Headers.TryAddWithoutValidation("Prefer", prefer);
        using var resp = await _http.SendAsync(req);
        if (!resp.IsSuccessStatusCode)
        {
            var text = await resp.Content.ReadAsStringAsync();
            throw new HttpRequestException($"Supabase {method} {path} 失败 {(int)resp.StatusCode}: {text}");
        }
    }
}
