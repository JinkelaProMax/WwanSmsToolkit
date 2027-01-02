using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using WwanSmsToolkit.Extensibility;
using WwanSmsToolkit.Interop;
using WwanSmsToolkit.Models;
using WwanSmsToolkit.Modules;
using WwanSmsToolkit.Services;

namespace WwanSmsToolkit.Views;

public partial class MainWindow : Window
{
    private static readonly SolidColorBrush ConnectedDotBrush = CreateFrozenBrush(0x10, 0x7C, 0x10);
    private static readonly SolidColorBrush DisconnectedDotBrush = CreateFrozenBrush(0xD1, 0x34, 0x38);

    private readonly App _app;
    private readonly DispatcherTimer _pollingTimer = new();
    private readonly DispatcherTimer _rfRefreshTimer = new();
    private readonly DispatcherTimer _logFlushTimer = new();
    private readonly ConcurrentQueue<string> _pendingLogLines = new();
    private readonly Dictionary<string, UIElement> _moduleViewCache = new();
    private SmsFolder _currentFolder = SmsFolder.Inbox;
    private string? _lastExtractedCode;
    private bool _forceExit;
    private bool _simSwapDialogShown;
    private bool _isRfRefreshing;
    private volatile bool _logViewActive;
    private volatile bool _logOverflowed;
    private long _lastSyncedLogVersion = -1;
    private int _deviceUiRefreshQueued;
    private DateTime _lastSimSwapCheckUtc = DateTime.MinValue;
    private AppThemePreference? _appliedTheme;
    private WindowBackdropPreference? _appliedBackdrop;
    private string _appliedModulesSignature = string.Empty;

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public MainWindow(App app)
    {
        _app = app;
        InitializeComponent();
        Title = $"WWAN SMS Toolkit ({RuntimeInformation.ProcessArchitecture})";

        ApplyVisualSettings();
        InitializeTray();
        MountExtensionModules();

        _app.LogService.LogAdded += OnLogAdded;
        _app.DataStore.DataChanged += () => Dispatcher.BeginInvoke(RefreshMessagesAndCounts);
        _app.WwanService.StatusUpdated += QueueDeviceUiRefresh;
        _app.WwanService.NewSmsReceived += OnNewSmsReceived;
        _app.WwanService.SimCardChanged += (oldCarrier, newCarrier) =>
            Dispatcher.BeginInvoke(() => ShowSimSwapRestartDialog(oldCarrier, newCarrier));
        _app.SettingsService.SettingsChanged += _ => Dispatcher.BeginInvoke(ApplyVisualSettings);
        LocalizationService.LanguageChanged += () => Dispatcher.BeginInvoke(() =>
        {
            _app.WwanService.RefreshDeviceStatus();
            _app.WwanService.RebuildLocalizedDeviceLog();
            RefreshDeviceUi();
            RefreshMessagesAndCounts();
            MountExtensionModules();
        });

        _logFlushTimer.Interval = TimeSpan.FromMilliseconds(250);
        _logFlushTimer.Tick += (_, _) => FlushPendingLogsToUi();

        _pollingTimer.Tick += (_, _) =>
        {
            if (_app.WwanService.Status.IsConnected)
                _app.WwanService.SynchronizeSms(MBN_SMS_FLAG.MBN_SMS_FLAG_NEW);
        };

        // 仅在主窗口可见、未最小化且未锁屏/休眠时每 8 秒刷新一次 5G 射频参数，隐藏到托盘或锁屏后停止轮询以省电
        _rfRefreshTimer.Interval = TimeSpan.FromSeconds(8);
        _rfRefreshTimer.Tick += async (_, _) =>
        {
            if (_isRfRefreshing || _app.IsSystemPaused || !IsVisible || WindowState == WindowState.Minimized || !_app.WwanService.Status.IsConnected)
                return;

            _isRfRefreshing = true;
            try
            {
                await Task.Run(() => _app.WwanService.RefreshDeviceStatus());

                // 换卡检测降频至 60 秒一次（网络注册/APN/UIM 变更事件仍会立即触发），避免每 8 秒重复创建 COM 对象
                if ((DateTime.UtcNow - _lastSimSwapCheckUtc).TotalSeconds >= 60)
                {
                    _lastSimSwapCheckUtc = DateTime.UtcNow;
                    _ = Task.Run(() => _app.WwanService.CheckForSimSwap());
                }

                var cpe = _app.Modules.Modules.OfType<CpeConsoleModule>().FirstOrDefault();
                if (cpe != null && _app.Settings.IsCpeConsoleUnlocked && _app.Settings.IsModuleEnabled(cpe.Id))
                {
                    // 当 5G CPE 控制台正在前台自动轮询时，由其 5 秒定时器统一更新底栏射频，避免双定时器重复轮询 QMI
                    if (!cpe.IsAutoRefreshActive)
                        await cpe.RefreshBottomBarFromQmiAsync();
                }
                else
                {
                    _app.WwanService.RequestLive5GCellInfo();
                }
            }
            catch (Exception ex)
            {
                _app.LogService.Debug($"[RF 刷新] 定时刷新异常: {ex.Message}");
            }
            finally
            {
                _isRfRefreshing = false;
            }
        };
        _rfRefreshTimer.Start();

        Loaded += MainWindow_Loaded;
        IsVisibleChanged += (_, _) => UpdateLogViewActiveState();
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        DebugLogCheckBox.IsChecked = _app.Settings.EnableDebugLog;
        FolderNavList.SelectedIndex = 0;
        UpdateLogViewActiveState();

        RefreshMessagesAndCounts();
        RefreshContacts();

        // 在后台线程连接真实 WWAN 接口（让 ThreadingModel=Both 的 MBN COM 对象驻留在 MTA，避免阻塞 UI 线程）
        if (await _app.WwanService.ConnectAsync())
        {
            _app.WwanService.SynchronizeSms(MBN_SMS_FLAG.MBN_SMS_FLAG_ALL);
            if (_app.Settings.IsCpeConsoleUnlocked && _app.Settings.IsModuleEnabled(CpeConsoleModule.ModuleId))
            {
                var cpe = _app.Modules.Modules.OfType<CpeConsoleModule>().FirstOrDefault();
                if (cpe != null) _ = cpe.RefreshBottomBarFromQmiAsync();
            }
        }
        RefreshDeviceUi();
    }

