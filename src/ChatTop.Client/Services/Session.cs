using ChatTop.Shared;
using ChatTop.Client.Models;
using ChatTop.Client.Windows;

namespace ChatTop.Client.Services;

/// <summary>当前会话：登录后拿到的账号信息 + 全局服务实例。</summary>
public static class Session
{
    public static AppConfig Config { get; private set; } = null!;
    public static LocalStore Store { get; private set; } = null!;
    public static ApiClient Api { get; private set; } = null!;
    public static ImClient Ws { get; private set; } = null!;
    public static CloudSync Sync { get; private set; } = null!;

    public static AccountDto? Me { get; set; }
    public static string Token { get; set; } = "";
    public static MainWindow? Main { get; set; }

    public static string UserId => Me?.UserId ?? "";
    public static string Nickname => Me?.Nickname ?? "";
    public static string Signature => Me?.Signature ?? "";

    public static void Init()
    {
        Config = AppConfig.Load();
        Store = new LocalStore(Config.DataDir);
        Api = new ApiClient
        {
            BaseUrl = Config.ServerUrl,
            DeviceId = Config.DeviceId,
            DeviceName = Config.DeviceName
        };
        Ws = new ImClient();
        Sync = new CloudSync(Store, Api, Config);
        LocalStore.ConversationChanged = key => Sync.Touch(key);
    }

    /// <summary>登录成功后建立会话：把账号信息写进本地缓存，并启动聊天通道。</summary>
    public static void Start(ApiResult result, bool autoLogin)
    {
        Me = result.Account;
        Token = result.Token ?? "";

        if (Me is not null)
        {
            var profile = Store.LoadProfile() ?? new ProfileData();
            profile.UserId = Me.UserId;
            profile.Nickname = Me.Nickname;
            profile.Email = Me.Email;
            profile.Signature = Me.Signature;
            profile.AutoReplyEnabled = Me.AutoReplyEnabled;
            profile.AutoReplyText = Me.AutoReplyText;
            profile.AutoLogin = autoLogin;
            profile.Token = autoLogin ? Token : "";
            Store.SaveProfile(profile);
        }

        Ws.Start(Api.BaseUrl, Token);
    }

    public static void Logout()
    {
        Ws.Stop();
        Me = null;
        Token = "";
        var profile = Store.LoadProfile();
        if (profile is not null)
        {
            profile.Token = "";
            profile.AutoLogin = false;
            Store.SaveProfile(profile);
        }
    }
}
