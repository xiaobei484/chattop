using System.Windows;
using System.Windows.Threading;
using ChatTop.Client.Services;
using ChatTop.Client.Windows;

namespace ChatTop.Client;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                MessageBox.Show(ex.Message, "chattop 出错了", MessageBoxButton.OK, MessageBoxImage.Error);
        };

        Session.Init();
        new LoginWindow().Show();
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.Message, "chattop 出错了", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
