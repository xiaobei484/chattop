using System.IO;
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
        Sync = new CloudSync(Store, Api, Config, "");   // 登录后用 UseUser 换成该账号自己的实例
        LocalStore.ConversationChanged = key => Sync.Touch(key);
    }

    /// <summary>
    /// 登录成功后切到该账号自己的数据目录。
    /// 1.1.2 之前所有账号共用一个目录，换个账号登录就把上一个账号的通讯录覆盖了，这里按账号分家。
    /// </summary>
    public static void UseUser(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId)) return;

        var baseDir = Config.DataDir;
        var userDir = Path.Combine(baseDir, LocalStore.SafeAppId(userId));

        LocalStore.MigrateLegacy(baseDir, userDir, userId);
        AdoptLegacyKey(userId, baseDir);

        Store = new LocalStore(userDir);
        Sync = new CloudSync(Store, Api, Config, userId);
        LocalStore.ConversationChanged = key => Sync.Touch(key);
    }

    /// <summary>老配置里那把全局备份密钥，只交给它真正的主人，别的账号重新登录时自己派生。</summary>
    private static void AdoptLegacyKey(string userId, string baseDir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(Config.SyncKey)) return;
            if (Config.SyncKeys.ContainsKey(userId)) return;

            var owner = LocalStore.LegacyOwner(baseDir);
            if (!string.IsNullOrWhiteSpace(owner) && !string.Equals(owner, userId, StringComparison.OrdinalIgnoreCase)) return;

            Config.SyncKeys[userId] = Config.SyncKey;
            Config.SyncKey = "";
            Config.Save();
        }
        catch { }
    }

    /// <summary>登录成功后建立会话：把账号信息写进本地缓存，并启动长连接。</summary>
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
