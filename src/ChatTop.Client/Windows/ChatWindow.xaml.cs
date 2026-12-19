using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ChatTop.Client.Models;
using ChatTop.Client.Services;
using ChatTop.Shared;

namespace ChatTop.Client.Windows;

public partial class ChatWindow : Window
{
    private readonly SessionItem _session;
    private readonly ObservableCollection<MessageItem> _messages = new();
    private long _lastReadSentTs;

    // ---- 引用回复 / 多选 ----
    private string _quoteFrom = "";
    private string _quoteText = "";
    private Popup? _emojiPopup;
    private bool _selectMode;

    public ChatWindow(SessionItem session)
    {
        InitializeComponent();
        _session = session;

        PeerName.Text = session.Title;
        PeerSub.Text = session.IsGroup ? $"{session.Members.Count} 人" : session.Signature;
        OnlineDot.Visibility = session.IsGroup || !session.Online ? Visibility.Collapsed : Visibility.Visible;

        MessageHost.ItemsSource = _messages;
        AtButton.Visibility = session.IsGroup ? Visibility.Visible : Visibility.Collapsed;
        InviteButton.Visibility = session.IsGroup ? Visibility.Visible : Visibility.Collapsed;
        LoadHistory();

        Loaded += (_, _) =>
        {
            ScrollToEnd();
            InputBox.Focus();
            SendReadIfNeeded();
        };
        Activated += (_, _) => SendReadIfNeeded();
    }

