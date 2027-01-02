using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WwanSmsToolkit.Interop;

/// <summary>
/// 零 WinForms 依赖的原生 Win32 系统托盘图标与系统通知气泡辅助类（100% 兼容 ARM64 / x64）。
/// </summary>
public sealed class TrayIconHelper : IDisposable
{
    private const int WM_USER = 0x0400;
    private const int WM_TRAYICON = WM_USER + 0x101;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;
    private const int NIN_BALLOONUSERCLICK = WM_USER + 5;

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIM_SETVERSION = 0x00000004;

    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;
    private const uint NIF_INFO = 0x00000010;
    private const uint NIIF_INFO = 0x00000001;

    private const uint TPM_RIGHTBUTTON = 0x0002;
    private const uint TPM_RETURNCMD = 0x0100;
    private const uint MF_STRING = 0x00000000;
    private const uint MF_SEPARATOR = 0x00000800;

    private const int CMD_OPEN = 1001;
    private const int CMD_NEW_SMS = 1002;
    private const int CMD_SYNC = 1003;
    private const int CMD_EXIT = 1004;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenu(IntPtr hMenu, uint uFlags, int x, int y, int nReserved, IntPtr hWnd, IntPtr prcRect);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private HwndSource? _hwndSource;
    private NOTIFYICONDATA _nid;
    private bool _created;
    private string _lastTooltip = string.Empty;
    private IntPtr _ownedHIcon = IntPtr.Zero;

    public event Action? OpenRequested;
    public event Action? NewSmsRequested;
    public event Action? SyncSmsRequested;
    public event Action? ExitRequested;
    public event Action? NotificationClicked;

    public void Initialize(Window ownerWindow, string tooltip = "WWAN SMS Toolkit")
    {
        if (_created) return;

        var helper = new WindowInteropHelper(ownerWindow);
        IntPtr hwnd = helper.Handle;
        if (hwnd == IntPtr.Zero)
            hwnd = helper.EnsureHandle();

        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);