    private void InitializeTray()
    {
        _app.TrayIcon.Initialize(this, "WWAN SMS Toolkit (ARM64)");
        _app.TrayIcon.OpenRequested += () => Dispatcher.Invoke(RestoreFromTray);
        _app.TrayIcon.NotificationClicked += () => Dispatcher.Invoke(RestoreFromTray);
        _app.TrayIcon.NewSmsRequested += () => Dispatcher.Invoke(() => OpenComposeWindow());
        _app.TrayIcon.SyncSmsRequested += () => Dispatcher.Invoke(() => _app.WwanService.SynchronizeSms());
        _app.TrayIcon.ExitRequested += () => Dispatcher.Invoke(ForceShutdown);
    }

    private void MountExtensionModules()
    {
        string sig = string.Join("|", _app.Modules.Modules
            .Where(m => _app.Settings.IsModuleEnabled(m.Id))
            .Select(m => $"{m.Id}:{m.DisplayName}"));

        if (sig == _appliedModulesSignature)
            return;
        _appliedModulesSignature = sig;

        string? prevSelectedTag = (SectionNavList.SelectedItem as ListBoxItem)?.Tag?.ToString();

        // 移除旧的动态模块导航项（保留前 4 个固定项：状态/设备/通讯录/日志）
        for (int i = SectionNavList.Items.Count - 1; i >= 0; i--)
        {
            if (SectionNavList.Items[i] is ListBoxItem li && li.Tag is string tag && tag.StartsWith("Module:"))
                SectionNavList.Items.RemoveAt(i);
        }

        foreach (var module in _app.Modules.Modules)
        {
            if (!_app.Settings.IsModuleEnabled(module.Id))
            {
                if (_moduleViewCache.TryGetValue(module.Id, out var cached) && ModuleHostPresenter.Content == cached)
                {
                    ModuleHostPresenter.Content = null;
                    if (ModuleHostView.Visibility == Visibility.Visible)
                        FolderNavList.SelectedIndex = 0;
                }
                module.Shutdown();
                continue;
            }

            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(new TextBlock
            {
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                Text = module.IconGlyph,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            panel.Children.Add(new TextBlock { Text = module.DisplayName, VerticalAlignment = VerticalAlignment.Center });

            var item = new ListBoxItem
            {
                Tag = $"Module:{module.Id}",
                Padding = new Thickness(8, 6, 8, 6),
                Content = panel,
                ToolTip = module.Description
            };
            SectionNavList.Items.Add(item);
            if (prevSelectedTag == $"Module:{module.Id}")
                SectionNavList.SelectedItem = item;
        }
    }

    public void PreviewBackgroundAdjustment(double opacity, double blurRadius)
    {
        if (CustomBgImage.Visibility == Visibility.Visible)
        {
            CustomBgImage.Opacity = Math.Clamp(opacity, 0.05, 1.0);
            CustomBgBlur.Radius = Math.Clamp(blurRadius, 0, 30);
        }
    }

    private void ApplyVisualSettings()
    {
        var s = _app.Settings;
        if (_appliedTheme != s.Theme || _appliedBackdrop != s.Backdrop)
        {
            _appliedTheme = s.Theme;
            _appliedBackdrop = s.Backdrop;
            WindowBackdropHelper.ApplyGlobal(s.Theme, s.Backdrop);
        }
        ApplyCustomBranding(s);
        Topmost = s.AlwaysOnTop;
        MenuAlwaysOnTop.IsChecked = s.AlwaysOnTop;
        MountExtensionModules();
        RefreshMessagesAndCounts();

        SmsDataGrid.RowHeight = s.LargeRows ? 36 : 30;
        FontSize = s.LargeText ? 14 : 13;

        _pollingTimer.Stop();
        if (s.EnableReceivePollingTimer)
        {
            _pollingTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(s.ReceivePollingIntervalSeconds, 10, 3600));
            _pollingTimer.Start();
        }
    }

    private void ApplyCustomBranding(AppSettings s)
    {
        // 1. 自定义背景图 + 透明度 + 模糊度
        if (!string.IsNullOrWhiteSpace(s.CustomBackgroundPath) && File.Exists(s.CustomBackgroundPath))
        {
            try
            {
                var bg = new BitmapImage();
                bg.BeginInit();
                bg.CacheOption = BitmapCacheOption.OnLoad;
                bg.UriSource = new Uri(s.CustomBackgroundPath, UriKind.Absolute);
                bg.EndInit();
                bg.Freeze();
                CustomBgImage.Source = bg;
                CustomBgImage.Opacity = Math.Clamp(s.BackgroundOpacity, 0.05, 1.0);
                CustomBgBlur.Radius = Math.Clamp(s.BackgroundBlurRadius, 0, 30);
                CustomBgImage.Visibility = Visibility.Visible;
            }
            catch
            {
                CustomBgImage.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            CustomBgImage.Source = null;
            CustomBgImage.Visibility = Visibility.Collapsed;
        }

        // 2. 自定义窗口图标 + 系统托盘图标
        if (!string.IsNullOrWhiteSpace(s.CustomIconPath) && File.Exists(s.CustomIconPath))
        {
            try
            {
                var ico = new BitmapImage();
                ico.BeginInit();
                ico.CacheOption = BitmapCacheOption.OnLoad;
                ico.UriSource = new Uri(s.CustomIconPath, UriKind.Absolute);
                ico.EndInit();
                ico.Freeze();
                foreach (Window w in Application.Current.Windows)
                    w.Icon = ico;
                _app.TrayIcon.UpdateIconFromFile(s.CustomIconPath);
            }
            catch { }
        }
        else
        {
            foreach (Window w in Application.Current.Windows)
                w.ClearValue(Window.IconProperty);
            _app.TrayIcon.UpdateIconFromFile(null);
        }
    }

    private void OnNewSmsReceived(SmsMessageItem sms)
    {
        Dispatcher.Invoke(() =>
        {
            RefreshMessagesAndCounts();
            _app.NotificationService.NotifyNewSms(sms);
        });
    }

    private void OnLogAdded(string line)
    {
        // 日志页未处于可见状态时，不向 WPF TextBox 投递 UI 消息，避免长期挂机内存无限增长与 UI 线程卡死
        if (!_logViewActive) return;

        if (_pendingLogLines.Count >= 500)
        {
            _logOverflowed = true;
            return;
        }
        _pendingLogLines.Enqueue(line);
    }

    private void UpdateLogViewActiveState()
    {
        bool active = IsVisible && WindowState != WindowState.Minimized && LogView.Visibility == Visibility.Visible;
        _logViewActive = active;
        if (active)
        {
            SyncLogBoxFromService();
            if (!_logFlushTimer.IsEnabled) _logFlushTimer.Start();
        }
        else
        {
            if (_logFlushTimer.IsEnabled) _logFlushTimer.Stop();
            while (_pendingLogLines.TryDequeue(out _)) { }
            _logOverflowed = false;
        }
    }

    private void SyncLogBoxFromService()
    {
        while (_pendingLogLines.TryDequeue(out _)) { }
        _logOverflowed = false;
        long ver = _app.LogService.Version;
        if (ver != _lastSyncedLogVersion)
        {
            AppLogBox.Text = _app.LogService.GetFullLog();
            AppLogBox.ScrollToEnd();
            _lastSyncedLogVersion = ver;
        }
    }

    private void FlushPendingLogsToUi()
    {
        if (!_logViewActive) return;

        if (_logOverflowed)
        {
            SyncLogBoxFromService();
            return;
        }

        if (_pendingLogLines.IsEmpty) return;

        var sb = new StringBuilder();
        while (_pendingLogLines.TryDequeue(out var line))
            sb.AppendLine(line);

        if (sb.Length == 0) return;

        // 严格限制 AppLogBox 字符上限，超限时直接同步已裁剪的环形日志缓冲，彻底杜绝 TextBox 无限膨胀
        if (AppLogBox.Text.Length + sb.Length > LogService.MaxBufferedChars)
        {
            AppLogBox.Text = _app.LogService.GetFullLog();
            AppLogBox.ScrollToEnd();
            _lastSyncedLogVersion = _app.LogService.Version;
            return;
        }

        AppLogBox.AppendText(sb.ToString());
        AppLogBox.ScrollToEnd();
        _lastSyncedLogVersion = _app.LogService.Version;
    }

    private void QueueDeviceUiRefresh()
    {
        if (Interlocked.Exchange(ref _deviceUiRefreshQueued, 1) == 0)
        {
            Dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _deviceUiRefreshQueued, 0);
                RefreshDeviceUi();
            });
        }
    }

    private void RefreshDeviceUi()
    {
        var st = _app.WwanService.Status;
        StatusDot.Fill = st.IsConnected ? ConnectedDotBrush : DisconnectedDotBrush;
        StatusConnectionText.Text = st.IsConnected
            ? LocalizationService.L("已连接", "Connected")
            : LocalizationService.L("离线模式", "Offline");
        StatusDeviceText.Text = $"{LocalizationService.L("设备", "Device")}: {st.Model}";
        StatusOperatorText.Text = $"{LocalizationService.L("运营商", "Carrier")}: {st.ProviderName}";
        StatusDataClassText.Text = st.DataClass;
        StatusRfDetailsText.Text = st.StatusBarRfDetails;
        StatusRfDetailsText.Visibility = string.IsNullOrEmpty(st.StatusBarRfDetails) ? Visibility.Collapsed : Visibility.Visible;
        StatusSignalIcon.Visibility = _app.Settings.ShowSignalStrength ? Visibility.Visible : Visibility.Collapsed;
        StatusSignalIcon.Text = st.SignalBarsText;
        StatusSignalText.Text = _app.Settings.ShowSignalStrength
            ? $"{st.SignalStrengthPercent}%"
            : "";

        string rfBrief = string.IsNullOrEmpty(st.StatusBarRfDetails) ? "" : $" | {st.StatusBarRfDetails}";
        _app.TrayIcon.UpdateTooltip($"WWAN SMS Toolkit - {st.ProviderName} ({st.DataClass}{rfBrief} {st.SignalStrengthPercent}%)");

        // 仅在状态页或设备诊断页实际可见时重建列表与文本，避免后台折叠状态下的无意义 WPF 布局/内存抖动
        if (StatusView.Visibility == Visibility.Visible)
            StatusDataGrid.ItemsSource = _app.WwanService.GetStatusRows();
        if (DeviceView.Visibility == Visibility.Visible)
            DeviceLogBox.Text = _app.WwanService.DetailedDeviceLog;
    }

    private void RefreshMessagesAndCounts()
    {
        var all = _app.DataStore.Messages;
        InboxCountText.Text = all.Count(m => m.Folder == SmsFolder.Inbox).ToString();
        SentCountText.Text = all.Count(m => m.Folder == SmsFolder.Sent).ToString();
        OutboxCountText.Text = all.Count(m => m.Folder == SmsFolder.Outbox).ToString();
        DraftsCountText.Text = all.Count(m => m.Folder == SmsFolder.Drafts).ToString();
        TemplatesCountText.Text = all.Count(m => m.Folder == SmsFolder.Templates).ToString();
        ReportsCountText.Text = all.Count(m => m.Folder == SmsFolder.Reports).ToString();

        string query = SearchBox.Text?.Trim() ?? string.Empty;
        var filtered = all
            .Where(m => m.Folder == _currentFolder)
            .Where(m => string.IsNullOrEmpty(query)
                        || m.PhoneNumber.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || m.ContactName.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || m.Body.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(m => m.Timestamp)
            .ToList();

        SmsDataGrid.ItemsSource = filtered;
        CurrentFolderTitle.Text = _currentFolder switch
        {
            SmsFolder.Inbox => LocalizationService.T("Nav_Inbox", "收件箱"),
            SmsFolder.Sent => LocalizationService.T("Nav_Sent", "已发送"),
            SmsFolder.Outbox => LocalizationService.T("Nav_Outbox", "发件箱"),
            SmsFolder.Drafts => LocalizationService.T("Nav_Drafts", "草稿箱"),
            SmsFolder.Templates => LocalizationService.T("Nav_Templates", "模板"),
            SmsFolder.Reports => LocalizationService.T("Nav_Reports", "报告"),
            _ => "SMS"
        };
        CurrentFolderSummary.Text = LocalizationService.IsEnglish
            ? $"{filtered.Count} messages"
            : $"{filtered.Count} 条短信";
    }

    private void RefreshContacts()
    {
        ContactsDataGrid.ItemsSource = null;
        ContactsDataGrid.ItemsSource = _app.DataStore.Contacts.OrderBy(c => c.DisplayName).ToList();
    }

    private void ShowOnlyView(UIElement view)
    {
        MessagesView.Visibility = Visibility.Collapsed;
        StatusView.Visibility = Visibility.Collapsed;
        DeviceView.Visibility = Visibility.Collapsed;
        ContactsView.Visibility = Visibility.Collapsed;
        LogView.Visibility = Visibility.Collapsed;
        ModuleHostView.Visibility = Visibility.Collapsed;
        view.Visibility = Visibility.Visible;
        UpdateLogViewActiveState();
    }

    private void FolderNavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FolderNavList.SelectedItem is not ListBoxItem item) return;
        SectionNavList.SelectedIndex = -1;

        if (Enum.TryParse<SmsFolder>(item.Tag?.ToString(), out var folder))
        {
            _currentFolder = folder;
            ShowOnlyView(MessagesView);
            RefreshMessagesAndCounts();
        }
    }

    private void SectionNavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SectionNavList.SelectedItem is not ListBoxItem item) return;
        FolderNavList.SelectedIndex = -1;

        string tag = item.Tag?.ToString() ?? "";
        switch (tag)
        {
            case "Status":
                ShowOnlyView(StatusView);
                RefreshDeviceUi();
                break;
            case "Device":
                ShowOnlyView(DeviceView);
                RefreshDeviceUi();
                break;
            case "Contacts":
                ShowOnlyView(ContactsView);
                RefreshContacts();
                break;
            case "Log":
                ShowOnlyView(LogView);
                break;
            default:
                if (tag.StartsWith("Module:"))
                {
                    string modId = tag["Module:".Length..];
                    var mod = _app.Modules.Modules.FirstOrDefault(m => m.Id == modId);
                    if (mod != null)
                    {
                        if (!_moduleViewCache.TryGetValue(modId, out var view))
                        {
                            view = mod.CreateView();
                            _moduleViewCache[modId] = view;
                        }
                        ModuleHostPresenter.Content = view;
                        ShowOnlyView(ModuleHostView);
                        mod.OnActivated();
                    }
                }
                break;
        }
    }

    private void SmsDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SmsDataGrid.SelectedItem is not SmsMessageItem msg)
        {
            DetailSenderText.Text = LocalizationService.T("Detail_NoneSelected", "未选择短信");
            DetailPhoneText.Text = "";
            DetailMetaText.Text = "";
            DetailBodyBox.Text = "";
            BtnCopyCode.Visibility = Visibility.Collapsed;
            return;
        }

        if (msg.IsUnread)
        {
            msg.IsUnread = false;
            msg.Status = "已读";
            _app.DataStore.SaveMessages();
        }

        DetailSenderText.Text = string.IsNullOrWhiteSpace(msg.ContactName) ? msg.PhoneNumber : msg.ContactName;
        DetailPhoneText.Text = string.IsNullOrWhiteSpace(msg.ContactName) ? "" : msg.PhoneNumber;
        DetailMetaText.Text = LocalizationService.IsEnglish
            ? $"{msg.DisplayTime}  |  Encoding: {msg.Encoding}  |  Parts: {msg.TotalParts}  |  Status: {msg.Status}"
            : $"{msg.DisplayTime}  |  编码: {msg.Encoding}  |  分段: {msg.TotalParts}  |  状态: {msg.Status}";
        DetailBodyBox.Text = msg.Body;

        _lastExtractedCode = NotificationService.TryExtractVerificationCode(msg.Body);
        if (!string.IsNullOrEmpty(_lastExtractedCode))
        {
            BtnCopyCode.Content = LocalizationService.L($"复制验证码 ({_lastExtractedCode})", $"Copy OTP ({_lastExtractedCode})");
            BtnCopyCode.Visibility = Visibility.Visible;
        }
        else
        {
            BtnCopyCode.Visibility = Visibility.Collapsed;
        }
    }

    private void SmsDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SmsDataGrid.SelectedItem is SmsMessageItem msg &&
            (msg.Folder == SmsFolder.Drafts || msg.Folder == SmsFolder.Templates))
        {
            OpenComposeWindow(msg.PhoneNumber, msg.Body);
        }
    }

    private void OpenComposeWindow(string initialPhone = "", string initialBody = "")
    {
        var win = new MessageWindow(_app, initialPhone, initialBody) { Owner = this };
        win.ShowDialog();
        RefreshMessagesAndCounts();
    }

    // ================= 按钮与菜单事件 =================

    private void BtnNewSms_Click(object sender, RoutedEventArgs e) => OpenComposeWindow();

    private void BtnReplySms_Click(object sender, RoutedEventArgs e)
    {
        if (SmsDataGrid.SelectedItem is SmsMessageItem msg)
            OpenComposeWindow(msg.PhoneNumber, "");
    }

    private void BtnForwardSms_Click(object sender, RoutedEventArgs e)
    {
        if (SmsDataGrid.SelectedItem is SmsMessageItem msg)
            OpenComposeWindow("", msg.Body);
    }

    private List<SmsMessageItem> GetSelectedOrActiveSmsItems()
    {
        var visible = SmsDataGrid.ItemsSource as IEnumerable<SmsMessageItem>;
        var checkedItems = visible?.Where(m => m.IsSelected).ToList() ?? new List<SmsMessageItem>();
        if (checkedItems.Count > 0) return checkedItems;
        if (SmsDataGrid.SelectedItem is SmsMessageItem single) return new List<SmsMessageItem> { single };
        return new List<SmsMessageItem>();
    }

    private void ChkSelectAllSms_Click(object sender, RoutedEventArgs e)
    {
        if (SmsDataGrid.ItemsSource is not IEnumerable<SmsMessageItem> items) return;
        var list = items.ToList();
        if (list.Count == 0) return;

        bool targetState = sender is CheckBox cb ? cb.IsChecked == true : list.Any(m => !m.IsSelected);
        foreach (var item in list)
            item.IsSelected = targetState;
    }

    private void BtnMarkRead_Click(object sender, RoutedEventArgs e)
    {
        var targets = GetSelectedOrActiveSmsItems();
        if (targets.Count == 0) return;

        foreach (var msg in targets)
        {
            msg.IsUnread = false;
            msg.Status = "已读";
            msg.IsSelected = false;
        }
        _app.DataStore.SaveMessages();
        RefreshMessagesAndCounts();
    }

    private void BtnMarkUnread_Click(object sender, RoutedEventArgs e)
    {
        var targets = GetSelectedOrActiveSmsItems();
        if (targets.Count == 0) return;

        foreach (var msg in targets)
        {
            msg.IsUnread = true;
            msg.Status = "未读";
            msg.IsSelected = false;
        }
        _app.DataStore.SaveMessages();
        RefreshMessagesAndCounts();
    }

    private void BtnDeleteSms_Click(object sender, RoutedEventArgs e)
    {
        var targets = GetSelectedOrActiveSmsItems();
        if (targets.Count == 0) return;

        string prompt = targets.Count == 1
            ? LocalizationService.L("确定要删除选中的短信吗？", "Delete the selected SMS message?")
            : LocalizationService.L($"确定要删除选定的 {targets.Count} 条短信吗？", $"Delete the {targets.Count} selected SMS messages?");

        if (MessageBox.Show(prompt,
            LocalizationService.L("删除确认", "Confirm Delete"),
            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        foreach (var msg in targets)
        {
            if (msg.SimIndex.HasValue && _app.WwanService.Status.IsConnected)
                _app.WwanService.DeleteSmsFromSim(msg.SimIndex.Value);
            msg.IsSelected = false;
            _app.DataStore.DeleteSms(msg);
        }
        RefreshMessagesAndCounts();
    }

    private void BtnCopyCode_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_lastExtractedCode))
        {
            Clipboard.SetText(_lastExtractedCode);
            _app.LogService.Info($"已复制验证码到剪贴板: {_lastExtractedCode}");
        }
    }

    private void BtnSyncSms_Click(object sender, RoutedEventArgs e) => _app.WwanService.SynchronizeSms();
    private async void BtnConnect_Click(object sender, RoutedEventArgs e)
    {
        foreach (var cpe in _app.Modules.Modules.OfType<CpeConsoleModule>())
            cpe.OnSystemResumed();
        bool ok = await _app.WwanService.ConnectAsync();
        RefreshDeviceUi();
        if (ok && _app.Settings.IsCpeConsoleUnlocked && _app.Settings.IsModuleEnabled(CpeConsoleModule.ModuleId))
        {
            var cpe = _app.Modules.Modules.OfType<CpeConsoleModule>().FirstOrDefault();
            if (cpe != null) _ = cpe.RefreshBottomBarFromQmiAsync();
        }
    }
    private async void BtnDisconnect_Click(object sender, RoutedEventArgs e)
    {
        await Task.Run(() => _app.WwanService.Disconnect());
        RefreshDeviceUi();
    }
    private async void BtnRefreshStatus_Click(object sender, RoutedEventArgs e)
    {
        await Task.Run(() => _app.WwanService.RefreshDeviceStatus(forceRequeryInterface: true));
        _app.WwanService.RequestLive5GCellInfo();
        RefreshDeviceUi();
    }
    private void MenuRadioOn_Click(object sender, RoutedEventArgs e) => _app.WwanService.SetRadioState(true);
    private void MenuRadioOff_Click(object sender, RoutedEventArgs e) => _app.WwanService.SetRadioState(false);

    private void BtnUssd_Click(object sender, RoutedEventArgs e)
    {
        var win = new UssdWindow(_app) { Owner = this };
        win.ShowDialog();
    }

    private void BtnSettings_Click(object sender, RoutedEventArgs e)
    {
        var win = new SettingsWindow(_app) { Owner = this };
        win.ShowDialog();
    }

    private void MenuAlwaysOnTop_Click(object sender, RoutedEventArgs e)
    {
        var s = _app.Settings.Clone();
        s.AlwaysOnTop = MenuAlwaysOnTop.IsChecked;
        _app.SettingsService.Save(s);
    }

    private void MenuEmulateSms_Click(object sender, RoutedEventArgs e)
    {
        _app.WwanService.EmulateIncomingSms("10086", $"【中国移动】您的登录验证码为 {Random.Shared.Next(100000, 999999)}，5分钟内有效，请勿泄露给他人。");
    }

    private void MenuProbeCapabilities_Click(object sender, RoutedEventArgs e)
    {
        var (qmiDetected, report) = _app.WwanService.RunCapabilityProbe();
        if (qmiDetected && !_app.Settings.ProbeCapabilityPassed)
        {
            var s = _app.Settings.Clone();
            s.ProbeCapabilityPassed = true;
            _app.SettingsService.Save(s);
        }
        try { Clipboard.SetText(report); } catch { }
        MessageBox.Show(report + "\n（完整报告已自动复制到剪贴板，同时已写入「程序日志」）",
            "WWAN 底层能力探针", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void MenuQmiHandshake_Click(object sender, RoutedEventArgs e)
    {
        var (passed, report) = await _app.WwanService.TestQmiHandshakeAsync();
        if (passed && !_app.Settings.ProbeQmiHandshakePassed)
        {
            var s = _app.Settings.Clone();
            s.ProbeQmiHandshakePassed = true;
            _app.SettingsService.Save(s);
        }
        try { Clipboard.SetText(report); } catch { }
        MessageBox.Show(report + "\n（结果已自动复制到剪贴板）",
            "Qualcomm QMI 握手测试", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshMessagesAndCounts();

    private void NavToMessages_Click(object sender, RoutedEventArgs e) => FolderNavList.SelectedIndex = 0;
    private void NavToStatus_Click(object sender, RoutedEventArgs e) => SectionNavList.SelectedIndex = 0;
    private void NavToDevice_Click(object sender, RoutedEventArgs e) => SectionNavList.SelectedIndex = 1;
    private void NavToContacts_Click(object sender, RoutedEventArgs e) => SectionNavList.SelectedIndex = 2;
    private void NavToLog_Click(object sender, RoutedEventArgs e) => SectionNavList.SelectedIndex = 3;

    // 通讯录操作
    private void BtnNewContact_Click(object sender, RoutedEventArgs e)
    {
        var win = new ContactWindow(_app, null) { Owner = this };
        if (win.ShowDialog() == true) RefreshContacts();
    }

    private void BtnEditContact_Click(object sender, RoutedEventArgs e)
    {
        if (ContactsDataGrid.SelectedItem is ContactItem c)
        {
            var win = new ContactWindow(_app, c) { Owner = this };
            if (win.ShowDialog() == true) RefreshContacts();
        }
    }

    private void ContactsDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e) => BtnEditContact_Click(sender, e);

    private void BtnSmsToContact_Click(object sender, RoutedEventArgs e)
    {
        if (ContactsDataGrid.SelectedItem is ContactItem c)
            OpenComposeWindow(c.PhoneNumber, "");
    }

    private void BtnDeleteContact_Click(object sender, RoutedEventArgs e)
    {
        if (ContactsDataGrid.SelectedItem is ContactItem c &&
            MessageBox.Show($"确定删除联系人 “{c.DisplayName}” 吗？", "确认", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
        {
            _app.DataStore.DeleteContact(c);
            RefreshContacts();
        }
    }

    private void MenuExportSms_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Filter = "CSV 文件 (*.csv)|*.csv", FileName = $"SMS_Export_{DateTime.Now:yyyyMMdd}.csv" };
        if (dlg.ShowDialog() == true)
        {
            _app.DataStore.ExportSmsToCsv(dlg.FileName, _app.Settings.CsvDelimiter);
            _app.LogService.Info($"已导出短信至 {dlg.FileName}");
        }
    }

    private void MenuExportContacts_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Filter = "CSV 文件 (*.csv)|*.csv", FileName = "Contacts.csv" };
        if (dlg.ShowDialog() == true)
        {
            _app.DataStore.ExportContactsToCsv(dlg.FileName, _app.Settings.CsvDelimiter);
            _app.LogService.Info($"已导出通讯录至 {dlg.FileName}");
        }
    }

    private void MenuImportContacts_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "CSV 文件 (*.csv)|*.csv" };
        if (dlg.ShowDialog() == true)
        {
            int count = _app.DataStore.ImportContactsFromCsv(dlg.FileName, _app.Settings.CsvDelimiter);
            RefreshContacts();
            MessageBox.Show($"成功导入 {count} 位联系人。", "导入完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void BtnCopyDeviceInfo_Click(object sender, RoutedEventArgs e) => Clipboard.SetText(_app.WwanService.DetailedDeviceLog);
    private void BtnCopyLog_Click(object sender, RoutedEventArgs e) => Clipboard.SetText(_app.LogService.GetFullLog());
    private void BtnClearLog_Click(object sender, RoutedEventArgs e)
    {
        _app.LogService.Clear();
        while (_pendingLogLines.TryDequeue(out _)) { }
        _logOverflowed = false;
        AppLogBox.Clear();
        _lastSyncedLogVersion = _app.LogService.Version;
    }

    private void DebugLogCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        var s = _app.Settings.Clone();
        s.EnableDebugLog = DebugLogCheckBox.IsChecked == true;
        _app.SettingsService.Save(s);
    }

    private void MenuAbout_Click(object sender, RoutedEventArgs e)
    {
        var win = new AboutWindow(_app) { Owner = this };
        win.ShowDialog();
    }

    // ================= 托盘与退出控制 =================

    private void MenuHideToTray_Click(object sender, RoutedEventArgs e) => HideToTray();

    private void HideToTray()
    {
        Hide();
        ShowInTaskbar = false;
        UpdateLogViewActiveState();
    }

    private void RestoreFromTray()
    {
        ShowInTaskbar = true;
        Show();
        WindowState = WindowState.Normal;
        Activate();
        UpdateLogViewActiveState();
    }

    private void MainWindow_StateChanged(object sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && _app.Settings.HideWhenMinimized)
            HideToTray();
        else
            UpdateLogViewActiveState();
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_forceExit && _app.Settings.HideWhenClosing)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        if (!_forceExit && _app.Settings.ConfirmBeforeExit)
        {
            if (MessageBox.Show(
                LocalizationService.L("确定要退出 WWAN SMS Toolkit 吗？退出后将无法在后台接收短信通知。",
                    "Exit WWAN SMS Toolkit? Background SMS notifications will stop."),
                LocalizationService.L("退出确认", "Confirm Exit"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
        }

        _pollingTimer.Stop();
        _rfRefreshTimer.Stop();
        _logFlushTimer.Stop();
        _logViewActive = false;
        _app.LogService.LogAdded -= OnLogAdded;
        _app.WwanService.StatusUpdated -= QueueDeviceUiRefresh;
        Application.Current.Shutdown();
    }

    private void MenuExit_Click(object sender, RoutedEventArgs e) => ForceShutdown();

    private void ForceShutdown()
    {
        _forceExit = true;
        _pollingTimer.Stop();
        _rfRefreshTimer.Stop();
        _logFlushTimer.Stop();
        _logViewActive = false;
        Close();
        _pollingTimer.Stop();
        _rfRefreshTimer.Stop();
        _logFlushTimer.Stop();
        _logViewActive = false;
        _app.LogService.LogAdded -= OnLogAdded;
        _app.WwanService.StatusUpdated -= QueueDeviceUiRefresh;
        Application.Current.Shutdown();
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetSystemMenu(IntPtr hWnd, bool bRevert);

    [DllImport("user32.dll")]
    private static extern bool EnableMenuItem(IntPtr hMenu, uint uIDEnableItem, uint uEnable);

    private const uint SC_CLOSE = 0xF060;
    private const uint MF_BYCOMMAND = 0x00000000;
    private const uint MF_GRAYED = 0x00000001;

    private void ShowSimSwapRestartDialog(string oldCarrier, string newCarrier)
    {
        if (_simSwapDialogShown) return;
        _simSwapDialogShown = true;

        bool allowClose = false;
        string title = LocalizationService.L("检测到 SIM 卡更换", "SIM Card Change Detected");
        string message = LocalizationService.L(
            $"检测到您的 SIM 卡已由 {oldCarrier} 更换为 {newCarrier}，为确保各项功能正常使用，请重启软件。",
            $"Your SIM card has changed from {oldCarrier} to {newCarrier}. Please restart the application to ensure all features work properly.");
        string btnText = LocalizationService.L("确定", "OK");

        var dialog = new Window
        {
            Title = title,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = IsVisible ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            ShowInTaskbar = !IsVisible,
            Topmost = true
        };
        if (IsVisible) dialog.Owner = this;

        dialog.SourceInitialized += (_, _) =>
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(dialog).Handle;
            var hMenu = GetSystemMenu(hwnd, false);
            if (hMenu != IntPtr.Zero)
                EnableMenuItem(hMenu, SC_CLOSE, MF_BYCOMMAND | MF_GRAYED);
        };
        dialog.Closing += (_, e) =>
        {
            if (!allowClose) e.Cancel = true;
        };

        var root = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        root.Children.Add(new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 14,
            LineHeight = 22
        });

        var btnOk = new Button
        {
            Content = btnText,
            IsDefault = true,
            MinWidth = 104,
            Height = 32,
            Margin = new Thickness(0, 20, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        btnOk.Click += (_, _) =>
        {
            allowClose = true;
            dialog.Close();
        };
        root.Children.Add(btnOk);
        dialog.Content = root;

        dialog.ShowDialog();

        _forceExit = true;
        _app.RestartApplication();
    }
}
