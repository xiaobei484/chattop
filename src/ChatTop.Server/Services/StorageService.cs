using System.Net.Http.Json;
using System.Text.Json;

namespace ChatTop.Server.Services;

/// <summary>
/// Supabase Storage 的薄封装。只做三件事：建桶、签发上传地址、签发下载地址。
/// 文件本身不经过这台服务器（免费主机只有 512MB 内存、流量也紧张），
/// 客户端拿到签名地址直接跟 Supabase 传，服务端只签发、只校验身份。
/// </summary>
public class StorageService
{
    public const string Bucket = "chatfiles";
    public const long MaxFileBytes = 50L * 1024 * 1024;   // Supabase 免费档单文件上限 50MB

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    private readonly AppSettings _cfg;
    private readonly ILogger<StorageService> _log;
    private bool _bucketChecked;

    public StorageService(AppSettings cfg, ILogger<StorageService> log)
    {
        _cfg = cfg;
        _log = log;
    }

    public bool Ready => _cfg.DbReady;

    private string Url => _cfg.SupabaseUrl + "/storage/v1";

    private HttpRequestMessage Request(HttpMethod method, string path, object? body = null)
    {
        var req = new HttpRequestMessage(method, Url + path);
        req.Headers.TryAddWithoutValidation("apikey", _cfg.SupabaseKey);
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _cfg.SupabaseKey);
        if (body is not null) req.Content = JsonContent.Create(body);
        return req;
    }

    /// <summary>桶不存在就建一个私有桶；已存在（400）视为成功。启动时调一次。</summary>
    public async Task<bool> EnsureBucketAsync()
    {
        if (!Ready || _bucketChecked) return Ready;
        try
        {
            using var resp = await Http.SendAsync(Request(HttpMethod.Post, "/bucket", new
            {
                id = Bucket,
                name = Bucket,
                @public = false
            }));
            var text = await resp.Content.ReadAsStringAsync();
            _bucketChecked = resp.IsSuccessStatusCode || text.Contains("already exists", StringComparison.OrdinalIgnoreCase);
            if (!_bucketChecked) _log.LogWarning("建存储桶失败：{Status} {Body}", (int)resp.StatusCode, text);
            return _bucketChecked;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "连不上 Supabase Storage");
            return false;
        }
    }

    /// <summary>签发一个只能写这个路径的上传地址，有效期 1 小时。</summary>
    public async Task<string?> CreateUploadUrlAsync(string path, TimeSpan ttl)
    {
        if (!await EnsureBucketAsync()) return null;
        try
        {
            using var resp = await Http.SendAsync(Request(HttpMethod.Post,
                $"/object/upload/sign/{Bucket}/{path}", new { expiresIn = (int)ttl.TotalSeconds }));
            if (!resp.IsSuccessStatusCode)
            {
                _log.LogWarning("签发上传地址失败：{Status}", (int)resp.StatusCode);
                return null;
            }

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var rel = doc.RootElement.TryGetProperty("url", out var u) ? u.GetString()
                    : doc.RootElement.TryGetProperty("signedURL", out var s) ? s.GetString() : null;
            return string.IsNullOrEmpty(rel) ? null : Url + rel;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "签发上传地址异常");
            return null;
        }
    }

    /// <summary>签发下载地址，默认 10 分钟，够一次下载了。</summary>
    public async Task<string?> CreateDownloadUrlAsync(string path, TimeSpan ttl)
    {
        if (!await EnsureBucketAsync()) return null;
        try
        {
            using var resp = await Http.SendAsync(Request(HttpMethod.Post,
                $"/object/sign/{Bucket}/{path}", new { expiresIn = (int)ttl.TotalSeconds }));
            if (!resp.IsSuccessStatusCode)
            {
                _log.LogWarning("签发下载地址失败：{Status}", (int)resp.StatusCode);
                return null;
            }

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var rel = doc.RootElement.TryGetProperty("signedURL", out var s) ? s.GetString()
                    : doc.RootElement.TryGetProperty("url", out var u) ? u.GetString() : null;
            return string.IsNullOrEmpty(rel) ? null : Url + rel;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "签发下载地址异常");
            return null;
        }
    }

    /// <summary>路径白名单：必须形如 user_id/f&lt;32位小写&gt;.bin，别让人拿路径去翻别的东西。</summary>
    public static bool IsValidPath(string? path) =>
        path is not null && System.Text.RegularExpressions.Regex.IsMatch(path, @"^[a-z0-9_]{3,20}/f[0-9a-f]{32}\.bin$");
}
