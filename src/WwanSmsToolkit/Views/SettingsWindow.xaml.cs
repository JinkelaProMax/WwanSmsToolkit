using System.Diagnostics;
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
        TxtDbStatusHint.Text = $"当前本地库包含 {_app.DataStore.Messages.Count} 条短信/模板、{_app.DataStore.Contacts.Count} 位联系人。";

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
        var s = _app.Settings.Clone();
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

        _app.SettingsService.Save(s);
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
            TxtDbStatusHint.Text = $"已备份至: {path}";
            MessageBox.Show($"数据库备份成功！\n\n保存路径:\n{path}", "备份完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"备份失败:\n{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnApply_Click(object sender, RoutedEventArgs e) => SaveUiToSettings();

    private void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        SaveUiToSettings();
        DialogResult = true;
    }
}
