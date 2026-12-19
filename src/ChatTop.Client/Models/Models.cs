using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using ChatTop.Client.Services;

namespace ChatTop.Client.Models;

public class Notify : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));
    }

    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public static class Avatars
{
    private static readonly string[] Palette =
    {
        "#5B8DEF", "#F2994A", "#27AE60", "#9B51E0", "#EB5757", "#2D9CDB", "#E2B93B", "#56CCF2"
    };

    public static Brush For(string key)
    {
        var hash = 0;
        foreach (var c in key) hash = unchecked(hash * 31 + c) & 0x7FFFFFFF;
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(Palette[hash % Palette.Length]));
        brush.Freeze();
        return brush;
    }
}

public class SessionItem : Notify
{
    public string Key { get; set; } = "";       // u_xxx / g_xxx
    public string PeerId { get; set; } = "";
    public bool IsGroup { get; set; }
    public List<string> Members { get; set; } = new();

    private string _title = "";
    public string Title { get => _title; set { Set(ref _title, value); Raise(nameof(Initial)); Raise(nameof(AvatarBrush)); } }

    private string _lastText = "";
    public string LastText { get => _lastText; set => Set(ref _lastText, value); }

    private long _lastTs;
    public long LastTs
    {
        get => _lastTs;
        set { Set(ref _lastTs, value); Raise(nameof(TimeText)); }
    }

    private bool _online;
    public bool Online
    {
        get => _online;
        set { Set(ref _online, value); Raise(nameof(OnlineVisibility)); }
    }

    private int _unread;
    /// <summary>没打开会话时收到的条数；打开会话即清零。</summary>
    public int UnreadCount
    {
        get => _unread;
        set
        {
            Set(ref _unread, value);
            Raise(nameof(UnreadText));
            Raise(nameof(UnreadVisibility));
            Raise(nameof(UnreadBrush));
        }
    }

    public string UnreadText => _unread > 99 ? "99+" : _unread.ToString();
    public Visibility UnreadVisibility => _unread > 0 ? Visibility.Visible : Visibility.Collapsed;

    private bool _muted;
    /// <summary>免打扰：还记账，但不闪任务栏、不弹通知、不响。</summary>
    public bool Muted
    {
        get => _muted;
        set { Set(ref _muted, value); Raise(nameof(UnreadBrush)); }
    }

    /// <summary>免打扰的未读用灰色，普通用红色。</summary>
    public Brush UnreadBrush => Muted
        ? new SolidColorBrush(Color.FromRgb(0xA7, 0xB3, 0xBF))
        : new SolidColorBrush(Color.FromRgb(0xF0, 0x53, 0x4B));

    private string _signature = "";
    public string Signature { get => _signature; set => Set(ref _signature, value); }

    private string _avatar = "";
    /// <summary>头像 Base64；空表示没有自定义头像，退回首字色块。</summary>
    public string Avatar
    {
        get => _avatar;
        set
        {
            Set(ref _avatar, value);
            Raise(nameof(AvatarImage));
            Raise(nameof(AvatarVisibility));
            Raise(nameof(InitialVisibility));
        }
    }

    public ImageSource? AvatarImage => AvatarStore.Decode(_avatar);
    public Visibility AvatarVisibility => string.IsNullOrEmpty(_avatar) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility InitialVisibility => string.IsNullOrEmpty(_avatar) ? Visibility.Visible : Visibility.Collapsed;

    public string Initial => string.IsNullOrEmpty(Title) ? "?" : Title[..1];
    public Brush AvatarBrush => Avatars.For(IsGroup ? "group:" + PeerId : PeerId);
    public Visibility OnlineVisibility => !IsGroup && Online ? Visibility.Visible : Visibility.Collapsed;
    public string TimeText
    {
        get
        {
            if (LastTs <= 0) return "";
            var t = DateTimeOffset.FromUnixTimeMilliseconds(LastTs).ToLocalTime();
            return t.Date == DateTime.Today ? t.ToString("HH:mm") : t.ToString("MM-dd");
        }
    }
}

