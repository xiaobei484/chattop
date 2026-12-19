using System.Collections.Concurrent;
using ChatTop.Client.Models;
using ChatTop.Shared;

namespace ChatTop.Client.Services;

/// <summary>
/// 聊天记录云端备份：本地 JSON 整段加密后上传，服务端只能保存密文。
/// 消息写入本地后延迟几秒推送，避免每条消息都打一次服务器。
/// 换设备登录后可以拉回来，按 msgId 合并去重。
/// </summary>
public class CloudSync
{
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(4);

    private readonly LocalStore _store;
    private readonly ApiClient _api;
    private readonly AppConfig _cfg;
    private readonly string _userId;

    private byte[]? _key;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _pending = new();
    private readonly SemaphoreSlim _pushGate = new(1, 1);

    public CloudSync(LocalStore store, ApiClient api, AppConfig cfg, string userId)
    {
        _store = store;
        _api = api;
        _cfg = cfg;
        _userId = userId ?? "";
        LoadStoredKey();
    }

    /// <summary>最近一次同步结果，设置页直接显示。</summary>
    public string LastStatus { get; private set; } = "还没同步过";
    public long LastSyncAt { get; private set; }

    public bool Enabled => _cfg.CloudSync;
    public bool HasKey => _key is not null;

    public void SetEnabled(bool enabled)
    {
        _cfg.CloudSync = enabled;
        _cfg.Save();
        LastStatus = enabled ? "已开启，改动会自动加密上传" : "已关闭，聊天记录只留在本机";
    }

    private void LoadStoredKey()
    {
        if (string.IsNullOrWhiteSpace(_userId)) return;
        if (!_cfg.SyncKeys.TryGetValue(_userId, out var stored) || string.IsNullOrWhiteSpace(stored)) return;
        try
        {
            var bytes = Convert.FromBase64String(stored);
            if (bytes.Length == 32) _key = bytes;
        }
        catch { /* 配置损坏就当没钥匙，重新登录时再派生 */ }
    }

    /// <summary>登录时调用：用密码派生密钥并记住（下次自动登录也能直接备份）。</summary>
    public void UsePassword(string password, string userId)
    {
        if (string.IsNullOrWhiteSpace(password) || string.IsNullOrWhiteSpace(userId)) return;
        _key = BlobCrypto.DeriveKey(password, userId);
        _cfg.SyncKeys[userId] = Convert.ToBase64String(_key);
        _cfg.Save();
    }

    /// <summary>改密码或换账号后，旧钥匙作废，重新派生并整库覆盖上传。</summary>
    public async Task RekeyAsync(string password, string userId)
    {
        _cfg.SyncKeys.Remove(userId);
        _cfg.Save();
        UsePassword(password, userId);
        await PushAllAsync();
    }

