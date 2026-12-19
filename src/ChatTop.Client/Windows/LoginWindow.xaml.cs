using System.Windows;
using System.Windows.Input;
using ChatTop.Client.Services;
using ChatTop.Shared;

namespace ChatTop.Client.Windows;

public partial class LoginWindow : Window
{
    private string? _ticket;
    private bool _busy;
    /// <summary>本次手动登录输入的密码，只用来派生备份密钥，用完立刻清空。</summary>
    private string _password = "";

    public LoginWindow()
    {
        InitializeComponent();

        var profile = LocalStore.LoadLatestProfile(Session.Config.DataDir);
        if (profile is not null)
        {
            UserBox.Text = profile.UserId;
            AutoLoginBox.IsChecked = profile.AutoLogin;
        }

        UserBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) Login_Click(this, new RoutedEventArgs()); };
        PwdBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) Login_Click(this, new RoutedEventArgs()); };
        CodeBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) VerifyCode_Click(this, new RoutedEventArgs()); };

        // 服务器空闲 15 分钟就休眠，一打开客户端就先把它叫醒，用户在输密码的时候就准备好了
        Session.Api.WakeStatus += text => Dispatcher.BeginInvoke(new Action(() => Status(text, false)));
        Loaded += async (_, _) => await BootAsync();
    }

    /// <summary>服务端是否已确认可用（唤醒过就不必每次点登录都等）。</summary>
    private bool _serverReady;

    private async Task BootAsync()
    {
        Status("正在连接服务器…", false);
        _serverReady = await Session.Api.EnsureAwakeAsync();
        Status("", false);
        await TryAutoLoginAsync();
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
        var profile = LocalStore.LoadLatestProfile(Session.Config.DataDir);
        if (profile is null || !profile.AutoLogin || string.IsNullOrWhiteSpace(profile.Token)) return;

        Status("正在自动登录…", false);
        var info = await Session.Api.GetInfoAsync(profile.Token);
        if (!info.Ok || info.Account is null)
        {
            Status("");
            return;
        }

        Status("");
        Session.UseUser(info.Account.UserId);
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
        _password = password;

        // 还没确认服务器醒着就先叫一次，省得用户看到一串英文报错
        if (!_serverReady)
        {
            Status("正在唤醒服务器，稍等一下…", false);
            _serverReady = await Session.Api.EnsureAwakeAsync();
            if (!_serverReady) { Status("服务器唤醒超时，稍等一下再点登录", false); return; }
        }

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
        // 先切到这个账号自己的目录，再写资料，否则会写进上一个账号的目录里
        if (r.Account is not null) Session.UseUser(r.Account.UserId);
        Session.Start(r, AutoLoginBox.IsChecked == true);

        // 登录时手上有密码，顺手派生备份密钥；自动登录则用配置里存的那把
        if (_password.Length > 0 && r.Account is not null)
            Session.Sync.UsePassword(_password, r.Account.UserId);
        _password = "";

        OpenMain();
        RestoreCloud();
    }

    /// <summary>进主窗口后静默拉一次云端备份，只补本地缺的消息，不覆盖已有的。</summary>
    private void RestoreCloud()
    {
        if (!Session.Sync.Enabled || !Session.Sync.HasKey) return;
        _ = Task.Run(async () => await Session.Sync.RestoreAsync());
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
            if (win.Result.Account is not null) Session.UseUser(win.Result.Account.UserId);
            Session.Start(win.Result, AutoLoginBox.IsChecked == true);
            if (!string.IsNullOrEmpty(win.Password) && win.Result.Account is not null)
                Session.Sync.UsePassword(win.Password, win.Result.Account.UserId);
            OpenMain();
            RestoreCloud();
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