public class ContactItem : Notify
{
    public string UserId { get; set; } = "";
    public string Nickname { get; set; } = "";

    private string _remark = "";
    public string Remark
    {
        get => _remark;
        set { Set(ref _remark, value); Raise(nameof(DisplayName)); Raise(nameof(Initial)); }
    }

    private string _signature = "";
    public string Signature
    {
        get => _signature;
        set { Set(ref _signature, value); Raise(nameof(SubText)); }
    }

    private bool _muted;
    public bool Muted
    {
        get => _muted;
        set { Set(ref _muted, value); }
    }

    private bool _blocked;
    public bool Blocked
    {
        get => _blocked;
        set { Set(ref _blocked, value); Raise(nameof(BlockedText)); }
    }
    public string BlockedText => Blocked ? "已拉黑" : "";

    private bool _online;
    public bool Online
    {
        get => _online;
        set { Set(ref _online, value); Raise(nameof(OnlineVisibility)); Raise(nameof(SubText)); }
    }

    private string _avatar = "";
    public string Avatar
    {
        get => _avatar;
        set
        {
            Set(ref _avatar, value);
            Raise(nameof(AvatarImage));
            Raise(nameof(AvatarVisibility));
            Raise(nameof(InitialVisibility));
        }
    }

    public ImageSource? AvatarImage => AvatarStore.Decode(_avatar);
    public Visibility AvatarVisibility => string.IsNullOrEmpty(_avatar) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility InitialVisibility => string.IsNullOrEmpty(_avatar) ? Visibility.Visible : Visibility.Collapsed;

    public string DisplayName => string.IsNullOrWhiteSpace(Remark) ? (string.IsNullOrWhiteSpace(Nickname) ? UserId : Nickname) : Remark;
    public string SubText => !string.IsNullOrWhiteSpace(Signature) ? Signature : (Online ? "在线" : "离线");
    public string Initial => string.IsNullOrEmpty(DisplayName) ? "?" : DisplayName[..1];
    public Brush AvatarBrush => Avatars.For(UserId);
    public Visibility OnlineVisibility => Online ? Visibility.Visible : Visibility.Collapsed;
}

public class ChatGroup : Notify
{
    public string GroupId { get; set; } = "";

    private string _name = "";
    public string Name { get => _name; set { Set(ref _name, value); Raise(nameof(Initial)); } }

    private List<string> _members = new();
    public List<string> Members
    {
        get => _members;
        set { Set(ref _members, value); Raise(nameof(MemberCountText)); }
    }

    public string Initial => string.IsNullOrEmpty(Name) ? "群" : Name[..1];
    public Brush AvatarBrush => Avatars.For("group:" + GroupId);
    public string MemberCountText => $"{Members.Count} 人";
}

public class MessageItem : Notify
{
    public string From { get; set; } = "";
    public string FromName { get; set; } = "";
    public string Content { get; set; } = "";
    public string MsgId { get; set; } = "";
    public string Image { get; set; } = "";
    public string FileId { get; set; } = "";
    public string FileName { get; set; } = "";
    public long FileSize { get; set; }
    public string FileKey { get; set; } = "";
    public long Ts { get; set; }
    public bool IsMine { get; set; }
    public bool IsAuto { get; set; }

    /// <summary>引用回复：被引用那条的发言人。</summary>
    public string QuoteFrom { get; set; } = "";
    /// <summary>引用回复：引用摘要，气泡上方灰底那行。</summary>
    public string QuoteText { get; set; } = "";
    public Visibility QuoteVisibility =>
        !Revoked && !string.IsNullOrWhiteSpace(QuoteText) ? Visibility.Visible : Visibility.Collapsed;
    public string QuoteLine => string.IsNullOrWhiteSpace(QuoteFrom) ? QuoteText : $"{QuoteFrom}：{QuoteText}";

