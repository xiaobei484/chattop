using ChatTop.Server;
using ChatTop.Server.Data;
using ChatTop.Server.Hub;
using ChatTop.Server.Services;
using ChatTop.Server.Web;
using Microsoft.AspNetCore.HttpOverrides;

var settings = AppSettings.FromEnv();

var builder = WebApplication.CreateBuilder(args);

// Docker / Render 用 PORT 环境变量；IIS（MonsterASP 这类 Windows 主机）由 ANCM 指定端口，
// 此时不能再抢着 UseUrls，否则 IIS 转发过来会连不上。
var envPort = Environment.GetEnvironmentVariable("PORT");
if (!string.IsNullOrWhiteSpace(envPort))
    builder.WebHost.UseUrls($"http://0.0.0.0:{envPort}");
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(o =>
{
    o.SingleLine = true;
    o.TimestampFormat = "HH:mm:ss ";
});

builder.Services.AddSingleton(settings);
// CHATTOP_DEV=1 时强制走内存库（本机自测不往线上表里写脏数据），存储桶仍用配置的 Supabase
builder.Services.AddSingleton<IStore>(_ => settings.DbReady && !settings.DevMode
    ? new SupabaseStore(settings.SupabaseUrl, settings.SupabaseKey)
    : new MemoryStore());
builder.Services.AddSingleton<TokenService>();
builder.Services.AddSingleton<MailService>();
builder.Services.AddSingleton<TicketService>();
builder.Services.AddSingleton<ChatHub>();
builder.Services.AddSingleton<MessageDispatcher>();
builder.Services.AddSingleton<StorageService>();
builder.Services.AddSingleton<WsEndpoint>();

// 安全中心可以挂 GitHub Pages（纯静态页），跨域调这里的接口。
// 账号接口本身就靠邮箱验证码 / secToken 鉴权，所以放开来源只影响"谁能发请求"，
// 拿不到验证码与 token 依然办不成事；限流在服务端，不依赖来源白名单。
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .SetIsOriginAllowed(_ => true)
    .AllowAnyHeader()
    .AllowAnyMethod()));

var app = builder.Build();

// Render 在反向代理后面，真实客户端 IP 从 X-Forwarded-For 取
app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
    KnownNetworks = { },
    KnownProxies = { }
});

var store = app.Services.GetRequiredService<IStore>();
if (!settings.DbReady)
    app.Logger.LogWarning("未配置 SUPABASE_URL / SUPABASE_SERVICE_KEY，正在使用内存存储：重启后账号会丢失，仅供本机调试。");
if (!settings.MailReady)
    app.Logger.LogWarning("未配置 EmailJS 凭据：注册 / 登录二验 / 改密的邮件发不出去。");
if (settings.Secret.StartsWith("chattop-dev-secret"))
    app.Logger.LogWarning("CHATTOP_SECRET 仍是默认值，公网部署前务必换成随机长字符串。");

app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });

app.UseCors();

app.MapApi();
app.MapSyncApi();
app.MapAccountApi();
app.MapSpaceApi();   // 好友分享（空间）
app.MapImApi();   // HTTP 长轮询传输层（不给 WebSocket 的主机走这条）
app.MapFileApi(); // 文件上传/下载的签名票据

// 启动时把私有存储桶准备好，第一次传文件就不用等建桶
var storage = app.Services.GetRequiredService<StorageService>();
if (storage.Ready) _ = storage.EnsureBucketAsync();
else app.Logger.LogWarning("未配置 SUPABASE_URL / SUPABASE_SERVICE_KEY：传文件功能不可用。");

var ws = app.Services.GetRequiredService<WsEndpoint>();
app.Map("/ws", (HttpContext ctx) => ws.HandleAsync(ctx));

app.MapGet("/security", () => Results.Content(SecurityCenterPage.Html, "text/html; charset=utf-8"));

app.MapGet("/", (AppSettings cfg) => Results.Content("""
<!DOCTYPE html>
<html lang="zh-CN"><head><meta charset="utf-8"><title>chattop</title>
<meta name="viewport" content="width=device-width,initial-scale=1">
<style>
body{margin:0;min-height:100vh;display:flex;align-items:center;justify-content:center;
font-family:-apple-system,"Segoe UI","Microsoft YaHei",sans-serif;background:linear-gradient(135deg,#eef6ff,#f7fbff);color:#2b333b}
.card{background:#fff;border-radius:16px;padding:40px 44px;box-shadow:0 16px 40px rgba(24,64,112,.10);max-width:520px}
h1{margin:0 0 6px;font-size:24px;color:#1E9FFF}
p{color:#66727f;line-height:1.8;margin:6px 0}
code{background:#f2f6fa;padding:2px 6px;border-radius:5px;font-size:13px}
a{color:#1E9FFF;text-decoration:none}
.dot{display:inline-block;width:8px;height:8px;border-radius:4px;background:#3CC77C;margin-right:6px}
</style></head>
<body><div class="card">
<h1>chattop</h1>
<p><span class="dot"></span>服务端运行中 · 在线 {{ONLINE}} 人 · 存储 {{DB}} · 邮件 {{MAIL}}</p>
<p>这是 chattop 的服务端，客户端连接地址填 <code>wss://本域名/ws</code>。</p>
<p style="margin-top:18px"><a href="/security">打开安全中心 →</a></p>
</div></body></html>
""".Replace("{{ONLINE}}", app.Services.GetRequiredService<ChatHub>().OnlineCount.ToString())
   .Replace("{{DB}}", cfg.DbReady ? "Supabase" : "内存(调试)")
   .Replace("{{MAIL}}", cfg.MailReady ? "EmailJS" : "未配置"),
   "text/html; charset=utf-8"));

app.Run();
