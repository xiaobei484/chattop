using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ChatTop.Client.Models;
using ChatTop.Client.Services;
using ChatTop.Shared;
using Microsoft.Win32;

namespace ChatTop.Client.Windows;

public partial class MainWindow : Window
{
    public ObservableCollection<SessionItem> Sessions { get; } = new();
    public ObservableCollection<ContactItem> Contacts { get; } = new();
    public ObservableCollection<ChatGroup> Groups { get; } = new();

    private readonly Dictionary<string, ChatWindow> _chatWindows = new();
    private DispatcherTimer? _toastTimer;
    private DispatcherTimer? _spaceTimer;
    private int _tab;

    // ---- 托盘 / 任务栏提醒 ----
    private System.Windows.Forms.NotifyIcon? _tray;
    private bool _exitRequested;
    private bool _tipShown;

    /// <summary>关窗口只是收进托盘；真正退出要用户从托盘菜单点。</summary>
    public bool SessionAlive => !_exitRequested && !LoggingOut;

    // ---- 好友分享 ----
    private readonly ObservableCollection<SpacePostItem> _spacePosts = new();
    private readonly List<string> _spaceImages = new();
    private bool _spaceLoaded;
    private bool _spaceLoading;
    private long _lastProfileBroadcast;

    /// <summary>退出登录时置 true：关窗不退出整个程序。</summary>
    public bool LoggingOut { get; set; }

    public MainWindow()
    {
        InitializeComponent();

        Session.Main = this;
        NickText.Text = Session.Nickname;
        AvatarText.Text = Session.Nickname.Length > 0 ? Session.Nickname[..1] : "C";
        RefreshSelfAvatar();

        SessionList.ItemsSource = Sessions;
        ContactList.ItemsSource = Contacts;
        GroupList.ItemsSource = Groups;
        SpaceFeed.ItemsSource = _spacePosts;

        LoadAll();

        Session.Ws.MessageReceived += OnWsMessage;
        Session.Ws.StateChanged += OnWsState;

        SetTab(0);
        SetSubTab(false);

        ConnDot.Fill = Session.Ws.Connected
            ? (Brush)FindResource("OnlineBrush")
            : new SolidColorBrush(Color.FromRgb(0xE2, 0xB9, 0x3B));
        ConnText.Text = Session.Ws.Connected ? "已连接" : "连接中…";

        Loaded += async (_, _) =>
        {
            await PushPendingAutoReplyAsync();
            BroadcastProfile();      // 一上线就把自己的昵称/头像推给好友，省得他们那边还是旧的
        };

        // 好友分享：开着这个页面时，每 30 秒悄悄拉一次新动态和点赞/评论
        _spaceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _spaceTimer.Tick += async (_, _) =>
        {
            if (_tab == 2 && IsActive && !_spaceLoading) await RefreshSpaceAsync();
        };
        _spaceTimer.Start();

        InitTray();
        Closing += MainWindow_Closing;
        Activated += (_, _) => StopFlash();
    }

    // ================= 托盘 / 未读 / 任务栏提醒 =================

    private void InitTray()
    {
        try
        {
            _tray = new System.Windows.Forms.NotifyIcon
            {
                Icon = LoadAppIcon(),
                Text = "chattop",
                Visible = true
            };
            var menu = new System.Windows.Forms.ContextMenuStrip();
            menu.Items.Add("打开 chattop", null, (_, _) => RestoreFromTray());
            menu.Items.Add("退出", null, (_, _) => ExitApp());
            _tray.ContextMenuStrip = menu;
            _tray.DoubleClick += (_, _) => RestoreFromTray();
        }
        catch
        {
            _tray = null;   // 托盘拿不到也不影响聊天，只是关窗就退
        }
    }

