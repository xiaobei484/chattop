using System.Windows;

namespace ChatTop.Client.Windows;

public partial class RecoveryCodesWindow : Window
{
    private readonly List<string> _codes;

    public RecoveryCodesWindow(List<string> codes)
    {
        InitializeComponent();
        _codes = codes;
        CodesHost.ItemsSource = codes;
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(string.Join(Environment.NewLine, _codes)); }
        catch { MessageBox.Show("复制失败，请手动抄写。", "chattop"); }
    }

    private void Confirm_Changed(object sender, RoutedEventArgs e) =>
        DoneButton.IsEnabled = ConfirmBox.IsChecked == true;

    private void Done_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
