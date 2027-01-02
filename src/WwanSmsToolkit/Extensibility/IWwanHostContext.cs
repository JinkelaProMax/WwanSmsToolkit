using WwanSmsToolkit.Models;
using WwanSmsToolkit.Services;

namespace WwanSmsToolkit.Extensibility;

/// <summary>
/// 暴露给扩展模块的宿主服务上下文。
/// </summary>
public interface IWwanHostContext
{
    MbnWwanService WwanService { get; }
    DataStoreService DataStore { get; }
    SettingsService SettingsService { get; }
    NotificationService NotificationService { get; }
    LogService LogService { get; }
    AppSettings Settings { get; }
    string DataDirectory { get; }
    bool IsSystemPaused { get; }
}
