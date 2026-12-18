namespace ChatTop.Server;

/// <summary>全部配置来自环境变量，公网/本机切换只改配置不改代码。</summary>
public class AppSettings
{
    public string Secret { get; init; } = "chattop-dev-secret-please-change";
    public int Port { get; init; } = 5000;
    public string PublicBaseUrl { get; init; } = "";
    public string SupabaseUrl { get; init; } = "";
    public string SupabaseKey { get; init; } = "";
    public string EmailJsServiceId { get; init; } = "";
    public string EmailJsTemplateId { get; init; } = "";
    public string EmailJsPublicKey { get; init; } = "";
    public string EmailJsPrivateKey { get; init; } = "";
    public int CodeMinutes { get; init; } = 10;
    public int TokenHours { get; init; } = 168;
    public bool DevMode { get; init; }
    public bool MailReady => !string.IsNullOrWhiteSpace(EmailJsServiceId)
                             && !string.IsNullOrWhiteSpace(EmailJsTemplateId)
                             && !string.IsNullOrWhiteSpace(EmailJsPublicKey);
    public bool DbReady => !string.IsNullOrWhiteSpace(SupabaseUrl) && !string.IsNullOrWhiteSpace(SupabaseKey);

    public static AppSettings FromEnv()
    {
        static string E(string k, string def = "") => Environment.GetEnvironmentVariable(k) ?? def;
        static int I(string k, int def) => int.TryParse(Environment.GetEnvironmentVariable(k), out var v) ? v : def;

        var port = I("PORT", 5000);
        return new AppSettings
        {
            Secret = E("CHATTOP_SECRET", "chattop-dev-secret-please-change"),
            Port = port,
            PublicBaseUrl = E("PUBLIC_BASE_URL").TrimEnd('/'),
            SupabaseUrl = E("SUPABASE_URL").TrimEnd('/'),
            SupabaseKey = E("SUPABASE_SERVICE_KEY"),
            EmailJsServiceId = E("EMAILJS_SERVICE_ID"),
            EmailJsTemplateId = E("EMAILJS_TEMPLATE_ID"),
            EmailJsPublicKey = E("EMAILJS_PUBLIC_KEY"),
            EmailJsPrivateKey = E("EMAILJS_PRIVATE_KEY"),
            CodeMinutes = I("CODE_MINUTES", 10),
            TokenHours = I("TOKEN_HOURS", 168),
            DevMode = E("CHATTOP_DEV", "0") == "1"
        };
    }
}
