namespace ChatTop.Server;

/// <summary>所有可调项都从环境变量读，方便 Render 直接配。</summary>
public sealed class AppSettings
{
    public int Port { get; init; } = 5000;
    public string Secret { get; init; } = "";
    public string PublicBaseUrl { get; init; } = "";

    public string SupabaseUrl { get; init; } = "";
    public string SupabaseServiceKey { get; init; } = "";

    public string EmailJsServiceId { get; init; } = "";
    public string EmailJsTemplateId { get; init; } = "";
    public string EmailJsPublicKey { get; init; } = "";
    public string EmailJsPrivateKey { get; init; } = "";

    public int CodeMinutes { get; init; } = 10;
    public int TokenHours { get; init; } = 168;

    /// <summary>开发模式：不真发邮件，验证码打到控制台；没配 Supabase 时用内存存储。</summary>
    public bool DevMode { get; init; }

    public bool HasSupabase => !string.IsNullOrWhiteSpace(SupabaseUrl) && !string.IsNullOrWhiteSpace(SupabaseServiceKey);
    public bool HasEmail => !string.IsNullOrWhiteSpace(EmailJsServiceId)
        && !string.IsNullOrWhiteSpace(EmailJsTemplateId)
        && !string.IsNullOrWhiteSpace(EmailJsPublicKey);

    public static AppSettings FromEnv()
    {
        string E(string key, string fallback = "") =>
            Environment.GetEnvironmentVariable(key) is { Length: > 0 } v ? v.Trim() : fallback;

        int I(string key, int fallback) =>
            int.TryParse(Environment.GetEnvironmentVariable(key), out var v) && v > 0 ? v : fallback;

        var port = I("PORT", 5000);
        if (int.TryParse(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")?.Split(':').LastOrDefault(), out var fromUrls) && fromUrls > 0)
            port = fromUrls;

        return new AppSettings
        {
            Port = port,
            Secret = E("CHATTOP_SECRET", "chattop-dev-secret-change-me"),
            PublicBaseUrl = E("PUBLIC_BASE_URL").TrimEnd('/'),
            SupabaseUrl = E("SUPABASE_URL").TrimEnd('/'),
            SupabaseServiceKey = E("SUPABASE_SERVICE_KEY"),
            EmailJsServiceId = E("EMAILJS_SERVICE_ID"),
            EmailJsTemplateId = E("EMAILJS_TEMPLATE_ID"),
            EmailJsPublicKey = E("EMAILJS_PUBLIC_KEY"),
            EmailJsPrivateKey = E("EMAILJS_PRIVATE_KEY"),
            CodeMinutes = I("CODE_MINUTES", 10),
            TokenHours = I("TOKEN_HOURS", 168),
            DevMode = E("CHATTOP_DEV") is "1" or "true" or "TRUE"
        };
    }
}
