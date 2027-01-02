using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using Microsoft.Win32;
using WwanSmsToolkit.Extensibility;
using WwanSmsToolkit.Interop;
using WwanSmsToolkit.Models;
using WwanSmsToolkit.Modules;
using WwanSmsToolkit.Services;
using WwanSmsToolkit.Views;

namespace WwanSmsToolkit;

public partial class App : Application, IWwanHostContext
{
    private Mutex? _singleInstanceMutex;

    public LogService LogService { get; private set; } = null!;
    public SettingsService SettingsService { get; private set; } = null!;
    public DataStoreService DataStore { get; private set; } = null!;
    public DatabaseMigrationService DatabaseService { get; private set; } = null!;
    public TrayIconHelper TrayIcon { get; private set; } = null!;
    public NotificationService NotificationService { get; private set; } = null!;
    public MbnWwanService WwanService { get; private set; } = null!;
    public ModuleRegistry Modules { get; private set; } = null!;
    public string DataDirectory { get; private set; } = string.Empty;

    public AppSettings Settings => SettingsService.Current;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, exArgs) =>
        {
            LogService?.Error($"[全局异常拦截] {exArgs.Exception.GetType().Name}: {exArgs.Exception.Message}");
            exArgs.Handled = true;
        };

        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        _singleInstanceMutex = new Mutex(true, "WwanSmsToolkit_SingleInstance_Mutex", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show("WWAN SMS Toolkit 已在后台运行，请在系统托盘中查看。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        // 数据与数据库统一保存在软件根目录下的 DB 文件夹中（绿色便携，不占 C 盘）
        DataDirectory = ResolveDataDirectory();

        LogService = new LogService();
        LogService.Info($"WWAN SMS Toolkit 启动 | 架构: {RuntimeInformation.ProcessArchitecture} | .NET: {Environment.Version}");
        LogService.Info($"数据目录: {DataDirectory}");

        SettingsService = new SettingsService(DataDirectory, LogService);
        LocalizationService.ApplyLanguage(Settings.Language);
        VerifyRuntimeOnce();
        DataStore = new DataStoreService(DataDirectory, LogService);
        DatabaseService = new DatabaseMigrationService(DataDirectory, DataStore, LogService);
        TrayIcon = new TrayIconHelper();
        NotificationService = new NotificationService(TrayIcon, SettingsService);
        WwanService = new MbnWwanService(LogService, DataStore);
        Modules = new ModuleRegistry();

        // 注册 5G CPE 高级控制台扩展模块（需双探针通过后解锁）
        Modules.Register(new CpeConsoleModule());
        Modules.InitializeAll(this);

        var mainWindow = new MainWindow(this);
        MainWindow = mainWindow;

        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase))
                              || Settings.StartMinimizedToTray;

        if (startMinimized)
        {
            mainWindow.ShowInTaskbar = false;
            mainWindow.WindowState = WindowState.Minimized;
            mainWindow.Show();
            mainWindow.Hide();
            LogService.Info("已按设定静默启动到系统托盘。");
        }
        else
        {
            mainWindow.Show();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        Modules?.ShutdownAll();
        WwanService?.Dispose();
        TrayIcon?.Dispose();
        try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;
        base.OnExit(e);
    }

    /// <summary>
    /// 安全释放所有底层句柄与单实例互斥锁，然后自动重新启动当前程序。
    /// </summary>
    public void RestartApplication()
    {
        try
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            Modules?.ShutdownAll();
            WwanService?.Dispose();
            TrayIcon?.Dispose();
            try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;

            string? exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exePath)
                {
                    UseShellExecute = true
                });
            }
        }
        catch (Exception ex)
        {
            LogService?.Warn($"自动重启程序失败: {ex.Message}");
        }
        finally
        {
            Shutdown();
        }
    }

    private DateTime _lastWakeReconnect = DateTime.MinValue;
    private volatile bool _isSessionLocked;
    private volatile bool _isSuspended;

    public bool IsSystemPaused => _isSessionLocked || _isSuspended;

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            _isSuspended = true;
        }
        else if (e.Mode == PowerModes.Resume)
        {
            _isSuspended = false;
            _ = ReconnectAfterWakeAsync("休眠/睡眠唤醒");
        }
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock)
        {
            _isSessionLocked = true;
        }
        else if (e.Reason == SessionSwitchReason.SessionUnlock)
        {
            _isSessionLocked = false;
            _ = ReconnectAfterWakeAsync("锁屏解锁");
        }
    }

    private async Task ReconnectAfterWakeAsync(string reason)
    {
        if ((DateTime.UtcNow - _lastWakeReconnect).TotalSeconds < 6) return;
        _lastWakeReconnect = DateTime.UtcNow;

        LogService?.Info($"[电源事件] 检测到{reason}，2.5 秒后在后台检测并恢复 WWAN 与 QMI 会话...");
        await Task.Delay(2500);
        try
        {
            // 先轻量刷新 MBN 状态并探测现有 QMI 会话是否依然存活：
            // 锁屏/短休眠唤醒后多数情况下 QMI 通道并未断开，盲目 Disconnect/Connect 反而会触发 WwanSvc 0x8007139F 冲突
            if (WwanService.Status.IsConnected)
            {
                await Task.Run(() => WwanService.RefreshDeviceStatus(forceRequeryInterface: true));

                var cpe = Modules.Modules.OfType<CpeConsoleModule>().FirstOrDefault();
                if (cpe != null && Settings.IsCpeConsoleUnlocked && Settings.IsModuleEnabled(cpe.Id))
                {
                    bool qmiAlive = await cpe.ProbeAndRefreshAfterWakeAsync();
                    if (qmiAlive)
                    {
                        WwanService.SynchronizeSms(MBN_SMS_FLAG.MBN_SMS_FLAG_NEW);
                        LogService?.Info($"[电源事件] {reason}后现有 WWAN 与 QMI 会话存活，已自动刷新射频数据与短信。");
                        return;
                    }
                    LogService?.Info($"[电源事件] {reason}后检测到 QMI 会话已失效，正在安全重建连接...");
                }
                else
                {
                    WwanService.SynchronizeSms(MBN_SMS_FLAG.MBN_SMS_FLAG_NEW);
                    LogService?.Info($"[电源事件] {reason}后已刷新 WWAN 状态与短信。");
                    return;
                }
            }

            // 仅当通道确实失效（深度休眠/网卡重置）时，先等待旧会话关闭释放，再完整重连
            foreach (var cpe in Modules.Modules.OfType<CpeConsoleModule>())
                cpe.OnSystemResumed();

            await WwanService.DisconnectAndWaitAsync(1500);
            await Task.Delay(500);

            bool ok = await WwanService.ConnectAsync();
            if (ok)
            {
                WwanService.SynchronizeSms(MBN_SMS_FLAG.MBN_SMS_FLAG_NEW);
                foreach (var cpe in Modules.Modules.OfType<CpeConsoleModule>())
                    cpe.TriggerViewRefreshAfterWake();
                LogService?.Info($"[电源事件] {reason}后 WWAN 与 QMI 会话已重建恢复。");
            }
        }
        catch (Exception ex)
        {
            LogService?.Warn($"[电源事件] 唤醒重连异常: {ex.Message}");
        }
    }

    private void VerifyRuntimeOnce()
    {
        if (Settings.RuntimeVerified) return;

        if (Environment.Version.Major < 10)
        {
            var r = MessageBox.Show(
                "检测到当前系统缺少 .NET 10 Desktop Runtime (ARM64/x64)。\n点击“确定”前往微软官网下载安装。",
                "缺少运行环境", MessageBoxButton.OKCancel, MessageBoxImage.Information);
            if (r == MessageBoxResult.OK)
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                        "https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0")
                    { UseShellExecute = true });
                }
                catch { }
            }
            Shutdown();
            return;
        }

        // 环境已就绪，标记以后不再检测
        var updated = Settings.Clone();
        updated.RuntimeVerified = true;
        SettingsService.Save(updated);
    }

    private static string ResolveDataDirectory()
    {
        string preferred = Path.Combine(AppContext.BaseDirectory, "DB");
        try
        {
            Directory.CreateDirectory(preferred);
            string probe = Path.Combine(preferred, ".write_test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return preferred;
        }
        catch
        {
            // 若程序放在无写入权限的受保护目录，则回退到当前用户目录
            string fallback = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WwanSmsToolkit", "DB");
            Directory.CreateDirectory(fallback);
            return fallback;
        }
    }
}
