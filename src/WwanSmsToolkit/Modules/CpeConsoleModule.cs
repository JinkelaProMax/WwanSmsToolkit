using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using WwanSmsToolkit.Extensibility;
using WwanSmsToolkit.Interop;
using WwanSmsToolkit.Models;

namespace WwanSmsToolkit.Modules;

/// <summary>
/// 5G CPE 高级控制台扩展模块（实现 IWwanFeatureModule）。
/// 需通过“能力探针 + QMI 握手探针”双重校验后方可解锁，提供 5G 实时射频监控、制式/频段锁定、QoS/QCI 诊断与短信自动转发。
/// </summary>
public class CpeConsoleModule : IWwanFeatureModule
{
    public const string ModuleId = "cpe-5g-console";

    private IWwanHostContext _host = null!;
    private QmiClient _qmi = null!;
    private CpeConsoleView? _view;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    public string Id => ModuleId;
    public string DisplayName => Services.LocalizationService.T("Nav_CpeConsole", "5G CPE 控制台");
    public string Description => Services.LocalizationService.L(
        "高通 QMI 5G 射频仪表盘、锁频段/制式、QoS/QCI 与短信自动转发",
        "Qualcomm QMI 5G RF dashboard, RAT/Band lock, GNSS Skyplot, QoS/QCI & SMS Webhook forwarding");
    public string IconGlyph => "\uE958"; // Cellular / Antenna
    public int Order => 10;
    public string Version => "1.0.0";
    public bool IsAutoRefreshActive => _view != null && _view.IsAutoRefreshActivelyPolling;

    public void Initialize(IWwanHostContext hostContext)
    {
        _host = hostContext;
        _qmi = new QmiClient(hostContext.WwanService, hostContext.LogService, hostContext.DataDirectory);

        // 挂接新短信事件用于自动转发
        _host.WwanService.NewSmsReceived += OnNewSmsReceived;
    }

    public UIElement CreateView()
    {
        _view ??= new CpeConsoleView(_host, _qmi);
        return _view;
    }

    public void OnActivated()
    {
        _view?.RefreshUnlockStateAndData();
    }

    public void OnSystemResumed()
    {
        _qmi?.ResetSessionCache();
    }

    /// <summary>
    /// 锁屏/休眠唤醒后的轻量健康探测：先尝试直接用现有 QMI 会话刷新一次，
    /// 如果会话依然存活就无需暴力销毁重建 COM 通道；同时同步更新 CPE 控制台界面。
    /// </summary>
    public async Task<bool> ProbeAndRefreshAfterWakeAsync()
    {
        if (!_host.Settings.IsCpeConsoleUnlocked || !_host.WwanService.Status.IsConnected)
            return false;

        var snap = await _qmi.QueryFullSnapshotAsync();
        bool alive = snap != null && (snap.HasNr || snap.HasLte || (!string.IsNullOrEmpty(snap.Apn) && snap.Apn != "-"));
        if (alive && snap != null)
        {
            if (snap.HasNr || snap.HasLte)
                _host.WwanService.ApplyQmiSnapshotToStatus(snap);

            if (_view != null)
                await _view.Dispatcher.InvokeAsync(() => _view.RefreshAfterWake());
        }
        return alive;
    }

    public void TriggerViewRefreshAfterWake()
    {
        if (_view != null)
            _ = _view.Dispatcher.InvokeAsync(() => _view.RefreshAfterWake());
    }

    public async Task RefreshBottomBarFromQmiAsync()
    {
        if (!_host.Settings.IsCpeConsoleUnlocked || !_host.WwanService.Status.IsConnected)
            return;

        var snap = await _qmi.QueryFullSnapshotAsync();
        if (snap != null && (snap.HasNr || snap.HasLte))
            _host.WwanService.ApplyQmiSnapshotToStatus(snap);
    }

    private async void OnNewSmsReceived(SmsMessageItem sms)
    {
        var s = _host.Settings;
        if (!s.IsModuleEnabled(Id) || !s.EnableSmsForwarding || string.IsNullOrWhiteSpace(s.SmsForwardWebhookUrl))
            return;

        if (!string.IsNullOrWhiteSpace(s.SmsForwardKeywordFilter))
        {
            var keywords = s.SmsForwardKeywordFilter.Split(new[] { ',', '，', ';', '；' }, StringSplitOptions.RemoveEmptyEntries);
            if (keywords.Length > 0 && !keywords.Any(k => sms.Body.Contains(k.Trim(), StringComparison.OrdinalIgnoreCase)))
                return;
        }

        await ForwardSmsAsync(s.SmsForwardWebhookUrl.Trim(), sms.DisplaySender, sms.Body, sms.DisplayTime);
    }

    public async Task<(bool Ok, string Message)> ForwardSmsAsync(string webhookUrl, string sender, string body, string time)
    {
        try
        {
            string text = $"[WWAN 新短信]\n发件人: {sender}\n时间: {time}\n内容: {body}";
            var payload = new
            {
                msg_type = "text",
                msgtype = "text",
                title = $"新短信 - {sender}",
                body = body,
                sender = sender,
                time = time,
                text = new { content = text },
                content = new { text = text }
            };
            using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync(webhookUrl, content).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                _host.LogService.Info($"[短信转发] 转发成功 ({(int)resp.StatusCode}) -> {sender}");
                return (true, $"转发成功 (HTTP {(int)resp.StatusCode})");
            }
            string err = $"HTTP {(int)resp.StatusCode}";
            _host.LogService.Warn($"[短信转发] 转发失败: {err}");
            return (false, err);
        }
        catch (Exception ex)
        {
            _host.LogService.Error($"[短信转发] 转发异常: {ex.Message}");
            return (false, ex.Message);
        }
    }

    public void Shutdown()
    {
        _view?.StopAutoRefresh();
        try { _qmi?.ReleaseAllClientIdsAsync().Wait(1500); } catch { }
    }
}
