using System.IO;
using System.Text.Json;
using ChatTop.Shared;

namespace ChatTop.Client.Services;

/// <summary>客户端配置：服务器地址、数据目录、设备标识。放在 %LOCALAPPDATA%\ChatTop\config.json。</summary>
public class AppConfig
{
    public string ServerUrl { get; set; } = "https://chattop-25ff9.containers.snapdeploy.app";
    public string DataDir { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string DeviceName { get; set; } = "";
    /// <summary>是否把聊天记录加密备份到云端。</summary>
    public bool CloudSync { get; set; } = true;
    /// <summary>由登录密码派生的备份密钥（Base64，32 字节），只用于加解密本机要上传的记录。</summary>
    public string SyncKey { get; set; } = "";

    public static string Root =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ChatTop");

    private static string ConfigPath => Path.Combine(Root, "config.json");

    public static AppConfig Load()
    {
        Directory.CreateDirectory(Root);
        AppConfig cfg;
        try
        {
            cfg = File.Exists(ConfigPath)
                ? JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath), ChatJson.Options) ?? new AppConfig()
                : new AppConfig();
        }
        catch
        {
            cfg = new AppConfig();
        }

        if (string.IsNullOrWhiteSpace(cfg.DataDir))
            cfg.DataDir = Path.Combine(Root, "chattop_data");
        if (string.IsNullOrWhiteSpace(cfg.DeviceId))
            cfg.DeviceId = Guid.NewGuid().ToString("N")[..12];
        if (string.IsNullOrWhiteSpace(cfg.DeviceName))
            cfg.DeviceName = "Windows · " + Environment.MachineName;

        Directory.CreateDirectory(cfg.DataDir);
        cfg.Save();
        return cfg;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
