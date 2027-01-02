using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using WwanSmsToolkit.Interop;
using WwanSmsToolkit.Models;

namespace WwanSmsToolkit.Services;

/// <summary>
/// 基于 Windows 原生 wwanapi.dll (MBN COM API) 的移动宽带核心服务。
/// 100% 支持 ARM64 / x64 原生调用，无需任何第三方原生 DLL。
/// </summary>
public sealed class MbnWwanService : IMbnSmsEvents, IMbnSignalEvents, IMbnRegistrationEvents, IMbnDeviceServicesEvents, IDisposable
{
    private readonly LogService _log;
    private readonly DataStoreService _store;

    private IMbnInterfaceManager? _interfaceManager;
    private IMbnInterface? _activeInterface;
    private IMbnSms? _activeSms;
    private IMbnSignal? _activeSignal;
    private IMbnRegistration? _activeRegistration;
    private IMbnRadio? _activeRadio;

    private IMbnDeviceServicesManager? _dsManager;
    private IMbnDeviceService? _basicConnectExtService;
    private bool _dsSessionOpen;
    private bool _dsRetriedWithoutNr;

    // QMI-over-MBIM 握手测试临时状态
    private IMbnDeviceService? _qmiService;
    private readonly SemaphoreSlim _qmiTransportLock = new(1, 1);
    private TaskCompletionSource<(int Status, byte[]? Data)>? _qmiOpenTcs;
    private TaskCompletionSource<(int Status, byte[]? Data)>? _qmiCmdTcs;

    private IConnectionPoint? _smsCp;
    private int _smsCookie;
    private IConnectionPoint? _signalCp;
    private int _signalCookie;
    private IConnectionPoint? _regCp;
    private int _regCookie;
    private IConnectionPoint? _dsCp;
    private int _dsCookie;

    // 长短信分段重组缓存（含时间戳以便清理残缺分段）
    private readonly object _smsStateLock = new();
    private readonly Dictionary<string, (DateTime CreatedUtc, Dictionary<int, DecodedSmsPdu> Parts)> _multipartCache = new();
    private readonly Dictionary<uint, Action<bool, int>> _pendingSendCallbacks = new();

    private string _initialIccid = string.Empty;
    private string _initialProviderName = string.Empty;
    private volatile bool _simSwapNotified;
    private int _checkingSimSwap;

    private static void SafeReleaseComObject(object? obj)
    {
        if (obj == null) return;
        try
        {
            if (Marshal.IsComObject(obj))
                Marshal.ReleaseComObject(obj);
        }
        catch { }
    }

    private static void SafeFinalReleaseComObject(object? obj)
    {
        if (obj == null) return;
        try
        {
            if (Marshal.IsComObject(obj))
                Marshal.FinalReleaseComObject(obj);
        }
        catch { }
    }

    public WwanDeviceStatus Status { get; } = new();
    public string DetailedDeviceLog { get; private set; } = string.Empty;

    public event Action<SmsMessageItem>? NewSmsReceived;
    public event Action? StatusUpdated;
    public event Action<byte[]>? QmiIndicationReceived;
    public event Action? QmiTransportReset;
    public event Action<string, string>? SimCardChanged;

    public Task<bool> ConnectAsync() => Task.Run(Connect);

    public MbnWwanService(LogService log, DataStoreService store)
    {
        _log = log;
        _store = store;
    }

    public bool Connect()
    {
        Disconnect();
        try
        {
            _log.Info("正在初始化 Windows Mobile Broadband (MBN) COM 接口...");
            var mgrObj = new MbnInterfaceManagerClass();
            _interfaceManager = (IMbnInterfaceManager)mgrObj;

            int hr = _interfaceManager.GetInterfaces(out object[] interfaces);
            if (hr != 0 || interfaces == null || interfaces.Length == 0)
            {
                _log.Warn($"未检测到可用的 WWAN 移动宽带设备 (HRESULT=0x{hr:X8})。当前以离线/浏览模式运行。");
                ApplyOfflineStatusDefaults();
                BuildDeviceLog();
                StatusUpdated?.Invoke();
                return false;
            }

            _activeInterface = (IMbnInterface)interfaces[0];
            for (int i = 1; i < interfaces.Length; i++)
                SafeReleaseComObject(interfaces[i]);
            _activeSms = _activeInterface as IMbnSms;
            _activeSignal = _activeInterface as IMbnSignal;
            _activeRegistration = _activeInterface as IMbnRegistration;
            _activeRadio = _activeInterface as IMbnRadio;

            Status.IsConnected = true;
            RefreshDeviceStatus();
            SubscribeEvents();
            InitializeDeviceServicesFor5G();

            _log.Info($"已连接 WWAN 设备: {Status.Manufacturer} {Status.Model} (固件: {Status.Firmware})");
            return true;
        }
        catch (COMException cex)
        {
            _log.Warn($"无法连接 MBN 服务 (可能本机无 WWAN 网卡或 WwanSvc 未启动): 0x{cex.HResult:X8} - {cex.Message}");
            ApplyOfflineStatusDefaults(serviceUnavailable: true);
            BuildDeviceLog();
            StatusUpdated?.Invoke();
            return false;
        }
        catch (Exception ex)
        {
            _log.Error($"初始化 MBN 接口异常: {ex.Message}");
            Status.IsConnected = false;
            StatusUpdated?.Invoke();
            return false;
        }
    }

    public void Disconnect() => _ = DisconnectAndWaitAsync(0);

    public async Task DisconnectAndWaitAsync(int waitMs = 1500)
    {
        // 避免锁屏/休眠唤醒后在 UI 线程同步调用已失效 COM 代理的 CloseCommandSession / Unadvise 导致界面卡死
        var oldSmsCp = _smsCp; int oldSmsCookie = _smsCookie;
        var oldSigCp = _signalCp; int oldSigCookie = _signalCookie;
        var oldRegCp = _regCp; int oldRegCookie = _regCookie;
        var oldDsCp = _dsCp; int oldDsCookie = _dsCookie;
        var oldExtSvc = _basicConnectExtService;
        bool wasExtOpen = _dsSessionOpen;
        var oldQmiSvc = _qmiService;
        var oldDsMgr = _dsManager;
        var oldActiveInterface = _activeInterface;
        var oldInterfaceManager = _interfaceManager;

        _smsCp = null; _smsCookie = 0;
        _signalCp = null; _signalCookie = 0;
        _regCp = null; _regCookie = 0;
        _dsCp = null; _dsCookie = 0;
        _dsSessionOpen = false;
        _basicConnectExtService = null;
        _qmiService = null;
        _dsManager = null;
        _activeRadio = null;
        _activeRegistration = null;
        _activeSignal = null;
        _activeSms = null;
        _activeInterface = null;
        _interfaceManager = null;
        _qmiOpenTcs?.TrySetCanceled();
        _qmiCmdTcs?.TrySetCanceled();

        List<Action<bool, int>> abortedSendCallbacks;
        lock (_smsStateLock)
        {
            abortedSendCallbacks = _pendingSendCallbacks.Values.ToList();
            _pendingSendCallbacks.Clear();
            _multipartCache.Clear();
        }
        foreach (var cb in abortedSendCallbacks)
        {
            try { cb(false, unchecked((int)0x800704C7)); } catch { }
        }

        QmiTransportReset?.Invoke();

        var cleanupTask = Task.Run(() =>
        {
            try { if (oldSmsCp != null && oldSmsCookie != 0) oldSmsCp.Unadvise(oldSmsCookie); } catch { }
            try { if (oldSigCp != null && oldSigCookie != 0) oldSigCp.Unadvise(oldSigCookie); } catch { }
            try { if (oldRegCp != null && oldRegCookie != 0) oldRegCp.Unadvise(oldRegCookie); } catch { }
            try { if (oldDsCp != null && oldDsCookie != 0) oldDsCp.Unadvise(oldDsCookie); } catch { }
            try { if (wasExtOpen && oldExtSvc != null) oldExtSvc.CloseCommandSession(out _); } catch { }
            try { if (oldQmiSvc != null) oldQmiSvc.CloseCommandSession(out _); } catch { }
            SafeFinalReleaseComObject(oldSmsCp);
            SafeFinalReleaseComObject(oldSigCp);
            SafeFinalReleaseComObject(oldRegCp);
            SafeFinalReleaseComObject(oldDsCp);
            SafeFinalReleaseComObject(oldQmiSvc);
            SafeFinalReleaseComObject(oldExtSvc);
            SafeFinalReleaseComObject(oldDsMgr);
            SafeFinalReleaseComObject(oldActiveInterface);
            SafeFinalReleaseComObject(oldInterfaceManager);
        });

        Status.IsConnected = false;
        Status.ReadyState = LocalizationService.L("已停止", "Stopped");
        StatusUpdated?.Invoke();

        if (waitMs > 0)
            await Task.WhenAny(cleanupTask, Task.Delay(waitMs));
    }

