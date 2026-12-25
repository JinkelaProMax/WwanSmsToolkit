namespace WwanSmsToolkit.Models;

public enum AppThemePreference
{
    System,
    Light,
    Dark
}

public enum WindowBackdropPreference
{
    Mica,
    MicaAlt,
    Acrylic,
    None
}

public class AppSettings
{
    // 常规
    public string Language { get; set; } = "zh-CN"; // zh-CN / en-US
    public bool AutoStartWithWindows { get; set; } = true; // 开机默认启动设定
    public bool StartMinimizedToTray { get; set; } = false;
    public bool HideWhenMinimized { get; set; } = true;
    public bool HideWhenClosing { get; set; } = true;
    public bool AlwaysOnTop { get; set; } = false;
    public bool ConfirmBeforeExit { get; set; } = false;
    public bool LargeButtons { get; set; } = false;
    public bool LargeText { get; set; } = false;
    public bool LargeRows { get; set; } = false;

    // 外观与现代化特效
    public AppThemePreference Theme { get; set; } = AppThemePreference.System;
    public WindowBackdropPreference Backdrop { get; set; } = WindowBackdropPreference.Mica;
    public string CustomIconPath { get; set; } = string.Empty;
    public string CustomBackgroundPath { get; set; } = string.Empty;
    public double BackgroundOpacity { get; set; } = 0.28;
    public double BackgroundBlurRadius { get; set; } = 8.0;

    // 短信
    public bool RequestDeliveryReport { get; set; } = false;
    public bool SaveSentMessages { get; set; } = true;
    public bool ConfirmBeforeSend { get; set; } = false;
    public bool EnableReceivePollingTimer { get; set; } = false;
    public int ReceivePollingIntervalSeconds { get; set; } = 30;
    public bool DeleteFromSimAfterRead { get; set; } = false;

    // 通知
    public bool EnableToastNotification { get; set; } = true;
    public bool EnableBalloonNotification { get; set; } = true;
    public bool NotifyOnDataClassChange { get; set; } = false;

    // 网络与 USSD
    public bool ShowSignalStrength { get; set; } = true;
    public bool UssdBigEndian { get; set; } = true;
    public bool ShowUssdVirtualKeyboard { get; set; } = true;

    // 通讯录与导出
    public bool EnableContacts { get; set; } = true;
    public string CsvDelimiter { get; set; } = ",";
    public bool EnableDebugLog { get; set; } = false;
    public bool RuntimeVerified { get; set; } = false;

    // 5G CPE 高级扩展模块解锁状态（需两项探针测试均通过）
    public bool ProbeCapabilityPassed { get; set; } = false;
    public bool ProbeQmiHandshakePassed { get; set; } = false;
    public bool IsCpeConsoleUnlocked => ProbeCapabilityPassed && ProbeQmiHandshakePassed;

    // 短信自动转发（Webhook）
    public bool EnableSmsForwarding { get; set; } = false;
    public string SmsForwardWebhookUrl { get; set; } = string.Empty;
    public string SmsForwardKeywordFilter { get; set; } = string.Empty;

    // 已禁用的扩展模块 ID 列表（为空表示全部已注册模块默认加载）
    public List<string> DisabledModuleIds { get; set; } = new();

    public bool IsModuleEnabled(string moduleId)
        => DisabledModuleIds == null || !DisabledModuleIds.Contains(moduleId, StringComparer.OrdinalIgnoreCase);

    public AppSettings Clone()
    {
        var copy = (AppSettings)MemberwiseClone();
        copy.DisabledModuleIds = DisabledModuleIds != null ? new List<string>(DisabledModuleIds) : new List<string>();
        return copy;
    }
}
