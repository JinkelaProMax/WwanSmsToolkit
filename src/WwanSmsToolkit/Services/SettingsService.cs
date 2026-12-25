using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using WwanSmsToolkit.Models;

namespace WwanSmsToolkit.Services;

public class SettingsService
{
    private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppRunValueName = "WwanSmsToolkit";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _settingsPath;
    private readonly LogService _log;

    public AppSettings Current { get; private set; } = new();
    public event Action<AppSettings>? SettingsChanged;

    public SettingsService(string dataDirectory, LogService log)
    {
        _log = log;
        Directory.CreateDirectory(dataDirectory);
        _settingsPath = Path.Combine(dataDirectory, "settings.json");
        Load();
    }

    public void Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var json = File.ReadAllText(_settingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json);
                if (loaded != null) Current = loaded;
            }
            else
            {
                // 首次启动：保持默认配置（默认开启随 Windows 启动），并立即落盘与同步注册表
                Save(Current);
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"读取设置失败，使用默认设置: {ex.Message}");
            Current = new AppSettings();
        }

        _log.DebugEnabled = Current.EnableDebugLog;
        ApplyAutoStartRegistry(Current.AutoStartWithWindows);
    }

    public void Save(AppSettings updated)
    {
        Current = updated.Clone();
        _log.DebugEnabled = Current.EnableDebugLog;
        try
        {
            var json = JsonSerializer.Serialize(Current, JsonOptions);
            File.WriteAllText(_settingsPath, json);
        }
        catch (Exception ex)
        {
            _log.Error($"保存设置失败: {ex.Message}");
        }

        ApplyAutoStartRegistry(Current.AutoStartWithWindows);
        SettingsChanged?.Invoke(Current);
    }

    public void ApplyAutoStartRegistry(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunRegistryPath);
            if (key == null) return;

            if (enable)
            {
                string? exePath = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exePath))
                {
                    string args = Current.StartMinimizedToTray ? " --minimized" : "";
                    key.SetValue(AppRunValueName, $"\"{exePath}\"{args}");
                    _log.Debug($"已写入开机自启项: {exePath}{args}");
                }
            }
            else
            {
                if (key.GetValue(AppRunValueName) != null)
                {
                    key.DeleteValue(AppRunValueName, throwOnMissingValue: false);
                    _log.Debug("已移除开机自启项");
                }
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"更新开机自启注册表失败: {ex.Message}");
        }
    }
}