    private void ResetStaleQmiTransport()
    {
        var oldDsCp = _dsCp; int oldDsCookie = _dsCookie;
        var oldQmiSvc = _qmiService;
        var oldDsMgr = _dsManager;
        _dsCp = null; _dsCookie = 0;
        _qmiService = null;
        _dsManager = null;
        _qmiOpenTcs?.TrySetCanceled();
        _qmiCmdTcs?.TrySetCanceled();
        QmiTransportReset?.Invoke();

        _ = Task.Run(() =>
        {
            try { if (oldDsCp != null && oldDsCookie != 0) oldDsCp.Unadvise(oldDsCookie); } catch { }
            try { if (oldQmiSvc != null) oldQmiSvc.CloseCommandSession(out _); } catch { }
            SafeFinalReleaseComObject(oldDsCp);
            SafeFinalReleaseComObject(oldQmiSvc);
            SafeFinalReleaseComObject(oldDsMgr);
        });
    }

    private void SubscribeEvents()
    {
        if (_interfaceManager is not IConnectionPointContainer cpc) return;
        try
        {
            Guid smsGuid = typeof(IMbnSmsEvents).GUID;
            cpc.FindConnectionPoint(ref smsGuid, out _smsCp);
            _smsCp?.Advise(this, out _smsCookie);

            Guid sigGuid = typeof(IMbnSignalEvents).GUID;
            cpc.FindConnectionPoint(ref sigGuid, out _signalCp);
            _signalCp?.Advise(this, out _signalCookie);

            Guid regGuid = typeof(IMbnRegistrationEvents).GUID;
            cpc.FindConnectionPoint(ref regGuid, out _regCp);
            _regCp?.Advise(this, out _regCookie);

            _log.Debug("已订阅 MBN 短信、信号、网络注册实时事件。");
        }
        catch (Exception ex)
        {
            _log.Warn($"订阅 MBN 事件时出现警告: {ex.Message}");
        }
    }

    private void UnsubscribeEvents()
    {
        try { if (_smsCp != null && _smsCookie != 0) _smsCp.Unadvise(_smsCookie); } catch { }
        try { if (_signalCp != null && _signalCookie != 0) _signalCp.Unadvise(_signalCookie); } catch { }
        try { if (_regCp != null && _regCookie != 0) _regCp.Unadvise(_regCookie); } catch { }
        try { if (_dsCp != null && _dsCookie != 0) _dsCp.Unadvise(_dsCookie); } catch { }
        _smsCp = null; _smsCookie = 0;
        _signalCp = null; _signalCookie = 0;
        _regCp = null; _regCookie = 0;
        _dsCp = null; _dsCookie = 0;
    }

    private void InitializeDeviceServicesFor5G()
    {
        if (string.IsNullOrWhiteSpace(Status.InterfaceId)) return;
        try
        {
            var dsObj = new MbnDeviceServicesManagerClass();
            _dsManager = (IMbnDeviceServicesManager)dsObj;

            if (_dsManager is IConnectionPointContainer cpc)
            {
                Guid dsGuid = typeof(IMbnDeviceServicesEvents).GUID;
                cpc.FindConnectionPoint(ref dsGuid, out _dsCp);
                _dsCp?.Advise(this, out _dsCookie);
            }

            int hr = _dsManager.GetDeviceServicesContext(Status.InterfaceId, out var ctx);
            if (hr != 0 || ctx == null)
            {
                _log.Debug($"[5G RF] 扩展基站服务不可用 (GetDeviceServicesContext=0x{hr:X8})，已启用 4G/5G RSRP 估算模型。");
                return;
            }

            try
            {
                hr = ctx.GetDeviceService(MbimCellParser.BasicConnectExtServiceUuid, out _basicConnectExtService);
                if (hr != 0 || _basicConnectExtService == null)
                {
                    _log.Debug($"[5G RF] 驱动未向用户态开放 MBIM BasicConnectExt 服务 (0x{hr:X8})，已启用 4G/5G RSRP 估算模型。");
                    return;
                }
            }
            finally
            {
                SafeReleaseComObject(ctx);
            }

            hr = _basicConnectExtService.OpenCommandSession(out uint reqId);
            _log.Debug($"[5G RF] 请求打开 MBIMEx 扩展射频会话 (hr=0x{hr:X8}, req={reqId})");
        }
        catch (Exception ex)
        {
            _log.Debug($"[5G RF] 初始化 MBIMEx 扩展信号服务跳过: {ex.Message}");
        }
    }

    public void RequestLive5GCellInfo()
    {
        if (!_dsSessionOpen || _basicConnectExtService == null) return;
        try
        {
            byte[] payload = MbimCellParser.BuildBaseStationsInfoRequest(includeNrCount: !_dsRetriedWithoutNr);
            int hr = _basicConnectExtService.QueryCommand(MbimCellParser.CidBaseStationsInfo, payload, out uint reqId);
            if (hr != 0)
                _log.Debug($"[5G RF] QueryCommand(BASE_STATIONS_INFO) 失败: 0x{hr:X8}");
        }
        catch (Exception ex)
        {
            _log.Debug($"[5G RF] 查询基站信息异常: {ex.Message}");
        }
    }

