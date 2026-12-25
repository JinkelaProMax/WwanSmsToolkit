using System.Windows;
using System.Windows.Controls;
using WwanSmsToolkit.Interop;
using WwanSmsToolkit.Models;

namespace WwanSmsToolkit.Views;

public partial class MessageWindow : Window
{
    private readonly App _app;

    public MessageWindow(App app, string initialPhone = "", string initialBody = "")
    {
        _app = app;
        InitializeComponent();
        WindowBackdropHelper.ApplyThemeAndBackdrop(this, _app.Settings.Theme, _app.Settings.Backdrop);

        foreach (var c in _app.DataStore.Contacts)
            PhoneBox.Items.Add($"{c.DisplayName} <{c.PhoneNumber}>");

        PhoneBox.Text = initialPhone;
        BodyBox.Text = initialBody;
        UpdateCounters();
    }

    private void BodyBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateCounters();

    private void UpdateCounters()
    {
        var (enc, chars, parts) = PduCodec.AnalyzeMessage(BodyBox.Text);
        EncodingText.Text = enc;
        CharCountText.Text = chars.ToString();
        PartsCountText.Text = parts.ToString();
    }

    private string ExtractPhoneNumber()
    {
        string raw = PhoneBox.Text.Trim();
        int lt = raw.LastIndexOf('<');
        int gt = raw.LastIndexOf('>');
        if (lt >= 0 && gt > lt)
            return raw.Substring(lt + 1, gt - lt - 1).Trim();
        return raw;
    }

    private void BtnPickContact_Click(object sender, RoutedEventArgs e)
    {
        PhoneBox.IsDropDownOpen = true;
    }

    private void BtnSaveDraft_Click(object sender, RoutedEventArgs e)
    {
        SaveLocal(SmsFolder.Drafts, "草稿");
        DialogResult = true;
    }

    private void BtnSaveTemplate_Click(object sender, RoutedEventArgs e)
    {
        SaveLocal(SmsFolder.Templates, "模板");
        DialogResult = true;
    }

    private void SaveLocal(SmsFolder folder, string status)
    {
        var (enc, _, parts) = PduCodec.AnalyzeMessage(BodyBox.Text);
        _app.DataStore.AddOrUpdateSms(new SmsMessageItem
        {
            Folder = folder,
            PhoneNumber = ExtractPhoneNumber(),
            Body = BodyBox.Text,
            Timestamp = DateTime.Now,
            Status = status,
            Encoding = enc,
            TotalParts = parts
        });
    }

    private async void BtnSend_Click(object sender, RoutedEventArgs e)
    {
        string phone = ExtractPhoneNumber();
        string body = BodyBox.Text;

        if (string.IsNullOrWhiteSpace(phone))
        {
            MessageBox.Show("请输入收件人号码。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(body))
        {
            MessageBox.Show("请输入短信内容。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_app.Settings.ConfirmBeforeSend &&
            MessageBox.Show($"确定发送短信给 {phone} 吗？", "发送确认", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        SendButton.IsEnabled = false;
        SendButton.Content = "发送中...";

        bool ok = await _app.WwanService.SendSmsAsync(phone, body, _app.Settings.RequestDeliveryReport);

        var (enc, _, parts) = PduCodec.AnalyzeMessage(body);
        if (ok)
        {
            if (_app.Settings.SaveSentMessages)
            {
                _app.DataStore.AddOrUpdateSms(new SmsMessageItem
                {
                    Folder = SmsFolder.Sent,
                    PhoneNumber = phone,
                    Body = body,
                    Timestamp = DateTime.Now,
                    Status = "已发送",
                    Encoding = enc,
                    TotalParts = parts
                });
            }
            DialogResult = true;
        }
        else
        {
            _app.DataStore.AddOrUpdateSms(new SmsMessageItem
            {
                Folder = SmsFolder.Outbox,
                PhoneNumber = phone,
                Body = body,
                Timestamp = DateTime.Now,
                Status = "发送失败",
                Encoding = enc,
                TotalParts = parts
            });
            MessageBox.Show("短信发送失败（请检查 WWAN 设备连接与信号），已保存到发件箱。", "发送失败",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            SendButton.IsEnabled = true;
            SendButton.Content = "发送";
        }
    }
}
