using System.Windows;
using System.Windows.Input;
using ChatTop.Client.Services;
using ChatTop.Shared;

namespace ChatTop.Client.Windows;

public partial class LoginWindow : Window
{
    private string? _ticket;
    private bool _busy;

    public LoginWindow()
    {
        InitializeComponent();

        var profile = Session.Store.LoadProfile();
        if (profile is not null)
        {
            UserBox.Text = profile.UserId;
            AutoLoginBox.IsChecked = profile.AutoLogin;
        }

        UserBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) Login_Click(this, new RoutedEventArgs()); };
        PwdBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) Login_Click(this, new RoutedEventArgs()); };
        CodeBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) VerifyCode_Click(this, new RoutedEventArgs()); };

        Loaded += async (_, _) => await TryAutoLoginAsync();
    }

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (Session.Main is null) Application.Current.Shutdown();
        else Close();
    }

    private void Status(string text, bool error = true)
    {
        StatusText.Text = text;
        StatusText.Foreground = error
            ? System.Windows.Media.Brushes.IndianRed
            : System.Windows.Media.Brushes.SeaGreen;
    }

    private async Task TryAutoLoginAsync()
    {
        var profile = Session.Store.LoadProfile();
        if (profile is null || !profile.AutoLogin || string.IsNullOrWhiteSpace(profile.Token)) return;

        Status("正在自动登录…", false);
        var info = await Session.Api.GetInfoAsync(profile.Token);
        if (!info.Ok || info.Account is null)
        {
            Status("");
            return;
        }

        Status("");
        Session.Start(new ApiResult { Ok = true, Account = info.Account, Token = profile.Token }, true);
        OpenMain();
    }

    private async void Login_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;

        var login = UserBox.Text.Trim();
        var password = PwdBox.Password;
        if (login.Length == 0) { Status("请输入账号或邮箱"); return; }
        if (password.Length == 0) { Status("请输入密码"); return; }

        _busy = true;
        LoginButton.IsEnabled = false;
        Status("正在登录…", false);

        var r = await Session.Api.PostAsync("/api/login", new LoginRequest
        {
            Login = login,
            Password = password,
            DeviceId = Session.Config.DeviceId,
            DeviceName = Session.Config.DeviceName
        });

        _busy = false;
        LoginButton.IsEnabled = true;

        if (!r.Ok) { Status(r.Message); return; }

        if (r.NeedCode)
        {
            _ticket = r.TicketId;
            CodePanel.Visibility = Visibility.Visible;
            CodeTip.Text = $"新设备登录，验证码已发到 {r.MaskedEmail}，10 分钟内有效。";
            Status("请填写邮箱验证码", false);
            CodeBox.Focus();
            return;
        }

        Finish(r);
    }

    private async void VerifyCode_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (string.IsNullOrWhiteSpace(_ticket)) { Status("请先获取验证码"); return; }
        var code = CodeBox.Text.Trim();
        if (code.Length == 0) { Status("请输入验证码"); return; }

        _busy = true;
        Status("正在验证…", false);

        var r = await Session.Api.PostAsync("/api/login/verify", new LoginVerifyRequest
        {
            TicketId = _ticket,
            Code = code,
            DeviceId = Session.Config.DeviceId,
            DeviceName = Session.Config.DeviceName
        });

        _busy = false;

        if (!r.Ok) { Status(r.Message); return; }
        Finish(r);
    }

    private void Finish(ApiResult r)
    {
        Session.Start(r, AutoLoginBox.IsChecked == true);
        OpenMain();
    }

    private void OpenMain()
    {
        var main = new MainWindow();
        Session.Main = main;
        Application.Current.MainWindow = main;
        main.Show();
        Close();
    }

    private void Register_Click(object sender, RoutedEventArgs e)
    {
        var win = new RegisterWindow { Owner = this };
        if (win.ShowDialog() == true && win.Result is not null)
        {
            Session.Start(win.Result, AutoLoginBox.IsChecked == true);
            OpenMain();
        }
    }

    private void Forgot_Click(object sender, RoutedEventArgs e)
    {
        new ForgotWindow { Owner = this }.ShowDialog();
    }

    private void ToggleServer_Click(object sender, RoutedEventArgs e)
    {
        ServerBox.Text = Session.Config.ServerUrl;
        ServerPanel.Visibility = ServerPanel.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private async void SaveServer_Click(object sender, RoutedEventArgs e)
    {
        var url = ServerBox.Text.Trim().TrimEnd('/');
        if (url.Length == 0) { Status("请填写服务器地址"); return; }
        if (!url.StartsWith("http://") && !url.StartsWith("https://"))
            url = "https://" + url;

        Session.Config.ServerUrl = url;
        Session.Config.Save();
        Session.Api.BaseUrl = url;

        var health = await Session.Api.GetAsync("/api/health");
        Status(health.Ok ? "连接正常，配置已保存" : "保存了，但连接不上：" + health.Message, !health.Ok);
        if (health.Ok) ServerPanel.Visibility = Visibility.Collapsed;
    }
}