    private static System.Drawing.Icon? LoadAppIcon()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
                return System.Drawing.Icon.ExtractAssociatedIcon(exe);
        }
        catch { }
        return System.Drawing.SystemIcons.Application;
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_exitRequested || LoggingOut || _tray is null) return;   // 真退出
        e.Cancel = true;
        Hide();
        if (!_tipShown)
        {
            _tipShown = true;
            ShowBalloon("chattop 还在后台", "消息照样收得到。要彻底退出，右键任务栏图标选「退出」。");
        }
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        StopFlash();
    }

    public void ExitApp()
    {
        _exitRequested = true;
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _tray = null;
        }
        Close();
        Application.Current.Shutdown();
    }

    /// <summary>这个会话正开着、而且聊天窗在前台，就不算未读。</summary>
    private bool IsReading(string key) =>
        _chatWindows.TryGetValue(key, out var w) && w.IsVisible && w.IsActive;

    private void BumpUnread(string key, string fromName, string preview)
    {
        if (IsReading(key)) return;
        var session = Sessions.FirstOrDefault(s => s.Key == key);
        if (session is null) return;

        session.UnreadCount++;
        UpdateTabDot();
        if (session.Muted) return;     // 免打扰：只记账，不打扰

        ShowToast($"{fromName}：{preview}");
        FlashTaskbar();
        ShowBalloon(fromName, preview);
    }

    public void ClearUnread(string key)
    {
        var session = Sessions.FirstOrDefault(s => s.Key == key);
        if (session is null || session.UnreadCount == 0) return;
        session.UnreadCount = 0;
        UpdateTabDot();
    }

    private void UpdateTabDot()
    {
        var total = Sessions.Sum(s => s.UnreadCount);
        TabMsgDot.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
        TabMsgDotText.Text = total > 99 ? "99+" : total.ToString();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FlashInfo pwfi);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public IntPtr Hwnd;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    private void FlashTaskbar()
    {
        if (!IsVisible) return;    // 收在托盘里就只靠气泡，不闪任务栏
        if (IsActive) return;
        var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        var info = new FlashInfo
        {
            Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<FlashInfo>(),
            Hwnd = handle,
            Flags = 0x0000000E,   // FLASHW_TRAY | FLASHW_TIMERNOFG
            Count = 3,
            Timeout = 0
        };
        FlashWindowEx(ref info);
    }

    private void StopFlash()
    {
        var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        var info = new FlashInfo
        {
            Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<FlashInfo>(),
            Hwnd = handle,
            Flags = 0,
            Count = 0,
            Timeout = 0
        };
        FlashWindowEx(ref info);
    }

    private void ShowBalloon(string title, string text)
    {
        if (_tray is null) return;
        try
        {
            _tray.BalloonTipTitle = title;
            _tray.BalloonTipText = text.Length > 120 ? text[..120] : text;
            _tray.ShowBalloonTip(3000);
        }
        catch { }
    }

    // ================= 本地数据 =================

    private void LoadAll()
    {
        Contacts.Clear();
        Groups.Clear();
        Sessions.Clear();

        foreach (var c in Session.Store.LoadContacts())
            Contacts.Add(ToContactVm(c));

        foreach (var g in Session.Store.LoadGroups())
            Groups.Add(ToGroupVm(g));

        foreach (var c in Contacts)
            EnsureSession(LocalStore.ConversationKey(c.UserId, false), c.DisplayName, false, c.UserId, c.Signature, c.Online);

        foreach (var g in Groups)
            EnsureSession(LocalStore.ConversationKey(g.GroupId, true), g.Name, true, g.GroupId, "", false);

        foreach (var s in Sessions.ToList())
            RefreshPreview(s);

        ResortSessions();
        UpdateEmptyState();
    }

    /// <summary>顶栏头像：有自定义图就显示图，没有就显示昵称首字。</summary>
    private void RefreshSelfAvatar()
    {
        var bmp = AvatarStore.Decode(Session.Me?.Avatar);
        SelfAvatarBrush.ImageSource = bmp;
        SelfAvatarEllipse.Visibility = bmp is null ? Visibility.Collapsed : Visibility.Visible;
        AvatarText.Visibility = bmp is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private static ContactItem ToContactVm(ContactRecord r) => new()
    {
        UserId = r.UserId,
        Nickname = r.Nickname,
        Remark = r.Remark,
        Signature = r.Signature,
        Avatar = r.Avatar,
        Muted = r.Muted,
        Blocked = r.Blocked
    };

    private static ChatGroup ToGroupVm(GroupRecord g) => new()
    {
        GroupId = g.GroupId,
        Name = g.Name,
        Members = new List<string>(g.Members)
    };

    private void RefreshPreview(SessionItem s)
    {
        var messages = Session.Store.LoadMessages(s.Key);
        if (messages.Count == 0) return;
        var last = messages[^1];
        if (last.Revoked)
        {
            s.LastText = "［已撤回］";
            s.LastTs = last.Ts;
            return;
        }
        var text = !string.IsNullOrWhiteSpace(last.FileId)
            ? "［文件］" + last.FileName
            : string.IsNullOrWhiteSpace(last.Image)
                ? last.Content
                : "［图片］" + (string.IsNullOrWhiteSpace(last.Content) ? "" : " " + last.Content);
        s.LastText = last.IsAuto ? "[自动回复] " + text : text;
        s.LastTs = last.Ts;
    }

    private void UpdateEmptyState()
    {
        SessionEmpty.Visibility = Sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private SessionItem EnsureSession(string key, string title, bool isGroup, string peerId, string signature, bool online)
    {
        var session = Sessions.FirstOrDefault(s => s.Key == key);
        if (session is null)
        {
            session = new SessionItem
            {
                Key = key,
                Title = title,
                IsGroup = isGroup,
                PeerId = peerId,
                Signature = signature,
                Online = online,
                Muted = !isGroup && (Contacts.FirstOrDefault(c => c.UserId == peerId)?.Muted ?? false)
            };
            if (isGroup)
            {
                var group = Groups.FirstOrDefault(g => g.GroupId == peerId);
                session.Members = group?.Members.ToList() ?? new List<string>();
            }
            Sessions.Add(session);
        }
        else
        {
            session.Title = title;
            session.Signature = signature;
            if (!isGroup) session.Avatar = Contacts.FirstOrDefault(c => c.UserId == peerId)?.Avatar ?? "";
            if (!isGroup) session.Online = online;
            if (!isGroup) session.Muted = Contacts.FirstOrDefault(c => c.UserId == peerId)?.Muted ?? false;
            if (isGroup)
            {
                var group = Groups.FirstOrDefault(g => g.GroupId == peerId);
                if (group is not null) session.Members = group.Members.ToList();
            }
        }
        UpdateEmptyState();
        return session;
    }

    private void ResortSessions()
    {
        var ordered = Sessions.OrderByDescending(s => s.LastTs).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            var index = Sessions.IndexOf(ordered[i]);
            if (index != i) Sessions.Move(index, i);
        }
    }

    private void TouchSession(string key, string title, bool isGroup, string peerId,
        string lastText, long ts, bool isAuto = false)
    {
        var session = EnsureSession(key, title, isGroup, peerId, "", false);
        if (!string.IsNullOrEmpty(lastText))
        {
            session.LastText = isAuto ? "[自动回复] " + lastText : lastText;
            session.LastTs = ts;
        }

        var index = Sessions.IndexOf(session);
        if (index > 0) Sessions.Move(index, 0);
    }

    // ================= WebSocket =================

    private void OnWsMessage(ChatMessage msg) =>
        Dispatcher.BeginInvoke(new Action(() => HandleMessage(msg)));

    private void OnWsState(bool connected) => Dispatcher.BeginInvoke(new Action(() =>
    {
        ConnDot.Fill = connected
            ? (Brush)FindResource("OnlineBrush")
            : new SolidColorBrush(Color.FromRgb(0xE2, 0xB9, 0x3B));
        ConnText.Text = connected ? "已连接" : "连接中…";

        if (connected)
        {
            _ = PushPendingAutoReplyAsync();
            BroadcastProfile();       // 断线重连后补一次，5 分钟内不会重复发
        }
        else
        {
            foreach (var c in Contacts) c.Online = false;
            foreach (var s in Sessions) s.Online = false;
        }
    }));

    private void HandleMessage(ChatMessage m)
    {
        switch (m.Type)
        {
            case MsgType.Hello:
                ApplyOnlineSnapshot(m.OnlineUsers);
                break;
            case MsgType.Presence:
                SetOnline(m.UserId ?? "", m.Online == true);
                break;
            case MsgType.Chat:
                ReceiveChat(m);
                break;
            case MsgType.File:
                if (string.IsNullOrWhiteSpace(m.GroupId)) ReceiveChat(m);
                else ReceiveGroup(m);
                break;
            case MsgType.AutoReply:
                ReceiveChat(m, true);
                break;
            case MsgType.GroupChat:
                ReceiveGroup(m);
                break;
            case MsgType.FriendRequest:
                HandleFriendRequest(m);
                break;
            case MsgType.FriendAccept:
                HandleFriendAccept(m);
                break;
            case MsgType.FriendReject:
                ShowToast($"{m.FromName ?? m.From} 拒绝了你的好友申请");
                break;
            case MsgType.GroupInvite:
                HandleGroupInvite(m);
                break;
            case MsgType.GroupAccept:
                HandleGroupAccept(m);
                break;
            case MsgType.GroupRoster:
                ApplyGroupRoster(m);
                break;
            case MsgType.Recall:
                ApplyRecall(m);
                break;
            case MsgType.Read:
                ApplyReadReceipt(m);
                break;
            case MsgType.Profile:
                ApplyProfile(m);
                break;
            case MsgType.FriendDelete:
                ApplyFriendDelete(m);
                break;
            case MsgType.GroupLeave:
                ApplyGroupLeave(m);
                break;
            case MsgType.GroupReject:
                ShowToast($"{m.FromName ?? m.From} 拒绝了群邀请");
                break;
            case MsgType.System:
            case MsgType.Error:
                ShowToast(m.Content ?? "");
                break;
        }
    }

    /// <summary>对方撤回了某条消息：改本地记录，开着的窗口同步变成「对方撤回了一条消息」。</summary>
    private void ApplyRecall(ChatMessage m)
    {
        var target = m.TargetMsgId ?? "";
        var from = (m.From ?? "").Trim().ToLowerInvariant();
        if (target.Length == 0 || from.Length == 0) return;
        if (from == Session.UserId) return;   // 自己撤回的那次已经在本地改过了

        var isGroup = !string.IsNullOrWhiteSpace(m.GroupId);
        var key = isGroup ? LocalStore.ConversationKey(m.GroupId!, true) : LocalStore.ConversationKey(from, false);

        if (!Session.Store.SetRevoked(key, target)) return;
        if (_chatWindows.TryGetValue(key, out var window)) window.ApplyRecall(target, from);
        RefreshConversation(key);
    }

    /// <summary>对方读到了某个时间点：把自己发的消息标成已读，气泡下面出现「已读」。</summary>
    private void ApplyReadReceipt(ChatMessage m)
    {
        var from = (m.From ?? "").Trim().ToLowerInvariant();
        var readTs = m.ReadTs ?? 0;
        if (from.Length == 0 || readTs <= 0) return;
        if (from == Session.UserId) return;
        if (!string.IsNullOrWhiteSpace(m.GroupId)) return;   // 群里不做已读

        var key = LocalStore.ConversationKey(from, false);
        if (Session.Store.MarkReadUpTo(key, readTs, Session.UserId) == 0) return;
        if (_chatWindows.TryGetValue(key, out var window)) window.ApplyRead(readTs);
    }

    /// <summary>某个会话的记录变了（撤回/删除），把列表里的预览也跟着刷新一下。</summary>
    public void RefreshConversation(string key)
    {
        var session = Sessions.FirstOrDefault(s => s.Key == key);
        if (session is null) return;
        RefreshPreview(session);
        ResortSessions();
    }

    private void ApplyOnlineSnapshot(List<string>? online)
    {
        var set = online?.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new HashSet<string>();
        foreach (var c in Contacts) c.Online = set.Contains(c.UserId);
        foreach (var s in Sessions.Where(s => !s.IsGroup)) s.Online = set.Contains(s.PeerId);
    }

    private void SetOnline(string userId, bool online)
    {
        if (string.IsNullOrEmpty(userId)) return;
        var contact = Contacts.FirstOrDefault(c => c.UserId.Equals(userId, StringComparison.OrdinalIgnoreCase));
        if (contact is not null) contact.Online = online;

        var session = Sessions.FirstOrDefault(s => !s.IsGroup && s.PeerId.Equals(userId, StringComparison.OrdinalIgnoreCase));
        if (session is not null) session.Online = online;

        var key = LocalStore.ConversationKey(userId, false);
        if (_chatWindows.TryGetValue(key, out var window)) window.SetOnline(online);
    }

    private void ReceiveChat(ChatMessage m, bool isAuto = false)
    {
        var from = (m.From ?? "").Trim().ToLowerInvariant();
        if (from.Length == 0 || from == Session.UserId) return;

        var contact = EnsureContact(from, m.FromName ?? from);
        if (contact.Blocked) return;   // 拉黑了：不发提醒、不落本地

        var key = LocalStore.ConversationKey(from, false);
        var ts = m.Ts > 0 ? m.Ts : ChatMessage.Now();

        var record = new MessageRecord
        {
            From = from,
            FromName = m.FromName ?? contact.DisplayName,
            Content = m.Content ?? "",
            Image = m.Image ?? "",
            FileId = m.FileId ?? "",
            FileName = m.FileName ?? "",
            FileSize = m.FileSize ?? 0,
            FileKey = m.FileKey ?? "",
            Ts = ts,
            Type = isAuto ? MsgType.AutoReply : (string.IsNullOrWhiteSpace(m.FileId) ? MsgType.Chat : MsgType.File),
            MsgId = m.MsgId ?? "",
            IsAuto = isAuto,
            QuoteFrom = m.QuoteFrom ?? "",
            QuoteText = m.QuoteText ?? ""
        };

        Session.Store.AppendMessage(key, record);
        var preview = string.IsNullOrWhiteSpace(record.Image) ? record.Content : "［图片］" + (record.Content.Length == 0 ? "" : " " + record.Content);
        if (!string.IsNullOrWhiteSpace(record.FileId)) preview = "［文件］" + record.FileName;
        TouchSession(key, contact.DisplayName, false, from, preview, ts, isAuto);

        if (_chatWindows.TryGetValue(key, out var window)) window.AppendRecord(record);
        BumpUnread(key, contact.DisplayName, preview);
    }

    private void ReceiveGroup(ChatMessage m)
    {
        var groupId = (m.GroupId ?? "").Trim();
        if (groupId.Length == 0) return;
        if ((m.From ?? "") == Session.UserId) return;

        var group = Groups.FirstOrDefault(g => g.GroupId == groupId);
        if (group is null)
        {
            var record = new GroupRecord
            {
                GroupId = groupId,
                Name = m.GroupName ?? "群聊",
                Members = (m.ToList ?? new List<string>()).Distinct().ToList()
            };
            if (!record.Members.Contains(Session.UserId)) record.Members.Add(Session.UserId);
            Session.Store.UpsertGroup(record);
            group = ToGroupVm(record);
            Groups.Add(group);
        }

        var key = LocalStore.ConversationKey(groupId, true);
        var ts = m.Ts > 0 ? m.Ts : ChatMessage.Now();
        Session.Store.RememberPeerName(m.From ?? "", m.FromName);
        var message = new MessageRecord
        {
            From = m.From ?? "",
            FromName = string.IsNullOrWhiteSpace(m.FromName) ? Session.Store.PeerName(m.From ?? "") : m.FromName,
            Content = m.Content ?? "",
            Image = m.Image ?? "",
            FileId = m.FileId ?? "",
            FileName = m.FileName ?? "",
            FileSize = m.FileSize ?? 0,
            FileKey = m.FileKey ?? "",
            Ts = ts,
            Type = MsgType.GroupChat,
            MsgId = m.MsgId ?? "",
            QuoteFrom = m.QuoteFrom ?? "",
            QuoteText = m.QuoteText ?? ""
        };

        Session.Store.AppendMessage(key, message);
        var groupPreview = string.IsNullOrWhiteSpace(message.Image) ? message.Content : "［图片］" + (message.Content.Length == 0 ? "" : " " + message.Content);
        if (!string.IsNullOrWhiteSpace(message.FileId)) groupPreview = "［文件］" + message.FileName;
        TouchSession(key, group.Name, true, groupId, groupPreview, ts);

        if (_chatWindows.TryGetValue(key, out var window)) window.AppendRecord(message);
        BumpUnread(key, $"{DisplayNameOf(message.From)}（{group.Name}）", groupPreview);
    }

    private ContactItem EnsureContact(string userId, string nickname)
    {
        var contact = Contacts.FirstOrDefault(c => c.UserId.Equals(userId, StringComparison.OrdinalIgnoreCase));
        if (contact is not null) return contact;

        var record = new ContactRecord { UserId = userId, Nickname = nickname, Remark = "" };
        Session.Store.UpsertContact(record);
        contact = ToContactVm(record);
        Contacts.Add(contact);
        return contact;
    }

    private void HandleFriendRequest(ChatMessage m)
    {
        var from = m.From ?? "";
        if (from.Length == 0) return;

        var answer = MessageBox.Show(
            $"{m.FromName ?? from}（{from}）申请加你为好友，是否同意？",
            "好友申请", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (answer == MessageBoxResult.Yes)
        {
            var contact = EnsureContact(from, m.FromName ?? from);
            var key = LocalStore.ConversationKey(from, false);
            EnsureSession(key, contact.DisplayName, false, from, contact.Signature, true);
            SendMessage(new ChatMessage { Type = MsgType.FriendAccept, To = from, Content = "" });
            ShowToast($"已同意 {contact.DisplayName} 的好友申请");
        }
        else
        {
            SendMessage(new ChatMessage { Type = MsgType.FriendReject, To = from, Content = "" });
        }
    }

    private void HandleFriendAccept(ChatMessage m)
    {
        var from = m.From ?? "";
        if (from.Length == 0) return;
        var contact = EnsureContact(from, m.FromName ?? from);
        var key = LocalStore.ConversationKey(from, false);
        EnsureSession(key, contact.DisplayName, false, from, contact.Signature, true);
        ShowToast($"{contact.DisplayName} 已同意你的好友申请");
    }

    private void HandleGroupInvite(ChatMessage m)
    {
        var from = m.From ?? "";
        var groupId = m.GroupId ?? "";
        if (from.Length == 0 || groupId.Length == 0) return;

        var name = string.IsNullOrWhiteSpace(m.GroupName) ? groupId : m.GroupName!;
        var answer = MessageBox.Show(
            $"{m.FromName ?? from} 邀请你加入群「{name}」，是否加入？",
            "群邀请", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes)
        {
            SendMessage(new ChatMessage { Type = MsgType.GroupReject, To = from, GroupId = groupId });
            return;
        }

        // Members 是群全名单（新客户端才会带）；老客户端只带 ToList，退回那个
        var members = (m.Members is { Count: > 0 } ? m.Members : m.ToList ?? new List<string>()).ToList();
        if (!members.Contains(from)) members.Add(from);
        if (!members.Contains(Session.UserId)) members.Add(Session.UserId);

        var record = new GroupRecord { GroupId = groupId, Name = name, Members = members };
        Session.Store.UpsertGroup(record);
        var existing = Groups.FirstOrDefault(g => g.GroupId == groupId);
        if (existing is null) Groups.Add(ToGroupVm(record));
        else { existing.Name = name; existing.Members = members; }

        EnsureSession(LocalStore.ConversationKey(groupId, true), name, true, groupId, "", false);
        SendMessage(new ChatMessage
        {
            Type = MsgType.GroupAccept,
            To = from,
            GroupId = groupId,
            GroupName = name
        });
        ShowToast($"已加入群「{name}」");
    }

    private void HandleGroupAccept(ChatMessage m)
    {
        var groupId = m.GroupId ?? "";
        var user = m.From ?? "";
        if (groupId.Length == 0 || user.Length == 0) return;

        var record = Session.Store.LoadGroups().FirstOrDefault(g => g.GroupId == groupId);
        if (record is null) return;
        if (!record.Members.Contains(user)) record.Members.Add(user);
        Session.Store.UpsertGroup(record);

        var vm = Groups.FirstOrDefault(g => g.GroupId == groupId);
        if (vm is not null) vm.Members = record.Members.ToList();

        var session = Sessions.FirstOrDefault(s => s.IsGroup && s.PeerId == groupId);
        if (session is not null) session.Members = record.Members.ToList();

        BroadcastRoster(groupId, record.Name, record.Members, user);
        ShowToast($"{m.FromName ?? user} 加入了群「{record.Name}」");
    }

    /// <summary>名单变了就广播一次，别的人才知道该给新成员发群消息。</summary>
    private void BroadcastRoster(string groupId, string groupName, List<string> members, string? joinedUser = null)
    {
        var others = members.Where(u => u != Session.UserId).Distinct().ToList();
        if (others.Count == 0) return;

        var msg = new ChatMessage
        {
            Type = MsgType.GroupRoster,
            GroupId = groupId,
            GroupName = groupName,
            Members = members.Distinct().ToList(),
            ToList = others,
            Content = joinedUser ?? "",
            From = Session.UserId,
            FromName = Session.Nickname,
            Ts = ChatMessage.Now(),
            MsgId = ChatMessage.NewId()
        };

        if (joinedUser is not null)
            msg.Content = DisplayNameOf(joinedUser);
        _ = Session.Ws.SendAsync(msg);
    }

    /// <summary>收到别人的名单同步：把本地群成员换成最新的一份。</summary>
    private void ApplyGroupRoster(ChatMessage m)
    {
        var groupId = m.GroupId ?? "";
        if (groupId.Length == 0 || m.Members is null || m.Members.Count == 0) return;

        var record = Session.Store.LoadGroups().FirstOrDefault(g => g.GroupId == groupId);
        if (record is null) return;

        var members = m.Members.Distinct().ToList();
        if (!members.Contains(Session.UserId)) members.Add(Session.UserId);

        var newJoiners = members.Where(u => !record.Members.Contains(u)).ToList();
        record.Members = members;
        Session.Store.UpsertGroup(record);

        var vm = Groups.FirstOrDefault(g => g.GroupId == groupId);
        if (vm is not null) vm.Members = members.ToList();

        var session = Sessions.FirstOrDefault(s => s.IsGroup && s.PeerId == groupId);
        if (session is not null) session.Members = members.ToList();

        var joined = newJoiners.FirstOrDefault();
        if (joined is not null)
            ShowToast($"{DisplayNameOf(joined)} 加入了群「{record.Name}」");
    }

    private async void SendMessage(ChatMessage msg)
    {
        msg.From = Session.UserId;
        msg.FromName = Session.Nickname;
        msg.Ts = ChatMessage.Now();
        msg.MsgId ??= ChatMessage.NewId();

        if (!await Session.Ws.SendAsync(msg))
            ShowToast("当前未连接服务器，这条消息没有发出");
    }

    public MessageRecord? SendChatMessage(string key, bool isGroup, string peerId, string content, List<string> members,
        string? image = null, string? quoteFrom = null, string? quoteText = null)
    {
        var msg = new ChatMessage
        {
            Type = isGroup ? MsgType.GroupChat : MsgType.Chat,
            Content = content,
            Image = string.IsNullOrWhiteSpace(image) ? null : image,
            QuoteFrom = string.IsNullOrWhiteSpace(quoteText) ? null : quoteFrom,
            QuoteText = string.IsNullOrWhiteSpace(quoteText) ? null : quoteText
        };

        if (isGroup)
        {
            msg.GroupId = peerId;
            msg.GroupName = Sessions.FirstOrDefault(s => s.Key == key)?.Title ?? "";
            msg.ToList = members.Where(u => u != Session.UserId).Distinct().ToList();
        }
        else
        {
            msg.To = peerId;
        }

        msg.From = Session.UserId;
        msg.FromName = Session.Nickname;
        msg.Ts = ChatMessage.Now();
        msg.MsgId = ChatMessage.NewId();

        var record = new MessageRecord
        {
            From = Session.UserId,
            FromName = Session.Nickname,
            Content = content,
            Image = string.IsNullOrWhiteSpace(image) ? "" : image,
            Ts = msg.Ts,
            Type = msg.Type,
            MsgId = msg.MsgId,
            QuoteFrom = string.IsNullOrWhiteSpace(quoteText) ? "" : quoteFrom ?? "",
            QuoteText = string.IsNullOrWhiteSpace(quoteText) ? "" : quoteText!
        };

        Session.Store.AppendMessage(key, record);
        var preview = string.IsNullOrWhiteSpace(image) ? content : "［图片］" + (string.IsNullOrWhiteSpace(content) ? "" : " " + content);
        TouchSession(key, Sessions.FirstOrDefault(s => s.Key == key)?.Title ?? peerId, isGroup, peerId, preview, msg.Ts);

        _ = SendOrWarnAsync(msg);
        return record;
    }

    // ================= 转发 =================

    /// <summary>账号 → 显示名（备注优先，其次记过的昵称），@ 和成员列表都用它。</summary>
    public string DisplayNameOf(string userId)
    {
        var contact = Contacts.FirstOrDefault(c => string.Equals(c.UserId, userId, StringComparison.OrdinalIgnoreCase));
        if (contact is not null) return contact.DisplayName;
        var cached = Session.Store.PeerName(userId);
        return string.IsNullOrWhiteSpace(cached) ? userId : cached;
    }

    /// <summary>转发面板的候选会话：除了当前这个，别的单聊和群都能选。</summary>
    public List<SessionItem> ForwardTargets(string exceptKey) =>
        Sessions.Where(s => s.Key != exceptKey).ToList();

    public bool ForwardMessage(MessageItem item, SessionItem target) =>
        ForwardMessage(new MessageRecord
        {
            Content = item.Content,
            Image = item.Image,
            FileId = item.FileId,
            Revoked = item.Revoked
        }, target);

    /// <summary>把一条已有消息转发到另一个会话。文件卡片暂不支持（路径属于原发送者）。</summary>
    public bool ForwardMessage(MessageRecord record, SessionItem target)
    {
        if (!string.IsNullOrWhiteSpace(record.FileId)) return false;
        if (record.Revoked) return false;
        if (string.IsNullOrWhiteSpace(record.Content) && string.IsNullOrWhiteSpace(record.Image)) return false;

        var image = string.IsNullOrWhiteSpace(record.Image) ? null : record.Image;
        var record2 = SendChatMessage(target.Key, target.IsGroup, target.PeerId, record.Content ?? "", target.Members, image);
        return record2 is not null;
    }

    /// <summary>文件已经在云端了，这里只发一条带路径和密钥的卡片消息。</summary>
    public MessageRecord? SendFileMessage(string key, bool isGroup, string peerId, List<string> members,
        string fileName, long fileSize, string fileId, string fileKey)
    {
        var msg = new ChatMessage
        {
            Type = MsgType.File,
            Content = "",
            FileId = fileId,
            FileName = fileName,
            FileSize = fileSize,
            FileKey = fileKey
        };

        if (isGroup)
        {
            msg.GroupId = peerId;
            msg.GroupName = Sessions.FirstOrDefault(s => s.Key == key)?.Title ?? "";
            msg.ToList = members.Where(u => u != Session.UserId).Distinct().ToList();
        }
        else
        {
            msg.To = peerId;
        }

        msg.From = Session.UserId;
        msg.FromName = Session.Nickname;
        msg.Ts = ChatMessage.Now();
        msg.MsgId = ChatMessage.NewId();

        var record = new MessageRecord
        {
            From = Session.UserId,
            FromName = Session.Nickname,
            Content = "",
            FileId = fileId,
            FileName = fileName,
            FileSize = fileSize,
            FileKey = fileKey,
            Ts = msg.Ts,
            Type = MsgType.File,
            MsgId = msg.MsgId
        };

        Session.Store.AppendMessage(key, record);
        TouchSession(key, Sessions.FirstOrDefault(s => s.Key == key)?.Title ?? peerId, isGroup, peerId,
            "［文件］" + fileName, msg.Ts);

        _ = SendOrWarnAsync(msg);
        return record;
    }

    private async Task SendOrWarnAsync(ChatMessage msg)
    {
        if (!await Session.Ws.SendAsync(msg))
            ShowToast("当前未连接服务器，这条消息只存在本地，没有发出");
    }

    // ================= 界面交互 =================

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        _spaceTimer?.Stop();
        _spaceTimer = null;
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _tray = null;
        }
        Session.Ws.MessageReceived -= OnWsMessage;
        Session.Ws.StateChanged -= OnWsState;
        foreach (var window in _chatWindows.Values.ToList()) window.Close();
        Session.Ws.Stop();
        Session.Main = null;
        base.OnClosed(e);
        if (!LoggingOut) Application.Current.Shutdown();
    }

    private void SetTab(int index)
    {
        _tab = index;
        MessagePage.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        ContactPage.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        SpacePage.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;

        var primary = (Brush)FindResource("PrimaryBrush");
        var sub = (Brush)FindResource("SubTextBrush");
        var transparent = Brushes.Transparent;

        TabMsgText.Foreground = index == 0 ? primary : sub;
        TabMsgText.FontWeight = index == 0 ? FontWeights.SemiBold : FontWeights.Normal;
        TabMsgLine.Background = index == 0 ? primary : transparent;

        TabContactText.Foreground = index == 1 ? primary : sub;
        TabContactText.FontWeight = index == 1 ? FontWeights.SemiBold : FontWeights.Normal;
        TabContactLine.Background = index == 1 ? primary : transparent;

        TabSpaceText.Foreground = index == 2 ? primary : sub;
        TabSpaceText.FontWeight = index == 2 ? FontWeights.SemiBold : FontWeights.Normal;
        TabSpaceLine.Background = index == 2 ? primary : transparent;
    }

    private void Tab_Msg_Click(object sender, RoutedEventArgs e) => SetTab(0);

    private void Tab_Contact_Click(object sender, RoutedEventArgs e) => SetTab(1);

    private void Tab_Space_Click(object sender, RoutedEventArgs e)
    {
        SetTab(2);
        _ = LoadSpaceAsync();
    }

    private void SetSubTab(bool group)
    {
        SubFriend.Foreground = group ? (Brush)FindResource("SubTextBrush") : (Brush)FindResource("PrimaryBrush");
        SubFriend.FontWeight = group ? FontWeights.Normal : FontWeights.SemiBold;
        SubGroup.Foreground = group ? (Brush)FindResource("PrimaryBrush") : (Brush)FindResource("SubTextBrush");
        SubGroup.FontWeight = group ? FontWeights.SemiBold : FontWeights.Normal;

        ContactList.Visibility = group ? Visibility.Collapsed : Visibility.Visible;
        GroupList.Visibility = group ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SubTab_Friend_Click(object sender, RoutedEventArgs e) => SetSubTab(false);

    private void SubTab_Group_Click(object sender, RoutedEventArgs e) => SetSubTab(true);

    private void SessionList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SessionList.SelectedItem is SessionItem s) OpenChat(s);
    }

    private void ContactList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ContactList.SelectedItem is not ContactItem c) return;
        var key = LocalStore.ConversationKey(c.UserId, false);
        var session = EnsureSession(key, c.DisplayName, false, c.UserId, c.Signature, c.Online);
        OpenChat(session);
        _ = RefreshProfileAsync(c.UserId);
    }

    private void GroupList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (GroupList.SelectedItem is not ChatGroup g) return;
        var key = LocalStore.ConversationKey(g.GroupId, true);
        var session = EnsureSession(key, g.Name, true, g.GroupId, "", false);
        OpenChat(session);
    }

    private async Task RefreshProfileAsync(string userId)
    {
        var r = await Session.Api.GetProfileAsync(userId, Session.Token);
        if (!r.Ok || r.Account is null) return;

        var contact = Contacts.FirstOrDefault(c => c.UserId == userId);
        if (contact is null) return;
        if (!string.IsNullOrWhiteSpace(r.Account.Nickname)) contact.Nickname = r.Account.Nickname;
        contact.Signature = r.Account.Signature;
        contact.Online = r.Account.Online;
        contact.Avatar = r.Account.Avatar;

        var record = Session.Store.LoadContacts().FirstOrDefault(c => c.UserId == userId);
        if (record is not null)
        {
            record.Nickname = contact.Nickname;
            record.Signature = contact.Signature;
            record.Avatar = contact.Avatar;
            Session.Store.UpsertContact(record);
        }

        var session = Sessions.FirstOrDefault(s => !s.IsGroup && s.PeerId == userId);
        if (session is not null)
        {
            session.Title = contact.DisplayName;
            session.Online = contact.Online;
            session.Avatar = contact.Avatar;
        }
    }

    private void OpenChat(SessionItem s)
    {
        ClearUnread(s.Key);
        if (_chatWindows.TryGetValue(s.Key, out var existing) && existing.IsVisible)
        {
            existing.Activate();
            return;
        }

        var window = new ChatWindow(s) { Owner = this };
        _chatWindows[s.Key] = window;
        window.Closed += (_, _) => _chatWindows.Remove(s.Key);
        window.Show();
    }

    private void AddFriend_Click(object sender, RoutedEventArgs e) =>
        new AddFriendWindow { Owner = this }.ShowDialog();

    private void CreateGroup_Click(object sender, RoutedEventArgs e)
    {
        var win = new CreateGroupWindow(Contacts) { Owner = this };
        if (win.ShowDialog() != true || win.Result is null) return;

        var group = win.Result;
        Session.Store.UpsertGroup(group);
        Groups.Add(ToGroupVm(group));
        var key = LocalStore.ConversationKey(group.GroupId, true);
        var session = EnsureSession(key, group.Name, true, group.GroupId, "", false);
        session.Members = group.Members.ToList();

        SendMessage(new ChatMessage
        {
            Type = MsgType.GroupInvite,
            GroupId = group.GroupId,
            GroupName = group.Name,
            ToList = group.Members.Where(u => u != Session.UserId).ToList(),
            Content = ""
        });

        SetTab(1);
        SetSubTab(true);
        OpenChat(session);
    }

    /// <summary>群里任何成员都能把好友拉进来：选人 → 发邀请，名单一起带上。</summary>
    public void InviteToGroup(SessionItem? session)
    {
        if (session is null || !session.IsGroup) return;

        var members = session.Members.ToList();
        var candidates = Contacts.Where(c => !members.Contains(c.UserId)).ToList();
        if (candidates.Count == 0)
        {
            ShowToast("你的好友都已经在这个群里了");
            return;
        }

        var window = new Window
        {
            Title = $"邀请好友进「{session.Title}」",
            Width = 320,
            Height = 430,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Background = Brushes.White
        };

        var list = new ListBox
        {
            Margin = new Thickness(12, 12, 12, 0),
            BorderThickness = new Thickness(0),
            SelectionMode = SelectionMode.Multiple,
            DisplayMemberPath = "DisplayName"
        };
        foreach (var c in candidates) list.Items.Add(c);

        var ok = new Button { Content = "发出邀请", Height = 30, Margin = new Thickness(12, 10, 12, 12), IsDefault = true };
        ok.Click += (_, _) =>
        {
            var picked = list.SelectedItems.OfType<ContactItem>().ToList();
            if (picked.Count == 0) { ShowToast("先点几个好友（按住 Ctrl 可多选）"); return; }

            window.Close();
            var roster = members.Concat(picked.Select(p => p.UserId)).Distinct().ToList();
            SendMessage(new ChatMessage
            {
                Type = MsgType.GroupInvite,
                GroupId = session.PeerId,
                GroupName = session.Title,
                Members = roster,
                ToList = picked.Select(p => p.UserId).ToList(),
                Content = ""
            });
            ShowToast($"已向 {picked.Count} 位好友发出进群邀请");
        };

        var dock = new DockPanel();
        DockPanel.SetDock(ok, Dock.Bottom);
        dock.Children.Add(ok);
        dock.Children.Add(list);
        window.Content = dock;
        window.ShowDialog();
    }

    private void OpenSecurity_Click(object sender, RoutedEventArgs e)
    {
        var url = Session.Config.ServerUrl.TrimEnd('/') + "/security";
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"打不开浏览器：{ex.Message}\n请手动访问 {url}", "chattop");
        }
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        new SettingsWindow { Owner = this }.ShowDialog();
        NickText.Text = Session.Nickname;
        RefreshSelfAvatar();
        AvatarText.Text = Session.Nickname.Length > 0 ? Session.Nickname[..1] : "C";
        BroadcastProfile();           // 换了头像/昵称/签名，好友那边立刻同步
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Filter = "chattop 备份包 (*.zip)|*.zip",
            FileName = $"chattop_backup_{DateTime.Now:yyyyMMdd_HHmm}.zip"
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var count = Session.Store.ExportZip(dialog.FileName);
            MessageBox.Show($"已导出 {count} 个文件到：\n{dialog.FileName}", "备份完成",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show("导出失败：" + ex.Message, "chattop");
        }
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;

        var zip = files.FirstOrDefault(f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        if (zip is null)
        {
            MessageBox.Show("请拖入 chattop 导出的 .zip 备份包", "chattop");
            return;
        }
        ImportBackup(zip);
    }

    public void ImportBackup(string path)
    {
        var choice = MessageBox.Show(
            "导入方式：\n\n「是」= 合并（按消息去重后并入，推荐）\n「否」= 覆盖（清空当前记录后恢复）\n「取消」= 不导入",
            "导入备份", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);

        if (choice == MessageBoxResult.Cancel) return;

        try
        {
            var (added, files) = Session.Store.ImportZip(path, choice == MessageBoxResult.No);

            foreach (var window in _chatWindows.Values.ToList()) window.Close();
            _chatWindows.Clear();

            LoadAll();
            ShowToast($"导入完成：{files} 个文件，新增 {added} 条记录");
        }
        catch (Exception ex)
        {
            MessageBox.Show("导入失败：" + ex.Message, "chattop");
        }
    }

    private async Task PushPendingAutoReplyAsync()
    {
        var profile = Session.Store.LoadProfile();
        if (profile is null || !profile.PendingAutoReply) return;
        if (!Session.Ws.Connected) return;

        var r = await Session.Api.PostAsync("/api/account/autoreply", new AutoReplyRequest
        {
            Token = Session.Token,
            Enabled = profile.AutoReplyEnabled,
            Text = profile.AutoReplyText
        });

        if (r.Ok)
        {
            profile.PendingAutoReply = false;
            Session.Store.SaveProfile(profile);
            if (Session.Me is not null)
            {
                Session.Me.AutoReplyEnabled = profile.AutoReplyEnabled;
                Session.Me.AutoReplyText = profile.AutoReplyText;
            }
        }
    }

    public void ShowToast(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        ToastText.Text = text;
        Toast.Visibility = Visibility.Visible;

        _toastTimer?.Stop();
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _toastTimer.Tick += (_, _) =>
        {
            Toast.Visibility = Visibility.Collapsed;
            _toastTimer?.Stop();
        };
        _toastTimer.Start();
    }

    // ================= 资料同步（好友换头像/昵称/签名） =================

    /// <summary>把自己的昵称、签名、头像推给通讯录里的好友。5 分钟内只发一次，断线重连不会刷屏。</summary>
    public void BroadcastProfile()
    {
        if (Session.Me is null || Contacts.Count == 0) return;
        var now = ChatMessage.Now();
        if (now - _lastProfileBroadcast < 5 * 60_000) return;
        _lastProfileBroadcast = now;

        var msg = new ChatMessage
        {
            Type = MsgType.Profile,
            From = Session.UserId,
            FromName = Session.Nickname,
            Signature = Session.Signature,
            Avatar = Session.Me.Avatar,
            ToList = Contacts.Select(c => c.UserId).ToList(),
            Ts = now,
            MsgId = ChatMessage.NewId()
        };
        _ = Session.Ws.SendAsync(msg);
    }

    /// <summary>好友改了资料：更新通讯录、会话标题、开着的聊天窗，以及他发过的动态头像。</summary>
    private void ApplyProfile(ChatMessage m)
    {
        var userId = (m.UserId ?? m.From ?? "").Trim().ToLowerInvariant();
        if (userId.Length == 0 || userId == Session.UserId) return;

        var contact = Contacts.FirstOrDefault(c => c.UserId.Equals(userId, StringComparison.OrdinalIgnoreCase));
        if (contact is null) return;   // 不是好友就不管

        var record = Session.Store.LoadContacts()
                         .FirstOrDefault(c => c.UserId.Equals(userId, StringComparison.OrdinalIgnoreCase))
                     ?? new ContactRecord { UserId = userId };

        var name = (m.FromName ?? "").Trim();
        if (name.Length > 0) { contact.Nickname = name; record.Nickname = name; }
        if (m.Signature is not null) { contact.Signature = m.Signature; record.Signature = m.Signature; }
        if (m.Avatar is not null) { contact.Avatar = m.Avatar; record.Avatar = m.Avatar; }
        Session.Store.UpsertContact(record);

        var session = Sessions.FirstOrDefault(s => !s.IsGroup && s.PeerId.Equals(userId, StringComparison.OrdinalIgnoreCase));
        if (session is not null)
        {
            session.Title = contact.DisplayName;
            session.Avatar = contact.Avatar;
            session.Signature = contact.Signature;
        }

        var key = LocalStore.ConversationKey(userId, false);
        if (_chatWindows.TryGetValue(key, out var window)) window.SetPeerInfo(contact.DisplayName, contact.Signature);

        foreach (var post in _spacePosts.Where(p => p.AuthorId.Equals(userId, StringComparison.OrdinalIgnoreCase)))
        {
            post.AuthorName = contact.DisplayName;
            post.AuthorAvatar = contact.Avatar;
        }
    }

    /// <summary>对方把你删了：这边也去掉联系人和会话，聊天记录留在本机。</summary>
    private void ApplyFriendDelete(ChatMessage m)
    {
        var userId = (m.From ?? "").Trim().ToLowerInvariant();
        if (userId.Length == 0 || userId == Session.UserId) return;

        var contact = Contacts.FirstOrDefault(c => c.UserId.Equals(userId, StringComparison.OrdinalIgnoreCase));
        var name = contact?.DisplayName ?? (string.IsNullOrWhiteSpace(m.FromName) ? userId : m.FromName);
        var key = LocalStore.ConversationKey(userId, false);

        Session.Store.RemoveContact(userId);
        if (contact is not null) Contacts.Remove(contact);
        if (_chatWindows.TryGetValue(key, out var window)) { window.Close(); _chatWindows.Remove(key); }

        var session = Sessions.FirstOrDefault(s => s.Key == key);
        if (session is not null) Sessions.Remove(session);

        UpdateEmptyState();
        ShowToast($"{name} 解除了和你的好友关系");
    }

    /// <summary>群里有人退了：把成员列表里的他划掉。</summary>
    private void ApplyGroupLeave(ChatMessage m)
    {
        var groupId = (m.GroupId ?? "").Trim();
        var user = (m.From ?? "").Trim().ToLowerInvariant();
        if (groupId.Length == 0 || user.Length == 0) return;

        var record = Session.Store.LoadGroups().FirstOrDefault(g => g.GroupId == groupId);
        if (record is null) return;

        record.Members.RemoveAll(u => string.Equals(u, user, StringComparison.OrdinalIgnoreCase));
        Session.Store.UpsertGroup(record);

        var vm = Groups.FirstOrDefault(g => g.GroupId == groupId);
        if (vm is not null) vm.Members = record.Members.ToList();

        var session = Sessions.FirstOrDefault(s => s.IsGroup && s.PeerId == groupId);
        if (session is not null) session.Members = record.Members.ToList();

        ShowToast($"{m.FromName ?? user} 退出了群「{record.Name}」");
    }

    // ================= 右键菜单：删好友 / 删记录 / 退群 =================

    private void SessionList_MouseRightButtonUp(object sender, MouseButtonEventArgs e) =>
        ShowSessionMenu(e, SessionList);

    private void ContactList_MouseRightButtonUp(object sender, MouseButtonEventArgs e) =>
        ShowSessionMenu(e, ContactList);

    private void GroupList_MouseRightButtonUp(object sender, MouseButtonEventArgs e) =>
        ShowSessionMenu(e, GroupList);

    private void ShowSessionMenu(MouseButtonEventArgs e, ListBox list)
    {
        var item = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (item is null) return;
        e.Handled = true;

        var menu = new ContextMenu { PlacementTarget = item };

        switch (item.DataContext)
        {
            case SessionItem s:
            {
                var open = new MenuItem { Header = "打开聊天" };
                open.Click += (_, _) => OpenChat(s);
                menu.Items.Add(open);
                if (s.IsGroup)
                {
                    var leave = new MenuItem { Header = "退出群聊" };
                    leave.Click += (_, _) => _ = LeaveGroupAsync(s);
                    menu.Items.Add(leave);
                }
                var del = new MenuItem { Header = "删除聊天记录" };
                del.Click += (_, _) => _ = DeleteConversationAsync(s);
                menu.Items.Add(del);
                break;
            }
            case ContactItem c:
            {
                var chat = new MenuItem { Header = "发消息" };
                chat.Click += (_, _) => OpenChat(EnsureSession(LocalStore.ConversationKey(c.UserId, false),
                    c.DisplayName, false, c.UserId, c.Signature, c.Online));
                menu.Items.Add(chat);

                var card = new MenuItem { Header = "查看资料" };
                card.Click += (_, _) => ShowProfileCard(c);
                menu.Items.Add(card);

                var remark = new MenuItem { Header = "修改备注" };
                remark.Click += (_, _) => EditRemark(c);
                menu.Items.Add(remark);

                var mute = new MenuItem { Header = c.Muted ? "取消免打扰" : "消息免打扰", IsCheckable = true, IsChecked = c.Muted };
                mute.Click += (_, _) => ToggleMute(c);
                menu.Items.Add(mute);

                var block = new MenuItem { Header = c.Blocked ? "移出黑名单" : "加入黑名单" };
                block.Click += (_, _) => ToggleBlock(c);
                menu.Items.Add(block);

                var del = new MenuItem { Header = "删除聊天记录" };
                del.Click += (_, _) =>
                {
                    var session = Sessions.FirstOrDefault(x => x.Key == LocalStore.ConversationKey(c.UserId, false));
                    if (session is not null) _ = DeleteConversationAsync(session);
                };
                menu.Items.Add(del);

                menu.Items.Add(new Separator());
                var remove = new MenuItem { Header = "删除好友" };
                remove.Click += (_, _) => _ = DeleteFriendAsync(c);
                menu.Items.Add(remove);
                break;
            }
            case ChatGroup g:
            {
                var chat = new MenuItem { Header = "打开群聊" };
                chat.Click += (_, _) => OpenChat(EnsureSession(LocalStore.ConversationKey(g.GroupId, true),
                    g.Name, true, g.GroupId, "", false));
                menu.Items.Add(chat);

                var invite = new MenuItem { Header = "邀请好友进群" };
                invite.Click += (_, _) => InviteToGroup(Sessions.FirstOrDefault(x => x.Key == LocalStore.ConversationKey(g.GroupId, true))
                    ?? EnsureSession(LocalStore.ConversationKey(g.GroupId, true), g.Name, true, g.GroupId, "", false));
                menu.Items.Add(invite);

                var leave = new MenuItem { Header = "退出群聊" };
                leave.Click += (_, _) =>
                {
                    var session = Sessions.FirstOrDefault(x => x.Key == LocalStore.ConversationKey(g.GroupId, true));
                    if (session is not null) _ = LeaveGroupAsync(session);
                };
                menu.Items.Add(leave);

                var del = new MenuItem { Header = "删除聊天记录" };
                del.Click += (_, _) =>
                {
                    var session = Sessions.FirstOrDefault(x => x.Key == LocalStore.ConversationKey(g.GroupId, true));
                    if (session is not null) _ = DeleteConversationAsync(session);
                };
                menu.Items.Add(del);
                break;
            }
            default:
                return;
        }

        menu.IsOpen = true;
    }

    // ================= 资料卡 / 备注 / 免打扰 =================

    private void ShowProfileCard(ContactItem c) =>
        new ProfileCardWindow(c.UserId, c.DisplayName, c.Signature, c.Online, false, c.Avatar)
        {
            Owner = this
        }.Show();

    private void EditRemark(ContactItem c)
    {
        var value = PromptText("修改备注", $"给「{c.Nickname}」起个你自己的名字（留空则显示原昵称）", c.Remark);
        if (value is null) return;

        c.Remark = value.Trim();
        SaveContact(c);
        var session = Sessions.FirstOrDefault(s => s.Key == LocalStore.ConversationKey(c.UserId, false));
        if (session is not null) session.Title = c.DisplayName;
    }

    private void ToggleMute(ContactItem c)
    {
        c.Muted = !c.Muted;
        SaveContact(c);
        var session = Sessions.FirstOrDefault(s => s.Key == LocalStore.ConversationKey(c.UserId, false));
        if (session is not null)
        {
            session.Muted = c.Muted;
            if (c.Muted) session.UnreadCount = 0;
        }
        UpdateTabDot();
        ShowToast(c.Muted ? $"已把「{c.DisplayName}」设为免打扰" : $"已取消「{c.DisplayName}」的免打扰");
    }

    private void ToggleBlock(ContactItem c)
    {
        c.Blocked = !c.Blocked;
        SaveContact(c);
        var session = Sessions.FirstOrDefault(s => s.Key == LocalStore.ConversationKey(c.UserId, false));
        if (session is not null && c.Blocked)
        {
            session.UnreadCount = 0;
            UpdateTabDot();
        }
        ShowToast(c.Blocked ? $"已把「{c.DisplayName}」拉黑，他发的消息不再显示" : $"已把「{c.DisplayName}」移出黑名单");
    }

    private void SaveContact(ContactItem c) => Session.Store.UpsertContact(new ContactRecord
    {
        UserId = c.UserId,
        Nickname = c.Nickname,
        Remark = c.Remark,
        Signature = c.Signature,
        Avatar = c.Avatar,
        Muted = c.Muted,
        Blocked = c.Blocked
    });

    /// <summary>一个最小可用的单行输入框。取消返回 null。</summary>
    private string? PromptText(string title, string label, string value)
    {
        var window = new Window
        {
            Title = title,
            Width = 360,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ResizeMode = ResizeMode.NoResize,
            Background = Brushes.White
        };
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.FromRgb(0x66, 0x72, 0x7F)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        });
        var box = new TextBox
        {
            Text = value,
            Height = 32,
            Padding = new Thickness(8, 6, 8, 6),
            MaxLength = 20,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        panel.Children.Add(box);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };
        var ok = new Button { Content = "保存", Width = 74, Height = 30, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancel = new Button { Content = "取消", Width = 74, Height = 30, IsCancel = true };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        window.Content = panel;

        ok.Click += (_, _) => { window.DialogResult = true; window.Close(); };
        box.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };

        return window.ShowDialog() == true ? box.Text : null;
    }

    private async Task DeleteFriendAsync(ContactItem contact)
    {
        var answer = MessageBox.Show(
            $"删除好友「{contact.DisplayName}」（{contact.UserId}）？\n\n" +
            "他那边的好友列表也会去掉你；本机的聊天记录会保留，需要的话可以再单独删。",
            "删除好友", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        var sent = await Session.Ws.SendAsync(new ChatMessage
        {
            Type = MsgType.FriendDelete,
            To = contact.UserId,
            From = Session.UserId,
            FromName = Session.Nickname,
            Ts = ChatMessage.Now(),
            MsgId = ChatMessage.NewId()
        });

        var key = LocalStore.ConversationKey(contact.UserId, false);
        Session.Store.RemoveContact(contact.UserId);
        Contacts.Remove(contact);
        if (_chatWindows.TryGetValue(key, out var window)) { window.Close(); _chatWindows.Remove(key); }

        var session = Sessions.FirstOrDefault(s => s.Key == key);
        if (session is not null) Sessions.Remove(session);
        UpdateEmptyState();

        ShowToast(sent ? $"已删除好友 {contact.DisplayName}" : "本地已删除，但没连上服务器：他那边暂时不会收到通知");
    }

    private Task DeleteConversationAsync(SessionItem session)
    {
        var who = session.IsGroup ? $"群「{session.Title}」" : session.Title;
        var answer = MessageBox.Show(
            $"删除和{who}的聊天记录？\n\n只删这台电脑上的记录，对方那边不受影响；删掉就找不回来了（导出过备份的除外）。",
            "删除聊天记录", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return Task.CompletedTask;

        if (_chatWindows.TryGetValue(session.Key, out var window)) { window.Close(); _chatWindows.Remove(session.Key); }

        var deleted = Session.Store.DeleteConversation(session.Key);
        _ = Session.Sync.DeleteAsync(session.Key);
        Sessions.Remove(session);
        UpdateEmptyState();
        ShowToast(deleted ? "聊天记录已删除" : "这个会话本来就是空的");
        return Task.CompletedTask;
    }

    private async Task LeaveGroupAsync(SessionItem session)
    {
        var group = Groups.FirstOrDefault(g => g.GroupId == session.PeerId);
        var members = (group?.Members ?? session.Members).Where(u => u != Session.UserId).Distinct().ToList();

        var answer = MessageBox.Show(
            $"退出群「{session.Title}」？\n\n本机的群和聊天记录会一起删掉，群里其他人会看到你退出了。",
            "退出群聊", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        if (members.Count > 0)
        {
            await Session.Ws.SendAsync(new ChatMessage
            {
                Type = MsgType.GroupLeave,
                GroupId = session.PeerId,
                GroupName = session.Title,
                ToList = members,
                From = Session.UserId,
                FromName = Session.Nickname,
                Ts = ChatMessage.Now(),
                MsgId = ChatMessage.NewId()
            });
        }

        Session.Store.RemoveGroup(session.PeerId);
        if (group is not null) Groups.Remove(group);
        Session.Store.DeleteConversation(session.Key);
        _ = Session.Sync.DeleteAsync(session.Key);
        if (_chatWindows.TryGetValue(session.Key, out var window)) { window.Close(); _chatWindows.Remove(session.Key); }

        Sessions.Remove(session);
        UpdateEmptyState();
        ShowToast("已退出群聊");
    }

    // ================= 好友分享 =================

    private async Task LoadSpaceAsync(bool force = false)
    {
        if (_spaceLoading || (_spaceLoaded && !force)) return;

        _spaceLoading = true;
        SpaceLoading.Visibility = Visibility.Visible;
        try
        {
            var r = await Session.Api.GetAsync(
                $"/api/space/feed?token={Uri.EscapeDataString(Session.Token)}&limit=40");
            if (!r.Ok)
            {
                ShowToast(r.Message);
                return;
            }

            _spacePosts.Clear();
            foreach (var dto in r.Posts ?? new List<SpacePostDto>())
                _spacePosts.Add(ToPostVm(dto));

            _spaceLoaded = true;
            UpdateSpaceEmpty();
        }
        finally
        {
            _spaceLoading = false;
            SpaceLoading.Visibility = Visibility.Collapsed;
        }
    }

    private SpacePostItem ToPostVm(SpacePostDto dto)
    {
        var vm = new SpacePostItem
        {
            Id = dto.Id,
            AuthorId = dto.AuthorId,
            AuthorName = dto.AuthorName,
            Text = dto.Text,
            Ts = dto.Ts,
            Audience = dto.Audience.ToList(),
            Likes = dto.Likes.ToList(),
            ImageData = dto.Images.ToList()
        };

        // 通讯录里的昵称和头像优先：好友改了名字/头像，动态上的也一起变
        var contact = Contacts.FirstOrDefault(c => c.UserId.Equals(dto.AuthorId, StringComparison.OrdinalIgnoreCase));
        if (contact is not null)
        {
            vm.AuthorName = contact.DisplayName;
            vm.AuthorAvatar = contact.Avatar;
        }
        else if (string.Equals(dto.AuthorId, Session.UserId, StringComparison.OrdinalIgnoreCase))
        {
            vm.AuthorName = Session.Nickname;
            vm.AuthorAvatar = Session.Me?.Avatar ?? "";
        }

        foreach (var c in dto.Comments)
            vm.Comments.Add(new SpaceCommentItem { UserId = c.UserId, Name = c.Name, Text = c.Text, Ts = c.Ts });

        return vm;
    }

    private static void ApplyPostUpdate(SpacePostItem vm, SpacePostDto dto)
    {
        vm.Likes = dto.Likes.ToList();
        vm.Comments.Clear();
        foreach (var c in dto.Comments)
            vm.Comments.Add(new SpaceCommentItem { UserId = c.UserId, Name = c.Name, Text = c.Text, Ts = c.Ts });
        vm.RefreshReactions();
    }

    /// <summary>手动刷新按钮：点了就强制重拉一次，顺手把按钮文字变成反馈。</summary>
    private async void SpaceRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (_spaceLoading) return;
        if (sender is Button button) { button.IsEnabled = false; button.Content = "刷新中…"; }
        try
        {
            await RefreshSpaceAsync();
            ShowToast("好友分享已刷新");
        }
        finally
        {
            if (sender is Button b) { b.IsEnabled = true; b.Content = "刷新"; }
        }
    }

    /// <summary>定时自动刷新：只更新已有动态的赞/评论、插入新动态、去掉已删除的，不整页重刷。</summary>
    private async Task RefreshSpaceAsync()
    {
        _spaceLoading = true;
        try
        {
            var r = await Session.Api.GetAsync(
                $"/api/space/feed?token={Uri.EscapeDataString(Session.Token)}&limit=40");
            if (!r.Ok) return;   // 静默失败，下个 30 秒再试

            var incoming = r.Posts ?? new List<SpacePostDto>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var hasNew = false;

            foreach (var dto in incoming)
            {
                seen.Add(dto.Id);
                var existing = _spacePosts.FirstOrDefault(p => string.Equals(p.Id, dto.Id, StringComparison.OrdinalIgnoreCase));
                if (existing is not null)
                {
                    ApplyPostUpdate(existing, dto);
                }
                else
                {
                    _spacePosts.Add(ToPostVm(dto));
                    hasNew = true;
                }
            }

            // 服务端已经没有的动态（被作者删了），本地也拿掉
            for (var i = _spacePosts.Count - 1; i >= 0; i--)
            {
                if (!seen.Contains(_spacePosts[i].Id)) _spacePosts.RemoveAt(i);
            }

            if (hasNew)
            {
                var ordered = _spacePosts.OrderByDescending(p => p.Ts).ToList();
                _spacePosts.Clear();
                foreach (var p in ordered) _spacePosts.Add(p);
            }

            _spaceLoaded = true;
            UpdateSpaceEmpty();
        }
        catch
        {
            // 网络抖动不打扰用户
        }
        finally
        {
            _spaceLoading = false;
        }
    }

    private void UpdateSpaceEmpty() =>
        SpaceEmpty.Visibility = _spacePosts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void UpdateSpaceImageHint()
    {
        SpaceImageHint.Text = $"配图 {_spaceImages.Count}/4";
        SpaceImageHint.Foreground = _spaceImages.Count == 0
            ? (Brush)FindResource("SubTextBrush")
            : (Brush)FindResource("PrimaryBrush");
    }

    private void SpacePickImages_Click(object sender, RoutedEventArgs e)
    {
        if (_spaceImages.Count >= 4) { ShowToast("最多 4 张图"); return; }

        var dialog = new OpenFileDialog
        {
            Title = "选择配图（可多选）",
            Filter = "图片|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp",
            Multiselect = true
        };
        if (dialog.ShowDialog(this) != true) return;

        foreach (var file in dialog.FileNames)
        {
            if (_spaceImages.Count >= 4) { ShowToast("最多 4 张图"); break; }
            var base64 = ChatImage.FromFile(file, out var error);
            if (base64 is null) { ShowToast(error ?? "这张图处理失败"); continue; }
            _spaceImages.Add(base64);
        }
        UpdateSpaceImageHint();
    }

    private async void SpacePublish_Click(object sender, RoutedEventArgs e)
    {
        var text = SpaceText.Text.Trim();
        if (text.Length == 0 && _spaceImages.Count == 0) { ShowToast("写点什么，或者加张图"); return; }

        SpacePublishButton.IsEnabled = false;
        try
        {
            var r = await Session.Api.PostAsync("/api/space/post", new SpacePostRequest
            {
                Token = Session.Token,
                Text = text,
                Images = _spaceImages.ToList(),
                Audience = Contacts.Select(c => c.UserId).ToList()
            });

            if (!r.Ok) { ShowToast(r.Message); return; }

            SpaceText.Clear();
            _spaceImages.Clear();
            UpdateSpaceImageHint();

            if (r.Post is not null)
            {
                _spacePosts.Insert(0, ToPostVm(r.Post));
                _spaceLoaded = true;
                UpdateSpaceEmpty();
            }
            ShowToast("已发布到好友分享");
        }
        finally
        {
            SpacePublishButton.IsEnabled = true;
        }
    }

    private async void SpaceLike_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SpacePostItem post) return;

        var r = await Session.Api.PostAsync("/api/space/like", new SpaceIdRequest
        {
            Token = Session.Token,
            PostId = post.Id
        });
        if (!r.Ok) { ShowToast(r.Message); return; }
        if (r.Post is not null) ApplyPostUpdate(post, r.Post);
    }

    private async void SpaceComment_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SpacePostItem post) return;
        var host = FindAncestor<ContentPresenter>(sender as DependencyObject);
        var box = host is null ? null : FindChild<TextBox>(host, "CmtBox");
        await SubmitCommentAsync(post, box);
    }

    private async void SpaceComment_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is not SpacePostItem post) return;
        await SubmitCommentAsync(post, sender as TextBox);
    }

    private async Task SubmitCommentAsync(SpacePostItem post, TextBox? box)
    {
        var text = (box?.Text ?? "").Trim();
        if (text.Length == 0) { ShowToast("评论不能为空"); return; }

        var r = await Session.Api.PostAsync("/api/space/comment", new SpaceCommentRequest
        {
            Token = Session.Token,
            PostId = post.Id,
            Text = text
        });
        if (!r.Ok) { ShowToast(r.Message); return; }

        if (box is not null) box.Clear();
        if (r.Post is not null) ApplyPostUpdate(post, r.Post);
    }

    private async void SpaceDelete_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SpacePostItem post) return;
        if (MessageBox.Show("删除这条动态？好友那边也会一起消失。", "删除动态",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        var r = await Session.Api.PostAsync("/api/space/delete", new SpaceIdRequest
        {
            Token = Session.Token,
            PostId = post.Id
        });
        if (!r.Ok) { ShowToast(r.Message); return; }

        _spacePosts.Remove(post);
        UpdateSpaceEmpty();
    }

    // ================= 视觉树小工具 =================

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node is not null)
        {
            if (node is T hit) return hit;
            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        return null;
    }

    private static T? FindChild<T>(DependencyObject? parent, string name) where T : FrameworkElement
    {
        if (parent is null) return null;
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T hit && hit.Name == name) return hit;
            var deeper = FindChild<T>(child, name);
            if (deeper is not null) return deeper;
        }
        return null;
    }
}
