using System.Windows;
using WwanSmsToolkit.Interop;
using WwanSmsToolkit.Models;

namespace WwanSmsToolkit.Views;

public partial class ContactWindow : Window
{
    private readonly App _app;
    private readonly ContactItem _contact;

    public ContactWindow(App app, ContactItem? existing)
    {
        _app = app;
        _contact = existing ?? new ContactItem();
        InitializeComponent();
        WindowBackdropHelper.ApplyThemeAndBackdrop(this, _app.Settings.Theme, _app.Settings.Backdrop);

        DisplayNameBox.Text = _contact.DisplayName;
        PhoneBox.Text = _contact.PhoneNumber;
        FirstNameBox.Text = _contact.FirstName;
        MiddleNameBox.Text = _contact.MiddleName;
        FamilyNameBox.Text = _contact.FamilyName;
        GroupBox.Text = _contact.Group;
        NotesBox.Text = _contact.Notes;
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(DisplayNameBox.Text) || string.IsNullOrWhiteSpace(PhoneBox.Text))
        {
            MessageBox.Show("显示名称和号码不能为空。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _contact.DisplayName = DisplayNameBox.Text.Trim();
        _contact.PhoneNumber = PhoneBox.Text.Trim();
        _contact.FirstName = FirstNameBox.Text.Trim();
        _contact.MiddleName = MiddleNameBox.Text.Trim();
        _contact.FamilyName = FamilyNameBox.Text.Trim();
        _contact.Group = string.IsNullOrWhiteSpace(GroupBox.Text) ? "默认" : GroupBox.Text.Trim();
        _contact.Notes = NotesBox.Text.Trim();

        _app.DataStore.UpsertContact(_contact);
        DialogResult = true;
    }
}
