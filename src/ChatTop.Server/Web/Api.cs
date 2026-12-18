using System.Net.Mail;
using ChatTop.Server.Hub;

namespace ChatTop.Server.Web;

/// <summary>所有 HTTP 接口。全部手写，没建 Controller 层。</summary>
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
        var tickets = app.Services.GetRequiredService<TicketService>();
        var hub = app.Services.GetRequiredService<ChatHub>();
        var cfg = app.Services.GetRequiredService<AppSettings>();

        // ---------- 健康检查 ----------
        app.MapGet("/api/health", () => Results.Json(new { ok = true, db = store.Kind, mail = cfg.HasEmail ? "emailjs" : "none" }));

        // ---------- 注册 ----------
        app.MapPost("/api/register/start", async (HttpContext ctx) =>
        {
            var req = await Body(ctx);
            if (req is null) return Bad("请求格式不对");
            if (!ValidEmail(req.Email)) return Bad("邮箱格式不对");
            if ((req.Password ?? "").Length < 6) return Bad("密码至少 6 位");
            if (string.IsNullOrWhiteSpace(req.Nickname) || req.Nickname.Trim().Length > 16) return Bad("昵称请填 1-16 个字");

            var exists = await store.GetByEmailAsync(req.Email!.Trim().ToLowerInvariant());
            if (exists is not null && exists.Status != UserStatus.Pending) return Bad("这个邮箱已经注册过了");

            var (hash, salt) = Crypto.HashPassword(req.Password!);
            var payload = Json.To(new { email = req.Email.Trim().ToLowerInvariant(), nickname = req.Nickname!.Trim(), hash, salt });
            var ticketId = await tickets.CreateAsync("", TicketPurpose.Register, req.Email.Trim().ToLowerInvariant(), payload);
            return Results.Json(new { ok = true, ticketId, minutes = cfg.CodeMinutes });
        });

        app.MapPost("/api/register/verify", async (HttpContext ctx) =>
        {
            var req = await Body(ctx);
            if (req?.TicketId is null || req.Code is null) return Bad("参数不全");

            var (ok, err, ticket) = await tickets.VerifyAsync(req.TicketId, req.Code.Trim(), TicketPurpose.Register);
            if (!ok) return Bad(err);

            var p = Json.From<RegPayload>(ticket!.Payload);
            if (p is null) return Bad("注册信息已损坏，请重新注册");

            var codes = new List<string>();
            var acc = new UserAccount
            {
                UserId = Crypto.NewId("u_"),
                Email = p.Email,
                Nickname = p.Nickname,
                PasswordHash = p.Hash,
                Salt = p.Salt,
                Status = UserStatus.Active,
                CreatedAt = Clock.NowMs(),
                LastLoginAt = Clock.NowMs()
            };

            for (var i = 0; i < 8; i++)
            {
                var code = Crypto.NewRecoveryCode();
                codes.Add(code);
                acc.RecoveryCodeHashes.Add(Crypto.Hmac(cfg.Secret, Crypto.NormalizeCode(code)));
            }

            try { await store.CreateUserAsync(acc); }
            catch (StoreConflictException) { return Bad("这个邮箱已经注册过了"); }

            await TouchDevice(store, acc.UserId, req.DeviceId, req.DeviceName, ClientIp(ctx));
            await Event(store, acc.UserId, "register", "新账号注册", ClientIp(ctx));

            return Results.Json(new
            {
                ok = true,
                token = tokens.Issue(acc.UserId, req.DeviceId ?? "", acc.TokenVersion, TokenService.KindSession),
                userId = acc.UserId,
                nickname = acc.Nickname,
                recoveryCodes = codes
            });
        });

        // ---------- 登录 ----------
        app.MapPost("/api/login", async (HttpContext ctx) =>
        {
            var req = await Body(ctx);
            if (!ValidEmail(req?.Email) || string.IsNullOrEmpty(req!.Password)) return Bad("邮箱或密码不对");

            var acc = await store.GetByEmailAsync(req.Email!.Trim().ToLowerInvariant());
            if (acc is null || !Crypto.VerifyPassword(req.Password!, acc.PasswordHash, acc.Salt)) return Bad("邮箱或密码不对");
            if (acc.Status == UserStatus.Frozen) return Results.Json(new { ok = false, error = "账号已被冻结，请到安全中心解冻" }, statusCode: 403);

            var device = string.IsNullOrWhiteSpace(req.DeviceId) ? null : await store.GetDeviceAsync(req.DeviceId!);
            if (device is not null && device.UserId == acc.UserId)
            {
                acc.LastLoginAt = Clock.NowMs();
                await store.UpdateUserAsync(acc);
                await TouchDevice(store, acc.UserId, req.DeviceId, req.DeviceName, ClientIp(ctx));
                return Results.Json(new
                {
                    ok = true,
                    needCode = false,
                    token = tokens.Issue(acc.UserId, req.DeviceId ?? "", acc.TokenVersion, TokenService.KindSession),
                    userId = acc.UserId,
                    nickname = acc.Nickname
                });
            }

            // 新设备：强制邮箱二验
            var ticketId = await tickets.CreateAsync(acc.UserId, TicketPurpose.Login, acc.Email);
            await Event(store, acc.UserId, "login_new_device", "新设备登录（已发邮箱验证）", ClientIp(ctx));
            return Results.Json(new { ok = true, needCode = true, ticketId, minutes = cfg.CodeMinutes });
        });

        app.MapPost("/api/login/verify", async (HttpContext ctx) =>
        {
            var req = await Body(ctx);
            if (req?.TicketId is null || req.Code is null || string.IsNullOrWhiteSpace(req.Email)) return Bad("参数不全");

            var (ok, err, ticket) = await tickets.VerifyAsync(req.TicketId, req.Code.Trim(), TicketPurpose.Login);
            if (!ok) return Bad(err);

            var acc = await store.GetByIdAsync(ticket!.UserId);
            if (acc is null) return Bad("账号不存在");
            if (acc.Status == UserStatus.Frozen) return Results.Json(new { ok = false, error = "账号已被冻结" }, statusCode: 403);

            acc.LastLoginAt = Clock.NowMs();
            await store.UpdateUserAsync(acc);
            await TouchDevice(store, acc.UserId, req.DeviceId, req.DeviceName, ClientIp(ctx));
            await Event(store, acc.UserId, "login", "新设备验证通过并登录", ClientIp(ctx));

            return Results.Json(new
            {
                ok = true,
                token = tokens.Issue(acc.UserId, req.DeviceId ?? "", acc.TokenVersion, TokenService.KindSession),
                userId = acc.UserId,
                nickname = acc.Nickname
            });
        });

        // ---------- 忘记密码 ----------
        app.MapPost("/api/password/forgot/start", async (HttpContext ctx) =>
        {
            var req = await Body(ctx);
            if (!ValidEmail(req?.Email)) return Bad("邮箱格式不对");
            var acc = await store.GetByEmailAsync(req!.Email!.Trim().ToLowerInvariant());
            if (acc is not null)
                await tickets.CreateAsync(acc.UserId, TicketPurpose.Reset, acc.Email);
            return Results.Json(new { ok = true, minutes = cfg.CodeMinutes });
        });

        app.MapPost("/api/password/forgot/verify", async (HttpContext ctx) =>
        {
            var req = await Body(ctx);
            if (req?.TicketId is null || req.Code is null || string.IsNullOrWhiteSpace(req.Password)) return Bad("参数不全");
            if (req.Password!.Length < 6) return Bad("密码至少 6 位");

            var (ok, err, ticket) = await tickets.VerifyAsync(req.TicketId, req.Code.Trim(), TicketPurpose.Reset);
            if (!ok) return Bad(err);

            var acc = await store.GetByIdAsync(ticket!.UserId);
            if (acc is null) return Bad("账号不存在");

            var (hash, salt) = Crypto.HashPassword(req.Password!);
            acc.PasswordHash = hash;
            acc.Salt = salt;
            acc.TokenVersion++;
            await store.UpdateUserAsync(acc);
            await hub.KickAsync(acc.UserId, "密码已修改，请重新登录");
            await Event(store, acc.UserId, "password_reset", "通过邮箱验证码重置密码", ClientIp(ctx));

            return Results.Json(new { ok = true });
        });

        // ---------- 个人资料 ----------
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

            // 自己也会被版本号影响，所以发一张新票
            return Results.Json(new { ok = true, token = tokens.Issue(acc.UserId, req.DeviceId!, acc.TokenVersion, TokenService.KindSession) });
        });

        // ---------- 紧急冻结（网页入口，无需登录）----------
        app.MapPost("/api/security/freeze", async (HttpContext ctx) =>
        {
            var req = await Body(ctx);
            if (!ValidEmail(req?.Email)) return Bad("邮箱格式不对");
            var acc = await store.GetByEmailAsync(req!.Email!.Trim().ToLowerInvariant());
            if (acc is null) return Results.Json(new { ok = true }); // 不泄露账号是否存在

            acc.Status = UserStatus.Frozen;
            acc.TokenVersion++;
            await store.UpdateUserAsync(acc);
            await hub.KickAsync(acc.UserId, "账号已冻结");
            await Event(store, acc.UserId, "freeze", "账号被紧急冻结", ClientIp(ctx));
            return Results.Json(new { ok = true });
        });

        // 邮件里的“一键冻结”签名链接
        app.MapGet("/api/security/quick-freeze", async (HttpContext ctx) =>
        {
            var userId = ctx.Request.Query["u"].ToString();
            var sig = ctx.Request.Query["s"].ToString();
            if (userId.Length == 0 || !Crypto.FixedEquals(Crypto.Hmac(cfg.Secret, "quick-freeze|" + userId), sig))
                return Results.Json(new { ok = false, error = "链接签名不对" }, statusCode: 400);

            var acc = await store.GetByIdAsync(userId);
            if (acc is null) return Bad("账号不存在");

            acc.Status = UserStatus.Frozen;
            acc.TokenVersion++;
            await store.UpdateUserAsync(acc);
            await hub.KickAsync(acc.UserId, "账号已冻结");
            await Event(store, acc.UserId, "freeze", "通过邮件链接紧急冻结", ClientIp(ctx));
            return Results.Json(new { ok = true });
        });

        // ---------- 解冻：验证码 + 恢复码 + 强制改密 ----------
        app.MapPost("/api/security/unfreeze/start", async (HttpContext ctx) =>
        {
            var req = await Body(ctx);
            if (!ValidEmail(req?.Email)) return Bad("邮箱格式不对");
            var acc = await store.GetByEmailAsync(req!.Email!.Trim().ToLowerInvariant());
            if (acc is null) return Results.Json(new { ok = true, minutes = cfg.CodeMinutes });
            if (acc.Status != UserStatus.Frozen) return Bad("这个账号没有被冻结");

            await tickets.CreateAsync(acc.UserId, TicketPurpose.Unfreeze, acc.Email);
            return Results.Json(new { ok = true, minutes = cfg.CodeMinutes });
        });

        app.MapPost("/api/security/unfreeze/verify", async (HttpContext ctx) =>
        {
            var req = await Body(ctx);
            if (req?.TicketId is null || req.Code is null || string.IsNullOrWhiteSpace(req.RecoveryCode) || string.IsNullOrWhiteSpace(req.Password))
                return Bad("验证码、恢复码、新密码都要填");
            if (req.Password!.Length < 6) return Bad("密码至少 6 位");

            var (ok, err, ticket) = await tickets.VerifyAsync(req.TicketId, req.Code.Trim(), TicketPurpose.Unfreeze);
            if (!ok) return Bad(err);

            var acc = await store.GetByIdAsync(ticket!.UserId);
            if (acc is null) return Bad("账号不存在");

            var normalized = Crypto.NormalizeCode(req.RecoveryCode!);
            var hash = Crypto.Hmac(cfg.Secret, normalized);
            var hit = acc.RecoveryCodeHashes.FirstOrDefault(h => Crypto.FixedEquals(h, hash));
            if (hit is null) return Bad("恢复码不对");

            acc.RecoveryCodeHashes.Remove(hit);
            var (pwdHash, salt) = Crypto.HashPassword(req.Password!);
            acc.PasswordHash = pwdHash;
            acc.Salt = salt;
            acc.Status = UserStatus.Active;
            acc.TokenVersion++;
            await store.UpdateUserAsync(acc);
            await Event(store, acc.UserId, "unfreeze", "账号已解冻（剩余恢复码 " + acc.RecoveryCodeHashes.Count + " 枚）", ClientIp(ctx));

            return Results.Json(new { ok = true, remainingCodes = acc.RecoveryCodeHashes.Count });
        });

        // ---------- 安全中心“本人区” ----------
        app.MapPost("/api/security/me/start", async (HttpContext ctx) =>
        {
            var req = await Body(ctx);
            if (!ValidEmail(req?.Email)) return Bad("邮箱格式不对");
            var acc = await store.GetByEmailAsync(req!.Email!.Trim().ToLowerInvariant());
            if (acc is null) return Bad("账号不存在");
            await tickets.CreateAsync(acc.UserId, TicketPurpose.Security, acc.Email, cfg.PublicBaseUrl + "/security");
            return Results.Json(new { ok = true, minutes = cfg.CodeMinutes });
        });

        app.MapPost("/api/security/me/login", async (HttpContext ctx) =>
        {
            var req = await Body(ctx);
            if (req?.TicketId is null || req.Code is null) return Bad("参数不全");
            var (ok, err, ticket) = await tickets.VerifyAsync(req.TicketId, req.Code.Trim(), TicketPurpose.Security);
            if (!ok) return Bad(err);

            var acc = await store.GetByIdAsync(ticket!.UserId);
            if (acc is null) return Bad("账号不存在");

            return Results.Json(new
            {
                ok = true,
                token = tokens.Issue(acc.UserId, "web", acc.TokenVersion, TokenService.KindSecurity, TimeSpan.FromHours(1)),
                nickname = acc.Nickname,
                maskedEmail = MaskEmail(acc.Email)
            });
        });

        app.MapGet("/api/security/me/overview", async (HttpContext ctx) =>
        {
            var acc = await SecurityAccount(ctx, store, tokens);
            if (acc is null) return Unauthorized();

            var devices = await store.ListDevicesAsync(acc.UserId);
            var events = await store.ListEventsAsync(acc.UserId, 30);
            return Results.Json(new
            {
                ok = true,
                userId = acc.UserId,
                nickname = acc.Nickname,
                maskedEmail = MaskEmail(acc.Email),
                status = acc.Status,
                remainingCodes = acc.RecoveryCodeHashes.Count,
                devices = devices.Select(d => new { d.DeviceId, d.DeviceName, d.LastSeen, d.Ip }),
                events = events.Select(e => new { e.Kind, e.Text, e.At, e.Ip })
            });
        });

        app.MapGet("/api/security/devices", async (HttpContext ctx) =>
        {
            var acc = await SecurityAccount(ctx, store, tokens);
            if (acc is null) return Unauthorized();
            var devices = await store.ListDevicesAsync(acc.UserId);
            return Results.Json(new { ok = true, devices = devices.Select(d => new { d.DeviceId, d.DeviceName, d.LastSeen, d.Ip }) });
        });

        app.MapPost("/api/security/me/sendcode", async (HttpContext ctx) =>
        {
            var acc = await SecurityAccount(ctx, store, tokens);
            if (acc is null) return Unauthorized();
            var ticketId = await tickets.CreateAsync(acc.UserId, TicketPurpose.Security, acc.Email);
            return Results.Json(new { ok = true, ticketId, minutes = cfg.CodeMinutes });
        });

        app.MapPost("/api/security/me/action", async (HttpContext ctx) =>
        {
            var acc = await SecurityAccount(ctx, store, tokens);
            if (acc is null) return Unauthorized();
            var req = await Body(ctx);
            if (req?.TicketId is null || req.Code is null) return Bad("参数不全");

            var (ok, err, _) = await tickets.VerifyAsync(req.TicketId, req.Code.Trim(), TicketPurpose.Security);
            if (!ok) return Bad(err);

            switch (req.Action)
            {
                case "changePassword":
                    if ((req.NewPassword ?? "").Length < 6) return Bad("密码至少 6 位");
                    var (h, s) = Crypto.HashPassword(req.NewPassword!);
                    acc.PasswordHash = h;
                    acc.Salt = s;
                    acc.TokenVersion++;
                    await store.UpdateUserAsync(acc);
                    await hub.KickAsync(acc.UserId, "密码已修改，请重新登录");
                    await Event(store, acc.UserId, "password_change", "在安全中心修改密码", ClientIp(ctx));
                    return Results.Json(new { ok = true, message = "密码已修改，请重新登录客户端" });

                case "logoutAll":
                    acc.TokenVersion++;
                    await store.UpdateUserAsync(acc);
                    await hub.KickAsync(acc.UserId, "你已在安全中心下线所有设备");
                    await Event(store, acc.UserId, "logout_all", "下线所有设备", ClientIp(ctx));
                    return Results.Json(new { ok = true, message = "所有设备已下线" });

                case "freeze":
                    acc.Status = UserStatus.Frozen;
                    acc.TokenVersion++;
                    await store.UpdateUserAsync(acc);
                    await hub.KickAsync(acc.UserId, "账号已冻结");
                    await Event(store, acc.UserId, "freeze", "在安全中心冻结", ClientIp(ctx));
                    return Results.Json(new { ok = true, message = "账号已冻结" });

                default:
                    return Bad("未知操作");
            }
        });
    }

    // ---------- 工具 ----------

    private sealed record RegPayload(string Email, string Nickname, string Hash, string Salt);

    private static async Task<Req?> Body(HttpContext ctx)
    {
        try { return await ctx.Request.ReadFromJsonAsync<Req>(); }
        catch { return null; }
    }

    private static IResult Bad(string message) => Results.Json(new { ok = false, error = message }, statusCode: 400);
    private static IResult Unauthorized() => Results.Json(new { ok = false, error = "请先登录" }, statusCode: 401);

    private static bool ValidEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Length > 120) return false;
        try { return new MailAddress(email.Trim()).Address.Contains('@'); }
        catch { return false; }
    }

    private static string MaskEmail(string email)
    {
        var at = email.IndexOf('@');
        if (at <= 1) return email;
        var head = email[..1];
        var tail = email[(at - 1)..];
        return head + "***" + tail;
    }

    private static string ClientIp(HttpContext ctx)
    {
        var fwd = ctx.Request.Headers["X-Forwarded-For"].ToString();
        if (!string.IsNullOrWhiteSpace(fwd)) return fwd.Split(',')[0].Trim();
        return ctx.Connection.RemoteIpAddress?.ToString() ?? "";
    }

    private static async Task TouchDevice(IStore store, string userId, string? deviceId, string? deviceName, string ip)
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

    private static Task Event(IStore store, string userId, string kind, string text, string ip)
        => store.AddEventAsync(new SecurityEvent
        {
            Id = Crypto.NewId("e_"),
            UserId = userId,
            Kind = kind,
            Text = text,
            At = Clock.NowMs(),
            Ip = ip
        });

    private static async Task<UserAccount?> Current(HttpContext ctx, IStore store, TokenService tokens)
    {
        var header = ctx.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        var payload = tokens.Verify(header[7..], TokenService.KindSession);
        if (payload is null) return null;
        var acc = await store.GetByIdAsync(payload.UserId);
        if (acc is null || acc.Status != UserStatus.Active || acc.TokenVersion != payload.Version) return null;
        return acc;
    }

    private static async Task<UserAccount?> SecurityAccount(HttpContext ctx, IStore store, TokenService tokens)
    {
        var token = ctx.Request.Headers.Authorization.ToString();
        token = token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? token[7..] : ctx.Request.Query["token"].ToString();
        var payload = tokens.Verify(token, TokenService.KindSecurity);
        if (payload is null) return null;
        return await store.GetByIdAsync(payload.UserId);
    }
}