    /// <summary>底层能力探针：枚举所有 MBIM Device Services (含 QMI/AT 通道) 及系统 COM 串口</summary>
    public (bool QmiDetected, string Report) RunCapabilityProbe()
    {
        bool qmiDetected = false;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("=== WWAN 5G / QMI / AT 底层能力探针报告 ===");
        sb.AppendLine($"设备: {Status.Manufacturer} {Status.Model} (固件: {Status.Firmware})");
        sb.AppendLine($"数据类别: {Status.DataClass} | RawRSSI={Status.RawRssi}");
        sb.AppendLine();

        // 1. 枚举 MBIM Device Services
        sb.AppendLine("[1] MBIM Device Services 开放列表:");
        if (string.IsNullOrWhiteSpace(Status.InterfaceId))
        {
            sb.AppendLine("  (未连接 WWAN 接口)");
        }
        else
        {
            IMbnDeviceServicesManager? tempMgr = null;
            IMbnDeviceServicesContext? ctx = null;
            try
            {
                var mgr = _dsManager;
                if (mgr == null)
                {
                    tempMgr = (IMbnDeviceServicesManager)new MbnDeviceServicesManagerClass();
                    mgr = tempMgr;
                }
                int hr = mgr.GetDeviceServicesContext(Status.InterfaceId, out ctx);
                if (hr != 0 || ctx == null)
                {
                    sb.AppendLine($"  GetDeviceServicesContext 失败: HRESULT=0x{hr:X8}");
                }
                else
                {
                    int hr2 = ctx.EnumerateDeviceServices(out var services);
                    if (hr2 != 0)
                    {
                        sb.AppendLine($"  EnumerateDeviceServices 失败: HRESULT=0x{hr2:X8}");
                    }
                    else if (services == null || services.Length == 0)
                    {
                        sb.AppendLine("  (返回 0 个设备服务 — 驱动未向用户态暴露 MBIM Device Services)");
                    }
                    else
                    {
                        sb.AppendLine($"  共发现 {services.Length} 个设备服务:");
                        foreach (var svc in services)
                        {
                            string id = svc.deviceServiceID ?? "";
                            if (id.Contains("D1A30BC2", StringComparison.OrdinalIgnoreCase))
                                qmiDetected = true;
                            string label = IdentifyDeviceServiceUuid(id);
                            sb.AppendLine($"  - {id}  [{label}]  (Read={svc.dataReadSupported}, Write={svc.dataWriteSupported})");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine($"  枚举异常: {ex.Message}");
            }
            finally
            {
                SafeReleaseComObject(ctx);
                SafeReleaseComObject(tempMgr);
            }
        }

        sb.AppendLine();

        // 2. 扫描系统串口 (COM Port)
        sb.AppendLine("[2] 系统可用 COM 串口 (AT / DIAG / Modem):");
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
            if (key == null || key.ValueCount == 0)
            {
                sb.AppendLine("  (未检测到任何活动 COM 串口)");
            }
            else
            {
                foreach (var name in key.GetValueNames())
                {
                    var val = key.GetValue(name)?.ToString() ?? "";
                    sb.AppendLine($"  - {val}  ({name})");
                }
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine($"  读取串口列表失败: {ex.Message}");
        }

        string report = sb.ToString();
        _log.Info(Environment.NewLine + report);
        return (qmiDetected, report);
    }

    private static string IdentifyDeviceServiceUuid(string uuid)
    {
        string norm = uuid.Trim().Trim('{', '}').ToUpperInvariant();
        return norm switch
        {
            "D1A30BC2-F97A-6E43-BF65-C7E24FB0F0D3" => "★ Qualcomm QMI-over-MBIM (可做 5G Band/SINR/锁频/QCI!)",
            "3D01DCC5-FEF5-4D05-0D3A-BEF7058E9AAF" => "Microsoft Basic Connect Extensions (5G/基站扩展)",
            "A289CC33-BCBB-8B4F-B6B0-133EC2AAE6DF" => "MBIM Basic Connect",
            "533FBEEF-4F72-4107-B410-B7E165C64987" => "★ Qualcomm/Vendor AT-over-MBIM",
            "E550A0C8-5E82-479E-82F7-10ABF4C3351F" => "Microsoft Firmware ID",
            "883B7C26-985F-43FA-9804-27D7FB80959C" => "Microsoft Host Shutdown",
            "C08A26DD-7718-4382-8482-6E0D583C4D0E" => "Microsoft Device Reset",
            "C2F6588E-F037-4BC9-8665-F4D44BD09367" => "Microsoft UICC Low-Level Access",
            "68223D04-9F6C-4E0F-822D-28441FB72340" => "Microsoft SAR Control",
            "5967BDCC-7FD2-49A2-9F5C-B2E70E527DB3" => "Microsoft Modem Logging",
            "F85D46EF-AB26-4081-9868-4D183C0A3AEC" => "Qualcomm/OEM Vendor Service",
            _ => "厂商/系统自定义服务"
        };
    }

    /// <summary>确保 QMI-over-MBIM 命令会话已打开，并发送一条原始 QMI QMUX 帧（线程安全串行化）</summary>
    public async Task<byte[]?> SendRawQmiPacketAsync(byte[] qmiPacket, int timeoutMs = 6000)
    {
        const string qmiUuid = "{D1A30BC2-F97A-6E43-BF65-C7E24FB0F0D3}";
        if (string.IsNullOrWhiteSpace(Status.InterfaceId)) return null;

        await _qmiTransportLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var mgr = _dsManager ?? (IMbnDeviceServicesManager)new MbnDeviceServicesManagerClass();
            _dsManager = mgr;
            if (_dsCp == null && mgr is IConnectionPointContainer cpc)
            {
                Guid dsGuid = typeof(IMbnDeviceServicesEvents).GUID;
                cpc.FindConnectionPoint(ref dsGuid, out _dsCp);
                _dsCp?.Advise(this, out _dsCookie);
            }

            if (_qmiService == null)
            {
                int ctxHr = mgr.GetDeviceServicesContext(Status.InterfaceId, out var ctx);
                if (ctxHr != 0 || ctx == null)
                {
                    _log.Debug($"[QMI-TX] GetDeviceServicesContext 失败: hr=0x{ctxHr:X8}，重建通道");
                    ResetStaleQmiTransport();
                    return null;
                }
                try
                {
                    int svcHr = ctx.GetDeviceService(qmiUuid, out _qmiService);
                    if (svcHr != 0 || _qmiService == null)
                    {
                        _log.Debug($"[QMI-TX] GetDeviceService(QMI) 失败: hr=0x{svcHr:X8}，重建通道");
                        ResetStaleQmiTransport();
                        return null;
                    }
                }
                finally
                {
                    SafeReleaseComObject(ctx);
                }
            }

            int openCheckHr = _qmiService.get_IsCommandSessionOpen(out int isOpen);
            if (openCheckHr != 0)
            {
                _log.Debug($"[QMI-TX] 检测到失效 QMI COM 会话 (hr=0x{openCheckHr:X8})，自动重建通道...");
                ResetStaleQmiTransport();
                return null;
            }
            if (isOpen == 0)
            {
                _qmiOpenTcs = new TaskCompletionSource<(int, byte[]?)>(TaskCreationOptions.RunContinuationsAsynchronously);
                int openHr = _qmiService.OpenCommandSession(out _);
                // 0x8007139F (ERROR_INVALID_STATE) 表示 WwanSvc 中会话已处于打开状态，直接继续发送命令
                if (openHr != 0 && openHr != unchecked((int)0x8007139F))
                {
                    _log.Debug($"[QMI-TX] OpenCommandSession 同步失败: hr=0x{openHr:X8}，重建通道");
                    ResetStaleQmiTransport();
                    return null;
                }
                if (openHr == 0)
                {
                    int st;
                    try
                    {
                        (st, _) = await _qmiOpenTcs.Task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs)).ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                        _log.Debug($"[QMI-TX] OpenCommandSession 超时 ({timeoutMs}ms)，重建通道");
                        ResetStaleQmiTransport();
                        return null;
                    }
                    if (st != 0 && st != unchecked((int)0x8007139F))
                    {
                        _log.Debug($"[QMI-TX] OpenCommandSession 回调失败: status=0x{st:X8}，重建通道");
                        ResetStaleQmiTransport();
                        return null;
                    }
                }
            }

            _qmiCmdTcs = new TaskCompletionSource<(int, byte[]?)>(TaskCreationOptions.RunContinuationsAsynchronously);
            int setHr = _qmiService.SetCommand(1, qmiPacket, out _);
            if (setHr != 0)
            {
                _log.Debug($"[QMI-TX] SetCommand 同步失败: hr=0x{setHr:X8}，自动重建 QMI 会话");
                ResetStaleQmiTransport();
                return null;
            }
            int cmdSt;
            byte[]? data;
            try
            {
                (cmdSt, data) = await _qmiCmdTcs.Task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                _log.Debug($"[QMI-TX] 等待基带响应超时 ({timeoutMs}ms)，自动重建 QMI 会话");
                ResetStaleQmiTransport();
                return null;
            }
            if (cmdSt != 0)
            {
                _log.Debug($"[QMI-RX] 基带返回错误 status=0x{cmdSt:X8}，自动重建 QMI 会话");
                ResetStaleQmiTransport();
                return null;
            }
            return data;
        }
        catch (Exception ex)
        {
            _log.Debug($"[QMI-TX] COM 通道异常 ({ex.Message})，自动重建 QMI 会话");
            ResetStaleQmiTransport();
            return null;
        }
        finally
        {
            _qmiOpenTcs = null;
            _qmiCmdTcs = null;
            _qmiTransportLock.Release();
        }
    }

    public void ApplyQmiSnapshotToStatus(QmiRfSnapshot snap)
    {
        Status.HasLiveCellMetrics = snap.HasNr || snap.HasLte;
        if (snap.HasNr)
        {
            Status.NrBand = string.IsNullOrEmpty(snap.NrBandwidth) ? snap.NrBand : $"{snap.NrBand} ({snap.NrBandwidth})";
            Status.NrArfcn = snap.NrArfcn;
            Status.NrRsrpDbm = snap.NrRsrpDbm;
            Status.NrRsrqDb = snap.NrRsrqDb;
            // 若本次 SINR 为 DRX 休眠占位值而被过滤(null)，保留上一次有效 SINR，避免底栏闪烁为 "-"
            if (snap.NrSinrDb.HasValue)
                Status.NrSinrDb = snap.NrSinrDb;
        }
        if (snap.HasLte)
        {
            Status.LteBand = snap.LteBand;
            Status.LteEarfcn = snap.LteEarfcn;
            Status.LteRsrpDbm = snap.LteRsrpDbm;
            Status.LteRsrqDb = snap.LteRsrqDb;
        }
        if (snap.HasNr)
        {
            if (snap.ServingPci.HasValue) Status.NrPci = snap.ServingPci;
            if (snap.ServingTac.HasValue) Status.NrTac = snap.ServingTac;
            if (snap.ServingCellId.HasValue) Status.NrNci = snap.ServingCellId;
        }
        else
        {
            if (snap.ServingPci.HasValue) Status.LtePci = snap.ServingPci;
            if (snap.ServingTac.HasValue) Status.LteTac = snap.ServingTac;
            if (snap.ServingCellId.HasValue && snap.ServingCellId.Value <= uint.MaxValue) Status.LteCellId = (uint)snap.ServingCellId.Value;
        }

        UpdateComputedSignalMetrics();
        BuildDeviceLog();
        StatusUpdated?.Invoke();
    }

