using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Navigation;
using WwanSmsToolkit.Interop;

namespace WwanSmsToolkit.Views;

public partial class AboutWindow : Window
{
    public AboutWindow(App app)
    {
        InitializeComponent();
        WindowBackdropHelper.ApplyThemeAndBackdrop(this, app.Settings.Theme, app.Settings.Backdrop);

        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        string verText = ver != null ? $"v{ver.Major}.{ver.Minor}.{ver.Build}" : "v1.0.1";
        TxtTitleVersion.Text = $"WWAN SMS Toolkit {verText}";

        string arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => "ARM64",
            Architecture.X64 => "X64",
            Architecture.X86 => "X86",
            _ => RuntimeInformation.ProcessArchitecture.ToString().ToUpperInvariant()
        };
        TxtArch.Text = Services.LocalizationService.L($"运行架构：{arch}", $"Architecture: {arch}");
    }

    private void GithubLink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
            e.Handled = true;
        }
        catch { }
    }
}
