using System.Collections.Concurrent;
using System.Net.Mail;
using System.Text.RegularExpressions;
using ChatTop.Server.Data;
using ChatTop.Server.Hub;
using ChatTop.Server.Services;

namespace ChatTop.Server.Web;

/// <summary>极简按 key 限流，仅用于紧急冻结等功能，防刷。</summary>
public static class RateLimit
{
    private static readonly ConcurrentDictionary<string, (long Start, int Count)> Map = new();

    public static bool Allow(string key, int max, TimeSpan window)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var entry = Map.AddOrUpdate(key, _ => (now, 1), (_, old) =>
            now - old.Start > window.TotalMilliseconds ? (now, 1) : (old.Start, old.Count + 1));
        return entry.Count <= max;
    }
}

public static class Api
{
    private static readonly Regex UidRule = new("^[a-z0-9_]{3,20}$", RegexOptions.Compiled);

    public static void MapApi(this WebApplication app)
    {
        var cfg = app.Services.GetRequiredService<AppSettings>();
        var store = app.Services.GetRequiredService<IStore>();
        var tokens = app.Services.GetRequiredService<TokenService>();
        var tickets = app.Services.GetRequiredService<TicketService>();
        var hub = app.Services.GetRequiredService<ChatHub>();
        var mail = app.Services.GetRequiredService<MailService>();
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Api");

        // ---------- 健康检查 ----------
        app.MapGet("/api/health", () => Results.Json(new
        {
            ok = true,
            db = cfg.DbReady ? "supabase" : "memory",
            mail = cfg.MailReady ? "emailjs" : "none",
            online = hub.OnlineCount,
            serverTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        }, ChatJson.Options));

        // ---------- 注册 ----------
        app.MapPost("/api/register/start", async (RegisterRequest req, HttpContext ctx) =>
        {
            var uid = (req.UserId ?? "").Trim().ToLowerInvariant();
            var nickname = (req.Nickname ?? "").Trim();
            var email = (req.Email ?? "").Trim().ToLowerInvariant();
            var password = req.Password ?? "";

            if (!UidRule.IsMatch(uid)) return Fail("账号需为 3~20 位字母、数字或下划线（英文）");
            if (nickname.Length is < 1 or > 20) return Fail("昵称需为 1~20 个字");
            if (!IsEmail(email)) return Fail("邮箱格式不正确");
            if (password.Length < 8) return Fail("密码至少 8 位");

            if (!RateLimit.Allow("reg:" + Ip(ctx), 10, TimeSpan.FromHours(1)))
                return Fail("注册请求过于频繁，请稍后再试");
            if (!RateLimit.Allow("reg:mail:" + email, 3, TimeSpan.FromMinutes(10)))
                return Fail("该邮箱请求过于频繁，请稍后再试");

            var existing = await store.GetAccountAsync(uid);
            if (existing is not null && existing.Status != "pending")
                return Fail("该账号已被注册，换一个吧");

            var byEmail = await store.FindByEmailAsync(email);
            if (byEmail is not null && byEmail.UserId != uid)
                return Fail("该邮箱已被其他账号使用");

            var account = existing ?? new Account
            {
                UserId = uid,
                CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };
            account.Nickname = nickname;
            account.Email = email;
            account.PwdHash = Crypto.HashPassword(password);
            account.Status = "pending";

            var created = existing is null;
            if (created)
            {
                if (!await store.CreateAccountAsync(account))
                    return Fail("账号创建失败，可能已被占用");
            }
            else
            {
                await store.UpdateAccountAsync(account);
            }

            var (ok, message, ticketId) = await tickets.IssueAsync(account, TicketService.PurposeRegister, email);
            if (!ok) return Fail(message);

            await AddEvent(store, uid, "申请注册", $"昵称 {nickname}，邮箱 {TicketService.Mask(email)}");
            return Ok(new ApiResult
            {
                Ok = true,
                TicketId = ticketId,
                MaskedEmail = TicketService.Mask(email),
                Message = "验证码已发送到邮箱"
            });
        });

        app.MapPost("/api/register/verify", async (VerifyRequest req, HttpContext ctx) =>
        {
            var (ok, message, ticket) = await tickets.VerifyAsync(req.TicketId, TicketService.PurposeRegister, req.Code);
            if (!ok || ticket is null) return Fail(message);

            var account = await store.GetAccountAsync(ticket.UserId);
            if (account is null) return Fail("账号不存在");
            if (account.Status == "active") return Fail("账号已激活，请直接登录");

            account.Status = "active";
            account.TokenVersion = 1;

            var recoveryCodes = new List<string>();
            account.RecoveryHashes = new List<string>();
            for (var i = 0; i < 8; i++)
            {
                var code = Crypto.RandomRecoveryCode();
                recoveryCodes.Add(code);
                account.RecoveryHashes.Add(Crypto.Hmac(cfg.Secret, $"{account.UserId}|recovery|{code}"));
            }

            await store.UpdateAccountAsync(account);

            var deviceId = string.IsNullOrWhiteSpace(req.DeviceId) ? ChatMessage.NewId() : req.DeviceId;
            await store.UpsertDeviceAsync(new Device
            {
                Id = $"{account.UserId}:{deviceId}",
                UserId = account.UserId,
                DeviceId = deviceId,
                Name = string.IsNullOrWhiteSpace(req.DeviceName) ? "Windows 客户端" : req.DeviceName,
                LastLogin = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                LastIp = Ip(ctx)
            });

            await AddEvent(store, account.UserId, "注册成功", $"邮箱 {TicketService.Mask(account.Email)}，下发 8 枚恢复码");

            log.LogInformation("新账号激活：{User}", account.UserId);
            return Ok(new ApiResult
            {
                Ok = true,
                Token = tokens.IssueWs(account.UserId, deviceId, account.TokenVersion),
                Account = account.ToDto(),
                RecoveryCodes = recoveryCodes,
                Message = "注册成功"
            });
        });

        // ---------- 登录 ----------
        app.MapPost("/api/login", async (LoginRequest req, HttpContext ctx) =>
        {
            var login = (req.Login ?? "").Trim();
            var account = login.Contains('@')
                ? await store.FindByEmailAsync(login.ToLowerInvariant())
                : await store.GetAccountAsync(login.ToLowerInvariant());

            if (account is null) return Fail("账号或密码不正确");
            if (!Crypto.VerifyPassword(req.Password ?? "", account.PwdHash))
            {
                await AddEvent(store, account.UserId, "登录失败", $"密码错误，IP {Ip(ctx)}");
                return Fail("账号或密码不正确");
            }

            switch (account.Status)
            {
                case "frozen": return Fail("账号已冻结，请打开安全中心完成解冻");
                case "deleted": return Fail("账号已注销");
                case "pending": return Fail("账号尚未激活，请先完成注册验证码验证");
            }

            var deviceId = string.IsNullOrWhiteSpace(req.DeviceId) ? ChatMessage.NewId() : req.DeviceId;
            var ip = Ip(ctx);
            // 只要这台设备此前成功登录过（设备列表里有它），就算老设备，直接放行。
            // 以前还额外比较 IP，换个网络（手机热点、校园网、VPN）就要再收一次验证码，太烦了。
            var device = (await store.ListDevicesAsync(account.UserId)).FirstOrDefault(d => d.DeviceId == deviceId);
            var needCode = device is null;

            if (needCode)
            {
                if (!RateLimit.Allow("login:" + account.UserId, 6, TimeSpan.FromMinutes(10)))
                    return Fail("登录验证请求过于频繁，请稍后再试");

                var (sent, msg, ticketId) = await tickets.IssueAsync(account, TicketService.PurposeLogin, account.Email);
                if (!sent) return Fail(msg);
                await AddEvent(store, account.UserId, "新设备登录", $"设备 {req.DeviceName}，IP {ip}");
                return Ok(new ApiResult
                {
                    Ok = true,
                    NeedCode = true,
                    TicketId = ticketId,
                    MaskedEmail = TicketService.Mask(account.Email),
                    Message = "新设备登录，验证码已发送到邮箱"
                });
            }

            await TouchDevice(store, account.UserId, deviceId, req.DeviceName, ip);
            await AddEvent(store, account.UserId, "登录成功", $"设备 {req.DeviceName}，IP {ip}");
            return Ok(new ApiResult
            {
                Ok = true,
                Token = tokens.IssueWs(account.UserId, deviceId, account.TokenVersion),
                Account = account.ToDto(),
                Message = "登录成功"
            });
        });

        app.MapPost("/api/login/verify", async (LoginVerifyRequest req, HttpContext ctx) =>
        {
            var (ok, message, ticket) = await tickets.VerifyAsync(req.TicketId, TicketService.PurposeLogin, req.Code);
            if (!ok || ticket is null) return Fail(message);

            var account = await store.GetAccountAsync(ticket.UserId);
            if (account is null) return Fail("账号不存在");
            if (account.Status != "active") return Fail("账号状态异常，请前往安全中心");

            var deviceId = string.IsNullOrWhiteSpace(req.DeviceId) ? ChatMessage.NewId() : req.DeviceId;
            await TouchDevice(store, account.UserId, deviceId, req.DeviceName, Ip(ctx));
            await AddEvent(store, account.UserId, "登录成功", $"邮箱二验通过，设备 {req.DeviceName}，IP {Ip(ctx)}");

            return Ok(new ApiResult
            {
                Ok = true,
                Token = tokens.IssueWs(account.UserId, deviceId, account.TokenVersion),
                Account = account.ToDto(),
                Message = "登录成功"
            });
        });

        // ---------- 忘记密码 ----------
        app.MapPost("/api/password/forgot/start", async (ForgotStartRequest req) =>
        {
            var email = (req.Email ?? "").Trim().ToLowerInvariant();
            if (!IsEmail(email)) return Fail("邮箱格式不正确");
            if (!RateLimit.Allow("forgot:" + email, 3, TimeSpan.FromMinutes(10)))
                return Fail("请求过于频繁，请稍后再试");

            var account = await store.FindByEmailAsync(email);
            if (account is null) return Fail("该邮箱没有注册 chattop 账号");
            if (account.Status == "deleted") return Fail("该账号已注销");

            var (ok, message, ticketId) = await tickets.IssueAsync(account, TicketService.PurposeReset, account.Email);
            if (!ok) return Fail(message);
            return Ok(new ApiResult { Ok = true, TicketId = ticketId, MaskedEmail = TicketService.Mask(email), Message = "验证码已发送" });
        });

        app.MapPost("/api/password/forgot/verify", async (ForgotVerifyRequest req, HttpContext ctx) =>
        {
            var (ok, message, ticket) = await tickets.VerifyAsync(req.TicketId, TicketService.PurposeReset, req.Code);
            if (!ok || ticket is null) return Fail(message);

            var account = await store.GetAccountAsync(ticket.UserId);
            if (account is null) return Fail("账号不存在");
            if ((req.NewPassword ?? "").Length < 8) return Fail("新密码至少 8 位");
            if (Crypto.VerifyPassword(req.NewPassword!, account.PwdHash)) return Fail("新密码不能与旧密码相同");

            account.PwdHash = Crypto.HashPassword(req.NewPassword!);
            account.TokenVersion++;
            await store.UpdateAccountAsync(account);
            await hub.KickAsync(account.UserId, "password changed");

            await AddEvent(store, account.UserId, "重置密码", $"邮箱验证码通过，IP {Ip(ctx)}，所有设备已下线");
            return Ok(new ApiResult { Ok = true, Message = "密码已重置，请用新密码登录" });
        });

        // ---------- 资料与账号设置 ----------
        app.MapGet("/api/profile", async (string? userId, string? token) =>
        {
            var payload = tokens.Verify(token, "ws");
            if (payload is null) return Fail("登录状态已失效，请重新登录");
            var account = await store.GetAccountAsync((userId ?? "").ToLowerInvariant());
            if (account is null || account.Status == "deleted") return Fail("账号不存在");

            var dto = account.ToDto();
            dto.Online = hub.IsOnline(account.UserId);
            dto.Email = "";
            return Ok(new ApiResult { Ok = true, Account = dto });
        });

        app.MapPost("/api/account/signature", async (SignatureRequest req) =>
        {
            var account = await RequireAccount(store, tokens, req.Token);
            if (account is null) return Fail("登录状态已失效，请重新登录");
            var signature = (req.Signature ?? "").Trim();
            if (signature.Length > 40) return Fail("签名最多 40 个字");

            account.Signature = signature;
            await store.UpdateAccountAsync(account);
            return Ok(new ApiResult { Ok = true, Message = "签名已更新", Account = account.ToDto() });
        });

        app.MapPost("/api/account/autoreply", async (AutoReplyRequest req) =>
        {
            var account = await RequireAccount(store, tokens, req.Token);
            if (account is null) return Fail("登录状态已失效，请重新登录");
            var text = (req.Text ?? "").Trim();
            if (text.Length > 100) return Fail("自动回复最多 100 个字");
            if (req.Enabled && string.IsNullOrWhiteSpace(text)) return Fail("开启自动回复需要填写内容");

            account.AutoReplyEnabled = req.Enabled;
            account.AutoReplyText = text;
            await store.UpdateAccountAsync(account);
            return Ok(new ApiResult { Ok = true, Message = "自动回复已保存", Account = account.ToDto() });
        });

        app.MapGet("/api/account/info", async (string? token) =>
        {
            var payload = tokens.Verify(token, "ws");
            if (payload is null) return Fail("登录状态已失效，请重新登录");
            var account = await store.GetAccountAsync(payload.UserId);
            if (account is null) return Fail("账号不存在");

            var dto = account.ToDto();
            dto.Online = hub.IsOnline(account.UserId);
            var devices = (await store.ListDevicesAsync(account.UserId)).Select(d => d.ToDto()).ToList();
            return Ok(new ApiResult { Ok = true, Account = dto, Devices = devices });
        });

        app.MapPost("/api/account/kick", async (TokenRequest req) =>
        {
            var account = await RequireAccount(store, tokens, req.Token);
            if (account is null) return Fail("登录状态已失效，请重新登录");

            account.TokenVersion++;
            await store.UpdateAccountAsync(account);
            await hub.KickAsync(account.UserId, "kicked");
            await AddEvent(store, account.UserId, "全部下线", "本人操作：让所有设备重新登录");
            return Ok(new ApiResult { Ok = true, Message = "所有设备已下线，请重新登录" });
        });

        // ---------- 紧急冻结（无需登录） ----------
        app.MapPost("/api/security/freeze", async (FreezeRequest req, HttpContext ctx) =>
        {
            var uid = (req.UserId ?? "").Trim().ToLowerInvariant();
            if (uid.Length == 0) return Fail("请填写账号");

            var ip = Ip(ctx);
            if (!RateLimit.Allow("freeze:ip:" + ip, 10, TimeSpan.FromHours(1)))
                return Fail("操作过于频繁，请稍后再试");
            if (!RateLimit.Allow("freeze:" + uid, 3, TimeSpan.FromHours(1)))
                return Fail("该账号刚刚被冻结过，请勿重复操作");

            var account = await store.GetAccountAsync(uid);
            if (account is null) return Fail("账号不存在");
            if (account.Status == "deleted") return Fail("账号已注销");
            if (account.Status == "frozen")
                return Ok(new ApiResult { Ok = true, Message = "该账号已处于冻结状态" });

            account.Status = "frozen";
            account.TokenVersion++;
            await store.UpdateAccountAsync(account);
            await hub.KickAsync(account.UserId, "frozen");
            await AddEvent(store, account.UserId, "紧急冻结", $"理由：{Trim(req.Reason, 60)}，来源 IP {ip}");

            _ = mail.SendAsync(account.Email,
                "【chattop】账号已被冻结",
                "你的 chattop 账号已被紧急冻结",
                "你的账号刚刚被发起紧急冻结，所有设备已下线。若这是你本人操作，请在安全中心完成解冻（需要邮箱验证码 + 一次性恢复码 + 设置新密码）。若不是你本人操作，说明有人可能盯上了你的账号，请尽快通过安全中心解冻并修改密码。",
                "—", cfg.CodeMinutes);

            return Ok(new ApiResult { Ok = true, Message = "账号已冻结，盗号者已被踢下线" });
        });

        app.MapGet("/api/security/quick-freeze", async (string? uid, long exp, string? sig) =>
        {
            var userId = (uid ?? "").Trim().ToLowerInvariant();
            if (userId.Length == 0 || !tokens.QuickFreezeValid(userId, exp, sig ?? ""))
                return Results.Content(QuickFreezePage("链接无效或已过期", "请打开安全中心手动冻结账号。", false), "text/html; charset=utf-8");

            var account = await store.GetAccountAsync(userId);
            if (account is null)
                return Results.Content(QuickFreezePage("账号不存在", "请确认账号是否输入正确。", false), "text/html; charset=utf-8");

            if (account.Status == "frozen")
                return Results.Content(QuickFreezePage("账号已是冻结状态", "无需重复冻结，可直接走解冻流程。", true), "text/html; charset=utf-8");

            account.Status = "frozen";
            account.TokenVersion++;
            await store.UpdateAccountAsync(account);
            await hub.KickAsync(account.UserId, "frozen");
            await AddEvent(store, account.UserId, "邮件一键冻结", "从告警邮件中的一键冻结链接发起");
            return Results.Content(QuickFreezePage("账号已冻结", "所有设备已被踢下线。解冻需要邮箱验证码 + 一次性恢复码，并设置新密码。", true), "text/html; charset=utf-8");
        });

        // ---------- 解冻 ----------
        app.MapPost("/api/security/unfreeze/start", async (UnfreezeStartRequest req) =>
        {
            var uid = (req.UserId ?? "").Trim().ToLowerInvariant();
            var email = (req.Email ?? "").Trim().ToLowerInvariant();
            var account = await store.GetAccountAsync(uid);
            if (account is null) return Fail("账号不存在");
            if (!string.Equals(account.Email, email, StringComparison.OrdinalIgnoreCase)) return Fail("账号与邮箱不匹配");
            if (account.Status != "frozen") return Fail("该账号当前不需要解冻");
            if (!RateLimit.Allow("unfreeze:" + uid, 5, TimeSpan.FromMinutes(10))) return Fail("请求过于频繁，请稍后再试");

            var (ok, msg, ticketId) = await tickets.IssueAsync(account, TicketService.PurposeUnfreeze, account.Email);
            if (!ok) return Fail(msg);
            return Ok(new ApiResult { Ok = true, TicketId = ticketId, MaskedEmail = TicketService.Mask(email), Message = "验证码已发送" });
        });

        app.MapPost("/api/security/unfreeze/verify", async (UnfreezeVerifyRequest req, HttpContext ctx) =>
        {
            var (ok, message, ticket) = await tickets.VerifyAsync(req.TicketId, TicketService.PurposeUnfreeze, req.Code);
            if (!ok || ticket is null) return Fail(message);

            var account = await store.GetAccountAsync(ticket.UserId);
            if (account is null) return Fail("账号不存在");
            if (account.Status != "frozen") return Fail("该账号当前不需要解冻");
            if ((req.NewPassword ?? "").Length < 8) return Fail("新密码至少 8 位");
            if (Crypto.VerifyPassword(req.NewPassword!, account.PwdHash)) return Fail("新密码不能与旧密码相同");
            if (!TryConsumeRecovery(account, req.RecoveryCode, cfg.Secret)) return Fail("恢复码不正确或已使用");

            account.PwdHash = Crypto.HashPassword(req.NewPassword!);
            account.Status = "active";
            account.TokenVersion++;
            await store.UpdateAccountAsync(account);
            await hub.KickAsync(account.UserId, "unfrozen");

            await AddEvent(store, account.UserId, "解除冻结", $"双因子通过，恢复码已作废一枚，IP {Ip(ctx)}");
            return Ok(new ApiResult { Ok = true, Message = "账号已解冻，请用新密码重新登录" });
        });

        // ---------- 安全中心本人区 ----------
        app.MapPost("/api/security/me/start", async (SecLoginRequest req) =>
        {
            var account = await store.GetAccountAsync((req.UserId ?? "").Trim().ToLowerInvariant());
            if (account is null) return Fail("账号不存在");
            if (!string.Equals(account.Email, (req.Email ?? "").Trim().ToLowerInvariant(), StringComparison.OrdinalIgnoreCase))
                return Fail("账号与邮箱不匹配");
            if (account.Status == "deleted") return Fail("账号已注销");
            if (!RateLimit.Allow("sec:" + account.UserId, 5, TimeSpan.FromMinutes(10))) return Fail("请求过于频繁，请稍后再试");

            var (ok, msg, ticketId) = await tickets.IssueAsync(account, TicketService.PurposeSecurity, account.Email);
            if (!ok) return Fail(msg);
            return Ok(new ApiResult { Ok = true, TicketId = ticketId, MaskedEmail = TicketService.Mask(account.Email), Message = "验证码已发送" });
        });

        app.MapPost("/api/security/me/login", async (SecVerifyRequest req) =>
        {
            var (ok, message, ticket) = await tickets.VerifyAsync(req.TicketId, TicketService.PurposeSecurity, req.Code);
            if (!ok || ticket is null) return Fail(message);

            var account = await store.GetAccountAsync(ticket.UserId);
            if (account is null) return Fail("账号不存在");
            return Ok(new ApiResult { Ok = true, SecToken = tokens.IssueSecurity(account.UserId), Message = "验证通过" });
        });

        app.MapGet("/api/security/me/overview", async (string? secToken) =>
        {
            var account = await RequireSecurity(store, tokens, secToken);
            if (account is null) return Fail("安全中心登录已过期，请重新验证");

            var dto = account.ToDto();
            dto.Online = hub.IsOnline(account.UserId);
            var devices = (await store.ListDevicesAsync(account.UserId)).Select(d => d.ToDto()).ToList();
            var events = (await store.ListEventsAsync(account.UserId, 30)).Select(e => e.ToDto()).ToList();
            return Ok(new ApiResult { Ok = true, Account = dto, Devices = devices, Events = events });
        });

        app.MapPost("/api/security/me/sendcode", async (SecSendCodeRequest req) =>
        {
            var account = await RequireSecurity(store, tokens, req.SecToken);
            if (account is null) return Fail("安全中心登录已过期，请重新验证");

            var newEmail = (req.NewEmail ?? "").Trim().ToLowerInvariant();
            if (!IsEmail(newEmail)) return Fail("新邮箱格式不正确");
            var exists = await store.FindByEmailAsync(newEmail);
            if (exists is not null && exists.UserId != account.UserId) return Fail("该邮箱已被其他账号使用");
            if (newEmail == account.Email) return Fail("新邮箱与当前邮箱相同");

            var (ok, msg, ticketId) = await tickets.IssueAsync(account, TicketService.PurposeRebind, newEmail, newEmail);
            if (!ok) return Fail(msg);
            return Ok(new ApiResult { Ok = true, TicketId = ticketId, Message = "验证码已发送到新邮箱" });
        });

        app.MapPost("/api/security/me/action", async (SecActionRequest req, HttpContext ctx) =>
        {
            var account = await RequireSecurity(store, tokens, req.SecToken);
            if (account is null) return Fail("安全中心登录已过期，请重新验证");

            switch (req.Action)
            {
                case "changePassword":
                {
                    if ((req.NewPassword ?? "").Length < 8) return Fail("新密码至少 8 位");
                    if (Crypto.VerifyPassword(req.NewPassword!, account.PwdHash)) return Fail("新密码不能与旧密码相同");
                    account.PwdHash = Crypto.HashPassword(req.NewPassword!);
                    account.TokenVersion++;
                    await store.UpdateAccountAsync(account);
                    await hub.KickAsync(account.UserId, "password changed");
                    await AddEvent(store, account.UserId, "修改密码", $"安全中心操作，IP {Ip(ctx)}");
                    return Ok(new ApiResult { Ok = true, Message = "密码已修改，所有设备已下线" });
                }
                case "kickAll":
                {
                    account.TokenVersion++;
                    await store.UpdateAccountAsync(account);
                    await hub.KickAsync(account.UserId, "kicked");
                    await AddEvent(store, account.UserId, "全部下线", "安全中心操作");
                    return Ok(new ApiResult { Ok = true, Message = "所有设备已下线" });
                }
                case "freeze":
                {
                    account.Status = "frozen";
                    account.TokenVersion++;
                    await store.UpdateAccountAsync(account);
                    await hub.KickAsync(account.UserId, "frozen");
                    await AddEvent(store, account.UserId, "本人冻结", "安全中心操作");
                    return Ok(new ApiResult { Ok = true, Message = "账号已冻结" });
                }
                case "unfreeze":
                {
                    return Fail("解冻需要恢复码，请使用安全中心的解冻入口");
                }
                case "delete":
                {
                    account.Status = "deleted";
                    account.TokenVersion++;
                    await store.UpdateAccountAsync(account);
                    await hub.KickAsync(account.UserId, "deleted");
                    await AddEvent(store, account.UserId, "注销账号", "软删除，账号保留占位");
                    return Ok(new ApiResult { Ok = true, Message = "账号已注销，本地聊天记录不受影响" });
                }
                case "rebindEmail":
                {
                    var newEmail = (req.NewEmail ?? "").Trim().ToLowerInvariant();
                    if (!IsEmail(newEmail)) return Fail("新邮箱格式不正确");
                    var (ok, message, ticket) = await tickets.VerifyAsync(req.TicketId, TicketService.PurposeRebind, req.NewEmailCode);
                    if (!ok || ticket is null) return Fail(message);
                    if (!string.Equals(ticket.UserId, account.UserId, StringComparison.OrdinalIgnoreCase)) return Fail("票据与账号不匹配");
                    if (!string.Equals(ticket.Target, newEmail, StringComparison.OrdinalIgnoreCase)) return Fail("新邮箱与申请时不一致");
                    if (!TryConsumeRecovery(account, req.RecoveryCode, cfg.Secret)) return Fail("恢复码不正确或已使用");

                    var oldEmail = account.Email;
                    account.Email = newEmail;
                    account.TokenVersion++;
                    await store.UpdateAccountAsync(account);
                    await hub.KickAsync(account.UserId, "email changed");
                    await AddEvent(store, account.UserId, "更换绑定邮箱", $"{TicketService.Mask(oldEmail)} → {TicketService.Mask(newEmail)}");
                    return Ok(new ApiResult { Ok = true, Message = "绑定邮箱已更换，请重新登录" });
                }
                default:
                    return Fail("未知操作");
            }
        });

        app.MapGet("/api/security/devices", async (string? secToken) =>
        {
            var account = await RequireSecurity(store, tokens, secToken);
            if (account is null) return Fail("安全中心登录已过期，请重新验证");
            var devices = (await store.ListDevicesAsync(account.UserId)).Select(d => d.ToDto()).ToList();
            return Ok(new ApiResult { Ok = true, Devices = devices });
        });
    }

