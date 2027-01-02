using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using WwanSmsToolkit.Extensibility;
using WwanSmsToolkit.Interop;

namespace WwanSmsToolkit.Modules;

public partial class CpeConsoleView : UserControl
{
    private record SignalSample(DateTime Time, int? Rsrp, double? Sinr);

    private const int MaxHandoverLogLines = 200;

    private static readonly SolidColorBrush ChartAxisBrush = FreezeBrush(Color.FromArgb(90, 128, 128, 128));
    private static readonly SolidColorBrush ChartGridBrush = FreezeBrush(Color.FromArgb(40, 128, 128, 128));
    private static readonly SolidColorBrush ChartRsrpBrush = FreezeBrush(Color.FromRgb(0x00, 0x78, 0xD4));
    private static readonly SolidColorBrush ChartSinrBrush = FreezeBrush(Color.FromRgb(0x10, 0x7C, 0x10));
    private static readonly SolidColorBrush ChartCrosshairBrush = FreezeBrush(Color.FromArgb(140, 128, 128, 128));
    private static readonly SolidColorBrush SkyRingStrokeBrush = FreezeBrush(Color.FromArgb(90, 128, 128, 128));
    private static readonly SolidColorBrush SkyRingOuterFillBrush = FreezeBrush(Color.FromArgb(24, 128, 128, 128));
    private static readonly SolidColorBrush SkyRingInnerFillBrush = FreezeBrush(Color.FromArgb(32, 128, 128, 128));
    private static readonly DoubleCollection GridDashArray = FreezeDash(3, 3);
    private static readonly DoubleCollection CrosshairDashArray = FreezeDash(2, 2);
    private static readonly FontFamily ConsolasFont = new("Consolas");
    private static readonly System.Windows.Media.Effects.DropShadowEffect SatBadgeShadow = FreezeShadow();

    private readonly IWwanHostContext _host;
    private readonly QmiClient _qmi;
    private readonly DispatcherTimer _timer = new();

    // 实时波形采样缓冲（最近 60 个点）
    private readonly List<SignalSample> _samples = new();
    private readonly Queue<string> _handoverLines = new(MaxHandoverLogLines);
    private int _hoverIndex = -1;
    private string _lastBandKey = string.Empty;
    private string _lastApn = string.Empty;
    private QmiGnssFix? _lastGnssFix;
    private bool _gnssRunning;
    private bool _isRefreshingRf;

    private static SolidColorBrush FreezeBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static DoubleCollection FreezeDash(params double[] values)
    {
        var dc = new DoubleCollection(values);
        dc.Freeze();
        return dc;
    }

