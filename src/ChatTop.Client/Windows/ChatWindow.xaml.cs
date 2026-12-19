using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ChatTop.Client.Models;
using ChatTop.Client.Services;

namespace ChatTop.Client.Windows;

public partial class ChatWindow : Window
{
    private readonly SessionItem _session;
    private readonly ObservableCollection<MessageItem> _messages = new();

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
        };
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
        Ts = record.Ts,
        IsMine = record.From == Session.UserId,
        IsAuto = record.IsAuto
    };

    public void AppendRecord(MessageRecord record)
    {
        _messages.Add(ToItem(record));
        EmptyHint.Visibility = Visibility.Collapsed;
        ScrollToEnd();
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

    public void SetOnline(bool online)
    {
        _session.Online = online;
        OnlineDot.Visibility = _session.IsGroup || !online ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Input_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            e.Handled = true;
            Send();
        }
    }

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