    private bool _selected;
    /// <summary>多选模式下是否勾上（用于转发/批量删除）。</summary>
    public bool Selected
    {
        get => _selected;
        set { Set(ref _selected, value); }
    }

    private bool _selectable;
    /// <summary>是否进入多选模式：勾选框显示。</summary>
    public bool Selectable
    {
        get => _selectable;
        set { Set(ref _selectable, value); Raise(nameof(SelectVisibility)); Raise(nameof(BubbleMargin)); }
    }

    public Visibility SelectVisibility => Selectable ? Visibility.Visible : Visibility.Collapsed;
    public Thickness BubbleMargin => Selectable ? new Thickness(24, 0, 0, 0) : new Thickness(0);

    private bool _revoked;
    /// <summary>撤回后：气泡里只剩一行灰字，图片/文件/正文都不再显示。</summary>
    public bool Revoked
    {
        get => _revoked;
        set
        {
            Set(ref _revoked, value);
            Raise(nameof(BubbleText));
            Raise(nameof(ImageVisibility));
            Raise(nameof(TextVisibility));
            Raise(nameof(FileVisibility));
            Raise(nameof(ReadVisibility));
            Raise(nameof(RevokedBrush));
        }
    }

    private bool _read;
    /// <summary>单聊里对方已读。</summary>
    public bool Read
    {
        get => _read;
        set { Set(ref _read, value); Raise(nameof(ReadVisibility)); }
    }

    /// <summary>真正显示在气泡里的那行字：撤回后换成提示语。</summary>
    public string BubbleText => Revoked
        ? (IsMine ? "你撤回了一条消息" : "对方撤回了一条消息")
        : Content;

    public long RecallLeftMs => Math.Max(0, 120_000 - (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - Ts));

    public string TimeText => Ts > 0
        ? DateTimeOffset.FromUnixTimeMilliseconds(Ts).ToLocalTime().ToString("HH:mm")
        : "";

    /// <summary>图片按 360 宽解码进内存；懒加载，XAML 第一次绑定才解码。</summary>
    public System.Windows.Media.ImageSource? ImageBitmap
    {
        get
        {
            if (_bitmap is not null || string.IsNullOrWhiteSpace(Image)) return _bitmap;
            _bitmap = Services.ChatImage.Decode(Image);
            return _bitmap;
        }
    }
    private System.Windows.Media.ImageSource? _bitmap;

    public Visibility ImageVisibility =>
        !Revoked && !string.IsNullOrWhiteSpace(Image) ? Visibility.Visible : Visibility.Collapsed;

    public Visibility TextVisibility =>
        Revoked || !string.IsNullOrWhiteSpace(Content) ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>文件卡片：有 FileId 就显示，标题是文件名，副标题是大小。</summary>
    public Visibility FileVisibility =>
        !Revoked && !string.IsNullOrWhiteSpace(FileId) ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>撤回后的那行灰字，用自己的颜色，别沿用气泡里的白字/黑字。</summary>
    public Brush RevokedBrush => IsMine
        ? new SolidColorBrush(Color.FromRgb(0xDF, 0xF1, 0xFF))
        : new SolidColorBrush(Color.FromRgb(0x9A, 0xA5, 0xB1));

    /// <summary>气泡文字颜色：撤回提示语单独一套，正文沿用原来的白/黑。</summary>
    public Brush BubbleForeBrush => Revoked ? RevokedBrush : ForeBrush;

    public string FileSizeText => FileSize switch
    {
        >= 1024L * 1024 * 1024 => $"{FileSize / 1024.0 / 1024.0 / 1024.0:0.##} GB",
        >= 1024L * 1024 => $"{FileSize / 1024.0 / 1024.0:0.#} MB",
        >= 1024 => $"{FileSize / 1024.0:0.#} KB",
        _ => $"{FileSize} B"
    };

    /// <summary>群聊里才在气泡上方显示发言人；单聊标题栏已经有名字，不再重复。</summary>
    public bool ShowName { get; set; }

