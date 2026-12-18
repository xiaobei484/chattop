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
        SignatureBox.Text = me?.Signature ?? "";
        AutoReplyCheck.IsChecked = me?.AutoReplyEnabled ?? false;
        AutoReplyBox.Text = me?.AutoReplyText ?? "";
        DirText.Text = "数据目录：" + Session.Store.Dir;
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
