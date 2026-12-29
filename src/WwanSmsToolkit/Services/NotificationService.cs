using System.Text.RegularExpressions;
using WwanSmsToolkit.Interop;
using WwanSmsToolkit.Models;

namespace WwanSmsToolkit.Services;

public class NotificationService
{
    private static readonly Regex VerificationCodeAfterKeywordRegex = new(
        @"(?:验证码|校验码|动态码|随机码|确认码|安全码|动态密码|一次性密码|口令|短信码|交易码|授权码|激活码|登录码|verification\s*code|security\s*code|passcode|pin\s*code|one[\-\s]?time\s*code|auth\s*code|code|OTP)[^\dA-Za-z]{0,12}(\d{4,8})(?!\d)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex VerificationCodeBeforeKeywordRegex = new(
        @"(?<!\d)(\d{4,8})[^\d]{0,16}(?:验证码|校验码|动态码|随机码|确认码|安全码|动态密码|一次性密码|口令|短信码|交易码|授权码|激活码|登录码|短信验证码|verification\s*code|security\s*code|passcode|OTP|code)",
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

        var m1 = VerificationCodeAfterKeywordRegex.Match(body);
        if (m1.Success) return m1.Groups[1].Value;

        var m2 = VerificationCodeBeforeKeywordRegex.Match(body);
        if (m2.Success) return m2.Groups[1].Value;

        return null;
    }
}