    /// <summary>气泡上方那行发言人昵称。XAML 绑的就是它，缺了名字就永远空白。</summary>
    public string NameText => FromName;

    public Visibility NameVisibility =>
        ShowName && !IsMine && !string.IsNullOrWhiteSpace(FromName) ? Visibility.Visible : Visibility.Collapsed;
    public HorizontalAlignment Alignment => IsMine ? HorizontalAlignment.Right : HorizontalAlignment.Left;
    public Brush BubbleBrush => IsMine ? new SolidColorBrush(Color.FromRgb(0x1E, 0x9F, 0xFF)) : Brushes.White;
    public Brush ForeBrush => IsMine ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x2B, 0x33, 0x3B));
    public Visibility AutoVisibility => IsAuto ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>只有自己发的、没撤回的、且对方已读，才在气泡下显示「已读」。</summary>
    public Visibility ReadVisibility => IsMine && Read && !Revoked ? Visibility.Visible : Visibility.Collapsed;
}

// ---------- 本地文件结构 ----------

public class MessageRecord
{
    public string From { get; set; } = "";
    public string FromName { get; set; } = "";
    public string Content { get; set; } = "";
    /// <summary>图片消息的 Base64（无前缀）；普通文本消息为空。</summary>
    public string Image { get; set; } = "";
    /// <summary>文件消息：云端路径（user_id/fXXXX.bin）；图片/文本消息为空。</summary>
    public string FileId { get; set; } = "";
    public string FileName { get; set; } = "";
    public long FileSize { get; set; }
    /// <summary>加密密钥串，跟消息一起存在本地，事后还能重下解密（本地历史本来就是明文）。</summary>
    public string FileKey { get; set; } = "";
    public long Ts { get; set; }
    public string Type { get; set; } = "chat";
    public string MsgId { get; set; } = "";
    public bool IsAuto { get; set; }
    /// <summary>已撤回：正文清空与否不影响，界面只看这个标记。</summary>
    public bool Revoked { get; set; }
    /// <summary>单聊里对方已读（仅对自己发出的消息有意义）。</summary>
    public bool Read { get; set; }
    /// <summary>引用回复：被引用那条的发送人 + 摘要。空表示不是引用消息。</summary>
    public string QuoteFrom { get; set; } = "";
    public string QuoteText { get; set; } = "";
}

public class ContactRecord
{
    public string UserId { get; set; } = "";
    public string Remark { get; set; } = "";
    public string Nickname { get; set; } = "";
    public string Signature { get; set; } = "";
    /// <summary>对方头像 Base64（从资料接口缓存下来，避免每次列表都请求）。</summary>
    public string Avatar { get; set; } = "";
    /// <summary>免打扰：来消息只记未读，不闪任务栏、不弹提醒。</summary>
    public bool Muted { get; set; }
    /// <summary>黑名单：他发来的单聊消息直接丢掉，不落本地、不弹提醒。</summary>
    public bool Blocked { get; set; }
}

public class GroupRecord
{
    public string GroupId { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> Members { get; set; } = new();
}

public class ProfileData
{
    public string UserId { get; set; } = "";
    public string Nickname { get; set; } = "";
    public string Email { get; set; } = "";
    public string Token { get; set; } = "";
    public string Signature { get; set; } = "";
    public bool AutoReplyEnabled { get; set; }
    public string AutoReplyText { get; set; } = "";
    public bool AutoLogin { get; set; }
    /// <summary>离线时改的自动回复先存本地，连上服务器后自动提交一次。</summary>
    public bool PendingAutoReply { get; set; }
}

// ---------- 好友分享（空间） ----------

public class SpaceCommentItem : Notify
{
    public string UserId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Text { get; set; } = "";
    public long Ts { get; set; }

