using ChatTop.Server.Data;
using ChatTop.Server.Services;
using ChatTop.Shared;

namespace ChatTop.Server.Web;

/// <summary>
/// 账号资料类接口。目前只有改昵称，单独成文件，避免 Api.cs 继续膨胀。
/// 昵称不要求唯一（账号 UserId 才是唯一标识），所以只做长度和频率限制。
/// </summary>
public static class AccountApi
{
    public static void MapAccountApi(this WebApplication app)
    {
        var store = app.Services.GetRequiredService<IStore>();
        var tokens = app.Services.GetRequiredService<TokenService>();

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