        IntPtr hIcon = LoadIcon(IntPtr.Zero, (IntPtr)32516); // IDI_INFORMATION fallback
        try
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath))
            {
                IntPtr extracted = ExtractAssociatedIcon(IntPtr.Zero, exePath, out _);
                if (extracted != IntPtr.Zero)
                {
                    hIcon = extracted;
                    _ownedHIcon = extracted;
                }
            }
        }
        catch { }

        string trimmedTip = tooltip.Length > 120 ? tooltip[..120] : tooltip;
        _lastTooltip = trimmedTip;

        _nid = new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = hwnd,
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = WM_TRAYICON,
            hIcon = hIcon,
            szTip = trimmedTip,
            szInfo = string.Empty,
            szInfoTitle = string.Empty
        };

        Shell_NotifyIcon(NIM_ADD, ref _nid);
        _nid.uTimeoutOrVersion = 4;
        Shell_NotifyIcon(NIM_SETVERSION, ref _nid);
        _created = true;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr ExtractAssociatedIcon(IntPtr hInst, string lpIconPath, out ushort lpiIcon);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImage(IntPtr hInst, string lpszName, uint uType, int cxDesired, int cyDesired, uint fuLoad);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern IntPtr CreateIconIndirect(ref ICONINFO piconinfo);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint cPlanes, uint cBitsPerPel, IntPtr lpvBits);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    public void UpdateIconFromFile(string? imagePath)
    {
        if (!_created) return;

        IntPtr newIcon = IntPtr.Zero;
        if (!string.IsNullOrWhiteSpace(imagePath) && File.Exists(imagePath))
        {
            try
            {
                if (imagePath.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
                {
                    newIcon = LoadImage(IntPtr.Zero, imagePath, 1 /* IMAGE_ICON */, 32, 32, 0x0010 /* LR_LOADFROMFILE */);
                }
                else
                {
                    newIcon = CreateHIconFromImageFile(imagePath, 32);
                }
            }
            catch { }
        }

        if (newIcon == IntPtr.Zero)
        {
            // 恢复默认 exe 图标
            try
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exePath))
                    newIcon = ExtractAssociatedIcon(IntPtr.Zero, exePath, out _);
            }
            catch { }
        }

        if (newIcon != IntPtr.Zero)
        {
            IntPtr oldOwned = _ownedHIcon;
            _ownedHIcon = newIcon;
            _nid.uFlags = NIF_ICON;
            _nid.hIcon = newIcon;
            Shell_NotifyIcon(NIM_MODIFY, ref _nid);
            if (oldOwned != IntPtr.Zero && oldOwned != newIcon)
                DestroyIcon(oldOwned);
        }
    }

    private static IntPtr CreateHIconFromImageFile(string path, int size)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.DecodePixelWidth = size;
        bmp.DecodePixelHeight = size;
        bmp.UriSource = new Uri(path, UriKind.Absolute);
        bmp.EndInit();
        bmp.Freeze();

        var formatted = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
        int w = formatted.PixelWidth;
        int h = formatted.PixelHeight;
        byte[] pixels = new byte[w * h * 4];
        formatted.CopyPixels(pixels, w * 4, 0);

        IntPtr colorBmp = IntPtr.Zero;
        IntPtr maskBmp = IntPtr.Zero;
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            colorBmp = CreateBitmap(w, h, 1, 32, handle.AddrOfPinnedObject());
            maskBmp = CreateBitmap(w, h, 1, 1, IntPtr.Zero);
            var ii = new ICONINFO { fIcon = true, hbmColor = colorBmp, hbmMask = maskBmp };
            return CreateIconIndirect(ref ii);
        }
        finally
        {
            handle.Free();
            if (colorBmp != IntPtr.Zero) DeleteObject(colorBmp);
            if (maskBmp != IntPtr.Zero) DeleteObject(maskBmp);
        }
    }

    public void UpdateTooltip(string tooltip)
    {
        if (!_created) return;
        string trimmed = tooltip.Length > 120 ? tooltip[..120] : tooltip;
        if (string.Equals(trimmed, _lastTooltip, StringComparison.Ordinal))
            return;
        _lastTooltip = trimmed;
        _nid.uFlags = NIF_TIP;
        _nid.szTip = trimmed;
        Shell_NotifyIcon(NIM_MODIFY, ref _nid);
    }

    public void ShowBalloon(string title, string message)
    {
        if (!_created) return;
        _nid.uFlags = NIF_INFO;
        _nid.szInfoTitle = title.Length > 60 ? title[..60] : title;
        _nid.szInfo = message.Length > 240 ? message[..240] : message;
        _nid.dwInfoFlags = NIIF_INFO;
        Shell_NotifyIcon(NIM_MODIFY, ref _nid);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_TRAYICON)
        {
            int evt = (int)(lParam.ToInt64() & 0xFFFF);
            if (evt == WM_LBUTTONDBLCLK)
            {
                OpenRequested?.Invoke();
                handled = true;
            }
            else if (evt == WM_RBUTTONUP)
            {
                ShowContextMenu(hwnd);
                handled = true;
            }
            else if (evt == NIN_BALLOONUSERCLICK)
            {
                NotificationClicked?.Invoke();
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    private void ShowContextMenu(IntPtr hwnd)
    {
        IntPtr menu = CreatePopupMenu();
        AppendMenu(menu, MF_STRING, (UIntPtr)CMD_OPEN, Services.LocalizationService.L("打开主窗口", "Open Main Window"));
        AppendMenu(menu, MF_STRING, (UIntPtr)CMD_NEW_SMS, Services.LocalizationService.L("新建短信...", "New SMS..."));
        AppendMenu(menu, MF_STRING, (UIntPtr)CMD_SYNC, Services.LocalizationService.L("立即同步短信", "Sync SMS Now"));
        AppendMenu(menu, MF_SEPARATOR, UIntPtr.Zero, null);
        AppendMenu(menu, MF_STRING, (UIntPtr)CMD_EXIT, Services.LocalizationService.L("退出程序", "Exit"));

        GetCursorPos(out var pt);
        SetForegroundWindow(hwnd);
        int cmd = TrackPopupMenu(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD, pt.X, pt.Y, 0, hwnd, IntPtr.Zero);
        DestroyMenu(menu);

        switch (cmd)
        {
            case CMD_OPEN: OpenRequested?.Invoke(); break;
            case CMD_NEW_SMS: NewSmsRequested?.Invoke(); break;
            case CMD_SYNC: SyncSmsRequested?.Invoke(); break;
            case CMD_EXIT: ExitRequested?.Invoke(); break;
        }
    }

    public void Dispose()
    {
        if (_created)
        {
            Shell_NotifyIcon(NIM_DELETE, ref _nid);
            _created = false;
        }
        if (_ownedHIcon != IntPtr.Zero)
        {
            DestroyIcon(_ownedHIcon);
            _ownedHIcon = IntPtr.Zero;
        }
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
    }
}