    /// <summary>只读握手测试：向高通 QMI-over-MBIM ({D1A30BC2-...}) 发送 QMI_CTL_GET_VERSION_INFO</summary>
    public async Task<(bool Passed, string Report)> TestQmiHandshakeAsync()
    {
        bool passed = false;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("=== Qualcomm QMI-over-MBIM 只读握手测试 ===");
        sb.AppendLine($"设备: {Status.Manufacturer} {Status.Model}");

        if (string.IsNullOrWhiteSpace(Status.InterfaceId))
        {
            sb.AppendLine("结果: 未连接 WWAN 设备。");
            return (false, sb.ToString());
        }

        byte[] qmiGetVersion = { 0x01, 0x0B, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x21, 0x00, 0x00, 0x00 };
        var respData = await SendRawQmiPacketAsync(qmiGetVersion, 5000);
        if (respData == null || respData.Length == 0)
        {
            sb.AppendLine("[失败] QMI 会话打开或握手响应失败/超时。");
        }
        else
        {
            passed = true;
            sb.AppendLine("[1/3] 获取 QMI DeviceService 对象: 成功");
            sb.AppendLine("[2/3] 打开 QMI 命令会话: 成功!");
            sb.AppendLine($"[3/3] ★ QMI 握手成功!! 收到基带响应 {respData.Length} 字节!");
            sb.AppendLine(ParseQmiVersionList(respData));
        }

        string report = sb.ToString();
        _log.Info(Environment.NewLine + report);
        return (passed, report);
    }

    private static string ParseQmiVersionList(byte[] data)
    {
        var sb = new System.Text.StringBuilder();
        try
        {
            // QMUX(6B) + QMI_CTL Header(6B: flags, txid, msgid[2], tlvlen[2]) = 12 bytes
            if (data.Length < 12) return $"  原始 Hex: {Convert.ToHexString(data)}";
            int pos = 12;
            while (pos + 3 <= data.Length)
            {
                byte tlvType = data[pos];
                ushort tlvLen = BitConverter.ToUInt16(data, pos + 1);
                pos += 3;
                if (pos + tlvLen > data.Length) break;

                if (tlvType == 0x01 && tlvLen >= 1)
                {
                    int count = data[pos];
                    sb.AppendLine($"  基带支持 {count} 个 QMI 服务 (部分核心服务):");
                    int p = pos + 1;
                    var core = new List<string>();
                    for (int i = 0; i < count && p + 5 <= pos + tlvLen; i++)
                    {
                        byte svcType = data[p];
                        ushort major = BitConverter.ToUInt16(data, p + 1);
                        ushort minor = BitConverter.ToUInt16(data, p + 3);
                        p += 5;
                        string? name = svcType switch
                        {
                            0x00 => "CTL",
                            0x01 => "WDS(数据/QCI)",
                            0x02 => "DMS(设备)",
                            0x03 => "NAS(5G射频/锁频)",
                            0x04 => "QOS",
                            0x05 => "WMS(短信)",
                            0x0B => "UIM(SIM/eSIM)",
                            0x10 => "LOC",
                            0x11 => "SAR",
                            _ => null
                        };
                        if (name != null) core.Add($"{name} v{major}.{minor}");
                    }
                    sb.AppendLine("  " + string.Join(" | ", core));
                }
                pos += tlvLen;
            }
            if (sb.Length == 0)
                sb.AppendLine($"  原始响应前 64B: {Convert.ToHexString(data, 0, Math.Min(64, data.Length))}");
        }
        catch
        {
            sb.AppendLine($"  原始响应前 64B: {Convert.ToHexString(data, 0, Math.Min(64, data.Length))}");
        }
        return sb.ToString();
    }

    public void RefreshDeviceStatus(bool forceRequeryInterface = false)
    {
        if (forceRequeryInterface)
        {
            MbnInterfaceManagerClass? mgr = null;
            try
            {
                mgr = new MbnInterfaceManagerClass();
                var imgr = (IMbnInterfaceManager)mgr;
                if (imgr.GetInterfaces(out object[] ifaces) == 0 && ifaces != null && ifaces.Length > 0)
                {
                    _activeInterface = (IMbnInterface)ifaces[0];
                    for (int i = 1; i < ifaces.Length; i++)
                        SafeReleaseComObject(ifaces[i]);
                    _activeSms = _activeInterface as IMbnSms;
                    _activeSignal = _activeInterface as IMbnSignal;
                    _activeRegistration = _activeInterface as IMbnRegistration;
                    _activeRadio = _activeInterface as IMbnRadio;
                }
            }
            catch (Exception ex)
            {
                _log.Debug($"重新获取 MBN 接口时跳过: {ex.Message}");
            }
            finally
            {
                SafeReleaseComObject(mgr);
            }
        }

        if (_activeInterface == null) return;
        string prevIccid = Status.SimIccId;

        try
        {
            if (_activeInterface.get_InterfaceID(out string id) == 0)
                Status.InterfaceId = id ?? "-";

            if (_activeInterface.GetInterfaceCapability(out var caps) == 0)
            {
                Status.Manufacturer = caps.manufacturer ?? "-";
                Status.Model = caps.model ?? "-";
                Status.Firmware = caps.firmwareInfo ?? "-";
                Status.DeviceId = caps.deviceID ?? "-";
            }

            if (_activeInterface.GetReadyState(out var ready) == 0)
                Status.ReadyState = FormatReadyState(ready);

            if (_activeInterface.GetSubscriberInformation(out var sub) == 0 && sub != null)
            {
                try
                {
                    if (sub.get_SubscriberID(out string imsi) == 0) Status.SubscriberId = imsi ?? "-";
                    if (sub.get_SimIccID(out string iccid) == 0) Status.SimIccId = iccid ?? "-";
                    if (sub.get_TelephoneNumbers(out string[] nums) == 0 && nums?.Length > 0)
                        Status.PhoneNumber = string.Join(", ", nums);
                    else
                        Status.PhoneNumber = "-";
                }
                finally
                {
                    SafeReleaseComObject(sub);
                }
            }

            if (_activeRegistration != null)
            {
                if (_activeRegistration.GetRegisterState(out var rs) == 0)
                    Status.RegisterState = FormatRegisterState(rs);
                if (_activeRegistration.GetProviderName(out string pname) == 0 && !string.IsNullOrWhiteSpace(pname))
                    Status.ProviderName = pname;
                if (_activeRegistration.GetProviderID(out string pid) == 0)
                    Status.ProviderId = pid ?? "-";
                if (_activeRegistration.GetCurrentDataClass(out uint dc) == 0)
                    Status.DataClass = FormatDataClass((MBN_DATA_CLASS)dc);
            }

            // 记录初始 SIM 卡 ICCID 与运营商名称，用于后续检测换卡
            if (string.IsNullOrEmpty(_initialIccid) && !string.IsNullOrEmpty(Status.SimIccId) && Status.SimIccId != "-")
            {
                _initialIccid = Status.SimIccId;
                _initialProviderName = !string.IsNullOrWhiteSpace(Status.ProviderName) && Status.ProviderName != "-"
                    ? Status.ProviderName
                    : LocalizationService.L("原运营商", "Previous Carrier");
            }
            else if (string.IsNullOrEmpty(_initialProviderName) || _initialProviderName == "-" ||
                     _initialProviderName == "原运营商" || _initialProviderName == "Previous Carrier")
            {
                if (!string.IsNullOrWhiteSpace(Status.ProviderName) && Status.ProviderName != "-")
                    _initialProviderName = Status.ProviderName;
            }

            // 检测到 SIM 换卡（ICCID 变化），通知 UI 提示用户重启软件
            if (!_simSwapNotified &&
                !string.IsNullOrEmpty(_initialIccid) &&
                !string.IsNullOrEmpty(Status.SimIccId) && Status.SimIccId != "-" &&
                !string.Equals(_initialIccid, Status.SimIccId, StringComparison.OrdinalIgnoreCase))
            {
                string oldCarrier = string.IsNullOrWhiteSpace(_initialProviderName) ? "-" : _initialProviderName;
                string newCarrier = !string.IsNullOrWhiteSpace(Status.ProviderName) && Status.ProviderName != "-"
                    ? Status.ProviderName
                    : LocalizationService.L("新运营商", "New Carrier");
                _simSwapNotified = true;
                _log.Info($"检测到 SIM 卡已由 {oldCarrier} 更换为 {newCarrier}，提示用户重启软件。");
                SimCardChanged?.Invoke(oldCarrier, newCarrier);
            }

            if (_activeSignal != null && _activeSignal.GetSignalStrength(out uint rssi) == 0)
            {
                Status.RawRssi = rssi;
                UpdateComputedSignalMetrics();
            }

            if (_activeRadio != null)
            {
                _activeRadio.get_SoftwareRadioState(out var sw);
                _activeRadio.get_HardwareRadioState(out var hw);
                Status.RadioState = LocalizationService.L(
                    $"软件: {(sw == MBN_RADIO.MBN_RADIO_ON ? "开" : "关")} / 硬件: {(hw == MBN_RADIO.MBN_RADIO_ON ? "开" : "关")}",
                    $"Software: {(sw == MBN_RADIO.MBN_RADIO_ON ? "On" : "Off")} / Hardware: {(hw == MBN_RADIO.MBN_RADIO_ON ? "On" : "Off")}");
            }

            if (_activeSms != null && _activeSms.GetSmsStatus(out var smsSt) == 0)
            {
                Status.SmsStoreStatus = LocalizationService.L(
                    $"Flag=0x{smsSt.flag:X}, 最新索引={smsSt.messageIndex}",
                    $"Flag=0x{smsSt.flag:X}, Latest Index={smsSt.messageIndex}");
            }
        }
        catch (Exception ex)
        {
            _log.Debug($"读取部分设备状态时发生异常: {ex.Message}");
        }

        BuildDeviceLog();
        StatusUpdated?.Invoke();
    }