    // ---------- 辅助 ----------

    private static IResult Ok(ApiResult r) => Results.Json(r, ChatJson.Options);
    private static IResult Fail(string msg) => Results.Json(ApiResult.Fail(msg), ChatJson.Options);

    private static bool IsEmail(string email)
    {
        try { return new MailAddress(email).Address.Equals(email, StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    private static string Ip(HttpContext ctx)
    {
        var xff = ctx.Request.Headers["X-Forwarded-For"].ToString();
        if (!string.IsNullOrWhiteSpace(xff)) return xff.Split(',')[0].Trim();
        return ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }

    private static string Trim(string? s, int max)
    {
        var v = (s ?? "").Trim();
        return v.Length <= max ? v : v[..max];
    }

    private static async Task<Account?> RequireAccount(IStore store, TokenService tokens, string? token)
    {
        var payload = tokens.Verify(token, "ws");
        if (payload is null) return null;
        var account = await store.GetAccountAsync(payload.UserId);
        if (account is null || account.Status is "deleted") return null;
        return account;
    }

    private static async Task<Account?> RequireSecurity(IStore store, TokenService tokens, string? secToken)
    {
        var payload = tokens.Verify(secToken, "sec");
        if (payload is null) return null;
        return await store.GetAccountAsync(payload.UserId);
    }

    private static async Task TouchDevice(IStore store, string userId, string deviceId, string? name, string ip)
    {
        await store.UpsertDeviceAsync(new Device
        {
            Id = $"{userId}:{deviceId}",
            UserId = userId,
            DeviceId = deviceId,
            Name = string.IsNullOrWhiteSpace(name) ? "Windows 客户端" : name,
            LastLogin = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            LastIp = ip
        });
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

    /// <summary>核验并作废一枚恢复码。</summary>
    private static bool TryConsumeRecovery(Account account, string? code, string secret)
    {
        var v = (code ?? "").Trim().ToUpperInvariant();
        if (v.Length == 0) return false;
        var hash = Crypto.Hmac(secret, $"{account.UserId}|recovery|{v}");
        var hit = account.RecoveryHashes.FirstOrDefault(h => Crypto.FixedEquals(h, hash));
        if (hit is null) return false;
        account.RecoveryHashes.Remove(hit);
        return true;
    }

    private static string QuickFreezePage(string title, string message, bool success) => $$"""
<!DOCTYPE html>
<html lang="zh-CN"><head><meta charset="utf-8"><title>chattop · {{title}}</title>
<meta name="viewport" content="width=device-width,initial-scale=1">
<style>
body{margin:0;font-family:-apple-system,"Segoe UI","Microsoft YaHei",sans-serif;background:#f2f6fa;color:#333;display:flex;align-items:center;justify-content:center;min-height:100vh}
.card{background:#fff;border-radius:14px;padding:36px 40px;box-shadow:0 12px 32px rgba(20,60,110,.10);max-width:460px}
h1{font-size:20px;margin:0 0 12px;color:{{(success ? "#1E9FFF" : "#e05555")}}}
p{line-height:1.8;color:#666;margin:0 0 20px}
a{color:#1E9FFF;text-decoration:none}
</style></head><body><div class="card"><h1>{{title}}</h1><p>{{message}}</p><a href="/security">前往安全中心 →</a></div></body></html>
""";
}
