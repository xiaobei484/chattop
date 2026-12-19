using ChatTop.Server.Data;
using ChatTop.Server.Services;
using ChatTop.Shared;

namespace ChatTop.Server.Web;

/// <summary>
/// 账号资料类接口。目前只有改昵称，单独成文件，避免 Api.cs 继续膨胀。
/// 昵称唯一性不要求（账号 UserId 才是唯一标识），所以这里只做长度和频率限制。
/// </summary>
public static class AccountApi
{
    /// <summary>头像上限：512KB 二进制。客户端会先裁成 256×256 的 JPEG，正常只有 20~40KB。</summary>
    private const int MaxAvatarBytes = 512 * 1024;

    public static void MapAccountApi(this WebApplication app)
    {
        var store = app.Services.GetRequiredService<IStore>();
        var tokens = app.Services.GetRequiredService<TokenService>();

        app.MapPost("/api/account/avatar", async (AvatarRequest req, HttpContext ctx) =>
        {
            var account = await Require(store, tokens, req.Token);
            if (account is null) return Fail("登录状态已失效，请重新登录");

            var data = (req.Avatar ?? "").Trim();

            // 空字符串 = 清除头像，回到首字色块
            if (data.Length == 0)
            {
                account.Avatar = "";
                await store.UpdateAccountAsync(account);
                return Ok(new ApiResult { Ok = true, Message = "已恢复默认头像", Account = account.ToDto() });
            }

            // 允许带 data:image/xxx;base64, 前缀，统一剥掉
            if (data.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
            {
                var comma = data.IndexOf(',');
                if (comma < 0) return Fail("图片数据不正确");
                data = data[(comma + 1)..];
            }

            byte[] bytes;
            try { bytes = Convert.FromBase64String(data); }
            catch { return Fail("图片数据不正确"); }

            if (bytes.Length > MaxAvatarBytes) return Fail("头像不能超过 500KB，请换一张小一点的图片");
            if (!IsImage(bytes)) return Fail("只支持 JPG / PNG 图片");

            if (!RateLimit.Allow("avatar:" + account.UserId, 10, TimeSpan.FromMinutes(10)))
                return Fail("换头像太频繁了，10 分钟后再试");

            account.Avatar = Convert.ToBase64String(bytes);
            await store.UpdateAccountAsync(account);
            await AddEvent(store, account.UserId, "修改头像", $"新头像 {bytes.Length / 1024.0:0.0} KB，IP {Ip(ctx)}");

            return Ok(new ApiResult { Ok = true, Message = "头像已更新", Account = account.ToDto() });
        });

        app.MapPost("/api/account/nickname", async (NicknameRequest req, HttpContext ctx) =>
        {
            var account = await Require(store, tokens, req.Token);
            if (account is null) return Fail("登录状态已失效，请重新登录");

            var nickname = (req.Nickname ?? "").Trim();
            if (nickname.Length is < 1 or > 20) return Fail("昵称需为 1~20 个字");
            if (nickname == account.Nickname)
                return Ok(new ApiResult { Ok = true, Message = "昵称没有变化", Account = account.ToDto() });

            // 防刷：10 分钟内最多 5 次，30 天内最多 3 次，避免频繁改名冒充他人
            if (!RateLimit.Allow("nick:" + account.UserId, 5, TimeSpan.FromMinutes(10)))
                return Fail("改昵称太频繁了，10 分钟后再试");
            if (!RateLimit.Allow("nick30d:" + account.UserId, 3, TimeSpan.FromDays(30)))
                return Fail("昵称 30 天内最多改 3 次");

            var before = account.Nickname;
            account.Nickname = nickname;
            await store.UpdateAccountAsync(account);
            await AddEvent(store, account.UserId, "修改昵称", $"「{before}」→「{nickname}」，IP {Ip(ctx)}");

            return Ok(new ApiResult { Ok = true, Message = "昵称已更新", Account = account.ToDto() });
        });
    }

    private static IResult Ok(ApiResult r) => Results.Json(r, ChatJson.Options);

    private static IResult Fail(string msg) => Results.Json(ApiResult.Fail(msg), ChatJson.Options);

    private static string Ip(HttpContext ctx) => ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    /// <summary>只放行真正的 JPEG / PNG（按文件头判断，不信扩展名）。</summary>
    private static bool IsImage(byte[] b) =>
        b.Length > 8 &&
        ((b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) ||
         (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47));

    private static async Task<Account?> Require(IStore store, TokenService tokens, string? token)
    {
        var payload = tokens.Verify(token, "ws");
        if (payload is null) return null;
        var account = await store.GetAccountAsync(payload.UserId);
        if (account is null || account.Status is "deleted") return null;
        return account;
    }

    private static async Task AddEvent(IStore store, string userId, string kind, string detail)
    {
        await store.AddEventAsync(new SecurityEvent
        {
            Id = Guid.NewGuid().ToString("N"),
            UserId = userId,
            Kind = kind,
            Detail = detail,
            CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        });
    }
}
