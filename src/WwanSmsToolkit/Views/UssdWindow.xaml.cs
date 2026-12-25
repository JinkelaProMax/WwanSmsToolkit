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
        SessionLogBox.Text = Services.LocalizationService.L(
            "提示: 输入 USSD 指令（如 *100#）并点击发送。\r\n当前版本已预留 WinRT UssdSession 接入点。\r\n",
            "Tip: Enter a USSD code (e.g. *100#) and click Send.\r\nWinRT UssdSession hook is reserved in this build.\r\n");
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
            SessionLogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] << {Services.LocalizationService.L("未检测到在线 WWAN 设备。", "No active WWAN modem detected.")}\r\n");
        else
            SessionLogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] << {Services.LocalizationService.L("已记录指令（部分国内 5G/VoLTE 网络已停用 USSD，若无响应属运营商限制）。", "Command logged (many 5G/VoLTE networks disable USSD; no response may be a carrier limitation).")}\r\n");
        SessionLogBox.ScrollToEnd();
    }
}