    public string Line => $"{Name}：{Text}";
}

/// <summary>时间线上的一条动态。图片与头像都按需解码，滚动时不重复解。</summary>
public class SpacePostItem : Notify
{
    public string Id { get; set; } = "";
    public string AuthorId { get; set; } = "";

    private string _authorName = "";
    public string AuthorName
    {
        get => _authorName;
        set { Set(ref _authorName, value); Raise(nameof(DisplayName)); Raise(nameof(Initial)); }
    }

    public string Text { get; set; } = "";
    public long Ts { get; set; }
    public List<string> Audience { get; set; } = new();
    public List<string> Likes { get; set; } = new();
    public ObservableCollection<SpaceCommentItem> Comments { get; } = new();

    private string _authorAvatar = "";
    /// <summary>作者头像：优先用通讯录里缓存的那份（好友刚换过头像也能对上）。</summary>
    public string AuthorAvatar
    {
        get => _authorAvatar;
        set
        {
            Set(ref _authorAvatar, value);
            Raise(nameof(AvatarImage));
            Raise(nameof(AvatarVisibility));
            Raise(nameof(InitialVisibility));
        }
    }

    private List<string> _imageData = new();
    public List<string> ImageData
    {
        get => _imageData;
        set
        {
            _imageData = value ?? new List<string>();
            _decoded = null;
            Raise(nameof(Images));
            Raise(nameof(ImagesVisibility));
        }
    }

    private List<System.Windows.Media.ImageSource>? _decoded;
    public List<System.Windows.Media.ImageSource> Images
    {
        get
        {
            if (_decoded is not null) return _decoded;
            var list = new List<System.Windows.Media.ImageSource>();
            foreach (var b64 in ImageData)
            {
                var img = Services.ChatImage.Decode(b64);
                if (img is not null) list.Add(img);
            }
            _decoded = list;
            return list;
        }
    }

    public System.Windows.Media.ImageSource? AvatarImage => AvatarStore.Decode(AuthorAvatar);
    public Visibility AvatarVisibility => string.IsNullOrEmpty(AuthorAvatar) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility InitialVisibility => string.IsNullOrEmpty(AuthorAvatar) ? Visibility.Visible : Visibility.Collapsed;
    public string Initial => string.IsNullOrEmpty(DisplayName) ? "?" : DisplayName[..1];
    public Brush AvatarBrush => Avatars.For(AuthorId);

    public string DisplayName => string.IsNullOrWhiteSpace(AuthorName) ? AuthorId : AuthorName;

    public string TimeText
    {
        get
        {
            if (Ts <= 0) return "";
            var t = DateTimeOffset.FromUnixTimeMilliseconds(Ts).ToLocalTime();
            return t.Date == DateTime.Today ? "今天 " + t.ToString("HH:mm") : t.ToString("MM-dd HH:mm");
        }
    }

    public Visibility TextVisibility => string.IsNullOrWhiteSpace(Text) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ImagesVisibility => ImageData.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

    public bool Liked => Likes.Any(u => string.Equals(u, Services.Session.UserId, StringComparison.OrdinalIgnoreCase));
    public string LikeGlyph => Liked ? "♥" : "♡";
    public string LikeText => Likes.Count == 0 ? "赞" : $"赞 {Likes.Count}";
    public Brush LikeBrush => Liked
        ? new SolidColorBrush(Color.FromRgb(0x1E, 0x9F, 0xFF))
        : new SolidColorBrush(Color.FromRgb(0x8A, 0x98, 0xA6));

    public Visibility CommentsVisibility => Comments.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    public bool IsMine => string.Equals(AuthorId, Services.Session.UserId, StringComparison.OrdinalIgnoreCase);
    public Visibility DeleteVisibility => IsMine ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>点赞 / 评论后刷新绑定字段。</summary>
    public void RefreshReactions()
    {
        Raise(nameof(Liked));
        Raise(nameof(LikeGlyph));
        Raise(nameof(LikeText));
        Raise(nameof(LikeBrush));
        Raise(nameof(CommentsVisibility));
    }
}
