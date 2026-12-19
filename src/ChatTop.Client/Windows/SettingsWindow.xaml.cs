using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using ChatTop.Client.Models;
using ChatTop.Client.Services;
using ChatTop.Shared;
using Microsoft.Win32;

namespace ChatTop.Client.Windows;

public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();

        var me = Session.Me;
        IdText.Text = $"{me?.Nickname}（{me?.UserId}）";
        EmailText.Text = me?.Email ?? "";
        StatusText.Text = $"账号状态：{StatusName(me?.Status)}　·　服务器：{Session.Config.ServerUrl}";
        ShowAvatar(me?.Avatar);
        NickBox.Text = me?.Nickname ?? "";
        SignatureBox.Text = me?.Signature ?? "";
        AutoReplyCheck.IsChecked = me?.AutoReplyEnabled ?? false;
        AutoReplyBox.Text = me?.AutoReplyText ?? "";
        DirText.Text = "数据目录：" + Session.Store.Dir;

        CloudSyncCheck.IsChecked = Session.Sync.Enabled;
        UpdateCloudStatus();
    }

    private void UpdateCloudStatus(string? extra = null)
    {
        var sync = Session.Sync;
        var parts = new List<string>();
        if (!sync.Enabled) parts.Add("已关闭，聊天记录只保存在本机");
        else if (!sync.HasKey) parts.Add("需要重新登录一次（输入密码）才能生成备份密钥");
        else
        {
            parts.Add(sync.LastStatus);
            if (sync.LastSyncAt > 0)
                parts.Add("最近 " + DateTimeOffset.FromUnixTimeMilliseconds(sync.LastSyncAt).ToLocalTime().ToString("HH:mm"));
        }
        if (!string.IsNullOrWhiteSpace(extra)) parts.Insert(0, extra);
        CloudStatusText.Text = string.Join("　·　", parts);
    }

    private void CloudSync_Changed(object sender, RoutedEventArgs e)
    {
        var enabled = CloudSyncCheck.IsChecked == true;
        Session.Sync.SetEnabled(enabled);
        UpdateCloudStatus();

        if (enabled && Session.Sync.HasKey && Session.Sync.LastSyncAt == 0)
            _ = Session.Sync.PushAllAsync();
    }

    private async void CloudPush_Click(object sender, RoutedEventArgs e)
    {
        CloudStatusText.Text = "正在备份…";
        var (count, message) = await Session.Sync.PushAllAsync();
        UpdateCloudStatus(message);
    }

    private async void CloudRestore_Click(object sender, RoutedEventArgs e)
    {
        CloudStatusText.Text = "正在从云端读取…";
        var (restored, skipped, message) = await Session.Sync.RestoreAsync();
        UpdateCloudStatus(message);
    }

    private static string StatusName(string? status) => status switch
    {
        "active" => "正常",
        "frozen" => "已冻结",
        "deleted" => "已注销",
        "pending" => "待激活",
        _ => status ?? "未知"
    };

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Tip(string text, bool ok = true)
    {
        TipText.Text = text;
        TipText.Foreground = ok ? System.Windows.Media.Brushes.SeaGreen : System.Windows.Media.Brushes.IndianRed;
    }

    private void ShowAvatar(string? avatar)
    {
        var photo = AvatarStore.Decode(avatar);
        AvatarBg.Fill = Avatars.For(Session.UserId);
        AvatarInitial.Text = Session.Nickname.Length > 0 ? Session.Nickname[..1] : "C";
        AvatarPhotoBrush.ImageSource = photo;
        AvatarPhoto.Visibility = photo is null ? Visibility.Collapsed : Visibility.Visible;
        AvatarInitial.Visibility = photo is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void PickAvatar_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "图片 (*.jpg;*.jpeg;*.png;*.bmp)|*.jpg;*.jpeg;*.png;*.bmp" };
        if (dialog.ShowDialog() != true) return;

        var base64 = AvatarStore.FromFile(dialog.FileName, out var error);
        if (string.IsNullOrEmpty(base64)) { Tip(error ?? "这张图用不了", false); return; }

        var r = await Session.Api.PostAsync("/api/account/avatar", new AvatarRequest
        {
            Token = Session.Token,
            Avatar = base64
        });
        if (!r.Ok) { Tip(r.Message, false); return; }

        if (Session.Me is not null) Session.Me.Avatar = base64;
        ShowAvatar(base64);
        Tip("头像已更新");
    }

    private async void ClearAvatar_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(Session.Me?.Avatar)) { Tip("现在就是默认头像", false); return; }

        var r = await Session.Api.PostAsync("/api/account/avatar", new AvatarRequest
        {
            Token = Session.Token,
            Avatar = ""
        });
        if (!r.Ok) { Tip(r.Message, false); return; }

        if (Session.Me is not null) Session.Me.Avatar = "";
        ShowAvatar("");
        Tip("已恢复默认头像");
    }

    private async void SaveNickname_Click(object sender, RoutedEventArgs e)
    {
        var nickname = NickBox.Text.Trim();
        if (nickname.Length is < 1 or > 20) { Tip("昵称需为 1~20 个字", false); return; }

        var r = await Session.Api.PostAsync("/api/account/nickname", new NicknameRequest
        {
            Token = Session.Token,
            Nickname = nickname
        });

        if (!r.Ok) { Tip(r.Message, false); return; }

        if (Session.Me is not null) Session.Me.Nickname = nickname;
        var profile = Session.Store.LoadProfile();
        if (profile is not null)
        {
            profile.Nickname = nickname;
            Session.Store.SaveProfile(profile);
        }
        IdText.Text = $"{nickname}（{Session.Me?.UserId}）";
        Tip(r.Message);
    }

    private async void SaveSignature_Click(object sender, RoutedEventArgs e)
    {
        var signature = SignatureBox.Text.Trim();
        var r = await Session.Api.PostAsync("/api/account/signature", new SignatureRequest
        {
            Token = Session.Token,
            Signature = signature
        });

        if (!r.Ok) { Tip(r.Message, false); return; }

        if (Session.Me is not null) Session.Me.Signature = signature;
        var profile = Session.Store.LoadProfile();
        if (profile is not null)
        {
            profile.Signature = signature;
            Session.Store.SaveProfile(profile);
        }
        Tip("签名已更新");
    }

    private async void SaveAutoReply_Click(object sender, RoutedEventArgs e)
    {
        var enabled = AutoReplyCheck.IsChecked == true;
        var text = AutoReplyBox.Text.Trim();

        if (enabled && text.Length == 0) { Tip("开启自动回复需要填写内容", false); return; }

        var r = await Session.Api.PostAsync("/api/account/autoreply", new AutoReplyRequest
        {
            Token = Session.Token,
            Enabled = enabled,
            Text = text
        });

        var profile = Session.Store.LoadProfile() ?? new ProfileData();
        profile.AutoReplyEnabled = enabled;
        profile.AutoReplyText = text;
        profile.PendingAutoReply = !r.Ok;
        Session.Store.SaveProfile(profile);

        if (r.Ok)
        {
            if (Session.Me is not null)
            {
                Session.Me.AutoReplyEnabled = enabled;
                Session.Me.AutoReplyText = text;
            }
            Tip("自动回复已保存到云端账号");
        }
        else
        {
            Tip("暂时连不上服务器，已存本地草稿，连上后会自动提交", false);
        }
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
            Tip($"已导出 {count} 个文件");
        }
        catch (Exception ex)
        {
            Tip("导出失败：" + ex.Message, false);
        }
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "chattop 备份包 (*.zip)|*.zip" };
        if (dialog.ShowDialog() != true) return;

        Close();
        Session.Main?.ImportBackup(dialog.FileName);
    }

    private void Security_Click(object sender, RoutedEventArgs e)
    {
        var url = Session.Config.ServerUrl.TrimEnd('/') + "/security";
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Tip("打不开浏览器：" + ex.Message + "，请手动访问 " + url, false); }
    }

    private void Logout_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("退出后需要重新输入密码登录，本地聊天记录不受影响。确定退出？", "chattop",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        if (Session.Main is not null) Session.Main.LoggingOut = true;

        Session.Logout();
        var login = new LoginWindow();
        Application.Current.MainWindow = login;
        login.Show();

        Close();
        Session.Main?.Close();
    }
}
