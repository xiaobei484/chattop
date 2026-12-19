using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ChatTop.Client.Services;
using ChatTop.Shared;

namespace ChatTop.Client.Windows;

public partial class RegisterWindow : Window
{
    private string? _ticket;
    private bool _busy;
    private int _cooldown;
    private DispatcherTimer? _timer;

    public ApiResult? Result { get; private set; }

    public RegisterWindow()
    {
        InitializeComponent();
    }

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    /// <summary>注册时填的密码，交给登录窗口派生备份密钥，用完即弃。</summary>
    public string? Password { get; private set; }

    private string _signupPassword = "";

    private void Status(string text, bool error = true)
    {
        StatusText.Text = text;
        StatusText.Foreground = error
            ? System.Windows.Media.Brushes.IndianRed
            : System.Windows.Media.Brushes.SeaGreen;
    }

    private void StartCooldown()
    {
        _cooldown = 60;
        _timer?.Stop();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) =>
        {
            _cooldown--;
            SendButton.Content = _cooldown > 0 ? $"重新发送（{_cooldown}s）" : "重新发送验证码";
            if (_cooldown <= 0)
            {
                _timer?.Stop();
                SendButton.IsEnabled = true;
            }
        };
        SendButton.IsEnabled = false;
        SendButton.Content = $"重新发送（{_cooldown}s）";
        _timer.Start();
    }

    private async void SendCode_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;

        var userId = UserBox.Text.Trim();
        var nick = NickBox.Text.Trim();
        var email = EmailBox.Text.Trim();
        var pwd = PwdBox.Password;
        _signupPassword = pwd;
        if (userId.Length == 0) { Status("请填写账号"); return; }
        if (nick.Length == 0) { Status("请填写昵称"); return; }
        if (email.Length == 0) { Status("请填写邮箱"); return; }
        if (pwd.Length < 8) { Status("密码至少 8 位"); return; }

        _busy = true;
        SendButton.IsEnabled = false;
        Status("正在发送验证码…", false);

        var r = await Session.Api.PostAsync("/api/register/start", new RegisterRequest
        {
            UserId = userId,
            Nickname = nick,
            Email = email,
            Password = pwd
        });

        _busy = false;

        if (!r.Ok)
        {
            Status(r.Message);
            SendButton.IsEnabled = true;
            return;
        }

        _ticket = r.TicketId;
        CodePanel.Visibility = Visibility.Visible;
        CodeTip.Text = $"验证码已发送到 {r.MaskedEmail}，10 分钟内有效。";
        Status("请查收邮箱并填写验证码", false);
        CodeBox.Focus();
        StartCooldown();
    }

    private async void Complete_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || string.IsNullOrWhiteSpace(_ticket)) return;
        var code = CodeBox.Text.Trim();
        if (code.Length == 0) { Status("请填写验证码"); return; }

        _busy = true;
        CompleteButton.IsEnabled = false;
        Status("正在验证…", false);

        var r = await Session.Api.PostAsync("/api/register/verify", new VerifyRequest
        {
            TicketId = _ticket,
            Code = code,
            DeviceId = Session.Config.DeviceId,
            DeviceName = Session.Config.DeviceName
        });

        _busy = false;
        CompleteButton.IsEnabled = true;

        if (!r.Ok) { Status(r.Message); return; }

        if (r.RecoveryCodes is { Count: > 0 })
        {
            var win = new RecoveryCodesWindow(r.RecoveryCodes) { Owner = this };
            win.ShowDialog();
        }

        Result = r;
        Password = _signupPassword;
        DialogResult = true;
    }
}
