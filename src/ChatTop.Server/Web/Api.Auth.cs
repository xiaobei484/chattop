namespace ChatTop.Server.Web;

/// <summary>注册 / 登录 / 忘记密码。新设备一律强制邮箱二验。</summary>
public static class AuthApi
{
    public static void Map(WebApplication app, TokenService tokens, IStore store, AppSettings cfg)
    {
        var tickets = app.Services.GetRequiredService<TicketService>();

        app.MapPost("/api/register/start", async (HttpContext ctx) =>
        {
            var req = await Api.Body(ctx);
            if (req is null) return Api.Bad("请求格式不对");
            if (!Api.ValidEmail(req.Email)) return Api.Bad("邮箱格式不对");
            if ((req.Password ?? "").Length < 6) return Api.Bad("密码至少 6 位");
            if (string.IsNullOrWhiteSpace(req.Nickname) || req.Nickname.Trim().Length > 16) return Api.Bad("昵称请填 1-16 个字");

            var email = req.Email!.Trim().ToLowerInvariant();
            var exists = await store.GetByEmailAsync(email);
            if (exists is not null) return Api.Bad("这个邮箱已经注册过了");

            var (hash, salt) = Crypto.HashPassword(req.Password!);
            var payload = Json.To(new RegPayload(email, req.Nickname!.Trim(), hash, salt));
            var ticketId = await tickets.CreateAsync("", TicketPurpose.Register, email, payload);
            return Results.Json(new { ok = true, ticketId, minutes = cfg.CodeMinutes });
        });

        app.MapPost("/api/register/verify", async (HttpContext ctx) =>
        {
            var req = await Api.Body(ctx);
            if (req?.TicketId is null || req.Code is null) return Api.Bad("参数不全");

            var (ok, err, ticket) = await tickets.VerifyAsync(req.TicketId, req.Code.Trim(), TicketPurpose.Register);
            if (!ok) return Api.Bad(err);

            var p = Json.From<RegPayload>(ticket!.Payload);
            if (p is null) return Api.Bad("注册信息已损坏，请重新注册");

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
            catch (StoreConflictException) { return Api.Bad("这个邮箱已经注册过了"); }

            await Api.TouchDevice(store, acc.UserId, req.DeviceId, req.DeviceName, Api.ClientIp(ctx));
            await Api.Event(store, acc.UserId, "register", "新账号注册", Api.ClientIp(ctx));

            return Results.Json(new
            {
                ok = true,
                token = tokens.Issue(acc.UserId, req.DeviceId ?? "", acc.TokenVersion, TokenService.KindSession),
                userId = acc.UserId,
                nickname = acc.Nickname,
                recoveryCodes = codes
            });
        });

        app.MapPost("/api/login", async (HttpContext ctx) =>
        {
            var req = await Api.Body(ctx);
            if (!Api.ValidEmail(req?.Email) || string.IsNullOrEmpty(req!.Password)) return Api.Bad("邮箱或密码不对");

            var acc = await store.GetByEmailAsync(req.Email!.Trim().ToLowerInvariant());
            if (acc is null || !Crypto.VerifyPassword(req.Password!, acc.PasswordHash, acc.Salt)) return Api.Bad("邮箱或密码不对");
            if (acc.Status == UserStatus.Frozen)
                return Results.Json(new { ok = false, error = "账号已被冻结，请到安全中心解冻" }, statusCode: 403);

            var device = string.IsNullOrWhiteSpace(req.DeviceId) ? null : await store.GetDeviceAsync(req.DeviceId!);
            if (device is not null && device.UserId == acc.UserId)
            {
                acc.LastLoginAt = Clock.NowMs();
                await store.UpdateUserAsync(acc);
                await Api.TouchDevice(store, acc.UserId, req.DeviceId, req.DeviceName, Api.ClientIp(ctx));
                return Results.Json(new
                {
                    ok = true,
                    needCode = false,
                    token = tokens.Issue(acc.UserId, req.DeviceId ?? "", acc.TokenVersion, TokenService.KindSession),
                    userId = acc.UserId,
                    nickname = acc.Nickname
                });
            }

            var ticketId = await tickets.CreateAsync(acc.UserId, TicketPurpose.Login, acc.Email);
            await Api.Event(store, acc.UserId, "login_new_device", "新设备登录（已发邮箱验证）", Api.ClientIp(ctx));
            return Results.Json(new { ok = true, needCode = true, ticketId, minutes = cfg.CodeMinutes, maskedEmail = Api.MaskEmail(acc.Email) });
        });

        app.MapPost("/api/login/verify", async (HttpContext ctx) =>
        {
            var req = await Api.Body(ctx);
            if (req?.TicketId is null || req.Code is null) return Api.Bad("参数不全");

            var (ok, err, ticket) = await tickets.VerifyAsync(req.TicketId, req.Code.Trim(), TicketPurpose.Login);
            if (!ok) return Api.Bad(err);

            var acc = await store.GetByIdAsync(ticket!.UserId);
            if (acc is null) return Api.Bad("账号不存在");
            if (acc.Status == UserStatus.Frozen)
                return Results.Json(new { ok = false, error = "账号已被冻结" }, statusCode: 403);

            acc.LastLoginAt = Clock.NowMs();
            await store.UpdateUserAsync(acc);
            await Api.TouchDevice(store, acc.UserId, req.DeviceId, req.DeviceName, Api.ClientIp(ctx));
            await Api.Event(store, acc.UserId, "login", "新设备验证通过并登录", Api.ClientIp(ctx));

            return Results.Json(new
            {
                ok = true,
                token = tokens.Issue(acc.UserId, req.DeviceId ?? "", acc.TokenVersion, TokenService.KindSession),
                userId = acc.UserId,
                nickname = acc.Nickname
            });
        });

        app.MapPost("/api/password/forgot/start", async (HttpContext ctx) =>
        {
            var req = await Api.Body(ctx);
            if (!Api.ValidEmail(req?.Email)) return Api.Bad("邮箱格式不对");
            var acc = await store.GetByEmailAsync(req!.Email!.Trim().ToLowerInvariant());
            string? ticketId = null;
            if (acc is not null) ticketId = await tickets.CreateAsync(acc.UserId, TicketPurpose.Reset, acc.Email);
            return Results.Json(new { ok = true, ticketId, minutes = cfg.CodeMinutes });
        });

        app.MapPost("/api/password/forgot/verify", async (HttpContext ctx) =>
        {
            var req = await Api.Body(ctx);
            if (req?.TicketId is null || req.Code is null || string.IsNullOrWhiteSpace(req.Password)) return Api.Bad("参数不全");
            if (req.Password!.Length < 6) return Api.Bad("密码至少 6 位");

            var (ok, err, ticket) = await tickets.VerifyAsync(req.TicketId, req.Code.Trim(), TicketPurpose.Reset);
            if (!ok) return Api.Bad(err);

            var acc = await store.GetByIdAsync(ticket!.UserId);
            if (acc is null) return Api.Bad("账号不存在");

            var (hash, salt) = Crypto.HashPassword(req.Password!);
            acc.PasswordHash = hash;
            acc.Salt = salt;
            acc.TokenVersion++;
            await store.UpdateUserAsync(acc);
            await app.Services.GetRequiredService<Hub.ChatHub>().KickAsync(acc.UserId, "密码已修改，请重新登录");
            await Api.Event(store, acc.UserId, "password_reset", "通过邮箱验证码重置密码", Api.ClientIp(ctx));

            return Results.Json(new { ok = true });
        });
    }

    private sealed record RegPayload(string Email, string Nickname, string Hash, string Salt);
}
