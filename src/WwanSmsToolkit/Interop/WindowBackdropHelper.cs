using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WwanSmsToolkit.Models;

namespace WwanSmsToolkit.Interop;

/// <summary>
/// Windows 11 原生 DWM 云母(Mica)/亚克力(Acrylic)材质、圆角与沉浸式深色标题栏辅助类。
/// </summary>
public static class WindowBackdropHelper
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

    private const int DWMSBT_NONE = 1;
    private const int DWMSBT_MAINWINDOW = 2;       // Mica
    private const int DWMSBT_TRANSIENTWINDOW = 3;  // Acrylic
    private const int DWMSBT_TABBEDWINDOW = 4;     // Mica Alt

    private const int DWMWCP_ROUND = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int Left, Right, Top, Bottom;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS pMarInset);

    public static bool IsSystemDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var val = key?.GetValue("AppsUseLightTheme");
            return val is int i && i == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>全局应用主题和窗口背景材质到当前所有窗口</summary>
    public static void ApplyGlobal(AppThemePreference themePref, WindowBackdropPreference backdropPref)
    {
        var app = Application.Current;
        if (app == null) return;

        app.ThemeMode = themePref switch
        {
            AppThemePreference.Dark => ThemeMode.Dark,
            AppThemePreference.Light => ThemeMode.Light,
            _ => ThemeMode.System
        };

        foreach (Window w in app.Windows)
        {
            ApplyThemeAndBackdrop(w, themePref, backdropPref);
        }
    }

    public static void ApplyThemeAndBackdrop(Window window, AppThemePreference themePref, WindowBackdropPreference backdropPref)
    {
        bool useDark = themePref switch
        {
            AppThemePreference.Dark => true,
            AppThemePreference.Light => false,
            _ => IsSystemDarkTheme()
        };

        window.ThemeMode = themePref switch
        {
            AppThemePreference.Dark => ThemeMode.Dark,
            AppThemePreference.Light => ThemeMode.Light,
            _ => ThemeMode.System
        };

        void ApplyNative()
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            int darkFlag = useDark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkFlag, sizeof(int));

            int corner = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

            var margins = backdropPref != WindowBackdropPreference.None
                ? new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 }
                : new MARGINS { Left = 0, Right = 0, Top = 0, Bottom = 0 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);

            int backdrop = backdropPref switch
            {
                WindowBackdropPreference.Mica => DWMSBT_MAINWINDOW,
                WindowBackdropPreference.MicaAlt => DWMSBT_TABBEDWINDOW,
                WindowBackdropPreference.Acrylic => DWMSBT_TRANSIENTWINDOW,
                _ => DWMSBT_NONE
            };
            int hr = DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));

            if (backdropPref != WindowBackdropPreference.None && hr == 0)
            {
                window.Background = Brushes.Transparent;
            }
            else
            {
                window.Background = useDark
                    ? new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20))
                    : new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF3));
            }
        }

        if (new WindowInteropHelper(window).Handle != IntPtr.Zero)
        {
            // 延迟一帧执行，确保在 WPF ThemeMode 内部重绘之后生效，不被 Fluent 默认材质覆盖
            window.Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(ApplyNative));
        }
        else
        {
            window.SourceInitialized += (_, _) =>
                window.Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(ApplyNative));
        }
    }
}
