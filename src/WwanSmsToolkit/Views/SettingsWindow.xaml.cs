using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using WwanSmsToolkit.Interop;
using WwanSmsToolkit.Models;
using WwanSmsToolkit.Services;

namespace WwanSmsToolkit.Views;

public partial class SettingsWindow : Window
{
    private readonly App _app;

    public SettingsWindow(App app)
    {
        _app = app;
        InitializeComponent();
        WindowBackdropHelper.ApplyThemeAndBackdrop(this, _app.Settings.Theme, _app.Settings.Backdrop);
        LoadSettingsToUi();
        CategoryList.SelectedIndex = 0;
    }

    private void LoadSettingsToUi()
    {
        var s = _app.Settings;
        ComboLanguage.SelectedIndex = string.Equals(s.Language, "en-US", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        ChkAutoStart.IsChecked = s.AutoStartWithWindows;
        ChkStartMin.IsChecked = s.StartMinimizedToTray;
        ChkHideMin.IsChecked = s.HideWhenMinimized;
        ChkHideClose.IsChecked = s.HideWhenClosing;
        ChkAlwaysOnTop.IsChecked = s.AlwaysOnTop;
        ChkConfirmExit.IsChecked = s.ConfirmBeforeExit;

        ComboTheme.SelectedIndex = s.Theme switch
        {
            AppThemePreference.Light => 1,
            AppThemePreference.Dark => 2,
            _ => 0
        };

        ComboBackdrop.SelectedIndex = s.Backdrop switch
        {
            WindowBackdropPreference.MicaAlt => 1,
            WindowBackdropPreference.Acrylic => 2,
            WindowBackdropPreference.None => 3,
            _ => 0
        };

        ChkLargeText.IsChecked = s.LargeText;
        ChkLargeRows.IsChecked = s.LargeRows;
        TxtCustomIcon.Text = string.IsNullOrWhiteSpace(s.CustomIconPath)
            ? LocalizationService.L("（使用默认液态玻璃图标）", "(Default Liquid Glass Icon)")
            : s.CustomIconPath;
        bool hasBg = !string.IsNullOrWhiteSpace(s.CustomBackgroundPath) && File.Exists(s.CustomBackgroundPath);
        TxtCustomBg.Text = hasBg ? s.CustomBackgroundPath : LocalizationService.L("（无背景图）", "(None)");
        SliderBgOpacity.Value = Math.Clamp(s.BackgroundOpacity * 100.0, 5, 100);
        SliderBgBlur.Value = Math.Clamp(s.BackgroundBlurRadius, 0, 30);
        SliderBgOpacity.IsEnabled = hasBg;
        SliderBgBlur.IsEnabled = hasBg;
        TxtBgOpacityVal.Text = $"{SliderBgOpacity.Value:0}%";
        TxtBgBlurVal.Text = $"{SliderBgBlur.Value:0}px";

        ChkDeliveryReport.IsChecked = s.RequestDeliveryReport;
        ChkSaveSent.IsChecked = s.SaveSentMessages;
        ChkConfirmSend.IsChecked = s.ConfirmBeforeSend;
        ChkPolling.IsChecked = s.EnableReceivePollingTimer;

        ChkToast.IsChecked = s.EnableToastNotification;
        ChkBalloon.IsChecked = s.EnableBalloonNotification;
        ChkDataClassNotify.IsChecked = s.NotifyOnDataClassChange;

        ChkShowSignal.IsChecked = s.ShowSignalStrength;
        ChkUssdKeyboard.IsChecked = s.ShowUssdVirtualKeyboard;
        ChkUssdBigEndian.IsChecked = s.UssdBigEndian;

        TxtDbPath.Text = _app.DataDirectory;
        TxtDbStatusHint.Text = LocalizationService.L(
            $"当前本地库包含 {_app.DataStore.Messages.Count} 条短信/模板、{_app.DataStore.Contacts.Count} 位联系人。",
            $"Local database contains {_app.DataStore.Messages.Count} messages/templates and {_app.DataStore.Contacts.Count} contacts.");

        ModulesTogglePanel.Children.Clear();
        if (_app.Modules.Modules.Count == 0)
        {
            ModulesTogglePanel.Children.Add(new TextBlock
            {
                Text = "当前暂无外部扩展模块。",
                Opacity = 0.7
            });
        }
        else
        {
            foreach (var m in _app.Modules.Modules)
            {
                var cb = new CheckBox
                {
                    Tag = m.Id,
                    IsChecked = s.IsModuleEnabled(m.Id),
                    Margin = new Thickness(0, 0, 0, 10),
                    Content = new StackPanel
                    {
                        Children =
                        {
                            new TextBlock { Text = $"{m.DisplayName} (v{m.Version})", FontWeight = FontWeights.SemiBold },
                            new TextBlock { Text = m.Description, Opacity = 0.7, FontSize = 12, TextWrapping = TextWrapping.Wrap }
                        }
                    }
                };
                ModulesTogglePanel.Children.Add(cb);
            }
        }
    }

    private void SaveUiToSettings()
    {
        var prev = _app.Settings;
        var s = prev.Clone();
        s.Language = ComboLanguage.SelectedIndex == 1 ? "en-US" : "zh-CN";
        if (!string.Equals(prev.Language, s.Language, StringComparison.OrdinalIgnoreCase))
            LocalizationService.ApplyLanguage(s.Language);
        s.AutoStartWithWindows = ChkAutoStart.IsChecked == true;
        s.StartMinimizedToTray = ChkStartMin.IsChecked == true;
        s.HideWhenMinimized = ChkHideMin.IsChecked == true;
        s.HideWhenClosing = ChkHideClose.IsChecked == true;
        s.AlwaysOnTop = ChkAlwaysOnTop.IsChecked == true;
        s.ConfirmBeforeExit = ChkConfirmExit.IsChecked == true;

        s.Theme = ComboTheme.SelectedIndex switch
        {
            1 => AppThemePreference.Light,
            2 => AppThemePreference.Dark,
            _ => AppThemePreference.System
        };

        s.Backdrop = ComboBackdrop.SelectedIndex switch
        {
            1 => WindowBackdropPreference.MicaAlt,
            2 => WindowBackdropPreference.Acrylic,
            3 => WindowBackdropPreference.None,
            _ => WindowBackdropPreference.Mica
        };

        s.LargeText = ChkLargeText.IsChecked == true;
        s.LargeRows = ChkLargeRows.IsChecked == true;
        s.BackgroundOpacity = Math.Round(SliderBgOpacity.Value / 100.0, 2);
        s.BackgroundBlurRadius = Math.Round(SliderBgBlur.Value, 1);

        s.RequestDeliveryReport = ChkDeliveryReport.IsChecked == true;
        s.SaveSentMessages = ChkSaveSent.IsChecked == true;
        s.ConfirmBeforeSend = ChkConfirmSend.IsChecked == true;
        s.EnableReceivePollingTimer = ChkPolling.IsChecked == true;

        s.EnableToastNotification = ChkToast.IsChecked == true;
        s.EnableBalloonNotification = ChkBalloon.IsChecked == true;
        s.NotifyOnDataClassChange = ChkDataClassNotify.IsChecked == true;

        s.ShowSignalStrength = ChkShowSignal.IsChecked == true;
        s.ShowUssdVirtualKeyboard = ChkUssdKeyboard.IsChecked == true;
        s.UssdBigEndian = ChkUssdBigEndian.IsChecked == true;

        s.DisabledModuleIds = ModulesTogglePanel.Children
            .OfType<CheckBox>()
            .Where(cb => cb.IsChecked != true && cb.Tag is string)
            .Select(cb => (string)cb.Tag)
            .ToList();

        bool visualChanged = prev.Theme != s.Theme || prev.Backdrop != s.Backdrop;
        _app.SettingsService.Save(s);
        if (visualChanged)
            WindowBackdropHelper.ApplyGlobal(s.Theme, s.Backdrop);
    }

    private void CategoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CategoryList.SelectedItem is not ListBoxItem item) return;
        string tag = item.Tag?.ToString() ?? "General";

