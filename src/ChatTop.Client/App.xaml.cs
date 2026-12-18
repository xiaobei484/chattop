using System.Windows;
using System.Windows.Threading;
using ChatTop.Client.Services;
using ChatTop.Client.Windows;

namespace ChatTop.Client;

public partial class App : Application
{
    public static AppConfig Config { get; private set; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;

        Config = AppConfig.Load();

        var login = new LoginWindow();
        MainWindow = login;
        login.Show();
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.Message, "chattop 出了点问题", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }

    public static void EnterMain()
    {
        var main = new MainWindow();
        Current.MainWindow = main;
        main.Show();

        foreach (Window w in Current.Windows)
        {
            if (w is LoginWindow or RegisterWindow or ForgotWindow or RecoveryCodesWindow) w.Close();
        }
    }

    public static void BackToLogin()
    {
        Session.End();

        var login = new LoginWindow();
        Current.MainWindow = login;
        login.Show();

        foreach (Window w in Current.Windows)
        {
            if (w is not LoginWindow) w.Close();
        }
    }
}