    private void UpdateComputedSignalMetrics()
    {
        // 优先使用高通/MBIMEx 上报的真实 5G NR 或 LTE RSRP (dBm)
        int? realRsrp = Status.NrRsrpDbm ?? Status.LteRsrpDbm;
        if (realRsrp.HasValue)
        {
            Status.EffectiveRsrpDbm = realRsrp.Value;
            Status.IsRsrpEstimated = false;
            Status.SignalStrengthPercent = MbimCellParser.RsrpDbmToPercent(realRsrp.Value);
            return;
        }

        // 若当前为 4G LTE / 5G，但尚未收到扩展 RSRP，则按 4G/5G RSRP 曲线换算，避免老旧 RSSI/31 显示过低
        bool isLteOr5G = Status.DataClass.Contains("5G") || Status.DataClass.Contains("LTE");
        if (isLteOr5G)
        {
            var (estDbm, pct) = MbimCellParser.EstimateLteNrFromRawRssi(Status.RawRssi);
            Status.EffectiveRsrpDbm = Status.RawRssi == 99 || Status.RawRssi == 0 ? null : estDbm;
            Status.IsRsrpEstimated = true;
            Status.SignalStrengthPercent = pct;
        }
        else
        {
            Status.EffectiveRsrpDbm = Status.RawRssi == 99 ? null : -113 + (int)Status.RawRssi * 2;
            Status.IsRsrpEstimated = true;
            Status.SignalStrengthPercent = Status.RawRssi == 99 ? 0 : (int)Math.Clamp(Status.RawRssi * 100.0 / 31.0, 0, 100);
        }
    }

