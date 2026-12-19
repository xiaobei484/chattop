using System.Text.RegularExpressions;
using ChatTop.Server.Data;
using ChatTop.Server.Services;

namespace ChatTop.Server.Web;

/// <summary>
/// 好友分享（空间）：发动态、看好友的时间线、点赞、评论。
/// 服务端不知道"谁是好友"——通讯录一直在客户端本地，所以发布时由客户端把可见好友一起带上来，
/// 存进 audience，读取时只放行 author=我 或 audience 含我 的记录。
/// 图片沿用聊天图那套：客户端压成 720 长边的 JPEG，这里只校验体积。
/// </summary>
public static class SpaceApi
{
    private const int MaxText = 500;
    private const int MaxImages = 4;
    private const int MaxImageChars = 95_000;   // Base64 长度，约 70KB 原图
    private const int MaxAudience = 200;
    private const int MaxComment = 200;
    private const int MaxComments = 200;

    private static readonly Regex UidRule = new("^[a-z0-9_]{3,20}$", RegexOptions.Compiled);

    public static void MapSpaceApi(this WebApplication app)
    {
        var store = app.Services.GetRequiredService<IStore>();
        var tokens = app.Services.GetRequiredService<TokenService>();

        // ---------- 时间线 ----------
        app.MapGet("/api/space/feed", async (string? token, int? limit) =>
        {
            var account = await Require(store, tokens, token);
            if (account is null) return Fail("登录状态已失效，请重新登录");

            var take = Math.Clamp(limit ?? 30, 1, 50);
            var posts = await store.ListSpaceFeedAsync(account.UserId, take);
            return Ok(new ApiResult { Ok = true, Posts = posts.Select(p => p.ToDto()).ToList() });
        });

        // ---------- 发一条 ----------
        app.MapPost("/api/space/post", async (SpacePostRequest req) =>
        {
            var account = await Require(store, tokens, req.Token);
            if (account is null) return Fail("登录状态已失效，请重新登录");

            var text = (req.Text ?? "").Trim();
            if (text.Length > MaxText) return Fail($"文字最多 {MaxText} 个字");

            var images = new List<string>();
            foreach (var raw in req.Images ?? new List<string>())
            {
                var data = StripPrefix(raw);
                if (data.Length == 0) continue;
                if (data.Length > MaxImageChars) return Fail("有图片太大了，换一张小一点的");
                if (!IsImage(data)) return Fail("图片数据不正确");
                images.Add(data);
                if (images.Count >= MaxImages) break;
            }

            if (text.Length == 0 && images.Count == 0) return Fail("写点什么，或者加张图");
            if (!RateLimit.Allow("space:post:" + account.UserId, 30, TimeSpan.FromHours(1)))
                return Fail("发得太频繁了，歇一会儿再发");

            var audience = new List<string> { account.UserId };
            foreach (var raw in req.Audience ?? new List<string>())
            {
                var uid = (raw ?? "").Trim().ToLowerInvariant();
                if (!UidRule.IsMatch(uid)) continue;
                if (audience.Contains(uid, StringComparer.OrdinalIgnoreCase)) continue;
                audience.Add(uid);
                if (audience.Count > MaxAudience) break;
            }

            var post = new SpacePost
            {
                Id = Guid.NewGuid().ToString("N")[..16],
                AuthorId = account.UserId,
                AuthorName = account.Nickname,
                Text = text,
                Images = images,
                Ts = ChatMessage.Now(),
                Audience = audience
            };
            await store.UpsertSpacePostAsync(post);

            return Ok(new ApiResult { Ok = true, Message = "已发布", Post = post.ToDto() });
        });

        // ---------- 点赞 / 取消 ----------
        app.MapPost("/api/space/like", async (SpaceIdRequest req) =>
        {
            var account = await Require(store, tokens, req.Token);
            if (account is null) return Fail("登录状态已失效，请重新登录");

            var post = await store.GetSpacePostAsync((req.PostId ?? "").Trim());
            if (post is null) return Fail("这条动态已经不在了");
            if (!post.Audience.Contains(account.UserId, StringComparer.OrdinalIgnoreCase))
                return Fail("你不在可见范围里");
            if (!RateLimit.Allow("space:like:" + account.UserId, 180, TimeSpan.FromMinutes(10)))
                return Fail("点得太快了");

            var already = post.Likes.Any(u => string.Equals(u, account.UserId, StringComparison.OrdinalIgnoreCase));
            if (already)
                post.Likes.RemoveAll(u => string.Equals(u, account.UserId, StringComparison.OrdinalIgnoreCase));
            else
                post.Likes.Add(account.UserId);

            await store.UpsertSpacePostAsync(post);
            return Ok(new ApiResult { Ok = true, Post = post.ToDto() });
        });

        // ---------- 评论 ----------
        app.MapPost("/api/space/comment", async (SpaceCommentRequest req) =>
        {
            var account = await Require(store, tokens, req.Token);
            if (account is null) return Fail("登录状态已失效，请重新登录");

            var post = await store.GetSpacePostAsync((req.PostId ?? "").Trim());
            if (post is null) return Fail("这条动态已经不在了");
            if (!post.Audience.Contains(account.UserId, StringComparer.OrdinalIgnoreCase))
                return Fail("你不在可见范围里");

            var text = (req.Text ?? "").Trim();
            if (text.Length == 0) return Fail("评论不能为空");
            if (text.Length > MaxComment) return Fail($"评论最多 {MaxComment} 个字");
            if (post.Comments.Count >= MaxComments) return Fail("评论太多了，这条就先这样吧");
            if (!RateLimit.Allow("space:cmt:" + account.UserId, 60, TimeSpan.FromMinutes(10)))
                return Fail("评论太频繁了，歇一会儿");

            post.Comments.Add(new SpaceComment
            {
                UserId = account.UserId,
                Name = account.Nickname,
                Text = text,
                Ts = ChatMessage.Now()
            });
            await store.UpsertSpacePostAsync(post);
            return Ok(new ApiResult { Ok = true, Post = post.ToDto() });
        });

        // ---------- 删自己的动态 ----------
        app.MapPost("/api/space/delete", async (SpaceIdRequest req) =>
        {
            var account = await Require(store, tokens, req.Token);
            if (account is null) return Fail("登录状态已失效，请重新登录");

            var post = await store.GetSpacePostAsync((req.PostId ?? "").Trim());
            if (post is null) return Ok(new ApiResult { Ok = true, Message = "已经删掉了" });
            if (!string.Equals(post.AuthorId, account.UserId, StringComparison.OrdinalIgnoreCase))
                return Fail("只能删自己的动态");

            await store.DeleteSpacePostAsync(post.Id);
            return Ok(new ApiResult { Ok = true, Message = "已删除" });
        });
    }

    // ---------- 辅助 ----------

    private static IResult Ok(ApiResult r) => Results.Json(r, ChatJson.Options);

    private static IResult Fail(string msg) => Results.Json(ApiResult.Fail(msg), ChatJson.Options);

    private static string StripPrefix(string? data)
    {
        var v = (data ?? "").Trim();
        if (!v.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) return v;
        var comma = v.IndexOf(',');
        return comma < 0 ? "" : v[(comma + 1)..];
    }

    /// <summary>只认真正的 JPEG / PNG（按文件头判断，不信扩展名）。</summary>
    private static bool IsImage(string base64)
    {
        try
        {
            var bytes = Convert.FromBase64String(base64);
            return bytes.Length > 8 &&
                   ((bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) ||
                    (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47));
        }
        catch
        {
            return false;
        }
    }

    private static async Task<Account?> Require(IStore store, TokenService tokens, string? token)
    {
        var payload = tokens.Verify(token, "ws");
        if (payload is null) return null;
        var account = await store.GetAccountAsync(payload.UserId);
        if (account is null || account.Status is "deleted" or "frozen") return null;
        return account;
    }
}
