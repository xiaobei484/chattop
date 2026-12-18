using System.Windows;
using System.Windows.Input;
using ChatTop.Client.Services;
using ChatTop.Shared;

namespace ChatTop.Client.Windows;

public partial class ForgotWindow : Window
{
    private string? _ticket;
    private bool _busy;

    public ForgotWindow() => InitializeComponent();

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Status(string text, bool error = true)
    {
        StatusText.Text = text;
        StatusText.Foreground = error
            ? System.Windows.Media.Brushes.IndianRed
            : System.Windows.Media.Brushes.SeaGreen;
    }

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var email = EmailBox.Text.Trim();
        if (email.Length == 0) { Status("请填写注册邮箱"); return; }

        _busy = true;
        SendButton.IsEnabled = false;
        Status("正在发送…", false);

        var r = await Session.Api.PostAsync("/api/password/forgot/start", new ForgotStartRequest { Email = email });

        _busy = false;
        SendButton.IsEnabled = true;

        if (!r.Ok) { Status(r.Message); return; }

        _ticket = r.TicketId;
        ResetPanel.Visibility = Visibility.Visible;
        Status($"验证码已发到 {r.MaskedEmail}", false);
    }

    private async void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || string.IsNullOrWhiteSpace(_ticket)) return;

        var code = CodeBox.Text.Trim();
        var pwd = PwdBox.Password;
        if (code.Length == 0) { Status("请填写验证码"); return; }
        if (pwd.Length < 8) { Status("新密码至少 8 位"); return; }

        _busy = true;
        ResetButton.IsEnabled = false;
        Status("正在重置…", false);

        var r = await Session.Api.PostAsync("/api/password/forgot/verify", new ForgotVerifyRequest
        {
            TicketId = _ticket,
            Code = code,
            NewPassword = pwd
        });

        _busy = false;
        ResetButton.IsEnabled = true;

        if (!r.Ok) { Status(r.Message); return; }

        MessageBox.Show("密码已重置，请用新密码登录。", "chattop", MessageBoxButton.OK, MessageBoxImage.Information);
        Close();
    }
}
