using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using ChatTop.Client.Models;
using ChatTop.Shared;

namespace ChatTop.Client.Services;

/// <summary>
/// 本地存储：一会话一 JSON，通讯录/群/资料各一个文件。
/// 服务端不存聊天记录，换设备靠导出 ZIP、导入 ZIP。
/// </summary>
public class LocalStore
{
    private static readonly JsonSerializerOptions Pretty = new(ChatJson.Options) { WriteIndented = true };

    public string Dir { get; }

    /// <summary>有新消息写进某个会话时触发，云端备份用它做延迟上传。</summary>
    public static Action<string>? ConversationChanged;

    public LocalStore(string dir)
    {
        Dir = dir;
        Directory.CreateDirectory(Dir);
    }

    public string ProfilePath => Path.Combine(Dir, "_profile.json");
    public string ContactsPath => Path.Combine(Dir, "_contacts.json");
    public string GroupsPath => Path.Combine(Dir, "_groups.json");

    /// <summary>见过面的账号 → 昵称。群成员大多不是好友，靠它把 userId 换成真名。</summary>
    public string PeersPath => Path.Combine(Dir, "_peers.json");

    private Dictionary<string, string>? _peers;

    private Dictionary<string, string> Peers =>
        _peers ??= ReadJson<Dictionary<string, string>>(PeersPath) ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>这个账号记过的昵称，没有就空串。</summary>
    public string PeerName(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId)) return "";
        return Peers.TryGetValue(userId.Trim().ToLowerInvariant(), out var name) ? name : "";
    }

    /// <summary>收到带昵称的消息就记一下；和上次一样就不写盘。</summary>
    public void RememberPeerName(string userId, string? nickname)
    {
        var id = (userId ?? "").Trim().ToLowerInvariant();
        var name = (nickname ?? "").Trim();
        if (id.Length == 0 || name.Length == 0) return;
        if (Peers.TryGetValue(id, out var old) && old == name) return;
        Peers[id] = name;
        try { WriteJson(PeersPath, Peers); } catch { /* 记不住名字不影响聊天 */ }
    }

    public static string ConversationKey(string userId, bool isGroup) => (isGroup ? "g_" : "u_") + userId;

    /// <summary>账号名转成能当文件夹名的形式（小写，只留字母数字和 _ -）。</summary>
    public static string SafeAppId(string userId)
    {
        var sb = new StringBuilder();
        foreach (var c in (userId ?? "").Trim().ToLowerInvariant())
            sb.Append(char.IsLetterOrDigit(c) || c is '_' or '-' or '.' ? c : '_');
        var s = sb.ToString().Trim('.');
        return s.Length == 0 ? "unknown" : s;
    }

    // ---------- 老版本目录迁移 ----------

    private const string LegacyFlag = "_migrated_1_1_2.flag";

    /// <summary>
    /// 1.1.2 之前所有账号共用一个数据目录，换账号登录会覆盖上一个账号的通讯录。
    /// 升级后按账号分目录，这里把老目录里的东西搬给<strong>它真正的主人</strong>：
    /// 老目录里 _profile.json 记着最后一次登录的是谁，只有这个人能继承通讯录和聊天记录。
    /// </summary>
    public static void MigrateLegacy(string baseDir, string userDir, string userId)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(baseDir) || string.IsNullOrWhiteSpace(userDir)) return;
            if (string.Equals(Path.GetFullPath(baseDir), Path.GetFullPath(userDir), StringComparison.OrdinalIgnoreCase)) return;
            if (!Directory.Exists(baseDir)) return;

            Directory.CreateDirectory(userDir);
            if (File.Exists(Path.Combine(userDir, LegacyFlag))) return;

            var owner = ReadJson<ProfileData>(Path.Combine(baseDir, "_profile.json"))?.UserId ?? "";
            var mine = !string.IsNullOrWhiteSpace(owner) && string.Equals(owner, userId, StringComparison.OrdinalIgnoreCase);

            if (mine)
            {
                foreach (var file in Directory.GetFiles(baseDir, "*.json"))
                {
                    var name = Path.GetFileName(file);
                    var target = Path.Combine(userDir, name);
                    if (File.Exists(target)) continue;   // 已有更新的本地数据，不覆盖
                    File.Copy(file, target, true);
                }
            }

            File.WriteAllText(Path.Combine(userDir, LegacyFlag), DateTimeOffset.UtcNow.ToString("O"));
        }
        catch { /* 迁移只是尽力而为，失败了就当新目录用，别拦着登录 */ }
    }

    /// <summary>老目录里最后一次登录的账号（没有就是空串）。</summary>
    public static string LegacyOwner(string baseDir)
    {
        try { return ReadJson<ProfileData>(Path.Combine(baseDir, "_profile.json"))?.UserId ?? ""; }
        catch { return ""; }
    }

    /// <summary>在所有账号目录里找最近登录过的那份资料，给登录窗口做“上次登录的是谁”。</summary>
    public static ProfileData? LoadLatestProfile(string baseDir)
    {
        try
        {
            ProfileData? best = null;
            long bestTime = 0;

            void Consider(string path)
            {
                var p = ReadJson<ProfileData>(path);
                if (p is null || string.IsNullOrWhiteSpace(p.UserId)) return;
                var ticks = File.GetLastWriteTimeUtc(path).Ticks;
                if (ticks <= bestTime) return;
                bestTime = ticks;
                best = p;
            }

            if (Directory.Exists(baseDir))
            {
                foreach (var dir in Directory.GetDirectories(baseDir))
                    Consider(Path.Combine(dir, "_profile.json"));
                Consider(Path.Combine(baseDir, "_profile.json"));
            }
            return best;
        }
        catch { return null; }
    }


    private string ConversationPath(string key) => Path.Combine(Dir, SafeName(key) + ".json");

    private static string SafeName(string name)
    {
        var sb = new StringBuilder();
        foreach (var c in name)
            sb.Append(Path.GetInvalidFileNameChars().Contains(c) ? '_' : c);
        return sb.ToString();
    }

    // ---------- 资料 ----------

    public ProfileData? LoadProfile() => ReadJson<ProfileData>(ProfilePath);

    public void SaveProfile(ProfileData profile) => WriteJson(ProfilePath, profile);

    // ---------- 通讯录 ----------

    public List<ContactRecord> LoadContacts() => ReadJson<List<ContactRecord>>(ContactsPath) ?? new List<ContactRecord>();

    public void SaveContacts(IEnumerable<ContactRecord> contacts) => WriteJson(ContactsPath, contacts.ToList());

    public void UpsertContact(ContactRecord contact)
    {
        var list = LoadContacts();
        list.RemoveAll(c => c.UserId == contact.UserId);
        list.Add(contact);
        SaveContacts(list);
    }

    /// <summary>从通讯录里去掉一个人（删好友 / 对方删了我）。</summary>
    public void RemoveContact(string userId)
    {
        var list = LoadContacts();
        if (list.RemoveAll(c => string.Equals(c.UserId, userId, StringComparison.OrdinalIgnoreCase)) > 0)
            SaveContacts(list);
    }

    // ---------- 群 ----------

    public List<GroupRecord> LoadGroups() => ReadJson<List<GroupRecord>>(GroupsPath) ?? new List<GroupRecord>();

    public void SaveGroups(IEnumerable<GroupRecord> groups) => WriteJson(GroupsPath, groups.ToList());

    public void UpsertGroup(GroupRecord group)
    {
        var list = LoadGroups();
        list.RemoveAll(g => g.GroupId == group.GroupId);
        list.Add(group);
        SaveGroups(list);
    }

    public void RemoveGroup(string groupId)
    {
        var list = LoadGroups();
        if (list.RemoveAll(g => string.Equals(g.GroupId, groupId, StringComparison.OrdinalIgnoreCase)) > 0)
            SaveGroups(list);
    }

    // ---------- 会话消息 ----------

    public List<MessageRecord> LoadMessages(string key) =>
        ReadJson<List<MessageRecord>>(ConversationPath(key)) ?? new List<MessageRecord>();

    public void AppendMessage(string key, MessageRecord record)
    {
        var list = LoadMessages(key);
        if (!string.IsNullOrEmpty(record.MsgId) && list.Any(m => m.MsgId == record.MsgId)) return;
        list.Add(record);
        WriteJson(ConversationPath(key), list);
        ConversationChanged?.Invoke(key);
    }

    public void ReplaceMessages(string key, IEnumerable<MessageRecord> messages) =>
        WriteJson(ConversationPath(key), messages.ToList());

    /// <summary>把某条消息标记为已撤回；找不到或本来就撤回返回 false。</summary>
    public bool SetRevoked(string key, string msgId)
    {
        if (string.IsNullOrEmpty(msgId)) return false;
        var list = LoadMessages(key);
        var record = list.FirstOrDefault(m => m.MsgId == msgId);
        if (record is null || record.Revoked) return false;
        record.Revoked = true;
        WriteJson(ConversationPath(key), list);
        ConversationChanged?.Invoke(key);
        return true;
    }

    /// <summary>本地删除一条消息，返回是否删掉了。</summary>
    public bool DeleteMessage(string key, string msgId)
    {
        if (string.IsNullOrEmpty(msgId)) return false;
        var list = LoadMessages(key);
        if (list.RemoveAll(m => m.MsgId == msgId) == 0) return false;
        WriteJson(ConversationPath(key), list);
        ConversationChanged?.Invoke(key);
        return true;
    }

    /// <summary>整段会话记录删掉（删聊天记录 / 退群用）。删完没有这个文件，列表里也就没这个会话了。</summary>
    public bool DeleteConversation(string key)
    {
        var path = ConversationPath(key);
        if (!File.Exists(path)) return false;
        try
        {
            File.Delete(path);
            ConversationChanged?.Invoke(key);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>对方读到了 readTs：把自己发的、这个时间之前、还没标已读的都打上标记。</summary>
    public int MarkReadUpTo(string key, long readTs, string myUserId)
    {
        if (readTs <= 0) return 0;
        var list = LoadMessages(key);
        var changed = 0;
        foreach (var m in list)
        {
            if (m.Read || m.Ts > readTs) continue;
            if (!string.Equals(m.From, myUserId, StringComparison.OrdinalIgnoreCase)) continue;
            m.Read = true;
            changed++;
        }
        if (changed > 0) WriteJson(ConversationPath(key), list);
        return changed;
    }

    // ---------- 供云端备份读写的原始接口 ----------

    /// <summary>整段会话 JSON 原文；不存在返回 null。</summary>
    public string? ReadConversationRaw(string key)
    {
        var path = ConversationPath(key);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    /// <summary>本地会话文件的最后写入时间（毫秒），用作云端版本号。</summary>
    public long ConversationUpdatedAt(string key)
    {
        var path = ConversationPath(key);
        return File.Exists(path)
            ? new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeMilliseconds()
            : 0;
    }

    /// <summary>所有会话的 key（不含 _profile / _contacts / _groups）。</summary>
    public IEnumerable<string> ConversationKeys()
    {
        foreach (var file in Directory.GetFiles(Dir, "*.json"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (name.StartsWith("_")) continue;
            yield return name;
        }
    }

    public int TotalMessageCount()
    {
        var total = 0;
        foreach (var file in Directory.GetFiles(Dir, "*.json"))
        {
            if (Path.GetFileName(file).StartsWith("_")) continue;
            total += ReadJson<List<MessageRecord>>(file)?.Count ?? 0;
        }
        return total;
    }

    // ---------- 备份 ----------

    /// <summary>把整个 chattop_data 压成 zip，包内保留 chattop_data/ 这一层。</summary>
    public int ExportZip(string zipPath)
    {
        if (File.Exists(zipPath)) File.Delete(zipPath);
        var count = 0;
        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var file in Directory.GetFiles(Dir, "*.json"))
        {
            var entry = archive.CreateEntry("chattop_data/" + Path.GetFileName(file), CompressionLevel.Optimal);
            using var es = entry.Open();
            using var fs = File.OpenRead(file);
            fs.CopyTo(es);
            count++;
        }
        return count;
    }

    /// <summary>导入备份包：默认按 msgId/时间戳合并去重，可选覆盖。</summary>
    public (int Added, int Files) ImportZip(string zipPath, bool overwrite)
    {
        var temp = Path.Combine(Path.GetTempPath(), "chattop_import_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            using (var archive = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in archive.Entries)
                {
                    if (entry.FullName.EndsWith("/")) continue;
                    var name = Path.GetFileName(entry.FullName);
                    if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
                    if (name.Equals("_profile.json", StringComparison.OrdinalIgnoreCase)) continue; // 不覆盖本机登录态

                    var target = Path.Combine(temp, SafeName(name));
                    entry.ExtractToFile(target, true);
                }
            }

            var files = 0;
            var added = 0;

            foreach (var file in Directory.GetFiles(temp, "*.json"))
            {
                var name = Path.GetFileName(file);
                var localPath = Path.Combine(Dir, name);
                files++;

                if (name.Equals("_contacts.json", StringComparison.OrdinalIgnoreCase))
                {
                    var incoming = ReadJson<List<ContactRecord>>(file) ?? new List<ContactRecord>();
                    var current = overwrite ? new List<ContactRecord>() : LoadContacts();
                    var before = current.Count;
                    foreach (var c in incoming)
                    {
                        var old = current.FirstOrDefault(x => x.UserId == c.UserId);
                        if (old is null) current.Add(c);
                        else
                        {
                            old.Remark = string.IsNullOrWhiteSpace(c.Remark) ? old.Remark : c.Remark;
                            old.Nickname = string.IsNullOrWhiteSpace(c.Nickname) ? old.Nickname : c.Nickname;
                            old.Signature = string.IsNullOrWhiteSpace(c.Signature) ? old.Signature : c.Signature;
                        }
                    }
                    SaveContacts(current);
                    added += current.Count - before;
                    continue;
                }

                if (name.Equals("_groups.json", StringComparison.OrdinalIgnoreCase))
                {
                    var incoming = ReadJson<List<GroupRecord>>(file) ?? new List<GroupRecord>();
                    var current = overwrite ? new List<GroupRecord>() : LoadGroups();
                    var before = current.Count;
                    foreach (var g in incoming)
                    {
                        var old = current.FirstOrDefault(x => x.GroupId == g.GroupId);
                        if (old is null) current.Add(g);
                        else old.Members = old.Members.Union(g.Members).ToList();
                    }
                    SaveGroups(current);
                    added += current.Count - before;
                    continue;
                }

                var messages = ReadJson<List<MessageRecord>>(file) ?? new List<MessageRecord>();
                if (overwrite)
                {
                    ReplaceMessages(name[..^5], messages);
                    added += messages.Count;
                }
                else
                {
                    var current = ReadJson<List<MessageRecord>>(localPath) ?? new List<MessageRecord>();
                    var keys = current.Select(m => Key(m)).ToHashSet();
                    var taken = messages.Where(m => !keys.Contains(Key(m))).ToList();
                    if (taken.Count > 0)
                    {
                        current.AddRange(taken);
                        current.Sort((a, b) => a.Ts.CompareTo(b.Ts));
                        WriteJson(localPath, current);
                    }
                    added += taken.Count;
                }
            }

            return (added, files);
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    private static string Key(MessageRecord m) =>
        string.IsNullOrEmpty(m.MsgId) ? $"{m.From}|{m.Ts}|{m.Content}" : m.MsgId;

    // ---------- 读写 ----------

    private static T? ReadJson<T>(string path)
    {
        try
        {
            if (!File.Exists(path)) return default;
            var text = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(text)) return default;
            return JsonSerializer.Deserialize<T>(text, ChatJson.Options);
        }
        catch
        {
            return default;
        }
    }

    private static void WriteJson<T>(string path, T value)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, Pretty), Encoding.UTF8);
        File.Copy(tmp, path, true);
        File.Delete(tmp);
    }
}
