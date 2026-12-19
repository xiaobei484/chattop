using ChatTop.Server.Data;
using ChatTop.Server.Services;
using ChatTop.Shared;

namespace ChatTop.Server.Web;

/// <summary>
/// 聊天记录云端备份。客户端先用密码派生的密钥把整段会话加密，这里只负责收、取、删密文。
/// 服务端没有密码，也就解不开内容。单会话 4MB、单账号 64MB 封顶，防止把免费额度打爆。
/// </summary>
public static class SyncApi
{
    private const int MaxBlobBytes = 4 * 1024 * 1024;
    private const int MaxTotalBytes = 64 * 1024 * 1024;

    public static void MapSyncApi(this WebApplication app)
    {
        var store = app.Services.GetRequiredService<IStore>();
        var tokens = app.Services.GetRequiredService<TokenService>();

        app.MapPost("/api/sync/put", async (SyncPutRequest req) =>
        {
            var account = await Require(store, tokens, req.Token);
            if (account is null) return Fail("登录状态已失效，请重新登录");

            var convKey = (req.ConvKey ?? "").Trim();
            if (convKey.Length is 0 or > 64) return Fail("会话标识不合法");

            var cipher = req.Cipher ?? "";
            if (cipher.Length == 0) return Fail("备份内容为空");
            if (cipher.Length > MaxBlobBytes) return Fail("这个会话的记录太大了，暂时无法备份");

            var existing = await store.GetBlobAsync(account.UserId, convKey);
            // 云端已经是更新的版本就不覆盖（多设备同时在线时以新者为准）
            if (existing is not null && existing.UpdatedAt > req.UpdatedAt)
                return Ok(ApiResult.Success("云端已是更新的版本"));

            var others = await store.ListBlobsAsync(account.UserId);
            var total = others.Where(b => b.ConvKey != convKey).Sum(b => (long)b.Cipher.Length) + cipher.Length;
            if (total > MaxTotalBytes) return Fail("云端备份空间已满（64MB），请先清理部分会话");

            await store.UpsertBlobAsync(new ConversationBlob
            {
                Id = account.UserId + "|" + convKey,
                UserId = account.UserId,
                ConvKey = convKey,
                UpdatedAt = req.UpdatedAt,
                Cipher = cipher
            });

            return Ok(ApiResult.Success("已备份"));
        });

        app.MapGet("/api/sync/list", async (string? token) =>
        {
            var account = await Require(store, tokens, token);
            if (account is null) return Fail("登录状态已失效，请重新登录");

            var blobs = await store.ListBlobsAsync(account.UserId);
            var result = ApiResult.Success();
            result.Backups = blobs.Select(b => new BlobInfoDto
            {
                ConvKey = b.ConvKey,
                UpdatedAt = b.UpdatedAt,
                Size = b.Cipher.Length
            }).ToList();
            return Ok(result);
        });

        app.MapGet("/api/sync/get", async (string? token, string? convKey) =>
        {
            var account = await Require(store, tokens, token);
            if (account is null) return Fail("登录状态已失效，请重新登录");

            var blob = await store.GetBlobAsync(account.UserId, (convKey ?? "").Trim());
            if (blob is null) return Fail("云端没有这个会话的备份");

            var result = ApiResult.Success();
            result.Conversation = new ConversationBlobDto
            {
                ConvKey = blob.ConvKey,
                UpdatedAt = blob.UpdatedAt,
                Cipher = blob.Cipher
            };
            return Ok(result);
        });

        app.MapPost("/api/sync/delete", async (SyncDeleteRequest req) =>
        {
            var account = await Require(store, tokens, req.Token);
            if (account is null) return Fail("登录状态已失效，请重新登录");

            await store.DeleteBlobAsync(account.UserId, (req.ConvKey ?? "").Trim());
            return Ok(ApiResult.Success("云端备份已删除"));
        });
    }

    private static IResult Ok(ApiResult r) => Results.Json(r, ChatJson.Options);
    private static IResult Fail(string msg) => Results.Json(ApiResult.Fail(msg), ChatJson.Options);

    private static async Task<Account?> Require(IStore store, TokenService tokens, string? token)
    {
        var payload = tokens.Verify(token, "ws");
        if (payload is null) return null;
        var account = await store.GetAccountAsync(payload.UserId);
        if (account is null || account.Status is "deleted") return null;
        return account;
    }
}
