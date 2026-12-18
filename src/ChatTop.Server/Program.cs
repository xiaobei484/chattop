using ChatTop.Server;
using ChatTop.Server.Data;
using ChatTop.Server.Hub;
using ChatTop.Server.Services;
using ChatTop.Server.Web;
using Microsoft.AspNetCore.HttpOverrides;

var cfg = AppSettings.FromEnv();

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls($"http://0.0.0.0:{cfg.Port}");

builder.Services.AddSingleton(cfg);
builder.Services.AddSingleton<IStore>(_ => cfg.HasSupabase ? new SupabaseStore(cfg) : new MemoryStore());
builder.Services.AddSingleton<TokenService>();
builder.Services.AddSingleton<MailService>();
builder.Services.AddSingleton<TicketService>();
builder.Services.AddSingleton<ChatHub>();

var app = builder.Build();
var store = app.Services.GetRequiredService<IStore>();

var forwarded = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
};
forwarded.KnownNetworks.Clear();
forwarded.KnownProxies.Clear();
app.UseForwardedHeaders(forwarded);

app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });

Api.Map(app);

app.Map("/ws", async (HttpContext ctx) =>
{
    await WsEndpoint.HandleAsync(
        ctx,
        ctx.RequestServices.GetRequiredService<ChatHub>(),
        ctx.RequestServices.GetRequiredService<IStore>(),
        ctx.RequestServices.GetRequiredService<TokenService>(),
        ctx.RequestServices.GetRequiredService<AppSettings>());
});

app.MapGet("/security", () => Results.Content(SecurityCenterPage.Html, "text/html; charset=utf-8"));

app.MapGet("/", () => Results.Content($"""
<!DOCTYPE html>
<html lang="zh-CN"><head><meta charset="utf-8"><title>chattop</title>
<style>body{{font-family:system-ui,sans-serif;background:#F4F8FC;color:#22313F;padding:40px 20px;line-height:1.8}}
.box{{max-width:460px;margin:0 auto;background:#fff;border:1px solid #E4EDF6;border-radius:12px;padding:22px}}
a{{color:#1E9FFF}}</style></head><body><div class="box">
<h2 style="margin-top:0">chattop 服务端运行中</h2>
<p>数据库：{store.Kind}</p>
<p>邮件：{(cfg.HasEmail ? "EmailJS 已配置" : "未配置（验证码只打日志）")}</p>
<p><a href="/security">打开安全中心</a> · <a href="/api/health">健康检查</a></p>
</div></body></html>
""", "text/html; charset=utf-8"));

Console.WriteLine("chattop server listening on 0.0.0.0:" + cfg.Port);
Console.WriteLine("  store = " + (cfg.HasSupabase ? "supabase" : "memory"));
Console.WriteLine("  mail  = " + (cfg.HasEmail ? "emailjs" : "none (DEV)"));

app.Run();