    /// <summary>消息写进本地后调用，延迟合并推送。</summary>
    public void Touch(string convKey)
    {
        if (!Enabled || _key is null || string.IsNullOrWhiteSpace(convKey)) return;

        var cts = _pending.AddOrUpdate(convKey,
            _ => new CancellationTokenSource(),
            (_, old) => { old.Cancel(); old.Dispose(); return new CancellationTokenSource(); });

        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(Delay, token);
                _pending.TryRemove(convKey, out _);
                await PushAsync(convKey);
            }
            catch (TaskCanceledException) { /* 又被新的改动顶掉了 */ }
            catch { /* 网络问题不打扰用户，下次改动再传 */ }
        });
    }

    public async Task<(bool Ok, string Message)> PushAsync(string convKey)
    {
        if (_key is null) return (false, "还没拿到同步密钥，请重新登录一次");
        var raw = _store.ReadConversationRaw(convKey);
        if (raw is null) return (false, "本地没有这个会话");

        await _pushGate.WaitAsync();
        try
        {
            var cipher = BlobCrypto.Encrypt(_key, raw);
            var r = await _api.PostAsync("/api/sync/put", new SyncPutRequest
            {
                Token = Session.Token,
                ConvKey = convKey,
                Cipher = cipher,
                UpdatedAt = _store.ConversationUpdatedAt(convKey)
            });

            if (r.Ok) Mark($"已备份 {convKey}（{cipher.Length / 1024} KB）");
            return (r.Ok, r.Message);
        }
        finally
        {
            _pushGate.Release();
        }
    }

    /// <summary>本地把某段记录删了，云端那份也一起删，免得换设备又恢复回来。</summary>
    public async Task DeleteAsync(string convKey)
    {
        if (_key is null || string.IsNullOrWhiteSpace(convKey)) return;
        try
        {
            await _api.PostAsync("/api/sync/delete", new SyncDeleteRequest
            {
                Token = Session.Token,
                ConvKey = convKey
            });
            Mark($"已删除云端备份 {convKey}");
        }
        catch { /* 网络问题就算了，下次整库上传时会覆盖 */ }
    }

    public async Task<(int Pushed, string Message)> PushAllAsync()
    {
        if (_key is null) return (0, "还没拿到同步密钥，请重新登录一次");
        var count = 0;
        string last = "";
        foreach (var key in _store.ConversationKeys())
        {
            var (ok, msg) = await PushAsync(key);
            if (ok) count++;
            else last = msg;
        }
        return (count, count > 0 ? $"已备份 {count} 个会话" : (last.Length > 0 ? last : "本地还没有聊天记录"));
    }

    /// <summary>拉取云端备份并合并进本地：按 msgId 去重，保留本机已有的消息。</summary>
    public async Task<(int Restored, int Skipped, string Message)> RestoreAsync()
    {
        if (_key is null) return (0, 0, "还没拿到同步密钥，请重新登录一次");

        var list = await _api.GetAsync($"/api/sync/list?token={Uri.EscapeDataString(Session.Token)}");
        if (!list.Ok) return (0, 0, list.Message);
        if (list.Backups is null || list.Backups.Count == 0) return (0, 0, "云端还没有备份");

        var restored = 0;
        var skipped = 0;

        foreach (var info in list.Backups)
        {
            var resp = await _api.GetAsync(
                $"/api/sync/get?token={Uri.EscapeDataString(Session.Token)}&convKey={Uri.EscapeDataString(info.ConvKey)}");
            if (!resp.Ok || resp.Conversation is null) { skipped++; continue; }

            var json = BlobCrypto.TryDecrypt(_key, resp.Conversation.Cipher);
            if (json is null) { skipped++; continue; }

            List<MessageRecord>? remote;
            try { remote = System.Text.Json.JsonSerializer.Deserialize<List<MessageRecord>>(json, ChatJson.Options); }
            catch { remote = null; }
            if (remote is null) { skipped++; continue; }

            var local = _store.LoadMessages(info.ConvKey);
            var known = local.Select(m => m.MsgId).Where(id => !string.IsNullOrEmpty(id)).ToHashSet();
            var add = remote.Where(m => !string.IsNullOrEmpty(m.MsgId) && known.Add(m.MsgId)).ToList();
            if (add.Count == 0) { skipped++; continue; }

            var merged = local.Concat(add).OrderBy(m => m.Ts).ToList();
            _store.ReplaceMessages(info.ConvKey, merged);
            restored++;
        }

        if (restored > 0)
        {
            Mark($"已从云端恢复 {restored} 个会话");
            return (restored, skipped, $"已恢复 {restored} 个会话（点开会话就能看到）");
        }

        return (0, skipped, skipped > 0 ? "云端备份都有更新或读取失败" : "没有需要恢复的内容");
    }

    public async Task<(int Count, long Bytes, string Message)> InfoAsync()
    {
        var list = await _api.GetAsync($"/api/sync/list?token={Uri.EscapeDataString(Session.Token)}");
        if (!list.Ok) return (0, 0, list.Message);
        var backups = list.Backups ?? new List<BlobInfoDto>();
        return (backups.Count, backups.Sum(b => (long)b.Size), $"云端 {backups.Count} 个会话，约 {backups.Sum(b => b.Size) / 1024} KB");
    }

    private void Mark(string status)
    {
        LastStatus = status;
        LastSyncAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    }
}
