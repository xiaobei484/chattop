using System.Windows;
using System.Windows.Input;
using ChatTop.Client.Services;
using ChatTop.Shared;

namespace ChatTop.Client.Windows;

public partial class AddFriendWindow : Window
{
    public AddFriendWindow() => InitializeComponent();

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        var userId = IdBox.Text.Trim().ToLowerInvariant();
        if (userId.Length == 0) { Tip("请填写对方账号", false); return; }
        if (userId == Session.UserId) { Tip("不能加自己为好友", false); return; }

        var msg = new ChatMessage
        {
            Type = MsgType.FriendRequest,
            To = userId,
            From = Session.UserId,
            FromName = Session.Nickname,
            Content = RemarkBox.Text.Trim(),
            Ts = ChatMessage.Now(),
            MsgId = ChatMessage.NewId()
        };

        if (!await Session.Ws.SendAsync(msg))
        {
            Tip("当前未连接服务器，申请没有发出", false);
            return;
        }

        Tip($"申请已发出，等待 {userId} 同意");
    }

    private void Tip(string text, bool ok = true)
    {
        TipText.Text = text;
        TipText.Foreground = ok ? System.Windows.Media.Brushes.SeaGreen : System.Windows.Media.Brushes.IndianRed;
    }
}