    private void LoadHistory()
    {
        foreach (var record in Session.Store.LoadMessages(_session.Key))
            _messages.Add(ToItem(record));

        EmptyHint.Visibility = _messages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private MessageItem ToItem(MessageRecord record) => new()
    {
        From = record.From,
        FromName = string.IsNullOrWhiteSpace(record.FromName)
            ? (Session.Main?.DisplayNameOf(record.From) ?? record.From)
            : record.FromName,
        ShowName = _session.IsGroup,
        Content = record.Content,
        MsgId = record.MsgId ?? "",
        Image = record.Image ?? "",
        FileId = record.FileId ?? "",
        FileName = record.FileName ?? "",
        FileSize = record.FileSize,
        FileKey = record.FileKey ?? "",
        Ts = record.Ts,
        IsMine = record.From == Session.UserId,
        IsAuto = record.IsAuto,
        Revoked = record.Revoked,
        Read = record.Read,
        QuoteFrom = record.QuoteFrom ?? "",
        QuoteText = record.QuoteText ?? ""
    };

    public void AppendRecord(MessageRecord record)
    {
        var item = ToItem(record);
        item.Selectable = _selectMode;
        _messages.Add(item);
        EmptyHint.Visibility = Visibility.Collapsed;
        ScrollToEnd();
        if (!record.IsAuto) SendReadIfNeeded();
    }

    private void ScrollToEnd() =>
        Dispatcher.BeginInvoke(new Action(() => Scroll.ScrollToEnd()), DispatcherPriority.Background);

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void PeerName_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2) return;
        e.Handled = true;
        new ProfileCardWindow(_session.PeerId, _session.Title, _session.Signature, _session.Online, _session.IsGroup, _session.Avatar)
        {
            Owner = this
        }.ShowDialog();
    }

    /// <summary>好友改了昵称/签名：窗口标题和副标题跟着变。</summary>
    public void SetPeerInfo(string title, string signature)
    {
        _session.Title = title;
        _session.Signature = signature;
        PeerName.Text = title;
        PeerSub.Text = _session.IsGroup ? $"{_session.Members.Count} 人" : signature;
    }

    public void SetOnline(bool online)
    {
        _session.Online = online;
        OnlineDot.Visibility = _session.IsGroup || !online ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Input_KeyDown(object sender, KeyEventArgs e)
    {
        // Ctrl+V：剪贴板里是图就直接发图，是文字就走默认粘贴
        if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (TryPasteImage()) { e.Handled = true; return; }
        }

        if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            e.Handled = true;
            Send();
        }
    }

    private void Image_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择要发送的图片",
            Filter = "图片|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp"
        };
        if (dialog.ShowDialog(this) != true) return;

        var base64 = ChatImage.FromFile(dialog.FileName, out var error);
        if (base64 is null) { Warn(error ?? "这张图处理失败"); return; }
        SendImage(base64);
    }

    /// <summary>剪贴板里是位图（截图、复制的图）就当场压缩发出去，返回是否处理了这次粘贴。</summary>
    private bool TryPasteImage()
    {
        try
        {
            if (!Clipboard.ContainsImage()) return false;
            var bmp = Clipboard.GetImage();
            if (bmp is null) return false;

            var base64 = ChatImage.FromBitmapSource(bmp, out var error);
            if (base64 is null) { Warn(error ?? "这张图处理失败"); return true; }
            SendImage(base64);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void SendImage(string base64)
    {
        var caption = InputBox.Text.Trim();
        var record = Session.Main?.SendChatMessage(_session.Key, _session.IsGroup, _session.PeerId, caption, _session.Members,
            base64, _quoteFrom, _quoteText);
        if (record is null) return;

        _messages.Add(ToItem(record));
        EmptyHint.Visibility = Visibility.Collapsed;
        InputBox.Clear();
        ClearReply();
        ScrollToEnd();
        InputBox.Focus();
    }

    /// <summary>选一个文件：本地加密 → 签名直传 Supabase → 只在聊天里发一条“文件卡片”。</summary>
    private async void File_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "选择要发送的文件" };
        if (dialog.ShowDialog(this) != true) return;

        var (cipherPath, keyBlob, error) = await FileTransfer.EncryptAsync(dialog.FileName);
        if (cipherPath is null) { Warn(error ?? "这个文件处理失败"); return; }

        try
        {
            var size = new FileInfo(dialog.FileName).Length;
            var (ticket, ticketError) = await FileTransfer.RequestTicketAsync(Session.Config.ServerUrl, Session.Token, size);
            if (ticket is null) { Warn(ticketError ?? "服务端拒绝了这次上传"); return; }

            var uploadError = await FileTransfer.UploadAsync(ticket.UploadUrl, cipherPath);
            if (uploadError is not null) { Warn(uploadError); return; }

            var record = Session.Main?.SendFileMessage(_session.Key, _session.IsGroup, _session.PeerId, _session.Members,
                Path.GetFileName(dialog.FileName), size, ticket.Path, keyBlob);
            if (record is null) { Warn("本地记录没写上"); return; }

            _messages.Add(ToItem(record));
            EmptyHint.Visibility = Visibility.Collapsed;
            ScrollToEnd();
        }
        finally
        {
            try { File.Delete(cipherPath); } catch { }
        }
    }

    /// <summary>点文件卡片：要下载地址 → 下载密文 → 本地解密 → 另存为。</summary>
    private async void File_Download(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not MessageItem item) return;
        if (string.IsNullOrWhiteSpace(item.FileId)) return;
        e.Handled = true;

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = item.FileName,
            Filter = "所有文件|*.*"
        };
        if (dialog.ShowDialog(this) != true) return;

        var (url, error) = await FileTransfer.RequestDownloadUrlAsync(Session.Config.ServerUrl, Session.Token, item.FileId);
        if (url is null) { Warn(error ?? "拿不到下载地址"); return; }

        var (cipherPath, downloadError) = await FileTransfer.DownloadAsync(url);
        if (cipherPath is null) { Warn(downloadError ?? "下载失败"); return; }

        try
        {
            var (plainPath, decryptError) = await FileTransfer.DecryptAsync(cipherPath, item.FileKey);
            if (plainPath is null) { Warn(decryptError ?? "解密失败"); return; }

            try
            {
                File.Move(plainPath, dialog.FileName, true);
                Warn("已保存到：\n" + dialog.FileName);
            }
            catch (Exception ex)
            {
                Warn("保存失败：" + ex.Message);
            }
        }
        finally
        {
            try { File.Delete(cipherPath); } catch { }
        }
    }

    // ================= 撤回 / 删除 / 已读 =================

    private void Bubble_RightClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not MessageItem item) return;
        e.Handled = true;

        var menu = new ContextMenu { PlacementTarget = (UIElement)sender };

        if (item.IsMine && !item.Revoked && !item.IsAuto && !string.IsNullOrEmpty(item.MsgId) && RecallLeft(item))
        {
            var recall = new MenuItem { Header = "撤回" };
            recall.Click += (_, _) => _ = RecallAsync(item);
            menu.Items.Add(recall);
        }

        var delete = new MenuItem { Header = "删除" };
        delete.Click += (_, _) => DeleteLocal(item);
        menu.Items.Add(delete);

        menu.Items.Add(new Separator());

        var quote = new MenuItem { Header = "引用" };
        quote.Click += (_, _) => Quote(item);
        menu.Items.Add(quote);

        var forward = new MenuItem { Header = "转发" };
        forward.Click += (_, _) => Forward(item);
        menu.Items.Add(forward);

        var select = new MenuItem { Header = _selectMode ? "退出多选" : "多选" };
        select.Click += (_, _) =>
        {
            EnterSelectMode(!_selectMode);
            if (_selectMode) item.Selected = true;
            UpdateSelectText();
        };
        menu.Items.Add(select);

        menu.IsOpen = true;
    }

    private static bool RecallLeft(MessageItem item) =>
        DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - item.Ts <= 120_000;

    private async Task RecallAsync(MessageItem item)
    {
        if (!RecallLeft(item)) { Warn("超过 2 分钟，撤不回了"); return; }

        var msg = new ChatMessage
        {
            Type = MsgType.Recall,
            TargetMsgId = item.MsgId,
            From = Session.UserId,
            FromName = Session.Nickname,
            Ts = ChatMessage.Now(),
            MsgId = ChatMessage.NewId()
        };

        if (_session.IsGroup)
        {
            msg.GroupId = _session.PeerId;
            msg.ToList = _session.Members.Where(u => u != Session.UserId).Distinct().ToList();
        }
        else
        {
            msg.To = _session.PeerId;
        }

        if (!await Session.Ws.SendAsync(msg))
        {
            Warn("没连上服务器，撤回没发出去");
            return;
        }

        Session.Store.SetRevoked(_session.Key, item.MsgId);
        item.Revoked = true;
        Session.Main?.RefreshConversation(_session.Key);
    }

    private void DeleteLocal(MessageItem item)
    {
        Session.Store.DeleteMessage(_session.Key, item.MsgId);
        _messages.Remove(item);
        EmptyHint.Visibility = _messages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Session.Main?.RefreshConversation(_session.Key);
    }

    /// <summary>收到对方的撤回帧：只认撤回自己那条，别人的消息别想借这个接口删掉。</summary>
    public void ApplyRecall(string targetMsgId, string fromUserId)
    {
        var item = _messages.FirstOrDefault(m => m.MsgId == targetMsgId);
        if (item is null) return;
        if (!string.Equals(item.From, fromUserId, StringComparison.OrdinalIgnoreCase)) return;
        item.Revoked = true;
    }

    /// <summary>收到对方的已读回执：把这条时间线之前自己发的都标已读。</summary>
    public void ApplyRead(long readTs)
    {
        foreach (var item in _messages)
        {
            if (item.IsMine && !item.Read && item.Ts <= readTs) item.Read = true;
        }
    }

    /// <summary>把「我读到这里了」告诉对方。群里不做已读，人多了没意义还费流量。</summary>
    private void SendReadIfNeeded()
    {
        if (_session.IsGroup || _session.PeerId.Length == 0) return;

        var last = _messages.LastOrDefault(m => !m.IsMine && m.Ts > _lastReadSentTs);
        if (last is null) return;

        _lastReadSentTs = last.Ts;
        _ = Session.Ws.SendAsync(new ChatMessage
        {
            Type = MsgType.Read,
            To = _session.PeerId,
            ReadTs = last.Ts,
            From = Session.UserId,
            FromName = Session.Nickname,
            Ts = ChatMessage.Now(),
            MsgId = ChatMessage.NewId()
        });
    }

    private void Warn(string text) => MessageBox.Show(this, text, "chattop", MessageBoxButton.OK, MessageBoxImage.Information);

    private void Send_Click(object sender, RoutedEventArgs e) => Send();

    private void Send()
    {
        var content = InputBox.Text.Trim();
        if (content.Length == 0) return;

        var record = Session.Main?.SendChatMessage(_session.Key, _session.IsGroup, _session.PeerId, content, _session.Members,
            null, _quoteFrom, _quoteText);
        if (record is not null) _messages.Add(ToItem(record));

        EmptyHint.Visibility = Visibility.Collapsed;
        InputBox.Clear();
        ClearReply();
        ScrollToEnd();
        InputBox.Focus();
    }

    // ================= 引用 / 转发 / 多选 / 表情 =================

    private void Quote(MessageItem item)
    {
        _quoteFrom = item.IsMine ? Session.Nickname : item.FromName;
        _quoteText = string.IsNullOrWhiteSpace(item.Content) ? "［图片/文件］" : item.Content;
        if (_quoteText.Length > 40) _quoteText = _quoteText[..40] + "…";

        ReplyText.Text = $"引用 {_quoteFrom}：{_quoteText}";
        ReplyBar.Visibility = Visibility.Visible;
        InputBox.Focus();
    }

    private void ClearReply()
    {
        _quoteFrom = "";
        _quoteText = "";
        ReplyBar.Visibility = Visibility.Collapsed;
    }

    private void CancelReply_Click(object sender, RoutedEventArgs e) => ClearReply();

    private static readonly string[] Emojis =
    {
        "😀", "😄", "😁", "😆", "😅", "😂", "🙂", "😉", "😊", "😍", "😘", "😜",
        "🤔", "😐", "😴", "😭", "😡", "👍", "👎", "👌", "🙏", "👏", "💪", "🤝",
        "🎉", "🔥", "💡", "❤️", "💔", "⭐", "☀️", "🌙", "🍚", "🍜", "☕", "🍺"
    };

    private void Emoji_Click(object sender, RoutedEventArgs e)
    {
        if (_emojiPopup is not null && _emojiPopup.IsOpen)
        {
            _emojiPopup.IsOpen = false;
            return;
        }

        if (_emojiPopup is null)
        {
            var grid = new UniformGrid { Columns = 8, Margin = new Thickness(5) };
            foreach (var emoji in Emojis)
            {
                var button = new Button
                {
                    Content = emoji,
                    Width = 30,
                    Height = 30,
                    FontSize = 15,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand
                };
                button.Click += (_, _) =>
                {
                    var at = InputBox.CaretIndex;
                    InputBox.Text = InputBox.Text.Insert(at, emoji);
                    InputBox.CaretIndex = at + emoji.Length;
                    InputBox.Focus();
                };
                grid.Children.Add(button);
            }

            _emojiPopup = new Popup
            {
                Child = new Border
                {
                    Child = grid,
                    Background = Brushes.White,
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0xE3, 0xEA, 0xF2)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9)
                },
                PlacementTarget = (UIElement)sender,
                Placement = PlacementMode.Top,
                StaysOpen = false,
                AllowsTransparency = true
            };
        }
        _emojiPopup.IsOpen = true;
    }

    private void Invite_Click(object sender, RoutedEventArgs e) => Session.Main?.InviteToGroup(_session);

    /// <summary>@{某人}：把「@昵称 」插到光标处。群里才用。</summary>
    private void At_Click(object sender, RoutedEventArgs e)
    {
        var members = _session.Members.Where(u => u != Session.UserId).ToList();
        if (members.Count == 0) { Warn("这个群还没有别的成员"); return; }

        var window = new Window
        {
            Title = "提醒谁",
            Width = 260,
            Height = 340,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Background = Brushes.White
        };

        var list = new ListBox { Margin = new Thickness(12), BorderThickness = new Thickness(0) };
        // 列表里显示昵称，真正插进输入框的是 userId
        var rows = members.Select(u => new KeyValuePair<string, string>(u, Session.Main?.DisplayNameOf(u) ?? u)).ToList();
        foreach (var row in rows) list.Items.Add(row.Value);
        list.SelectedIndex = 0;
        window.Content = list;

        list.MouseDoubleClick += (_, _) => { if (list.SelectedIndex >= 0) InsertMention(rows[list.SelectedIndex].Key); };
        list.KeyDown += (_, ev) =>
        {
            if (ev.Key != Key.Enter) return;
            if (list.SelectedIndex >= 0) InsertMention(rows[list.SelectedIndex].Key);
        };

        window.ShowDialog();
    }

    private void InsertMention(string? userId)
    {
        if (string.IsNullOrWhiteSpace(userId)) return;
        var name = Session.Main?.DisplayNameOf(userId) ?? userId;
        var at = InputBox.CaretIndex;
        InputBox.Text = InputBox.Text.Insert(at, "@" + name + " ");
        InputBox.CaretIndex = at + name.Length + 2;
        InputBox.Focus();

        // 找到开着的那个选择框并关掉
        foreach (Window w in Application.Current.Windows)
            if (ReferenceEquals(w.Owner, this) && w.Title == "提醒谁") { w.Close(); break; }
    }

    private void SelectMode_Click(object sender, RoutedEventArgs e) => EnterSelectMode(!_selectMode);

    private void ExitSelect_Click(object sender, RoutedEventArgs e) => EnterSelectMode(false);

    private void EnterSelectMode(bool on)
    {
        _selectMode = on;
        foreach (var item in _messages)
        {
            item.Selectable = on;
            if (!on) item.Selected = false;
        }
        SelectBar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        ReplyBar.Visibility = !on && _quoteText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateSelectText();
    }

    private void SelectBox_Changed(object sender, RoutedEventArgs e) => UpdateSelectText();

    private void UpdateSelectText() =>
        SelectText.Text = $"已选 {_messages.Count(m => m.Selected)} 条";

    private List<MessageItem> SelectedItems() => _messages.Where(m => m.Selected).ToList();

    private void DeleteSelected_Click(object sender, RoutedEventArgs e)
    {
        var picks = SelectedItems();
        if (picks.Count == 0) { Warn("还没勾选消息"); return; }

        var answer = MessageBox.Show($"删除选中的 {picks.Count} 条消息？只删你本机这一份。",
            "删除消息", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        foreach (var item in picks)
        {
            Session.Store.DeleteMessage(_session.Key, item.MsgId);
            _messages.Remove(item);
        }
        EmptyHint.Visibility = _messages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Session.Main?.RefreshConversation(_session.Key);
        UpdateSelectText();
    }

    private void Forward(MessageItem item) => OpenForwardPicker(new List<MessageItem> { item });

    private void ForwardSelected_Click(object sender, RoutedEventArgs e)
    {
        var picks = SelectedItems();
        if (picks.Count == 0) { Warn("还没勾选消息"); return; }
        OpenForwardPicker(picks);
    }

    /// <summary>转发面板：列出除当前会话外的所有联系人/群，选一个就发过去。</summary>
    private void OpenForwardPicker(List<MessageItem> items)
    {
        var targets = Session.Main?.ForwardTargets(_session.Key) ?? new List<SessionItem>();
        if (targets.Count == 0) { Warn("没有别的会话可以转发"); return; }

        var window = new Window
        {
            Title = "转发到",
            Width = 300,
            Height = 380,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Background = Brushes.White
        };

        var list = new ListBox { Margin = new Thickness(12, 12, 12, 0), BorderThickness = new Thickness(0) };
        foreach (var t in targets) list.Items.Add(t.Title);
        list.SelectedIndex = 0;

        var ok = new Button { Content = $"转发 {items.Count} 条", Height = 30, Margin = new Thickness(12, 10, 12, 12) };
        ok.Click += (_, _) =>
        {
            if (list.SelectedIndex < 0) return;
            var target = targets[list.SelectedIndex];
            var done = 0;
            var skipped = 0;
            foreach (var item in items)
            {
                if (item.Revoked) { skipped++; continue; }
                if (Session.Main?.ForwardMessage(item, target) == true) done++; else skipped++;
            }
            window.Close();
            EnterSelectMode(false);
            Warn(skipped == 0
                ? $"已转发 {done} 条给「{target.Title}」"
                : $"已转发 {done} 条；{skipped} 条不能转发（文件、撤回的消息暂不支持）");
        };

        var dock = new DockPanel();
        DockPanel.SetDock(ok, Dock.Bottom);
        dock.Children.Add(ok);
        dock.Children.Add(list);
        window.Content = dock;

        window.ShowDialog();
    }
}
