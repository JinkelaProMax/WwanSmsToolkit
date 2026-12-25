using System.Windows;

namespace WwanSmsToolkit.Services;

/// <summary>
/// 动态多语言资源字典切换服务（支持简体中文 zh-CN / English en-US 实时热切换）。
/// </summary>
public static class LocalizationService
{
    private static ResourceDictionary? _activeDict;

    public static string CurrentLanguage { get; private set; } = "zh-CN";
    public static bool IsEnglish => CurrentLanguage.StartsWith("en", StringComparison.OrdinalIgnoreCase);

    public static void ApplyLanguage(string? languageCode)
    {
        string normalized = string.Equals(languageCode, "en-US", StringComparison.OrdinalIgnoreCase)
            ? "en-US"
            : "zh-CN";

        CurrentLanguage = normalized;
        var app = Application.Current;
        if (app == null) return;

        var uri = new Uri($"pack://application:,,,/Resources/Strings.{normalized}.xaml", UriKind.Absolute);
        var newDict = new ResourceDictionary { Source = uri };

        if (_activeDict != null)
            app.Resources.MergedDictionaries.Remove(_activeDict);

        app.Resources.MergedDictionaries.Add(newDict);
        _activeDict = newDict;
    }

    public static string T(string key, string fallback = "")
    {
        if (Application.Current?.TryFindResource(key) is string s)
            return s;
        return string.IsNullOrEmpty(fallback) ? key : fallback;
    }
}
