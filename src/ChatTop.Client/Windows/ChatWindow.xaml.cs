using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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

    public ChatWindow(SessionItem session)
    {
        InitializeComponent();
        _session = session;

        PeerName.Text = session.Title;
        PeerSub.Text = session.IsGroup ? $"{session.Members.Count} 人" : session.Signature;
        OnlineDot.Visibility = session.IsGroup || !session.Online ? Visibility.Collapsed : Visibility.Visible;

        MessageHost.ItemsSource = _messages;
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

    private static MessageItem ToItem(MessageRecord record) => new()
    {
        From = record.From,
        FromName = string.IsNullOrWhiteSpace(record.FromName) ? record.From : record.FromName,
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
        Read = record.Read
    };

    public void AppendRecord(MessageRecord record)
    {
        _messages.Add(ToItem(record));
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
        var record = Session.Main?.SendChatMessage(_session.Key, _session.IsGroup, _session.PeerId, caption, _session.Members, base64);
        if (record is null) return;

        _messages.Add(ToItem(record));
        EmptyHint.Visibility = Visibility.Collapsed;
        InputBox.Clear();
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

        var record = Session.Main?.SendChatMessage(_session.Key, _session.IsGroup, _session.PeerId, content, _session.Members);
        if (record is not null) _messages.Add(ToItem(record));

        EmptyHint.Visibility = Visibility.Collapsed;
        InputBox.Clear();
        ScrollToEnd();
        InputBox.Focus();
    }
}
