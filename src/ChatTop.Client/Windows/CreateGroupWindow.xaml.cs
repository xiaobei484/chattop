using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using ChatTop.Client.Models;
using ChatTop.Client.Services;

namespace ChatTop.Client.Windows;

public partial class CreateGroupWindow : Window
{
    public GroupRecord? Result { get; private set; }

    public CreateGroupWindow(IEnumerable<ContactItem> contacts)
    {
        InitializeComponent();
        Picker.ItemsSource = new ObservableCollection<ContactItem>(contacts);
    }

    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (name.Length == 0) { TipText.Text = "请填写群名"; return; }

        var selected = Picker.SelectedItems.Cast<ContactItem>().Select(c => c.UserId).ToList();
        if (selected.Count == 0) { TipText.Text = "至少选一个好友"; return; }

        var groupId = Guid.NewGuid().ToString("N")[..10];
        var members = new List<string> { Session.UserId };
        members.AddRange(selected);
        members = members.Distinct().ToList();

        Result = new GroupRecord { GroupId = groupId, Name = name, Members = members };
        DialogResult = true;
    }
}
