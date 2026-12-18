using ChatTop.Server.Hub;

namespace ChatTop.Server.Web;

/// <summary>冻结 / 解冻 / 安全中心本人区。冻结不自动解除，解冻=验证码+恢复码+改密。</summary>
public static class SecurityApi
{
    public static void Map(WebApplication app, TokenService tokens, IStore store, ChatHub hub, AppSettings cfg)
    {
        var tickets = app.Services.GetRequiredService<TicketService>();

        // 紧急冻结：只要知道注册邮箱就能冻（不需要密码，就是为了防骗验证码）
        app.MapPost("/api/security/freeze", async (HttpContext ctx) =>
        {
            var req = await Api.Body(ctx);
            if (!Api.ValidEmail(req?.Email)) return Api.Bad("邮箱格式不对");
            var acc = await store.GetByEmailAsync(req!.Email!.Trim().ToLowerInvariant());
            if (acc is null) return Results.Json(new { ok = true }); // 不泄露账号是否存在

            acc.Status = UserStatus.Frozen;
            acc.TokenVersion++;
            await store.UpdateUserAsync(acc);
            await hub.KickAsync(acc.UserId, "账号已冻结");
            await Api.Event(store, acc.UserId, "freeze", "账号被紧急冻结", Api.ClientIp(ctx));
            return Results.Json(new { ok = true });
        });

        // 邮件里的签名冻结链接
        app.MapGet("/api/security/quick-freeze", async (HttpContext ctx) =>
        {
            var userId = ctx.Request.Query["u"].ToString();
            var sig = ctx.Request.Query["s"].ToString();
            if (userId.Length == 0 || !Crypto.FixedEquals(Crypto.Hmac(cfg.Secret, "quick-freeze|" + userId), sig))
                return Results.Json(new { ok = false, error = "链接签名不对" }, statusCode: 400);

            var acc = await store.GetByIdAsync(userId);
            if (acc is null) return Api.Bad("账号不存在");

            acc.Status = UserStatus.Frozen;
            acc.TokenVersion++;
            await store.UpdateUserAsync(acc);
            await hub.KickAsync(acc.UserId, "账号已冻结");
            await Api.Event(store, acc.UserId, "freeze", "通过邮件链接紧急冻结", Api.ClientIp(ctx));
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/security/unfreeze/start", async (HttpContext ctx) =>
        {
            var req = await Api.Body(ctx);
            if (!Api.ValidEmail(req?.Email)) return Api.Bad("邮箱格式不对");
            var acc = await store.GetByEmailAsync(req!.Email!.Trim().ToLowerInvariant());
            if (acc is null) return Results.Json(new { ok = false, error = "账号不存在" }, statusCode: 404);
            if (acc.Status != UserStatus.Frozen) return Api.Bad("这个账号没有被冻结");

            var ticketId = await tickets.CreateAsync(acc.UserId, TicketPurpose.Unfreeze, acc.Email);
            return Results.Json(new { ok = true, ticketId, minutes = cfg.CodeMinutes });
        });

        app.MapPost("/api/security/unfreeze/verify", async (HttpContext ctx) =>
        {
            var req = await Api.Body(ctx);
            if (req?.TicketId is null || req.Code is null || string.IsNullOrWhiteSpace(req.RecoveryCode) || string.IsNullOrWhiteSpace(req.Password))
                return Api.Bad("验证码、恢复码、新密码都要填");
            if (req.Password!.Length < 6) return Api.Bad("密码至少 6 位");

            var (ok, err, ticket) = await tickets.VerifyAsync(req.TicketId, req.Code.Trim(), TicketPurpose.Unfreeze);
            if (!ok) return Api.Bad(err);

            var acc = await store.GetByIdAsync(ticket!.UserId);
            if (acc is null) return Api.Bad("账号不存在");

            var normalized = Crypto.NormalizeCode(req.RecoveryCode!);
            var hash = Crypto.Hmac(cfg.Secret, normalized);
            var hit = acc.RecoveryCodeHashes.FirstOrDefault(h => Crypto.FixedEquals(h, hash));
            if (hit is null) return Api.Bad("恢复码不对");

            acc.RecoveryCodeHashes.Remove(hit);
            var (pwdHash, salt) = Crypto.HashPassword(req.Password!);
            acc.PasswordHash = pwdHash;
            acc.Salt = salt;
            acc.Status = UserStatus.Active;
            acc.TokenVersion++;
            await store.UpdateUserAsync(acc);
            await Api.Event(store, acc.UserId, "unfreeze", "账号已解冻（剩余恢复码 " + acc.RecoveryCodeHashes.Count + " 枚）", Api.ClientIp(ctx));

            return Results.Json(new { ok = true, remainingCodes = acc.RecoveryCodeHashes.Count });
        });

        // ---------- 本人区 ----------

        app.MapPost("/api/security/me/start", async (HttpContext ctx) =>
        {
            var req = await Api.Body(ctx);
            if (!Api.ValidEmail(req?.Email)) return Api.Bad("邮箱格式不对");
            var acc = await store.GetByEmailAsync(req!.Email!.Trim().ToLowerInvariant());
            if (acc is null) return Api.Bad("账号不存在");

            var ticketId = await tickets.CreateAsync(acc.UserId, TicketPurpose.Security, acc.Email);
            return Results.Json(new { ok = true, ticketId, minutes = cfg.CodeMinutes });
        });

        app.MapPost("/api/security/me/login", async (HttpContext ctx) =>
        {
            var req = await Api.Body(ctx);
            if (req?.TicketId is null || string.IsNullOrWhiteSpace(req.Code)) return Api.Bad("参数不全");

            var (ok, err, ticket) = await tickets.VerifyAsync(req.TicketId, req.Code.Trim(), TicketPurpose.Security);
            if (!ok) return Api.Bad(err);

            var acc = await store.GetByIdAsync(ticket!.UserId);
            if (acc is null) return Api.Bad("账号不存在");

            return Results.Json(new
            {
                ok = true,
                token = tokens.Issue(acc.UserId, "web", acc.TokenVersion, TokenService.KindSecurity, TimeSpan.FromHours(1)),
                nickname = acc.Nickname,
                maskedEmail = Api.MaskEmail(acc.Email)
            });
        });

        app.MapGet("/api/security/me/overview", async (HttpContext ctx) =>
        {
            var acc = await Api.SecurityAccount(ctx, store, tokens);
            if (acc is null) return Api.Unauthorized();

            var devices = await store.ListDevicesAsync(acc.UserId);
            var events = await store.ListEventsAsync(acc.UserId, 30);
            return Results.Json(new
            {
                ok = true,
                userId = acc.UserId,
                nickname = acc.Nickname,
                maskedEmail = Api.MaskEmail(acc.Email),
                status = acc.Status,
                remainingCodes = acc.RecoveryCodeHashes.Count,
                devices = devices.Select(d => new { d.DeviceId, d.DeviceName, d.LastSeen, d.Ip }),
                events = events.Select(e => new { e.Kind, e.Text, e.At, e.Ip })
            });
        });

        app.MapGet("/api/security/devices", async (HttpContext ctx) =>
        {
            var acc = await Api.SecurityAccount(ctx, store, tokens);
            if (acc is null) return Api.Unauthorized();
            var devices = await store.ListDevicesAsync(acc.UserId);
            return Results.Json(new { ok = true, devices = devices.Select(d => new { d.DeviceId, d.DeviceName, d.LastSeen, d.Ip }) });
        });

        app.MapPost("/api/security/me/sendcode", async (HttpContext ctx) =>
        {
            var acc = await Api.SecurityAccount(ctx, store, tokens);
            if (acc is null) return Api.Unauthorized();
            var ticketId = await tickets.CreateAsync(acc.UserId, TicketPurpose.Security, acc.Email);
            return Results.Json(new { ok = true, ticketId, minutes = cfg.CodeMinutes });
        });

        app.MapPost("/api/security/me/action", async (HttpContext ctx) =>
        {
            var acc = await Api.SecurityAccount(ctx, store, tokens);
            if (acc is null) return Api.Unauthorized();
            var req = await Api.Body(ctx);
            if (req?.TicketId is null || string.IsNullOrWhiteSpace(req.Code)) return Api.Bad("参数不全");

            var (ok, err, _) = await tickets.VerifyAsync(req.TicketId, req.Code.Trim(), TicketPurpose.Security);
            if (!ok) return Api.Bad(err);

            switch (req.Action)
            {
                case "changePassword":
                    if ((req.NewPassword ?? "").Length < 6) return Api.Bad("密码至少 6 位");
                    var (h, s) = Crypto.HashPassword(req.NewPassword!);
                    acc.PasswordHash = h;
                    acc.Salt = s;
                    acc.TokenVersion++;
                    await store.UpdateUserAsync(acc);
                    await hub.KickAsync(acc.UserId, "密码已修改，请重新登录");
                    await Api.Event(store, acc.UserId, "password_change", "在安全中心修改密码", Api.ClientIp(ctx));
                    return Results.Json(new { ok = true, message = "密码已修改，请用新密码重新登录客户端" });

                case "logoutAll":
                    acc.TokenVersion++;
                    await store.UpdateUserAsync(acc);
                    await hub.KickAsync(acc.UserId, "你已在安全中心下线所有设备");
                    await Api.Event(store, acc.UserId, "logout_all", "下线所有设备", Api.ClientIp(ctx));
                    return Results.Json(new { ok = true, message = "所有设备已下线" });

                case "freeze":
                    acc.Status = UserStatus.Frozen;
                    acc.TokenVersion++;
                    await store.UpdateUserAsync(acc);
                    await hub.KickAsync(acc.UserId, "账号已冻结");
                    await Api.Event(store, acc.UserId, "freeze", "在安全中心冻结", Api.ClientIp(ctx));
                    return Results.Json(new { ok = true, message = "账号已冻结" });

                default:
                    return Api.Bad("未知操作");
            }
        });
    }
}
