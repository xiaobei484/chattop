using ChatTop.Server.Data;
using ChatTop.Server.Services;

namespace ChatTop.Server.Web;

/// <summary>
/// 文件传输的两个"票务"接口。真正的字节走 Supabase Storage，不经过本机：
///   GET /api/file/ticket?token=&amp;size=    → 分配存储路径 + 上传签名地址
///   GET /api/file/link?token=&amp;path=      → 拿下载签名地址（10 分钟有效）
/// 文件是客户端加密过的密文，密钥只放在聊天消息里，服务端和存储桶都看不到明文。
/// </summary>
public static class FileApi
{
    public static void MapFileApi(this WebApplication app)
    {
        app.MapGet("/api/file/ticket", async (HttpContext ctx, TokenService tokens, IStore store, StorageService storage) =>
        {
            var payload = tokens.Verify(ctx.Request.Query["token"].ToString(), "ws");
            if (payload is null) return Results.Json(new { ok = false, error = "token invalid" });

            var account = await store.GetAccountAsync(payload.UserId);
            if (account is null || account.Status != "active" || account.TokenVersion != payload.Version)
                return Results.Json(new
                {
                    ok = false,
                    error = account?.Status == "frozen" ? "account frozen" : "account unavailable"
                });

            if (!long.TryParse(ctx.Request.Query["size"], out var size) || size <= 0)
                return Results.Json(new { ok = false, error = "文件大小不对" });
            if (size > StorageService.MaxFileBytes)
                return Results.Json(new { ok = false, error = $"单个文件最大 {StorageService.MaxFileBytes / 1024 / 1024}MB" });

            // 10 分钟内最多 30 个文件，防止有人拿它当网盘刷容量
            if (!RateLimit.Allow("file:ticket:" + account.UserId, 30, TimeSpan.FromMinutes(10)))
                return Results.Json(new { ok = false, error = "传得太频繁了，歇一会儿" });

            if (!storage.Ready) return Results.Json(new { ok = false, error = "服务端没配置存储" });

            var id = "f" + Guid.NewGuid().ToString("N");
            var path = $"{account.UserId}/{id}.bin";
            var uploadUrl = await storage.CreateUploadUrlAsync(path, TimeSpan.FromHours(1));
            if (uploadUrl is null) return Results.Json(new { ok = false, error = "拿不到上传地址，稍后再试" });

            return Results.Json(new { ok = true, id, path, uploadUrl, max = StorageService.MaxFileBytes });
        });

        app.MapGet("/api/file/link", async (HttpContext ctx, TokenService tokens, IStore store, StorageService storage) =>
        {
            var payload = tokens.Verify(ctx.Request.Query["token"].ToString(), "ws");
            if (payload is null) return Results.Json(new { ok = false, error = "token invalid" });

            var account = await store.GetAccountAsync(payload.UserId);
            if (account is null || account.Status != "active" || account.TokenVersion != payload.Version)
                return Results.Json(new
                {
                    ok = false,
                    error = account?.Status == "frozen" ? "account frozen" : "account unavailable"
                });

            var path = ctx.Request.Query["path"].ToString();
            if (!StorageService.IsValidPath(path)) return Results.Json(new { ok = false, error = "文件标识不对" });

            if (!RateLimit.Allow("file:link:" + account.UserId, 60, TimeSpan.FromMinutes(10)))
                return Results.Json(new { ok = false, error = "取得太频繁了，歇一会儿" });

            var url = await storage.CreateDownloadUrlAsync(path, TimeSpan.FromMinutes(10));
            if (url is null) return Results.Json(new { ok = false, error = "文件不存在或已删除" });

            return Results.Json(new { ok = true, url });
        });
    }
}
