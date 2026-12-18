using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ChatTop.Client.Models;

public abstract class Notify : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
    protected void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>消息列表里的一行（会话）。</summary>
public sealed class SessionItem : Notify
{
    private string _title = "";
    private string _last = "";
    private string _timeText = "";
    private int _unread;
    private bool _online;

    public string Key { get; set; } = "";        // u_xxx / g_xxx
    public bool IsGroup { get; set; }
    public List<string> Members { get; set; } = new();

    public string Title { get => _title; set { Set(ref _title, value); Raise(nameof(Initial)); } }
    public string Last { get => _last; set => Set(ref _last, value); }
    public string TimeText { get => _timeText; set => Set(ref _timeText, value); }
    public int Unread { get => _unread; set { Set(ref _unread, value); Raise(nameof(UnreadText)); Raise(nameof(HasUnread)); } }
    public bool Online { get => _online; set => Set(ref _online, value); }

    public string UnreadText => Unread > 99 ? "99+" : Unread.ToString();
    public bool HasUnread => Unread > 0;
    public string Initial => string.IsNullOrEmpty(Title) ? "?" : Title.Substring(0, 1);
    public string AvatarColor => Avatars.ColorOf(Key);
}

/// <summary>联系人一行。</summary>
public sealed class ContactItem : Notify
{
    private bool _online;
    private string _signature = "";
    private string _nickname = "";

    public string UserId { get; set; } = "";
    public string Nickname { get => _nickname; set { Set(ref _nickname, value); Raise(nameof(Initial)); Raise(nameof(AvatarColor)); } }
    public string Signature { get => _signature; set => Set(ref _signature, value); }
    public bool Online { get => _online; set { Set(ref _online, value); Raise(nameof(StatusText)); } }
    public string StatusText => Online ? "在线" : "离线";
    public string Initial => string.IsNullOrEmpty(Nickname) ? "?" : Nickname.Substring(0, 1);
    public string AvatarColor => Avatars.ColorOf(UserId);
}

/// <summary>群（不能叫 GroupItem，会和 System.Windows.Controls.GroupItem 撞名）。</summary>
public sealed class ChatGroup : Notify
{
    private string _name = "";
    public string GroupId { get; set; } = "";
    public string Name { get => _name; set { Set(ref _name, value); Raise(nameof(Initial)); } }
    public List<string> Members { get; set; } = new();
    public string Initial => string.IsNullOrEmpty(Name) ? "群" : Name.Substring(0, 1);
    public string AvatarColor => Avatars.ColorOf(GroupId);
    public string MemberText => Members.Count + " 人";
}

/// <summary>聊天窗口里的一条消息。</summary>
public sealed class MessageItem
{
    public string From { get; set; } = "";
    public string FromName { get; set; } = "";
    public string Text { get; set; } = "";
    public long Time { get; set; }
    public bool IsMine { get; set; }
    public bool IsSystem { get; set; }
    public bool IsAutoReply { get; set; }

    public string TimeText => DateTimeOffset.FromUnixTimeMilliseconds(Time).ToLocalTime().ToString("HH:mm");
    public string Initial => string.IsNullOrEmpty(FromName) ? "?" : FromName.Substring(0, 1);
    public string AvatarColor => Avatars.ColorOf(From);
}

// ---------- 落盘的结构 ----------

public sealed class MessageRecord
{
    public string From { get; set; } = "";
    public string FromName { get; set; } = "";
    public string Text { get; set; } = "";
    public long Time { get; set; }
    public bool Mine { get; set; }
    public bool AutoReply { get; set; }
}

public sealed class ContactRecord
{
    public string UserId { get; set; } = "";
    public string Nickname { get; set; } = "";
    public string Signature { get; set; } = "";
    public long AddedAt { get; set; }
}

public sealed class GroupRecord
{
    public string GroupId { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> Members { get; set; } = new();
    public long CreatedAt { get; set; }
}

public sealed class ProfileData
{
    public string UserId { get; set; } = "";
    public string Nickname { get; set; } = "";
    public string Signature { get; set; } = "";
    public string AutoReply { get; set; } = "";
    public string Email { get; set; } = "";
}

public static class Avatars
{
    private static readonly string[] Colors =
    {
        "#1E9FFF", "#5B8FF9", "#61DDAA", "#65789B", "#F6BD16", "#7262FD", "#78D3F8", "#9661BC", "#F6903D", "#008685"
    };

    public static string ColorOf(string? key)
    {
        if (string.IsNullOrEmpty(key)) return Colors[0];
        var sum = 0;
        foreach (var c in key) sum = (sum * 31 + c) & 0x7fffffff;
        return Colors[sum % Colors.Length];
    }
}
