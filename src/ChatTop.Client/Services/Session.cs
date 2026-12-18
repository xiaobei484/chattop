using ChatTop.Client.Models;

namespace ChatTop.Client.Services;

/// <summary>当前登录态。窗口全通过它拿 Api / Store / Ws。</summary>
public static class Session
{
    public static AppConfig Config { get; private set; } = new();
    public static ApiClient Api { get; private set; } = new(new AppConfig());
    public static LocalStore Store { get; private set; } = new(new AppConfig());
    public static WsClient? Ws { get; private set; }
    public static ProfileData Profile { get; private set; } = new();

    public static bool LoggedIn => !string.IsNullOrEmpty(Api.Token);

    public static void Init(AppConfig cfg)
    {
        Config = cfg;
        Api = new ApiClient(cfg) { Token = cfg.Token };
        Store = new LocalStore(cfg);
        Profile = Store.LoadProfile();
    }

    /// <summary>登录成功后统一收尾：存 token、建数据目录、开长连接。</summary>
    public static void AfterLogin(string token, string userId, string nickname)
    {
        Api.Token = token;
        Config.Token = token;
        Config.UserId = userId;
        Config.Nickname = nickname;
        Config.Save();

        Profile.UserId = userId;
        Profile.Nickname = nickname;
        Store.SaveProfile(Profile);

        StartWs();
    }

    public static void StartWs()
    {
        if (Ws is not null) return;
        Ws = new WsClient(Api.WsUrl);
        Ws.Start();
    }

    public static void End()
    {
        Ws?.Stop();
        Ws = null;

        Api.Token = null;
        Config.Token = "";
        Config.Save();
        Profile = new ProfileData();
    }
}