    public List<StatusKeyValueItem> GetStatusRows()
    {
        static string L(string zh, string en) => LocalizationService.L(zh, en);

        string rsrpDesc = Status.EffectiveRsrpDbm.HasValue
            ? $"{(Status.IsRsrpEstimated ? "≈" : "")}{Status.EffectiveRsrpDbm.Value} dBm"
            : "-";

        var rows = new List<StatusKeyValueItem>
        {
            new() { Category = L("硬件设备", "Hardware"), Name = L("制造商", "Manufacturer"), Value = Status.Manufacturer },
            new() { Category = L("硬件设备", "Hardware"), Name = L("型号", "Model"), Value = Status.Model },
            new() { Category = L("硬件设备", "Hardware"), Name = L("固件版本", "Firmware"), Value = Status.Firmware },
            new() { Category = L("硬件设备", "Hardware"), Name = L("设备 ID (IMEI)", "Device ID (IMEI)"), Value = Status.DeviceId },
            new() { Category = L("硬件设备", "Hardware"), Name = L("接口 GUID", "Interface GUID"), Value = Status.InterfaceId },
            new() { Category = "SIM / eSIM", Name = L("就绪状态", "Ready State"), Value = Status.ReadyState },
            new() { Category = "SIM / eSIM", Name = "IMSI", Value = Status.SubscriberId },
            new() { Category = "SIM / eSIM", Name = "ICCID", Value = Status.SimIccId },
            new() { Category = "SIM / eSIM", Name = L("本机号码", "Phone Number"), Value = Status.PhoneNumber },
            new() { Category = L("移动网络", "Cellular"), Name = L("运营商", "Carrier"), Value = $"{Status.ProviderName} ({Status.ProviderId})" },
            new() { Category = L("移动网络", "Cellular"), Name = L("注册状态", "Registration"), Value = Status.RegisterState },
            new() { Category = L("移动网络", "Cellular"), Name = L("当前数据类别", "Data Class"), Value = Status.DataClass },
            new() { Category = L("移动网络", "Cellular"), Name = L("综合信号强度", "Signal Strength"), Value = $"{Status.SignalStrengthPercent}% ({rsrpDesc}, RawRSSI={Status.RawRssi})" },
            new() { Category = L("移动网络", "Cellular"), Name = L("射频开关状态", "Radio State"), Value = Status.RadioState },
        };

        if (!string.IsNullOrEmpty(Status.NrBand) || Status.NrRsrpDbm.HasValue)
        {
            rows.Add(new() { Category = L("5G NR 射频", "5G NR RF"), Name = L("NR 频段 (Band)", "NR Band"), Value = $"{Status.NrBand} (NR-ARFCN={Status.NrArfcn})" });
            rows.Add(new() { Category = L("5G NR 射频", "5G NR RF"), Name = "NR RSRP", Value = Status.NrRsrpDbm.HasValue ? $"{Status.NrRsrpDbm.Value} dBm" : "-" });
            rows.Add(new() { Category = L("5G NR 射频", "5G NR RF"), Name = "NR RSRQ / SINR", Value = $"RSRQ: {(Status.NrRsrqDb.HasValue ? $"{Status.NrRsrqDb.Value:0.#} dB" : "-")}  |  SINR: {(Status.NrSinrDb.HasValue ? $"{Status.NrSinrDb.Value:0.#} dB" : "-")}" });
            rows.Add(new() { Category = L("5G NR 射频", "5G NR RF"), Name = "NR PCI / TAC / NCI", Value = $"PCI={Status.NrPci?.ToString() ?? "-"}, TAC={Status.NrTac?.ToString() ?? "-"}, NCI={Status.NrNci?.ToString() ?? "-"}" });
        }

        if (!string.IsNullOrEmpty(Status.LteBand) || Status.LteRsrpDbm.HasValue)
        {
            rows.Add(new() { Category = L("4G LTE 锚点/小区", "4G LTE Cell"), Name = L("LTE 频段 (Band)", "LTE Band"), Value = $"{Status.LteBand} (EARFCN={Status.LteEarfcn})" });
            rows.Add(new() { Category = L("4G LTE 锚点/小区", "4G LTE Cell"), Name = "LTE RSRP / RSRQ", Value = $"RSRP: {(Status.LteRsrpDbm.HasValue ? $"{Status.LteRsrpDbm.Value} dBm" : "-")}  |  RSRQ: {(Status.LteRsrqDb.HasValue ? $"{Status.LteRsrqDb.Value} dB" : "-")}" });
            rows.Add(new() { Category = L("4G LTE 锚点/小区", "4G LTE Cell"), Name = "LTE PCI / TAC / CellID", Value = $"PCI={Status.LtePci?.ToString() ?? "-"}, TAC={Status.LteTac?.ToString() ?? "-"}, CellID={Status.LteCellId?.ToString() ?? "-"}" });
        }

        rows.Add(new() { Category = L("短信存储", "SMS Store"), Name = L("SIM 短信状态", "SIM SMS Store"), Value = Status.SmsStoreStatus });
        return rows;
    }

    public void SynchronizeSms(MBN_SMS_FLAG flag = MBN_SMS_FLAG.MBN_SMS_FLAG_ALL)
    {
        if (_activeSms == null)
        {
            _log.Warn("未连接 WWAN 短信接口，无法同步短信。");
            return;
        }

        try
        {
            var filter = new MBN_SMS_FILTER { flag = flag, messageIndex = 0 };
            int hr = _activeSms.SmsRead(ref filter, MBN_SMS_FORMAT.MBN_SMS_FORMAT_PDU, out uint reqId);
            if (hr == 0)
                _log.Info($"已发起短信同步请求 (RequestID={reqId}, Flag={flag})");
            else
                _log.Warn($"发起短信读取失败: HRESULT=0x{hr:X8}");
        }
        catch (Exception ex)
        {
            _log.Error($"同步短信异常: {ex.Message}");
        }
    }

    public Task<bool> SendSmsAsync(string phoneNumber, string text, bool requestReport = false)
    {
        var tcs = new TaskCompletionSource<bool>();
        if (_activeSms == null)
        {
            _log.Warn("未连接 WWAN 短信接口，无法发送短信。");
            tcs.SetResult(false);
            return tcs.Task;
        }

        try
        {
            var pdus = PduCodec.EncodeSubmitPdus(phoneNumber, text, requestReport);
            _log.Info($"准备向 {phoneNumber} 发送短信，共 {pdus.Count} 段 PDU...");

            int remaining = pdus.Count;
            bool allOk = true;

            foreach (var pdu in pdus)
            {
                int hr = _activeSms.SmsSendPdu(pdu.PduHex, pdu.TpduLength, out uint reqId);
                if (hr != 0)
                {
                    _log.Error($"发送 PDU 失败: HRESULT=0x{hr:X8}");
                    tcs.TrySetResult(false);
                    return tcs.Task;
                }
                _log.Debug($"已提交短信段 RequestID={reqId}, TPDU={pdu.TpduLength}B");
                lock (_smsStateLock)
                {
                    _pendingSendCallbacks[reqId] = (ok, status) =>
                    {
                        if (!ok) allOk = false;
                        if (Interlocked.Decrement(ref remaining) == 0)
                            tcs.TrySetResult(allOk);
                    };
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error($"编码或发送短信异常: {ex.Message}");
            tcs.TrySetResult(false);
        }

        return tcs.Task;
    }

    public void DeleteSmsFromSim(uint simIndex)
    {
        if (_activeSms == null) return;
        try
        {
            var filter = new MBN_SMS_FILTER { flag = MBN_SMS_FLAG.MBN_SMS_FLAG_INDEX, messageIndex = simIndex };
            int hr = _activeSms.SmsDelete(ref filter, out uint reqId);
            _log.Info(hr == 0 ? $"已请求删除 SIM 卡短信索引 #{simIndex} (Req={reqId})" : $"删除 SIM 卡短信失败: 0x{hr:X8}");
        }
        catch (Exception ex)
        {
            _log.Error($"删除 SIM 卡短信异常: {ex.Message}");
        }
    }

    public void SetRadioState(bool turnOn)
    {
        if (_activeRadio == null)
        {
            _log.Warn("当前设备未暴露射频控制接口。");
            return;
        }
        int hr = _activeRadio.SetSoftwareRadioState(turnOn ? MBN_RADIO.MBN_RADIO_ON : MBN_RADIO.MBN_RADIO_OFF, out uint reqId);
        _log.Info(hr == 0 ? $"已请求{(turnOn ? "打开" : "关闭")}射频 (Req={reqId})" : $"射频控制失败: 0x{hr:X8}");
    }

    /// <summary>调试/演示：模拟接收一条新短信（方便无 WWAN 网卡的开发机测试通知与 UI）</summary>
    public void EmulateIncomingSms(string sender, string body)
    {
        var item = new SmsMessageItem
        {
            Folder = SmsFolder.Inbox,
            PhoneNumber = sender,
            Body = body,
            Timestamp = DateTime.Now,
            IsUnread = true,
            Status = "新短信(模拟)",
            Encoding = PduCodec.AnalyzeMessage(body).EncodingName
        };
        if (_store.AddOrUpdateSms(item))
        {
            _log.Info($"[模拟短信] 收到来自 {sender} 的短信");
            NewSmsReceived?.Invoke(item);
        }
    }

    // ================= COM 事件回调 =================

    public int OnSmsConfigurationChange(IMbnSms sms)
    {
        _log.Debug("MBN 事件: OnSmsConfigurationChange");
        return 0;
    }

    public int OnSetSmsConfigurationComplete(IMbnSms sms, uint requestID, int status)
    {
        _log.Debug($"MBN 事件: OnSetSmsConfigurationComplete Req={requestID}, Status=0x{status:X8}");
        return 0;
    }

    public int OnSmsSendComplete(IMbnSms sms, uint requestID, int status)
    {
        bool ok = status == 0;
        _log.Info($"短信发送完成: Req={requestID}, 结果={(ok ? "成功" : $"失败(0x{status:X8})")}");
        Action<bool, int>? cb = null;
        lock (_smsStateLock)
        {
            _pendingSendCallbacks.Remove(requestID, out cb);
        }
        cb?.Invoke(ok, status);
        return 0;
    }

    public int OnSmsReadComplete(IMbnSms sms, MBN_SMS_FORMAT smsFormat, object[] readMsgs, bool moreMsgs, uint requestID, int status)
    {
        _log.Info($"短信读取回调: Req={requestID}, 条数={readMsgs?.Length ?? 0}, More={moreMsgs}, Status=0x{status:X8}");
        if (readMsgs == null) return 0;

        try
        {
            if (status != 0) return 0;

            foreach (var obj in readMsgs)
            {
                if (obj is not IMbnSmsReadMsgPdu pduMsg) continue;
                try
                {
                    pduMsg.get_Index(out uint idx);
                    pduMsg.get_Status(out var msgStatus);
                    pduMsg.get_PduData(out string pduHex);

                    var decoded = PduCodec.DecodePdu(pduHex);
                    ProcessDecodedPdu(idx, msgStatus, decoded, isClass0: false, rawPdu: pduHex);
                }
                catch (Exception ex)
                {
                    _log.Error($"解析 PDU 短信失败: {ex.Message}");
                }
            }
        }
        finally
        {
            foreach (var obj in readMsgs)
                SafeReleaseComObject(obj);
        }
        return 0;
    }

    public int OnSmsNewClass0Message(IMbnSms sms, MBN_SMS_FORMAT smsFormat, object[] readMsgs)
    {
        _log.Info("收到 Class 0 闪信！");
        if (readMsgs == null) return 0;
        try
        {
            foreach (var obj in readMsgs)
            {
                if (obj is IMbnSmsReadMsgPdu pduMsg && pduMsg.get_PduData(out string pduHex) == 0)
                {
                    var decoded = PduCodec.DecodePdu(pduHex);
                    ProcessDecodedPdu(0, MBN_MSG_STATUS.MBN_MSG_STATUS_NEW, decoded, isClass0: true, rawPdu: pduHex);
                }
            }
        }
        finally
        {
            foreach (var obj in readMsgs)
                SafeReleaseComObject(obj);
        }
        return 0;
    }

    public int OnSmsDeleteComplete(IMbnSms sms, uint requestID, int status)
    {
        _log.Info($"SIM 卡短信删除完成: Req={requestID}, Status=0x{status:X8}");
        return 0;
    }

    public int OnSmsStatusChange(IMbnSms sms)
    {
        _log.Info("检测到 SIM 卡新短信到达事件，自动读取新短信...");
        SynchronizeSms(MBN_SMS_FLAG.MBN_SMS_FLAG_NEW);
        return 0;
    }

    public int OnSignalStateChange(IMbnSignal newInterface)
    {
        RefreshDeviceStatus();
        return 0;
    }

    public int OnRegisterModeAvailable(IMbnRegistration newInterface) => 0;

    /// <summary>
    /// 轻量级只读检测 SIM 卡是否发生热插拔更换（不修改当前运行中的 COM 句柄），
    /// 若检测到 ICCID 变化则触发 SimCardChanged 事件提示重启软件。
    /// 每次检测结束后均显式释放临时 COM 对象，防止长期轮询导致原生 COM/RPC 句柄与内存泄漏。
    /// </summary>
    public void CheckForSimSwap()
    {
        if (_simSwapNotified || string.IsNullOrEmpty(_initialIccid)) return;
        if (Interlocked.Exchange(ref _checkingSimSwap, 1) != 0) return;

        MbnInterfaceManagerClass? mgr = null;
        object[]? ifaces = null;
        IMbnSubscriberInformation? sub = null;
        try
        {
            mgr = new MbnInterfaceManagerClass();
            var imgr = (IMbnInterfaceManager)mgr;
            if (imgr.GetInterfaces(out ifaces) != 0 || ifaces == null || ifaces.Length == 0)
                return;

            var iface = (IMbnInterface)ifaces[0];
            if (iface.GetSubscriberInformation(out sub) != 0 || sub == null)
                return;

            if (sub.get_SimIccID(out string newIccid) != 0 || string.IsNullOrWhiteSpace(newIccid) || newIccid == "-")
                return;

            if (string.Equals(newIccid, _initialIccid, StringComparison.OrdinalIgnoreCase))
                return;

            string newCarrier = string.Empty;
            if (iface is IMbnRegistration reg)
            {
                // 换卡刚注网时运营商名可能延迟 1~2 秒就绪，稍作等待以便展示准确名称
                for (int i = 0; i < 4; i++)
                {
                    if (reg.GetProviderName(out string pname) == 0 && !string.IsNullOrWhiteSpace(pname))
                    {
                        newCarrier = pname;
                        break;
                    }
                    Thread.Sleep(500);
                }
            }

            if (string.IsNullOrWhiteSpace(newCarrier))
                newCarrier = LocalizationService.L("新运营商", "New Carrier");

            string oldCarrier = string.IsNullOrWhiteSpace(_initialProviderName)
                ? LocalizationService.L("原运营商", "Previous Carrier")
                : _initialProviderName;

            if (_simSwapNotified) return;
            _simSwapNotified = true;
            _log.Info($"检测到 SIM 卡已由 {oldCarrier} 更换为 {newCarrier}，提示用户重启软件。");
            SimCardChanged?.Invoke(oldCarrier, newCarrier);
        }
        catch (Exception ex)
        {
            _log.Debug($"SIM 换卡检测跳过: {ex.Message}");
        }
        finally
        {
            SafeReleaseComObject(sub);
            if (ifaces != null)
            {
                foreach (var obj in ifaces)
                    SafeReleaseComObject(obj);
            }
            SafeReleaseComObject(mgr);
            Interlocked.Exchange(ref _checkingSimSwap, 0);
        }
    }

    public int OnRegisterStateChange(IMbnRegistration newInterface)
    {
        RefreshDeviceStatus();
        _ = Task.Run(CheckForSimSwap);
        return 0;
    }

    public int OnPacketServiceStateChange(IMbnRegistration newInterface)
    {
        RefreshDeviceStatus();
        return 0;
    }

    public int OnSetRegisterModeComplete(IMbnRegistration newInterface, uint requestID, int status) => 0;

    // ================= IMbnDeviceServicesEvents (5G NR / LTE 实时基站射频) =================

    public int OnQuerySupportedCommandsComplete(IMbnDeviceService deviceService, uint[] commandIDList, int status, uint requestID) => 0;

    public int OnOpenCommandSessionComplete(IMbnDeviceService deviceService, int status, uint requestID)
    {
        if (IsQmiService(deviceService) && _qmiOpenTcs != null)
        {
            _qmiOpenTcs.TrySetResult((status, null));
            return 0;
        }

        if (status == 0)
        {
            _dsSessionOpen = true;
            _log.Debug("[5G RF] MBIMEx 扩展信号会话已就绪，开始读取真实 5G NR / LTE 射频参数...");
            RequestLive5GCellInfo();
        }
        else
        {
            _log.Debug($"[5G RF] 打开 MBIMEx 扩展射频会话受限 (status=0x{status:X8})，已自动使用 4G/5G RSRP 估算模型。");
        }
        return 0;
    }

    public int OnCloseCommandSessionComplete(IMbnDeviceService deviceService, int status, uint requestID)
    {
        if (!IsQmiService(deviceService))
            _dsSessionOpen = false;
        return 0;
    }

    public int OnSetCommandComplete(IMbnDeviceService deviceService, uint responseID, byte[] deviceServiceData, int status, uint requestID)
    {
        if (IsQmiService(deviceService) && _qmiCmdTcs != null)
        {
            _qmiCmdTcs.TrySetResult((status, deviceServiceData));
        }
        return 0;
    }

    private static bool IsQmiService(IMbnDeviceService? svc)
    {
        if (svc == null) return false;
        try
        {
            if (svc.get_DeviceServiceID(out string id) == 0 && !string.IsNullOrEmpty(id))
                return id.Contains("D1A30BC2", StringComparison.OrdinalIgnoreCase);
        }
        catch { }
        return false;
    }

    public int OnQueryCommandComplete(IMbnDeviceService deviceService, uint responseID, byte[] deviceServiceData, int status, uint requestID)
    {
        if (responseID != MbimCellParser.CidBaseStationsInfo) return 0;

        if (status != 0)
        {
            _log.Debug($"[5G RF] BASE_STATIONS_INFO 返回状态 0x{status:X8}");
            if (!_dsRetriedWithoutNr)
            {
                _dsRetriedWithoutNr = true;
                RequestLive5GCellInfo();
            }
            return 0;
        }

        try
        {
            var parsed = MbimCellParser.ParseBaseStationsInfo(deviceServiceData);
            Status.HasLiveCellMetrics = parsed.HasNr || parsed.HasLte;

            Status.NrBand = parsed.NrBand;
            Status.NrArfcn = parsed.NrArfcn;
            Status.NrRsrpDbm = parsed.NrRsrpDbm;
            Status.NrRsrqDb = parsed.NrRsrqDb;
            Status.NrSinrDb = parsed.NrSinrDb;
            Status.NrPci = parsed.NrPci;
            Status.NrTac = parsed.NrTac;
            Status.NrNci = parsed.NrNci;

            Status.LteBand = parsed.LteBand;
            Status.LteEarfcn = parsed.LteEarfcn;
            Status.LteRsrpDbm = parsed.LteRsrpDbm;
            Status.LteRsrqDb = parsed.LteRsrqDb;
            Status.LtePci = parsed.LtePci;
            Status.LteTac = parsed.LteTac;
            Status.LteCellId = parsed.LteCellId;

            UpdateComputedSignalMetrics();
            BuildDeviceLog();
            StatusUpdated?.Invoke();

            _log.Debug($"[5G RF] 已更新真实射频数据 ({deviceServiceData?.Length ?? 0}B): {Status.StatusBarRfDetails} ({Status.SignalStrengthPercent}%)");
        }
        catch (Exception ex)
        {
            _log.Debug($"[5G RF] 解析基站数据异常: {ex.Message}");
        }
        return 0;
    }

    public int OnEventNotification(IMbnDeviceService deviceService, uint eventID, byte[] deviceServiceData)
    {
        if (IsQmiService(deviceService) && deviceServiceData != null && deviceServiceData.Length > 0)
        {
            QmiIndicationReceived?.Invoke(deviceServiceData);
        }
        return 0;
    }
    public int OnOpenDataSessionComplete(IMbnDeviceService deviceService, int status, uint requestID) => 0;
    public int OnCloseDataSessionComplete(IMbnDeviceService deviceService, int status, uint requestID) => 0;
    public int OnWriteDataComplete(IMbnDeviceService deviceService, int status, uint requestID) => 0;
    public int OnReadData(IMbnDeviceService deviceService, byte[] deviceServiceData) => 0;
    public int OnInterfaceStateChange(string interfaceID, uint stateChange) => 0;

    private void ProcessDecodedPdu(uint simIndex, MBN_MSG_STATUS msgStatus, DecodedSmsPdu decoded, bool isClass0, string? rawPdu = null)
    {
        string finalBody = decoded.Body;
        int totalParts = decoded.TotalParts;

        if (decoded.IsMultipart && decoded.TotalParts > 1)
        {
            string key = $"{decoded.Sender}_{decoded.ConcatRef}_{decoded.TotalParts}";
            lock (_smsStateLock)
            {
                var now = DateTime.UtcNow;
                if (_multipartCache.Count > 32)
                {
                    var expired = _multipartCache
                        .Where(kv => (now - kv.Value.CreatedUtc).TotalMinutes > 30)
                        .Select(kv => kv.Key)
                        .ToList();
                    foreach (var k in expired) _multipartCache.Remove(k);
                }

                if (!_multipartCache.TryGetValue(key, out var entry))
                {
                    entry = (now, new Dictionary<int, DecodedSmsPdu>());
                    _multipartCache[key] = entry;
                }
                entry.Parts[decoded.PartNumber] = decoded;

                if (entry.Parts.Count < decoded.TotalParts)
                    return; // 等待其余分段到达

                finalBody = string.Concat(entry.Parts.OrderBy(kv => kv.Key).Select(kv => kv.Value.Body));
                _multipartCache.Remove(key);
            }
        }

        var folder = decoded.IsStatusReport ? SmsFolder.Reports : msgStatus switch
        {
            MBN_MSG_STATUS.MBN_MSG_STATUS_SENT => SmsFolder.Sent,
            MBN_MSG_STATUS.MBN_MSG_STATUS_DRAFT => SmsFolder.Drafts,
            _ => SmsFolder.Inbox
        };

        var item = new SmsMessageItem
        {
            SimIndex = simIndex > 0 ? simIndex : null,
            Folder = folder,
            Timestamp = decoded.Timestamp,
            PhoneNumber = decoded.Sender,
            Body = finalBody,
            IsUnread = msgStatus == MBN_MSG_STATUS.MBN_MSG_STATUS_NEW,
            IsFlashClass0 = isClass0,
            Encoding = decoded.Encoding,
            TotalParts = totalParts,
            RawPdu = rawPdu,
            Status = isClass0 ? "闪信" : msgStatus switch
            {
                MBN_MSG_STATUS.MBN_MSG_STATUS_NEW => "未读",
                MBN_MSG_STATUS.MBN_MSG_STATUS_OLD => "已读",
                MBN_MSG_STATUS.MBN_MSG_STATUS_SENT => "已发送",
                MBN_MSG_STATUS.MBN_MSG_STATUS_DRAFT => "草稿",
                _ => "正常"
            }
        };

        bool added = _store.AddOrUpdateSms(item);
        if (added && folder == SmsFolder.Inbox && (item.IsUnread || isClass0))
        {
            NewSmsReceived?.Invoke(item);
        }
    }

    private bool _offlineServiceUnavailable;

    private void ApplyOfflineStatusDefaults(bool serviceUnavailable = false)
    {
        _offlineServiceUnavailable = serviceUnavailable;
        Status.IsConnected = false;
        Status.Manufacturer = serviceUnavailable
            ? LocalizationService.L("WWAN 服务不可用", "WWAN Service Unavailable")
            : LocalizationService.L("未检测到 WWAN 设备", "No WWAN Modem Detected");
        Status.Model = LocalizationService.L("离线模式", "Offline Mode");
        Status.ReadyState = LocalizationService.L("未连接", "Disconnected");
        Status.ProviderName = LocalizationService.L("无服务", "No Service");
        Status.RegisterState = LocalizationService.L("未注册", "Not Registered");
        Status.DataClass = LocalizationService.L("无", "None");
        Status.RadioState = LocalizationService.L("未知", "Unknown");
    }

    public void RebuildLocalizedDeviceLog()
    {
        if (!Status.IsConnected)
            ApplyOfflineStatusDefaults(_offlineServiceUnavailable);
        BuildDeviceLog();
    }

    private void BuildDeviceLog()
    {
        static string L(string zh, string en) => LocalizationService.L(zh, en);

        DetailedDeviceLog = string.Join(Environment.NewLine,
            $"{L("检测时间", "Timestamp")}: {DateTime.Now:yyyy-MM-dd HH:mm:ss}",
            $"{L("进程架构", "Process Arch")}: {RuntimeInformation.ProcessArchitecture} (OS: {RuntimeInformation.OSArchitecture})",
            $"{L("连接状态", "Connection")}: {(Status.IsConnected ? L("已连接", "Connected") : L("未连接 / 离线", "Disconnected / Offline"))}",
            $"{L("制造商:  ", "Manufacturer:")} {Status.Manufacturer}",
            $"{L("型号:    ", "Model:       ")} {Status.Model}",
            $"{L("固件:    ", "Firmware:    ")} {Status.Firmware}",
            $"IMEI:     {Status.DeviceId}",
            $"IMSI:     {Status.SubscriberId}",
            $"ICCID:    {Status.SimIccId}",
            $"{L("运营商:  ", "Carrier:     ")} {Status.ProviderName} ({Status.ProviderId})",
            $"{L("注册状态", "Registration")}: {Status.RegisterState}",
            $"{L("数据类别", "Data Class")}:   {Status.DataClass}",
            $"{L("信号强度", "Signal")}:       {Status.SignalStrengthPercent}% (RSRP={(Status.EffectiveRsrpDbm.HasValue ? $"{(Status.IsRsrpEstimated ? "≈" : "")}{Status.EffectiveRsrpDbm.Value} dBm" : "-")}, RawRSSI={Status.RawRssi})",
            $"5G NR:    {(string.IsNullOrEmpty(Status.NrBand) ? "-" : $"{Status.NrBand}, ARFCN={Status.NrArfcn}, RSRP={Status.NrRsrpDbm} dBm, RSRQ={Status.NrRsrqDb} dB, SINR={Status.NrSinrDb} dB, PCI={Status.NrPci}")}",
            $"4G LTE:   {(string.IsNullOrEmpty(Status.LteBand) ? "-" : $"{Status.LteBand}, EARFCN={Status.LteEarfcn}, RSRP={Status.LteRsrpDbm} dBm, RSRQ={Status.LteRsrqDb} dB, PCI={Status.LtePci}")}",
            $"{L("射频状态", "Radio State")}:  {Status.RadioState}",
            $"{L("短信存储", "SMS Store")}:    {Status.SmsStoreStatus}");
    }

    private static string FormatReadyState(MBN_READY_STATE s) => s switch
    {
        MBN_READY_STATE.MBN_READY_STATE_INITIALIZED => LocalizationService.L("已就绪", "Ready"),
        MBN_READY_STATE.MBN_READY_STATE_SIM_NOT_INSERTED => LocalizationService.L("未插入 SIM 卡", "SIM Not Inserted"),
        MBN_READY_STATE.MBN_READY_STATE_BAD_SIM => LocalizationService.L("SIM 卡异常", "Bad SIM"),
        MBN_READY_STATE.MBN_READY_STATE_DEVICE_LOCKED => LocalizationService.L("设备已锁定 (需 PIN)", "Device Locked (PIN Required)"),
        MBN_READY_STATE.MBN_READY_STATE_NO_ESIM_PROFILE => LocalizationService.L("无激活 eSIM 配置文件", "No Active eSIM Profile"),
        MBN_READY_STATE.MBN_READY_STATE_OFF => LocalizationService.L("已关闭", "Off"),
        _ => s.ToString()
    };

    private static string FormatRegisterState(MBN_REGISTER_STATE s) => s switch
    {
        MBN_REGISTER_STATE.MBN_REGISTER_STATE_HOME => LocalizationService.L("已注册 (本地网络)", "Registered (Home)"),
        MBN_REGISTER_STATE.MBN_REGISTER_STATE_ROAMING => LocalizationService.L("已注册 (漫游)", "Registered (Roaming)"),
        MBN_REGISTER_STATE.MBN_REGISTER_STATE_SEARCHING => LocalizationService.L("正在搜网...", "Searching..."),
        MBN_REGISTER_STATE.MBN_REGISTER_STATE_DENIED => LocalizationService.L("注册被拒", "Denied"),
        MBN_REGISTER_STATE.MBN_REGISTER_STATE_DEREGISTERED => LocalizationService.L("未注册", "Deregistered"),
        _ => LocalizationService.L("未知", "Unknown")
    };

    private static string FormatDataClass(MBN_DATA_CLASS dc)
    {
        if (dc.HasFlag(MBN_DATA_CLASS.MBN_DATA_CLASS_5G_SA)) return "5G SA";
        if (dc.HasFlag(MBN_DATA_CLASS.MBN_DATA_CLASS_5G_NSA)) return "5G NSA";
        if (dc.HasFlag(MBN_DATA_CLASS.MBN_DATA_CLASS_LTE)) return "4G LTE";
        if (dc.HasFlag(MBN_DATA_CLASS.MBN_DATA_CLASS_HSDPA) || dc.HasFlag(MBN_DATA_CLASS.MBN_DATA_CLASS_UMTS)) return "3G";
        if (dc.HasFlag(MBN_DATA_CLASS.MBN_DATA_CLASS_EDGE) || dc.HasFlag(MBN_DATA_CLASS.MBN_DATA_CLASS_GPRS)) return "2G";
        return "无数据网络";
    }

    public void Dispose() => Disconnect();
}
