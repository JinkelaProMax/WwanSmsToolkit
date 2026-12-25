using System.Windows;
using System.Windows.Controls;
using WwanSmsToolkit.Interop;

namespace WwanSmsToolkit.Views;

public partial class UssdWindow : Window
{
    private readonly App _app;

    public UssdWindow(App app)
    {
        _app = app;
        InitializeComponent();
        WindowBackdropHelper.ApplyThemeAndBackdrop(this, _app.Settings.Theme, _app.Settings.Backdrop);
        KeypadPanel.Visibility = _app.Settings.ShowUssdVirtualKeyboard ? Visibility.Visible : Visibility.Collapsed;
        SessionLogBox.Text = "提示: 输入 USSD 指令（如 *100#）并点击发送。\r\n当前版本已预留 WinRT UssdSession 接入点。\r\n";
    }

    private void Keypad_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn) UssdInputBox.Text += btn.Content?.ToString();
    }

    private void KeypadBackspace_Click(object sender, RoutedEventArgs e)
    {
        if (UssdInputBox.Text.Length > 0)
            UssdInputBox.Text = UssdInputBox.Text[..^1];
    }

    private void KeypadClear_Click(object sender, RoutedEventArgs e) => UssdInputBox.Text = string.Empty;

    private void BtnSendUssd_Click(object sender, RoutedEventArgs e)
    {
        string cmd = UssdInputBox.Text.Trim();
        if (string.IsNullOrEmpty(cmd)) return;
        SessionLogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] >> {cmd}\r\n");
        if (!_app.WwanService.Status.IsConnected)
            SessionLogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] << 未检测到在线 WWAN 设备。\r\n");
        else
            SessionLogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] << 已记录指令（部分国内 5G/VoLTE 网络已停用 USSD，若无响应属运营商限制）。\r\n");
        SessionLogBox.ScrollToEnd();
    }
}
