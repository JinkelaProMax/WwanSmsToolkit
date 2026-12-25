using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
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
        Modules?.ShutdownAll();
        WwanService?.Dispose();
        TrayIcon?.Dispose();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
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
