using System.IO;
using System.Text.Json;

namespace ChatTop.Client.Services;

/// <summary>本地配置，存在 %LOCALAPPDATA%\ChatTop\config.json。</summary>
public sealed class AppConfig
{
    public string ServerUrl { get; set; } = "http://127.0.0.1:5000";
    public string DataDir { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string DeviceName { get; set; } = "";
    public string LastEmail { get; set; } = "";
    public string Token { get; set; } = "";
    public string UserId { get; set; } = "";
    public string Nickname { get; set; } = "";

    public static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ChatTop");

    public static string FilePath => Path.Combine(Dir, "config.json");

    public string ResolveDataDir()
        => string.IsNullOrWhiteSpace(DataDir) ? Path.Combine(Dir, "chattop_data") : DataDir;

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(FilePath)) ?? new AppConfig();
                cfg.Normalize();
                return cfg;
            }
        }
        catch { /* 配置坏了就重新生成一份 */ }

        var fresh = new AppConfig();
        fresh.Normalize();
        return fresh;
    }

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(ServerUrl)) ServerUrl = "http://127.0.0.1:5000";
        ServerUrl = ServerUrl.Trim().TrimEnd('/');
        if (!ServerUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)) ServerUrl = "http://" + ServerUrl;

        if (string.IsNullOrWhiteSpace(DeviceId)) DeviceId = Guid.NewGuid().ToString("N");
        if (string.IsNullOrWhiteSpace(DeviceName)) DeviceName = Environment.MachineName + " 上的电脑";
    }

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