    private static System.Windows.Media.Effects.DropShadowEffect FreezeShadow()
    {
        var eff = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = 4,
            ShadowDepth = 1,
            Opacity = 0.28
        };
        eff.Freeze();
        return eff;
    }

    private bool IsHostWindowActive()
    {
        var win = Window.GetWindow(this);
        return win != null && win.IsVisible && win.WindowState != WindowState.Minimized;
    }

    public bool IsAutoRefreshActivelyPolling =>
        IsVisible &&
        _host.Settings.IsCpeConsoleUnlocked &&
        ChkAutoRefresh.IsChecked == true &&
        !_host.IsSystemPaused &&
        IsHostWindowActive();

    public CpeConsoleView(IWwanHostContext host, QmiClient qmi)
    {
        _host = host;
        _qmi = qmi;
        InitializeComponent();

        _qmi.GnssUpdated += fix => Dispatcher.BeginInvoke(() => UpdateGnssUi(fix));
        Services.LocalizationService.LanguageChanged += () => Dispatcher.BeginInvoke(() =>
        {
            RefreshUnlockStateAndData();
            if (_lastGnssFix != null) UpdateGnssUi(_lastGnssFix);
            else RedrawSkyplot();
        });

        SignalChartCanvas.IsVisibleChanged += (_, _) =>
        {
            if (SignalChartCanvas.IsVisible) RedrawSignalChart();
        };
        SkyplotCanvas.IsVisibleChanged += (_, _) =>
        {
            if (SkyplotCanvas.IsVisible) RedrawSkyplot();
        };

        _timer.Interval = TimeSpan.FromSeconds(5);
        _timer.Tick += async (_, _) =>
        {
            if (IsAutoRefreshActivelyPolling)
                await RefreshRfAsync();
        };

        LoadForwardSettings();
        RefreshUnlockStateAndData();
    }

    public void RefreshUnlockStateAndData()
    {
        var s = _host.Settings;
        TxtProbe1State.Text = (s.ProbeCapabilityPassed ? "✔" : "○") +
            Services.LocalizationService.L(" 探针 1：检测高通 QMI-over-MBIM 服务", " Probe 1: Detect Qualcomm QMI-over-MBIM Service") +
            (s.ProbeCapabilityPassed
                ? Services.LocalizationService.L("（已通过）", " (Passed)")
                : Services.LocalizationService.L("（未通过）", " (Not Passed)"));
        TxtProbe2State.Text = (s.ProbeQmiHandshakePassed ? "✔" : "○") +
            Services.LocalizationService.L(" 探针 2：QMI 5G 通道只读握手测试", " Probe 2: QMI 5G Read-Only Handshake Test") +
            (s.ProbeQmiHandshakePassed
                ? Services.LocalizationService.L("（已通过）", " (Passed)")
                : Services.LocalizationService.L("（未通过）", " (Not Passed)"));

        if (s.IsCpeConsoleUnlocked)
        {
            LockedPanel.Visibility = Visibility.Collapsed;
            UnlockedPanel.Visibility = Visibility.Visible;
            if (ChkAutoRefresh.IsChecked == true) _timer.Start();
            _ = RefreshRfAsync();
            _ = RefreshHardwareHealthAsync();
        }
        else
        {
            LockedPanel.Visibility = Visibility.Visible;
            UnlockedPanel.Visibility = Visibility.Collapsed;
            _timer.Stop();
        }
    }

    public void StopAutoRefresh()
    {
        _timer.Stop();
        if (_gnssRunning)
        {
            _gnssRunning = false;
            _ = _qmi.StopGnssAsync();
        }
    }

    private async void BtnRunProbesNow_Click(object sender, RoutedEventArgs e)
    {
        BtnRunProbesNow.IsEnabled = false;
        TxtProbeHint.Text = Services.LocalizationService.L("正在执行两项只读探针检测...", "Running both read-only probes...");
        try
        {
            var (qmiFound, _) = _host.WwanService.RunCapabilityProbe();
            var (handshakeOk, _) = await _host.WwanService.TestQmiHandshakeAsync();

            var updated = _host.Settings.Clone();
            if (qmiFound) updated.ProbeCapabilityPassed = true;
            if (handshakeOk) updated.ProbeQmiHandshakePassed = true;
            _host.SettingsService.Save(updated);

            RefreshUnlockStateAndData();
            if (!updated.IsCpeConsoleUnlocked)
                TxtProbeHint.Text = Services.LocalizationService.L(
                    "未完全通过检测（当前设备可能未开放高通 QMI 通道或未连接 WWAN 网卡）。",
                    "Probes did not pass (Qualcomm QMI-over-MBIM may be unavailable or no WWAN modem connected).");
        }
        finally
        {
            BtnRunProbesNow.IsEnabled = true;
        }
    }

    public void RefreshAfterWake()
    {
        if (_host.Settings.IsCpeConsoleUnlocked)
        {
            _ = RefreshRfAsync();
            _ = RefreshHardwareHealthAsync();
        }
    }

    private async void BtnRefreshNow_Click(object sender, RoutedEventArgs e)
    {
        await Task.Run(() => _host.WwanService.RefreshDeviceStatus(forceRequeryInterface: true));
        await RefreshRfAsync();
        await RefreshHardwareHealthAsync();
    }

    private void ChkAutoRefresh_Changed(object sender, RoutedEventArgs e)
    {
        if (ChkAutoRefresh.IsChecked == true && _host.Settings.IsCpeConsoleUnlocked)
            _timer.Start();
        else
            _timer.Stop();
    }

    private async Task RefreshRfAsync()
    {
        if (_isRefreshingRf) return;
        _isRefreshingRf = true;
        try
        {
            await RefreshRfCoreAsync();
        }
        finally
        {
            _isRefreshingRf = false;
        }
    }

    private async Task RefreshRfCoreAsync()
    {
        var snap = await _qmi.QueryFullSnapshotAsync();
        if (snap == null) return;

        if (snap.HasNr || snap.HasLte)
            _host.WwanService.ApplyQmiSnapshotToStatus(snap);

        // 若检测到数据承载 APN 发生变化（例如换卡导致 ctnet -> 3GNET），触发轻量级 SIM 换卡检测
        if (!string.IsNullOrEmpty(snap.Apn) && snap.Apn != "-")
        {
            if (!string.IsNullOrEmpty(_lastApn) && !string.Equals(_lastApn, snap.Apn, StringComparison.OrdinalIgnoreCase))
            {
                _ = Task.Run(() => _host.WwanService.CheckForSimSwap());
            }
            _lastApn = snap.Apn;
        }

        var st = _host.WwanService.Status;
        TxtCzImei.Text = st.DeviceId;
        TxtCzOperator.Text = st.ProviderName;
        TxtCzImsi.Text = st.SubscriberId;
        TxtCzIccid.Text = st.SimIccId;
        TxtCzPhone.Text = st.PhoneNumber;

        string pid = st.ProviderId ?? "";
        TxtCzMccMnc.Text = pid.Length >= 5 ? $"MCC {pid[..3]}  /  MNC {pid[3..]}" : pid;

        TxtApnQci.Text = $"{snap.Apn}  |  {(snap.Qci.HasValue ? $"QCI {snap.Qci.Value}" : "QCI -")}";
        bool hasRx = snap.MaxRxMbps.HasValue && snap.MaxRxMbps.Value > 0;
        bool hasTx = snap.MaxTxMbps.HasValue && snap.MaxTxMbps.Value > 0;
        string linkPart = (hasTx && hasRx)
            ? $"↑ {snap.MaxTxMbps!.Value:0} / ↓ {snap.MaxRxMbps!.Value:0} Mbps"
            : (hasRx ? $"↓ {snap.MaxRxMbps!.Value:0} Mbps"
            : (hasTx ? $"↑ {snap.MaxTxMbps!.Value:0} Mbps" : "-"));
        string livePart = (snap.LiveRxMbps.HasValue || snap.LiveTxMbps.HasValue)
            ? $"  ({Services.LocalizationService.L("实时", "Live")} ↓ {snap.LiveRxMbps ?? 0:0.0} / ↑ {snap.LiveTxMbps ?? 0:0.0} Mbps)"
            : string.Empty;
        TxtRates.Text = linkPart == "-" ? "-" : linkPart + livePart;
        TxtIpMtu.Text = $"{snap.IpAddress} / MTU {snap.Mtu?.ToString() ?? "-"}";

        TxtCzDataNet.Text = st.DataClass;
        TxtCzCellType.Text = snap.HasNr ? (snap.HasLte ? "NR5G + LTE" : "NR5G") : (snap.HasLte ? "LTE" : "-");
        TxtCzTac.Text = snap.ServingTac?.ToString() ?? "-";
        TxtCzPci.Text = snap.ServingPci?.ToString() ?? "-";
        TxtCzEci.Text = snap.ServingCellId?.ToString() ?? "-";

        string arfcnText = snap.HasNr && snap.NrArfcn > 0
            ? $"NR {snap.NrArfcn}" + (snap.HasLte && snap.LteEarfcn > 0 ? $"  /  LTE {snap.LteEarfcn}" : "")
            : (snap.HasLte && snap.LteEarfcn > 0 ? $"LTE {snap.LteEarfcn}" : "-");
        TxtCzArfcn.Text = arfcnText;

        double? freqMhz = snap.HasNr && snap.NrArfcn > 0
            ? MbimCellParser.NrArfcnToFreqMhz(snap.NrArfcn)
            : (snap.HasLte && snap.LteEarfcn > 0 ? MbimCellParser.EarfcnToFreqMhz(snap.LteEarfcn) : null);
        TxtCzFreq.Text = freqMhz.HasValue ? $"{freqMhz.Value:0.0} MHz" : "-";

        string mainBand = snap.HasNr
            ? (string.IsNullOrEmpty(snap.NrBandwidth) ? snap.NrBand : $"{snap.NrBand} ({snap.NrBandwidth})")
            : (snap.HasLte ? snap.LteBand : "-");
        TxtCzBand.Text = mainBand;

        TxtNrRsrp.Text = snap.NrRsrpDbm.HasValue ? $"{snap.NrRsrpDbm.Value} dBm" : "-";
        // 若本次 SINR 为 DRX 休眠占位值被过滤(null)，优先显示状态中保留的最近有效值
        double? displayNrSinr = snap.NrSinrDb ?? (snap.HasNr ? st.NrSinrDb : null);
        TxtNrSinr.Text = displayNrSinr.HasValue ? $"{displayNrSinr.Value:0.#} dB" : "-";
        TxtNrRsrq.Text = snap.NrRsrqDb.HasValue ? $"{snap.NrRsrqDb.Value:0.#} dB" : "-";
        TxtLteBand.Text = snap.HasLte ? snap.LteBand : "-";
        TxtLteRsrp.Text = snap.LteRsrpDbm.HasValue
            ? $"{snap.LteRsrpDbm.Value} dBm / {(snap.LteRsrqDb.HasValue ? $"{snap.LteRsrqDb.Value} dB" : "-")}"
            : "-";

        // 更新波形图采样（过滤掉 DRX 占位值，若 RSRP 有效但 SINR 瞬时为 null 则沿用上一有效 SINR）
        int? rsrp = snap.NrRsrpDbm ?? snap.LteRsrpDbm;
        double? sinr = snap.NrSinrDb ?? snap.LteSnrDb;
        if (!sinr.HasValue && rsrp.HasValue && _samples.Count > 0)
            sinr = _samples[^1].Sinr;
        if (rsrp.HasValue || sinr.HasValue)
        {
            _samples.Add(new SignalSample(DateTime.Now, rsrp, sinr));
            if (_samples.Count > 60) _samples.RemoveAt(0);
        }
        RedrawSignalChart();

        // 记录基站/频段切换日志（限制最多保留 200 条，防止长期运行 TextBox 无限膨胀）
        string bandKey = $"{_host.WwanService.Status.DataClass}|{snap.NrBand}|{snap.LteBand}|{snap.ServingPci}";
        if (bandKey != _lastBandKey && (snap.HasNr || snap.HasLte))
        {
            string info = $"[{DateTime.Now:HH:mm:ss}] {_host.WwanService.Status.DataClass} {(string.IsNullOrEmpty(snap.NrBand) ? snap.LteBand : snap.NrBand)}" +
                          (snap.ServingPci.HasValue ? $" PCI={snap.ServingPci}" : "") +
                          (rsrp.HasValue ? $" ({rsrp} dBm)" : "");
            _handoverLines.Enqueue(info);
            while (_handoverLines.Count > MaxHandoverLogLines)
                _handoverLines.Dequeue();
            TxtHandoverLog.Text = string.Join(Environment.NewLine, _handoverLines);
            TxtHandoverLog.ScrollToEnd();
            _lastBandKey = bandKey;
        }
    }

    private const double PadLeft = 38;
    private const double PadRight = 34;
    private const double PadTop = 10;
    private const double PadBottom = 22;

    private void SignalChartCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RedrawSignalChart();

    private void SignalChartCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (_samples.Count == 0) return;
        double w = SignalChartCanvas.ActualWidth;
        double plotW = w - PadLeft - PadRight;
        if (plotW <= 10) return;

        var pos = e.GetPosition(SignalChartCanvas);
        double relX = Math.Clamp((pos.X - PadLeft) / plotW, 0, 1);
        int idx = _samples.Count == 1 ? 0 : (int)Math.Round(relX * (_samples.Count - 1));
        idx = Math.Clamp(idx, 0, _samples.Count - 1);

        _hoverIndex = idx;
        RedrawSignalChart();

        var sample = _samples[idx];
        ChartTipTime.Text = sample.Time.ToString("HH:mm:ss");
        ChartTipRsrp.Text = sample.Rsrp.HasValue ? $"RSRP: {sample.Rsrp.Value} dBm" : "RSRP: -";
        ChartTipSinr.Text = sample.Sinr.HasValue ? $"SINR: {sample.Sinr.Value:0.#} dB" : "SINR: -";
        ChartTooltipBorder.Visibility = Visibility.Visible;

        double snapX = PadLeft + (_samples.Count == 1 ? plotW / 2.0 : idx * (plotW / (_samples.Count - 1)));
        double tipW = ChartTooltipBorder.ActualWidth > 0 ? ChartTooltipBorder.ActualWidth : 120;
        double tipH = ChartTooltipBorder.ActualHeight > 0 ? ChartTooltipBorder.ActualHeight : 54;

        double left = snapX + 12;
        if (left + tipW > w - 4) left = snapX - tipW - 12;
        double top = Math.Clamp(pos.Y - tipH / 2.0, 4, Math.Max(4, SignalChartCanvas.ActualHeight - tipH - 4));
        ChartTooltipBorder.Margin = new Thickness(Math.Max(4, left), top, 0, 0);
    }

    private void SignalChartCanvas_MouseLeave(object sender, MouseEventArgs e)
    {
        _hoverIndex = -1;
        ChartTooltipBorder.Visibility = Visibility.Collapsed;
        RedrawSignalChart();
    }

    private void RedrawSignalChart()
    {
        if (!SignalChartCanvas.IsVisible) return;
        double w = SignalChartCanvas.ActualWidth;
        double h = SignalChartCanvas.ActualHeight;
        double plotW = w - PadLeft - PadRight;
        double plotH = h - PadTop - PadBottom;
        if (plotW < 40 || plotH < 30) return;

        SignalChartCanvas.Children.Clear();

        var axisBrush = ChartAxisBrush;
        var gridBrush = ChartGridBrush;
        var rsrpBrush = ChartRsrpBrush;
        var sinrBrush = ChartSinrBrush;

        // 4 条水平网格线 + 左 Y 轴 (RSRP -60..-120 dBm) + 右 Y 轴 (SINR 30..-10 dB)
        int[] rsrpTicks = { -60, -80, -100, -120 };
        int[] sinrTicks = { 30, 17, 3, -10 };
        for (int i = 0; i < 4; i++)
        {
            double y = PadTop + plotH * i / 3.0;
            SignalChartCanvas.Children.Add(new Line
            {
                X1 = PadLeft, X2 = PadLeft + plotW, Y1 = y, Y2 = y,
                Stroke = i == 3 ? axisBrush : gridBrush,
                StrokeThickness = 1,
                StrokeDashArray = i == 3 ? null : GridDashArray
            });

            var leftLbl = new TextBlock { Text = rsrpTicks[i].ToString(), FontSize = 10, Foreground = rsrpBrush, Opacity = 0.85 };
            Canvas.SetLeft(leftLbl, 2);
            Canvas.SetTop(leftLbl, y - 7);
            SignalChartCanvas.Children.Add(leftLbl);

            var rightLbl = new TextBlock { Text = sinrTicks[i].ToString(), FontSize = 10, Foreground = sinrBrush, Opacity = 0.85 };
            Canvas.SetLeft(rightLbl, PadLeft + plotW + 5);
            Canvas.SetTop(rightLbl, y - 7);
            SignalChartCanvas.Children.Add(rightLbl);
        }

        // 左右纵轴竖线
        SignalChartCanvas.Children.Add(new Line { X1 = PadLeft, X2 = PadLeft, Y1 = PadTop, Y2 = PadTop + plotH, Stroke = axisBrush, StrokeThickness = 1 });
        SignalChartCanvas.Children.Add(new Line { X1 = PadLeft + plotW, X2 = PadLeft + plotW, Y1 = PadTop, Y2 = PadTop + plotH, Stroke = axisBrush, StrokeThickness = 1 });

        if (_samples.Count == 0) return;

        double GetX(int i) => PadLeft + (_samples.Count == 1 ? plotW / 2.0 : i * (plotW / (_samples.Count - 1)));
        double GetRsrpY(int v) => PadTop + plotH * (1.0 - Math.Clamp((v + 120.0) / 60.0, 0, 1));
        double GetSinrY(double v) => PadTop + plotH * (1.0 - Math.Clamp((v + 10.0) / 40.0, 0, 1));

        // 横坐标时间刻度（起点 / 中点 / 最新）
        int[] xIndices = _samples.Count >= 3
            ? new[] { 0, _samples.Count / 2, _samples.Count - 1 }
            : (_samples.Count == 2 ? new[] { 0, 1 } : new[] { 0 });

        foreach (int xi in xIndices)
        {
            double x = GetX(xi);
            var tLbl = new TextBlock { Text = _samples[xi].Time.ToString("HH:mm:ss"), FontSize = 10, Opacity = 0.65, FontFamily = ConsolasFont };
            Canvas.SetLeft(tLbl, Math.Clamp(x - 24, PadLeft, PadLeft + plotW - 48));
            Canvas.SetTop(tLbl, PadTop + plotH + 4);
            SignalChartCanvas.Children.Add(tLbl);
        }

        // 绘制 RSRP 折线
        var rsrpPts = new PointCollection();
        var sinrPts = new PointCollection();
        for (int i = 0; i < _samples.Count; i++)
        {
            double x = GetX(i);
            if (_samples[i].Rsrp.HasValue)
                rsrpPts.Add(new Point(x, GetRsrpY(_samples[i].Rsrp!.Value)));
            if (_samples[i].Sinr.HasValue)
                sinrPts.Add(new Point(x, GetSinrY(_samples[i].Sinr!.Value)));
        }

        if (rsrpPts.Count >= 2)
            SignalChartCanvas.Children.Add(new Polyline { Points = rsrpPts, Stroke = rsrpBrush, StrokeThickness = 2 });
        if (sinrPts.Count >= 2)
            SignalChartCanvas.Children.Add(new Polyline { Points = sinrPts, Stroke = sinrBrush, StrokeThickness = 2 });

        // 鼠标悬停吸附准星与高亮点
        if (_hoverIndex >= 0 && _hoverIndex < _samples.Count)
        {
            double hx = GetX(_hoverIndex);
            SignalChartCanvas.Children.Add(new Line
            {
                X1 = hx, X2 = hx, Y1 = PadTop, Y2 = PadTop + plotH,
                Stroke = ChartCrosshairBrush,
                StrokeThickness = 1,
                StrokeDashArray = CrosshairDashArray
            });

            var s = _samples[_hoverIndex];
            if (s.Rsrp.HasValue)
            {
                var dot = new Ellipse { Width = 7, Height = 7, Fill = rsrpBrush, Stroke = Brushes.White, StrokeThickness = 1.5 };
                Canvas.SetLeft(dot, hx - 3.5);
                Canvas.SetTop(dot, GetRsrpY(s.Rsrp.Value) - 3.5);
                SignalChartCanvas.Children.Add(dot);
            }
            if (s.Sinr.HasValue)
            {
                var dot = new Ellipse { Width = 7, Height = 7, Fill = sinrBrush, Stroke = Brushes.White, StrokeThickness = 1.5 };
                Canvas.SetLeft(dot, hx - 3.5);
                Canvas.SetTop(dot, GetSinrY(s.Sinr.Value) - 3.5);
                SignalChartCanvas.Children.Add(dot);
            }
        }
    }

    // ================= GNSS 卫星定位 =================

    private async void BtnStartGnss_Click(object sender, RoutedEventArgs e)
    {
        BtnStartGnss.IsEnabled = false;
        var (ok, msg) = await _qmi.StartGnssAsync();
        TxtGnssStatus.Text = msg;
        _gnssRunning = ok;
        BtnStartGnss.IsEnabled = !ok;
        BtnStopGnss.IsEnabled = ok;
    }

    private async void BtnStopGnss_Click(object sender, RoutedEventArgs e)
    {
        BtnStopGnss.IsEnabled = false;
        _gnssRunning = false;
        await _qmi.StopGnssAsync();
        BtnStartGnss.IsEnabled = true;
    }

    private void UpdateGnssUi(QmiGnssFix fix)
    {
        _lastGnssFix = fix;
        bool en = Services.LocalizationService.IsEnglish;
        TxtGnssStatus.Text = en ? fix.SessionStatus switch
        {
            "已定位 (3D Fix)" => "3D Fix",
            "搜星中..." => "Searching...",
            "定位超时/信号弱" => "Timeout / Weak Signal",
            "已停止定位" => "Stopped",
            "未启动" => "Idle",
            _ => fix.SessionStatus
        } : fix.SessionStatus;
        TxtGnssSats.Text = en
            ? $"{fix.SatellitesInView} visible / {fix.SatellitesTracked} tracked / {fix.SatellitesUsed} used"
            : $"{fix.SatellitesInView} 颗可见 / {fix.SatellitesTracked} 颗跟踪 / {fix.SatellitesUsed} 颗使用";
        string constText = string.IsNullOrWhiteSpace(fix.Constellations) || fix.Constellations == "-"
            ? (en ? "GPS / BeiDou" : "GPS / 北斗")
            : (en ? fix.Constellations.Replace("北斗", "BeiDou") : fix.Constellations);
        TxtGnssConstellations.Text = constText;
        TxtGnssLon.Text = fix.Longitude.HasValue ? $"{fix.Longitude.Value:F6}" : "-";
        TxtGnssLat.Text = fix.Latitude.HasValue ? $"{fix.Latitude.Value:F6}" : "-";
        TxtGnssAlt.Text = fix.AltitudeMeters.HasValue ? $"{fix.AltitudeMeters.Value:0.#}" : "-";
        TxtGnssHeading.Text = fix.HeadingDeg.HasValue
            ? $"{fix.HeadingDeg.Value:0.##}°"
            : (fix.SpeedMps.HasValue && fix.SpeedMps.Value < 0.05 ? Services.LocalizationService.L("静止 (-)", "Stationary (-)") : "-");
        TxtGnssSpeed.Text = fix.SpeedMps.HasValue ? $"{fix.SpeedMps.Value:0.00} m/s ({fix.SpeedKmh:0.#} km/h)" : "-";
        TxtGnssAcc.Text = fix.AccuracyMeters.HasValue ? $"{fix.AccuracyMeters.Value:0.#}" : "-";
        TxtGnssTime.Text = en ? $"Updated {fix.Timestamp:HH:mm:ss}" : $"更新于 {fix.Timestamp:HH:mm:ss}";
        GnssSatGrid.ItemsSource = fix.Satellites.ToList();
        RedrawSkyplot();
    }

    private void SkyplotCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RedrawSkyplot();

    private void RedrawSkyplot()
    {
        if (!SkyplotCanvas.IsVisible) return;
        double w = SkyplotCanvas.ActualWidth;
        double h = SkyplotCanvas.ActualHeight;
        if (w < 80 || h < 80) return;

        SkyplotCanvas.Children.Clear();

        double cx = w / 2.0;
        double cy = h / 2.0 + 18;
        double maxR = Math.Min(w - 48, h - 72) / 2.0;
        if (maxR < 30) return;

        var ringStroke = SkyRingStrokeBrush;
        var ringFillOuter = SkyRingOuterFillBrush;
        var ringFillInner = SkyRingInnerFillBrush;

        // 三层同心圆（0° / 30° / 60° 高度角）
        double[] radii = { maxR, maxR * 2.0 / 3.0, maxR / 3.0 };
        for (int i = 0; i < radii.Length; i++)
        {
            double r = radii[i];
            var circle = new Ellipse
            {
                Width = r * 2, Height = r * 2,
                Stroke = ringStroke, StrokeThickness = 1,
                Fill = i == 0 ? ringFillOuter : (i == 2 ? ringFillInner : Brushes.Transparent)
            };
            Canvas.SetLeft(circle, cx - r);
            Canvas.SetTop(circle, cy - r);
            SkyplotCanvas.Children.Add(circle);
        }

        // 十字方位线 + N / E / S / W 标注
        SkyplotCanvas.Children.Add(new Line { X1 = cx - maxR, X2 = cx + maxR, Y1 = cy, Y2 = cy, Stroke = ringStroke, StrokeThickness = 0.8 });
        SkyplotCanvas.Children.Add(new Line { X1 = cx, X2 = cx, Y1 = cy - maxR, Y2 = cy + maxR, Stroke = ringStroke, StrokeThickness = 0.8 });

        void AddDir(string t, double x, double y)
        {
            var tb = new TextBlock { Text = t, FontSize = 10, FontWeight = FontWeights.SemiBold, Opacity = 0.65 };
            Canvas.SetLeft(tb, x); Canvas.SetTop(tb, y);
            SkyplotCanvas.Children.Add(tb);
        }
        AddDir("N", cx - 4, cy - maxR - 14);
        AddDir("S", cx - 3, cy + maxR + 1);
        AddDir("W", cx - maxR - 13, cy - 7);
        AddDir("E", cx + maxR + 4, cy - 7);

        var sats = _lastGnssFix?.Satellites ?? new List<QmiSatelliteItem>();

        // 左上角各星座国旗图例与数量
        var grouped = sats.GroupBy(s => s.System).OrderByDescending(g => g.Count()).ToList();
        double ly = 4;
        foreach (var g in grouped)
        {
            var flagImg = new Image
            {
                Source = Helpers.FlagIconHelper.GetFlagForConstellation(g.Key),
                Width = 16,
                Height = 11,
                Stretch = Stretch.Uniform
            };
            Canvas.SetLeft(flagImg, 4);
            Canvas.SetTop(flagImg, ly + 2);
            SkyplotCanvas.Children.Add(flagImg);

            string legendName = Services.LocalizationService.IsEnglish && g.Key == "北斗" ? "BeiDou" : g.Key;
            var lbl = new TextBlock { Text = $"{legendName} {g.Count()}", FontSize = 11, Opacity = 0.85 };
            Canvas.SetLeft(lbl, 24);
            Canvas.SetTop(lbl, ly);
            SkyplotCanvas.Children.Add(lbl);
            ly += 18;
        }

        // 在极坐标雷达图上绘制每颗卫星的国旗图标与 SVID
        foreach (var sat in sats)
        {
            if (sat.ElevationDeg <= 0 && sat.AzimuthDeg <= 0) continue;
            double r = maxR * (1.0 - Math.Clamp(sat.ElevationDeg, 0, 90) / 90.0);
            double rad = (sat.AzimuthDeg - 90.0) * Math.PI / 180.0;
            double sx = cx + r * Math.Cos(rad);
            double sy = cy + r * Math.Sin(rad);

            double fw = sat.UsedInFix ? 16 : 13;
            double fh = sat.UsedInFix ? 11 : 9;

            var badge = new Border
            {
                Width = fw,
                Height = fh,
                CornerRadius = new CornerRadius(1.5),
                Effect = SatBadgeShadow,
                Child = new Image
                {
                    Source = sat.FlagIcon,
                    Width = fw,
                    Height = fh,
                    Stretch = Stretch.Fill
                },
                ToolTip = Services.LocalizationService.IsEnglish
                    ? $"{sat.DisplaySystem} SV#{sat.SvId} | C/N0: {sat.SnrText} | Elev: {sat.ElevationText} | Azim: {sat.AzimuthText}"
                    : $"{sat.System} SV#{sat.SvId} | SNR: {sat.SnrText} | 仰角: {sat.ElevationText} | 方位: {sat.AzimuthText}"
            };
            Canvas.SetLeft(badge, sx - badge.Width / 2.0);
            Canvas.SetTop(badge, sy - badge.Height / 2.0);
            SkyplotCanvas.Children.Add(badge);

            var idLbl = new TextBlock
            {
                Text = sat.SvId.ToString(),
                FontSize = 9,
                FontWeight = FontWeights.SemiBold,
                Opacity = 0.88
            };
            Canvas.SetLeft(idLbl, sx + fw / 2.0 + 2);
            Canvas.SetTop(idLbl, sy - 6);
            SkyplotCanvas.Children.Add(idLbl);
        }
    }

    private void BtnCopyGnss_Click(object sender, RoutedEventArgs e)
    {
        if (_lastGnssFix?.Latitude != null && _lastGnssFix?.Longitude != null)
            Clipboard.SetText($"{_lastGnssFix.Latitude.Value:F6}, {_lastGnssFix.Longitude.Value:F6}");
    }

    private void BtnOpenMap_Click(object sender, RoutedEventArgs e)
    {
        if (_lastGnssFix?.Latitude != null && _lastGnssFix?.Longitude != null)
        {
            string url = $"https://www.openstreetmap.org/?mlat={_lastGnssFix.Latitude.Value:F6}&mlon={_lastGnssFix.Longitude.Value:F6}#map=16/{_lastGnssFix.Latitude.Value:F6}/{_lastGnssFix.Longitude.Value:F6}";
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
    }

    // ================= SIM / eSIM + SAR / 温度 + 语音检测 =================

    private async void BtnRefreshHw_Click(object sender, RoutedEventArgs e) => await RefreshHardwareHealthAsync();

    private async Task RefreshHardwareHealthAsync()
    {
        var hw = await _qmi.QueryHardwareHealthAsync();
        TxtSarState.Text = hw.SarState;
        TxtTxPower.Text = hw.TxPowerDbm.HasValue ? $"{hw.TxPowerDbm.Value:0.0} dBm" : Services.LocalizationService.L("空闲 / 未发射", "Idle / Not Transmitting");
        TxtModemTemps.Text = hw.Temperatures;
        SimSlotsGrid.ItemsSource = hw.Slots;

        // 若 QMI UIM 检测到当前激活卡槽的 ICCID 与初始 SIM 不一致，触发轻量级换卡检测弹窗
        var activeSlot = hw.Slots.FirstOrDefault(x => x.IsActive && !string.IsNullOrWhiteSpace(x.IccId) && x.IccId != "-");
        if (activeSlot != null && !string.Equals(activeSlot.IccId, _host.WwanService.Status.SimIccId, StringComparison.OrdinalIgnoreCase))
        {
            _ = Task.Run(() => _host.WwanService.CheckForSimSwap());
        }
    }

    private async void BtnSwitchSlot1_Click(object sender, RoutedEventArgs e) => await SwitchSlotWithConfirmAsync(1);
    private async void BtnSwitchSlot2_Click(object sender, RoutedEventArgs e) => await SwitchSlotWithConfirmAsync(2);

    private void BtnOpenWinCellular_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:network-cellular") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            TxtSlotHint.Text = $"打开 Windows 手机网络设置失败: {ex.Message}";
        }
    }

    private async Task SwitchSlotWithConfirmAsync(int slot)
    {
        if (MessageBox.Show(
            Services.LocalizationService.L(
                $"确定要切换至卡槽 {slot} 吗？切换过程中移动网络会短暂断开并重新注册。",
                $"Switch to SIM slot {slot}? Cellular connectivity will briefly disconnect and re-register."),
            Services.LocalizationService.L("切换 SIM / eSIM 卡槽", "Switch SIM / eSIM Slot"),
            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        TxtSlotHint.Text = Services.LocalizationService.L($"正在切换至卡槽 {slot}...", $"Switching to slot {slot}...");
        var (_, msg) = await _qmi.SwitchSimSlotAsync(slot);
        TxtSlotHint.Text = msg;
        await Task.Delay(2000);
        await RefreshHardwareHealthAsync();
    }

    private async void BtnProbeFcc_Click(object sender, RoutedEventArgs e)
    {
        TxtFccResult.Text = Services.LocalizationService.L("正在通过 QMI DMS 检测 FCC 锁与匹配 WWAN 硬件特征库...", "Checking FCC lock and matching WWAN hardware profile via QMI DMS...");
        TxtFccResult.Text = await _qmi.ProbeFccLockAndWhitelistAsync();
    }

    private async void BtnProbeCarrierLock_Click(object sender, RoutedEventArgs e)
    {
        TxtCarrierLockResult.Text = Services.LocalizationService.L("正在通过 QMI UIM 检测 SIM 运营商网络锁状态...", "Checking SIM carrier network lock via QMI UIM...");
        TxtCarrierLockResult.Text = await _qmi.ProbeCarrierSimLockAsync();
    }

    private async void BtnProbeVoice_Click(object sender, RoutedEventArgs e)
    {
        TxtVoiceResult.Text = Services.LocalizationService.L("正在检测基带 QMI VOICE (0x09) 语音服务...", "Probing modem QMI VOICE (0x09) service...");
        TxtVoiceResult.Text = await _qmi.ProbeVoiceCapabilityAsync();
    }

    private async void BtnDialCall_Click(object sender, RoutedEventArgs e)
    {
        string num = TxtDialNumber.Text.Trim();
        if (string.IsNullOrEmpty(num))
        {
            TxtVoiceResult.Text = Services.LocalizationService.L("请先输入要拨打的测试号码。", "Please enter a test phone number first.");
            return;
        }
        TxtVoiceResult.Text = Services.LocalizationService.L($"正在向 {num} 发起 QMI 语音拨号...", $"Dialing {num} via QMI VOICE...");
        var (_, msg) = await _qmi.DialVoiceCallAsync(num);
        TxtVoiceResult.Text = msg;
    }

    private async void BtnAnswerCall_Click(object sender, RoutedEventArgs e)
    {
        var (_, msg) = await _qmi.AnswerVoiceCallAsync();
        TxtVoiceResult.Text = msg;
    }

    private async void BtnEndCall_Click(object sender, RoutedEventArgs e)
    {
        var (_, msg) = await _qmi.EndVoiceCallAsync();
        TxtVoiceResult.Text = msg;
    }

    private async void BtnCallState_Click(object sender, RoutedEventArgs e)
    {
        TxtVoiceResult.Text = await _qmi.QueryVoiceCallStateAsync();
    }

    // ================= 制式与频段锁定 =================

    private async void BtnApplyLock_Click(object sender, RoutedEventArgs e)
    {
        var rat = RbRat5G.IsChecked == true ? PreferredRatMode.Nr5GOnly
                : RbRat4G.IsChecked == true ? PreferredRatMode.Lte4GOnly
                : PreferredRatMode.Auto5G4G;

        var nrBands = NrBandsPanel.Children.OfType<CheckBox>()
            .Where(c => c.IsChecked == true && int.TryParse(c.Tag?.ToString(), out _))
            .Select(c => int.Parse(c.Tag.ToString()!)).ToList();

        var lteBands = LteBandsPanel.Children.OfType<CheckBox>()
            .Where(c => c.IsChecked == true && int.TryParse(c.Tag?.ToString(), out _))
            .Select(c => int.Parse(c.Tag.ToString()!)).ToList();

        BtnApplyLock.IsEnabled = false;
        TxtLockStatus.Text = Services.LocalizationService.L("正在向基带下发 QMI 制式/频段偏好...", "Applying QMI RAT/Band selection preference...");
        try
        {
            var (ok, msg) = await _qmi.SetSelectionPreferenceAsync(rat, lteBands, nrBands, resetAllBands: false);
            TxtLockStatus.Text = msg;
            if (ok) await Task.Delay(1500);
            await RefreshRfAsync();
        }
        finally
        {
            BtnApplyLock.IsEnabled = true;
        }
    }

    private async void BtnResetBands_Click(object sender, RoutedEventArgs e)
    {
        RbRatAuto.IsChecked = true;
        foreach (var cb in NrBandsPanel.Children.OfType<CheckBox>()) cb.IsChecked = false;
        foreach (var cb in LteBandsPanel.Children.OfType<CheckBox>()) cb.IsChecked = false;

        BtnResetBands.IsEnabled = false;
        TxtLockStatus.Text = Services.LocalizationService.L("正在恢复全频段默认配置...", "Resetting all bands to hardware defaults...");
        try
        {
            var (_, msg) = await _qmi.SetSelectionPreferenceAsync(PreferredRatMode.Auto5G4G, null, null, resetAllBands: true);
            TxtLockStatus.Text = msg;
            await Task.Delay(1500);
            await RefreshRfAsync();
        }
        finally
        {
            BtnResetBands.IsEnabled = true;
        }
    }

    // ================= 短信自动转发 =================

    private void LoadForwardSettings()
    {
        ChkForwardEnable.IsChecked = _host.Settings.EnableSmsForwarding;
        TxtWebhookUrl.Text = _host.Settings.SmsForwardWebhookUrl;
        TxtForwardKeywords.Text = _host.Settings.SmsForwardKeywordFilter;
    }

    private void BtnSaveForward_Click(object sender, RoutedEventArgs e)
    {
        var s = _host.Settings.Clone();
        s.EnableSmsForwarding = ChkForwardEnable.IsChecked == true;
        s.SmsForwardWebhookUrl = TxtWebhookUrl.Text.Trim();
        s.SmsForwardKeywordFilter = TxtForwardKeywords.Text.Trim();
        _host.SettingsService.Save(s);
        TxtForwardStatus.Text = Services.LocalizationService.L("转发配置已保存。", "Forwarding settings saved.");
    }

    private async void BtnTestForward_Click(object sender, RoutedEventArgs e)
    {
        string url = TxtWebhookUrl.Text.Trim();
        if (string.IsNullOrWhiteSpace(url))
        {
            TxtForwardStatus.Text = Services.LocalizationService.L("请先填写 Webhook 地址。", "Please enter a Webhook URL first.");
            return;
        }
        TxtForwardStatus.Text = Services.LocalizationService.L("正在发送测试转发...", "Sending test webhook notification...");
        var mod = ((App)Application.Current).Modules.Modules.OfType<CpeConsoleModule>().FirstOrDefault();
        if (mod != null)
        {
            var (_, msg) = await mod.ForwardSmsAsync(url, "10086", "这是一条来自 WWAN SMS Toolkit 5G CPE 模块的测试转发短信。", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            TxtForwardStatus.Text = msg;
        }
    }
}
