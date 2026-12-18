using System.Net.Mail;

namespace ChatTop.Server.Web;

/// <summary>接口总入口 + 公共小工具。具体路由拆在 Api.Auth / Api.Security 里。</summary>
public static class Api
{
    public sealed class Req
    {
        public string? Email { get; set; }
        public string? Password { get; set; }
        public string? NewPassword { get; set; }
        public string? Nickname { get; set; }
        public string? Code { get; set; }
        public string? TicketId { get; set; }
        public string? DeviceId { get; set; }
        public string? DeviceName { get; set; }
        public string? Signature { get; set; }
        public string? AutoReply { get; set; }
        public string? UserId { get; set; }
        public string? RecoveryCode { get; set; }
        public string? Action { get; set; }
    }

    public static void Map(WebApplication app)
    {
        var tokens = app.Services.GetRequiredService<TokenService>();
        var store = app.Services.GetRequiredService<IStore>();
        var hub = app.Services.GetRequiredService<ChatHub>();
        var cfg = app.Services.GetRequiredService<AppSettings>();

        app.MapGet("/api/health", () => Results.Json(new
        {
            ok = true,
            db = store.Kind,
            mail = cfg.HasEmail ? "emailjs" : "none",
            time = Clock.NowMs()
        }));

        app.MapGet("/api/profile", async (HttpContext ctx) =>
        {
            var acc = await Current(ctx, store, tokens);
            if (acc is null) return Unauthorized();
            return Results.Json(new
            {
                ok = true,
                userId = acc.UserId,
                nickname = acc.Nickname,
                email = MaskEmail(acc.Email),
                signature = acc.Signature,
                autoReply = acc.AutoReply,
                createdAt = acc.CreatedAt
            });
        });

        app.MapGet("/api/account/info", async (HttpContext ctx) =>
        {
            var acc = await Current(ctx, store, tokens);
            if (acc is null) return Unauthorized();
            return Results.Json(new { ok = true, userId = acc.UserId, nickname = acc.Nickname, signature = acc.Signature });
        });

        app.MapPost("/api/account/signature", async (HttpContext ctx) =>
        {
            var acc = await Current(ctx, store, tokens);
            if (acc is null) return Unauthorized();
            var req = await Body(ctx);
            acc.Signature = (req?.Signature ?? "").Trim();
            if (acc.Signature.Length > 40) acc.Signature = acc.Signature[..40];
            await store.UpdateUserAsync(acc);
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/account/autoreply", async (HttpContext ctx) =>
        {
            var acc = await Current(ctx, store, tokens);
            if (acc is null) return Unauthorized();
            var req = await Body(ctx);
            acc.AutoReply = (req?.AutoReply ?? "").Trim();
            if (acc.AutoReply.Length > 60) acc.AutoReply = acc.AutoReply[..60];
            await store.UpdateUserAsync(acc);
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/account/kick", async (HttpContext ctx) =>
        {
            var acc = await Current(ctx, store, tokens);
            if (acc is null) return Unauthorized();
            var req = await Body(ctx);
            if (string.IsNullOrWhiteSpace(req?.DeviceId)) return Bad("参数不全");

            var device = await store.GetDeviceAsync(req.DeviceId!);
            if (device is not null)
            {
                device.UserId = "";
                device.DeviceName = "";
                await store.SaveDeviceAsync(device);
            }

            acc.TokenVersion++;
            await store.UpdateUserAsync(acc);
            await hub.KickAsync(acc.UserId, "已在其他设备下线");
            await Event(store, acc.UserId, "kick", "主动下线其他设备", ClientIp(ctx));

            return Results.Json(new { ok = true, token = tokens.Issue(acc.UserId, req.DeviceId!, acc.TokenVersion, TokenService.KindSession) });
        });

        AuthApi.Map(app, tokens, store, cfg);
        SecurityApi.Map(app, tokens, store, hub, cfg);
    }

    // ---------- 公共小工具 ----------

    public static async Task<Req?> Body(HttpContext ctx)
    {
        try { return await ctx.Request.ReadFromJsonAsync<Req>(); }
        catch { return null; }
    }

    public static IResult Bad(string message)
        => Results.Json(new { ok = false, error = message }, statusCode: 400);

    public static IResult Unauthorized()
        => Results.Json(new { ok = false, error = "请先登录" }, statusCode: 401);

    public static bool ValidEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Length > 120) return false;
        try { return new MailAddress(email.Trim()).Address.Contains('@'); }
        catch { return false; }
    }

    public static string MaskEmail(string email)
    {
        var at = email.IndexOf('@');
        if (at <= 1) return email;
        return email[..1] + "***" + email[(at - 1)..];
    }

    public static string ClientIp(HttpContext ctx)
    {
        var fwd = ctx.Request.Headers["X-Forwarded-For"].ToString();
        if (!string.IsNullOrWhiteSpace(fwd)) return fwd.Split(',')[0].Trim();
        return ctx.Connection.RemoteIpAddress?.ToString() ?? "";
    }

    public static async Task TouchDevice(IStore store, string userId, string? deviceId, string? deviceName, string ip)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return;
        await store.SaveDeviceAsync(new DeviceInfo
        {
            DeviceId = deviceId!,
            UserId = userId,
            DeviceName = string.IsNullOrWhiteSpace(deviceName) ? "未命名设备" : deviceName!.Trim(),
            LastSeen = Clock.NowMs(),
            Ip = ip
        });
    }

    public static Task Event(IStore store, string userId, string kind, string text, string ip)
        => store.AddEventAsync(new SecurityEvent
        {
            Id = Crypto.NewId("e_"),
            UserId = userId,
            Kind = kind,
            Text = text,
            At = Clock.NowMs(),
            Ip = ip
        });

    public static async Task<UserAccount?> Current(HttpContext ctx, IStore store, TokenService tokens)
    {
        var header = ctx.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        var payload = tokens.Verify(header[7..], TokenService.KindSession);
        if (payload is null) return null;
        var acc = await store.GetByIdAsync(payload.UserId);
        if (acc is null || acc.Status != UserStatus.Active || acc.TokenVersion != payload.Version) return null;
        return acc;
    }

    public static async Task<UserAccount?> SecurityAccount(HttpContext ctx, IStore store, TokenService tokens)
    {
        var token = ctx.Request.Headers.Authorization.ToString();
        token = token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? token[7..] : ctx.Request.Query["token"].ToString();
        var payload = tokens.Verify(token, TokenService.KindSecurity);
        if (payload is null) return null;
        return await store.GetByIdAsync(payload.UserId);
    }
}
