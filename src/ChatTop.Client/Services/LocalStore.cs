using System.IO;
using System.IO.Compression;
using System.Text.Json;
using ChatTop.Client.Models;

namespace ChatTop.Client.Services;

/// <summary>
/// 全部聊天数据都在这里：一个会话一个 JSON。
/// 文件名用 ID（u_xxx.json / g_xxx.json），因为好友改名后文件名就对不上。
/// </summary>
public sealed class LocalStore
{
    private static readonly JsonSerializerOptions JsonOpt = new() { WriteIndented = false };
    private const int MaxMessagesPerSession = 3000;

    public string Root { get; }

    public LocalStore(AppConfig cfg)
    {
        Root = cfg.ResolveDataDir();
        Directory.CreateDirectory(Root);
    }

    private string PathOf(string key) => Path.Combine(Root, key + ".json");

    public bool HasSession(string key) => File.Exists(PathOf(key));

    public List<MessageRecord> LoadMessages(string key)
    {
        try
        {
            if (!File.Exists(PathOf(key))) return new List<MessageRecord>();
            return JsonSerializer.Deserialize<List<MessageRecord>>(File.ReadAllText(PathOf(key))) ?? new List<MessageRecord>();
        }
        catch { return new List<MessageRecord>(); }
    }

    public void SaveMessages(string key, List<MessageRecord> list)
    {
        if (list.Count > MaxMessagesPerSession)
            list = list.GetRange(list.Count - MaxMessagesPerSession, MaxMessagesPerSession);
        File.WriteAllText(PathOf(key), JsonSerializer.Serialize(list, JsonOpt));
    }

    public void Append(string key, MessageRecord rec)
    {
        var list = LoadMessages(key);
        list.Add(rec);
        SaveMessages(key, list);
    }

    public ProfileData LoadProfile()
    {
        try
        {
            var p = Path.Combine(Root, "_profile.json");
            if (!File.Exists(p)) return new ProfileData();
            return JsonSerializer.Deserialize<ProfileData>(File.ReadAllText(p)) ?? new ProfileData();
        }
        catch { return new ProfileData(); }
    }

    public void SaveProfile(ProfileData profile)
        => File.WriteAllText(Path.Combine(Root, "_profile.json"), JsonSerializer.Serialize(profile, JsonOpt));

    public List<ContactRecord> LoadContacts() => LoadList<ContactRecord>("_contacts.json");
    public void SaveContacts(List<ContactRecord> list) => SaveList("_contacts.json", list);
    public List<GroupRecord> LoadGroups() => LoadList<GroupRecord>("_groups.json");
    public void SaveGroups(List<GroupRecord> list) => SaveList("_groups.json", list);

    private List<T> LoadList<T>(string name)
    {
        try
        {
            var p = Path.Combine(Root, name);
            if (!File.Exists(p)) return new List<T>();
            return JsonSerializer.Deserialize<List<T>>(File.ReadAllText(p)) ?? new List<T>();
        }
        catch { return new List<T>(); }
    }

    private void SaveList<T>(string name, List<T> list)
        => File.WriteAllText(Path.Combine(Root, name), JsonSerializer.Serialize(list, JsonOpt));

    /// <summary>导出 zip：里面保留 chattop_data/ 这一层。</summary>
    public string ExportZip()
    {
        var dir = Path.GetDirectoryName(Root) ?? Root;
        var name = "chattop_backup_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".zip";
        var path = Path.Combine(dir, name);
        if (File.Exists(path)) File.Delete(path);

        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var file in Directory.GetFiles(Root, "*.json"))
            zip.CreateEntryFromFile(file, "chattop_data/" + Path.GetFileName(file));
        return path;
    }

    /// <summary>导入：合并去重；overwrite=true 时以备份包为准。返回（消息条数, 会话数）。</summary>
    public (int messages, int sessions) ImportZip(string zipPath, bool overwrite = false)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var imported = 0;
        var sessions = 0;

        foreach (var entry in zip.Entries)
        {
            var name = Path.GetFileName(entry.FullName);
            if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
            if (name == "_profile.json") continue; // 不覆盖当前账号资料

            using var reader = new StreamReader(entry.Open());
            var text = reader.ReadToEnd();

            if (name is "_contacts.json" or "_groups.json")
            {
                MergeJsonList(name, text, overwrite);
                continue;
            }

            var key = Path.GetFileNameWithoutExtension(name);
            List<MessageRecord> incoming;
            try { incoming = JsonSerializer.Deserialize<List<MessageRecord>>(text) ?? new List<MessageRecord>(); }
            catch { continue; }

            var existing = overwrite ? new List<MessageRecord>() : LoadMessages(key);
            foreach (var rec in incoming)
            {
                if (existing.Any(e => e.Time == rec.Time && e.From == rec.From && e.Text == rec.Text)) continue;
                existing.Add(rec);
                imported++;
            }
            existing.Sort((a, b) => a.Time.CompareTo(b.Time));
            SaveMessages(key, existing);
            sessions++;
        }

        return (imported, sessions);
    }

    private void MergeJsonList(string name, string incomingText, bool overwrite)
    {
        if (name == "_contacts.json")
        {
            var incoming = JsonSerializer.Deserialize<List<ContactRecord>>(incomingText) ?? new List<ContactRecord>();
            var existing = overwrite ? new List<ContactRecord>() : LoadContacts();
            foreach (var c in incoming)
            {
                var hit = existing.FirstOrDefault(e => e.UserId == c.UserId);
                if (hit is null) existing.Add(c);
                else if (overwrite) { hit.Nickname = c.Nickname; hit.Signature = c.Signature; }
            }
            SaveContacts(existing);
        }
        else
        {
            var incoming = JsonSerializer.Deserialize<List<GroupRecord>>(incomingText) ?? new List<GroupRecord>();
            var existing = overwrite ? new List<GroupRecord>() : LoadGroups();
            foreach (var g in incoming)
            {
                var hit = existing.FirstOrDefault(e => e.GroupId == g.GroupId);
                if (hit is null) existing.Add(g);
                else if (overwrite) { hit.Name = g.Name; hit.Members = g.Members; }
            }
            SaveGroups(existing);
        }
    }
}