        PanelGeneral.Visibility = tag == "General" ? Visibility.Visible : Visibility.Collapsed;
        PanelAppearance.Visibility = tag == "Appearance" ? Visibility.Visible : Visibility.Collapsed;
        PanelSms.Visibility = tag == "Sms" ? Visibility.Visible : Visibility.Collapsed;
        PanelNotification.Visibility = tag == "Notification" ? Visibility.Visible : Visibility.Collapsed;
        PanelNetwork.Visibility = tag == "Network" ? Visibility.Visible : Visibility.Collapsed;
        PanelDatabase.Visibility = tag == "Database" ? Visibility.Visible : Visibility.Collapsed;
        PanelModules.Visibility = tag == "Modules" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BtnOpenDbFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", _app.DataDirectory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"打开目录失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnImportDb_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择要恢复或导入的数据库文件",
            Filter = "支持的数据库文件 (*.db;*.wwandb.json;*.json)|*.db;*.wwandb.json;*.json|原版 MbnSms 数据库 (*.db)|*.db|本软件备份包 (*.wwandb.json)|*.wwandb.json|所有文件 (*.*)|*.*"
        };
        if (dlg.ShowDialog() == true)
            RunImport(dlg.FileName);
    }

    private void RunImport(string filePath)
    {
        try
        {
            var res = _app.DatabaseService.ImportAuto(filePath);
            TxtDbStatusHint.Text = $"恢复/导入成功！当前本地库共 {_app.DataStore.Messages.Count} 条短信/模板、{_app.DataStore.Contacts.Count} 位联系人。";
            MessageBox.Show(res.Summary, "数据库恢复 / 导入完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"恢复/导入失败:\n{ex.Message}", "失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnQuickBackup_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string path = _app.DatabaseService.CreateQuickBackup();
            TxtDbStatusHint.Text = LocalizationService.L($"✔ 备份完成，已保存至: {path}", $"✔ Backup saved to: {path}");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"备份失败:\n{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnPickIcon_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择自定义程序图标",
            Filter = "图标或图片 (*.ico;*.png;*.jpg;*.jpeg)|*.ico;*.png;*.jpg;*.jpeg"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            string ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
            string dest = Path.Combine(_app.DataDirectory, "custom_icon" + ext);
            File.Copy(dlg.FileName, dest, overwrite: true);
            var s = _app.Settings.Clone();
            s.CustomIconPath = dest;
            _app.SettingsService.Save(s);
            TxtCustomIcon.Text = dest;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"设置自定义图标失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnResetIcon_Click(object sender, RoutedEventArgs e)
    {
        var s = _app.Settings.Clone();
        s.CustomIconPath = string.Empty;
        _app.SettingsService.Save(s);
        TxtCustomIcon.Text = LocalizationService.L("（使用默认液态玻璃图标）", "(Default Liquid Glass Icon)");
    }

    private void BtnPickBg_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择自定义软件背景图",
            Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.bmp"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            string ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
            string dest = Path.Combine(_app.DataDirectory, "custom_bg" + ext);
            File.Copy(dlg.FileName, dest, overwrite: true);
            var s = _app.Settings.Clone();
            s.CustomBackgroundPath = dest;
            s.BackgroundOpacity = Math.Round(SliderBgOpacity.Value / 100.0, 2);
            s.BackgroundBlurRadius = Math.Round(SliderBgBlur.Value, 1);
            _app.SettingsService.Save(s);
            TxtCustomBg.Text = dest;
            SliderBgOpacity.IsEnabled = true;
            SliderBgBlur.IsEnabled = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"设置背景图失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnClearBg_Click(object sender, RoutedEventArgs e)
    {
        var s = _app.Settings.Clone();
        s.CustomBackgroundPath = string.Empty;
        _app.SettingsService.Save(s);
        TxtCustomBg.Text = LocalizationService.L("（无背景图）", "(None)");
        SliderBgOpacity.IsEnabled = false;
        SliderBgBlur.IsEnabled = false;
    }

    private void SliderBg_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtBgOpacityVal != null) TxtBgOpacityVal.Text = $"{SliderBgOpacity.Value:0}%";
        if (TxtBgBlurVal != null) TxtBgBlurVal.Text = $"{SliderBgBlur.Value:0}px";
        if (IsLoaded && _app.MainWindow is MainWindow mw)
            mw.PreviewBackgroundAdjustment(SliderBgOpacity.Value / 100.0, SliderBgBlur.Value);
    }

    private void BtnApply_Click(object sender, RoutedEventArgs e) => SaveUiToSettings();

    private void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        SaveUiToSettings();
        DialogResult = true;
    }
}
