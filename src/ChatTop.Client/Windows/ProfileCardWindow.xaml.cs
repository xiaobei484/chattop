using System.Windows;
using System.Windows.Input;
using ChatTop.Client.Models;

namespace ChatTop.Client.Windows;

public partial class ProfileCardWindow : Window
{
    public ProfileCardWindow(string userId, string displayName, string signature, bool online, bool isGroup)
    {
        InitializeComponent();

        NameText.Text = displayName;
        IdText.Text = isGroup ? "群号：" + userId : "账号：" + userId;
        SignatureText.Text = string.IsNullOrWhiteSpace(signature)
            ? (isGroup ? "这个群还没有介绍" : "这个人还没有写签名")
            : signature;

        Avatar.Background = Avatars.For(isGroup ? "group:" + userId : userId);
        InitialText.Text = string.IsNullOrEmpty(displayName) ? "?" : displayName[..1];

        if (isGroup)
        {
            Dot.Visibility = Visibility.Collapsed;
            StateText.Text = "群聊";
        }
        else
        {
            Dot.Fill = online
                ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x3C, 0xC7, 0x7C))
                : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xB9, 0xC3, 0xCC));
            StateText.Text = online ? "在线" : "离线";
        }
    }

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
