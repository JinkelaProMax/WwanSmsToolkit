using System.Text.RegularExpressions;
using WwanSmsToolkit.Interop;
using WwanSmsToolkit.Models;

namespace WwanSmsToolkit.Services;

public class NotificationService
{
    private static readonly Regex VerificationCodeRegex = new(
        @"(?:验证码|校验码|动态码|确认码|code|OTP)[^\d]{0,12}(\d{4,8})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly TrayIconHelper _tray;
    private readonly SettingsService _settings;

    public NotificationService(TrayIconHelper tray, SettingsService settings)
    {
        _tray = tray;
        _settings = settings;
    }

    public void NotifyNewSms(SmsMessageItem sms)
    {
        if (!_settings.Current.EnableToastNotification && !_settings.Current.EnableBalloonNotification)
            return;

        string title = $"新短信 - {sms.DisplaySender}";
        string preview = sms.PreviewBody.Length > 120 ? sms.PreviewBody[..120] + "..." : sms.PreviewBody;
        _tray.ShowBalloon(title, preview);
    }

    public void NotifyInfo(string title, string message)
    {
        if (!_settings.Current.EnableToastNotification && !_settings.Current.EnableBalloonNotification)
            return;
        _tray.ShowBalloon(title, message);
    }

    public static string? TryExtractVerificationCode(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        var m = VerificationCodeRegex.Match(body);
        return m.Success ? m.Groups[1].Value : null;
    }
}
