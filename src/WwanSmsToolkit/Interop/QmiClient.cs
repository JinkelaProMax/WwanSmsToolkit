using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using WwanSmsToolkit.Services;

namespace WwanSmsToolkit.Interop;

public class QmiRfSnapshot
{
    // 5G NR
    public bool HasNr { get; set; }
    public string NrBand { get; set; } = string.Empty;
    public uint NrArfcn { get; set; }
    public string NrBandwidth { get; set; } = string.Empty;
    public int? NrRsrpDbm { get; set; }
    public double? NrRsrqDb { get; set; }
    public double? NrSinrDb { get; set; }

    // 4G LTE
    public bool HasLte { get; set; }
    public string LteBand { get; set; } = string.Empty;
    public uint LteEarfcn { get; set; }
    public string LteBandwidth { get; set; } = string.Empty;
    public int? LteRsrpDbm { get; set; }
    public int? LteRsrqDb { get; set; }
    public double? LteSnrDb { get; set; }
    public int? LteRssiDbm { get; set; }

    // Cell ID / PCI / TAC
    public uint? ServingPci { get; set; }
    public uint? ServingTac { get; set; }
    public ulong? ServingCellId { get; set; }

    // WDS / QoS / QCI
    public string Apn { get; set; } = "-";
    public string IpAddress { get; set; } = "-";
    public uint? Mtu { get; set; }
    public double? MaxTxMbps { get; set; }
    public double? MaxRxMbps { get; set; }
    public double? LiveTxMbps { get; set; }
    public double? LiveRxMbps { get; set; }
    public int? Qci { get; set; }
    public string RawDiagnostic { get; set; } = string.Empty;
}

public enum PreferredRatMode
{
    Auto5G4G,
    Nr5GOnly,
    Lte4GOnly
}

public class QmiSatelliteItem
{
    public string System { get; set; } = "-";
    public ushort SvId { get; set; }
    public string Status { get; set; } = "-";
    public string SnrText { get; set; } = "-";
    public string ElevationText { get; set; } = "-";
    public string AzimuthText { get; set; } = "-";
    public double SnrValue { get; set; }
    public double ElevationDeg { get; set; }
    public double AzimuthDeg { get; set; }
    public bool HasAlmanac { get; set; }
    public bool HasEphemeris { get; set; }
    public bool UsedInFix { get; set; }

    public string AlmanacMark => HasAlmanac ? "✔" : "-";
    public string EphemerisMark => HasEphemeris ? "✔" : "-";
    public string UsedMark => UsedInFix ? "✔" : "-";
    public string DisplaySystem => Services.LocalizationService.IsEnglish && System == "北斗" ? "BeiDou" : System;
    public System.Windows.Media.ImageSource FlagIcon => Helpers.FlagIconHelper.GetFlagForConstellation(System);
}

public class QmiGnssFix
{
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public string SessionStatus { get; set; } = "未启动";
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public double? AltitudeMeters { get; set; }
    public double? HeadingDeg { get; set; }
    public double? SpeedMps { get; set; }
    public double? SpeedKmh { get; set; }
    public double? AccuracyMeters { get; set; }
    public int SatellitesInView { get; set; }
    public int SatellitesTracked { get; set; }
    public int SatellitesUsed { get; set; }
    public string Constellations { get; set; } = "-";
    public List<QmiSatelliteItem> Satellites { get; set; } = new();
}

public class QmiSimSlotInfo
{
    public int SlotNumber { get; set; }
    public string PhysicalStatus { get; set; } = "-";
    public string LogicalStatus { get; set; } = "-";
    public string IccId { get; set; } = "-";
    public bool IsActive { get; set; }
}

public class QmiHardwareHealth
{
    public string SarState { get; set; } = "-";
    public double? TxPowerDbm { get; set; }
    public string Temperatures { get; set; } = "-";
    public string PinStatus { get; set; } = "-";
    public List<QmiSimSlotInfo> Slots { get; set; } = new();
}

/// <summary>
/// 高通 QMI-over-MBIM 客户端引擎（通过 MbnWwanService 的 QMI 通道收发原生 QMUX 帧）。
/// 支持 NAS (0x03)、WDS (0x01)、DMS (0x02)、VOICE (0x09)、UIM (0x0B)、LOC (0x10)、SAR (0x11)、TS (0x17)。
/// </summary>
public class QmiClient
{
    private const byte SVC_CTL = 0x00;
    private const byte SVC_WDS = 0x01;
    private const byte SVC_DMS = 0x02;
    private const byte SVC_NAS = 0x03;
    private const byte SVC_VOICE = 0x09;
    private const byte SVC_UIM = 0x0B;
    private const byte SVC_LOC = 0x10;
    private const byte SVC_SAR = 0x11;
    private const byte SVC_TS = 0x17;

    private readonly MbnWwanService _wwan;
    private readonly LogService _log;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private byte _ctlTxId = 2;
    private ushort _svcTxId = 1;
    private readonly ConcurrentDictionary<byte, byte> _clientIds = new();
    private readonly QmiGnssFix _latestGnss = new();
    private readonly HashSet<ushort> _usedSvIds = new();
    private readonly string? _clientCachePath;
    private bool _orphansReclaimed;
    private bool _loggedSvSample;
    private ushort _lastClientIdError;
    private volatile bool _gnssActive;

    public ushort LastClientIdError => _lastClientIdError;
    public event Action<QmiGnssFix>? GnssUpdated;

    public QmiClient(MbnWwanService wwan, LogService log, string? dataDirectory = null)
    {
        _wwan = wwan;
        _log = log;
        if (!string.IsNullOrWhiteSpace(dataDirectory))
            _clientCachePath = Path.Combine(dataDirectory, "qmi_clients.txt");
        _wwan.QmiIndicationReceived += OnQmiIndication;
        _wwan.QmiTransportReset += ResetSessionCache;
    }

    /// <summary>休眠唤醒或重连后清空已失效的 QMI ClientID 缓存</summary>
    public void ResetSessionCache()
    {
        _clientIds.Clear();
        _orphansReclaimed = false;
        _lastClientIdError = 0;
    }

    private void SaveClientIdsCache()
    {
        if (string.IsNullOrEmpty(_clientCachePath)) return;
        try
        {
            var lines = _clientIds.Select(kv => $"{kv.Key:X2}={kv.Value:X2}");
            File.WriteAllLines(_clientCachePath, lines);
        }
        catch { }
    }

    private async Task ReclaimOrphanedClientIdsAsync()
    {
        if (_orphansReclaimed) return;
        _orphansReclaimed = true;
        if (string.IsNullOrEmpty(_clientCachePath) || !File.Exists(_clientCachePath)) return;

        try
        {
            var lines = File.ReadAllLines(_clientCachePath);
            File.Delete(_clientCachePath);
            foreach (var line in lines)
            {
                var parts = line.Split('=');
                if (parts.Length == 2 &&
                    byte.TryParse(parts[0], System.Globalization.NumberStyles.HexNumber, null, out byte svc) &&
                    byte.TryParse(parts[1], System.Globalization.NumberStyles.HexNumber, null, out byte cid))
                {
                    await ReleaseClientIdRawAsync(svc, cid).ConfigureAwait(false);
                    _log.Debug($"[QMI-CTL] 已回收上次残留 ClientID: Svc=0x{svc:X2} CID=0x{cid:X2}");
                }
            }
        }
        catch { }
    }

    private async Task ReleaseClientIdRawAsync(byte serviceType, byte clientId)
    {
        // QMI_CTL_RELEASE_CLIENT_ID (0x0023), TLV 0x01 = [serviceType, clientId]
        byte tx = ++_ctlTxId;
        if (tx == 0) tx = ++_ctlTxId;
        byte[] req = { 0x01, 0x10, 0x00, 0x00, SVC_CTL, 0x00, 0x00, tx, 0x23, 0x00, 0x05, 0x00, 0x01, 0x02, 0x00, serviceType, clientId };
        await _wwan.SendRawQmiPacketAsync(req, 1500).ConfigureAwait(false);
    }

    /// <summary>程序退出时向基带归还所有已申请的 QMI ClientID，防止基带句柄耗尽 (CLIENT_IDS_EXHAUSTED)</summary>
    public async Task ReleaseAllClientIdsAsync()
    {
        if (_clientIds.IsEmpty) return;
        var snapshot = _clientIds.ToArray();
        _clientIds.Clear();
        foreach (var (svc, cid) in snapshot)
        {
            try
            {
                await ReleaseClientIdRawAsync(svc, cid).ConfigureAwait(false);
                _log.Debug($"[QMI-CTL] 已释放 ClientID: Svc=0x{svc:X2} CID=0x{cid:X2}");
            }
            catch { }
        }
        try
        {
            if (!string.IsNullOrEmpty(_clientCachePath) && File.Exists(_clientCachePath))
                File.Delete(_clientCachePath);
        }
        catch { }
    }

    private async Task<byte?> EnsureClientIdAsync(byte serviceType)
    {
        await ReclaimOrphanedClientIdsAsync().ConfigureAwait(false);

        if (_clientIds.TryGetValue(serviceType, out byte existing))
            return existing;

        // QMI_CTL_GET_CLIENT_ID (0x0022), TLV 0x01 = serviceType (1 byte)
        byte tx = ++_ctlTxId;
        if (tx == 0) tx = ++_ctlTxId;
        byte[] req = { 0x01, 0x0F, 0x00, 0x00, SVC_CTL, 0x00, 0x00, tx, 0x22, 0x00, 0x04, 0x00, 0x01, 0x01, 0x00, serviceType };
        var resp = await _wwan.SendRawQmiPacketAsync(req).ConfigureAwait(false);
        if (resp == null || resp.Length < 12)
        {
            _log.Debug($"[QMI-CTL] GET_CLIENT_ID Svc=0x{serviceType:X2} => NULL (无响应)");
            return null;
        }

        ushort errCode = 0;
        foreach (var (t, v) in ParseTlvs(resp, 12))
        {
            if (t == 0x02 && v.Length >= 4)
            {
                errCode = BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(2, 2));
            }
            else if (t == 0x01 && v.Length >= 2 && v[0] == serviceType)
            {
                _clientIds[serviceType] = v[1];
                _lastClientIdError = 0;
                SaveClientIdsCache();
                _log.Debug($"[QMI-CTL] GET_CLIENT_ID Svc=0x{serviceType:X2} => CID=0x{v[1]:X2}");
                return v[1];
            }
        }

        _lastClientIdError = errCode;
        string errHint = errCode == 0x0005 ? "CLIENT_IDS_EXHAUSTED (基带客户端句柄已耗尽，请开关一次飞行模式或重启电脑释放)" : $"0x{errCode:X4}";
        _log.Debug($"[QMI-CTL] GET_CLIENT_ID Svc=0x{serviceType:X2} 失败! Err={errHint}");
        return null;
    }

    private async Task<byte[]?> SendServiceRequestAsync(byte serviceType, ushort msgId, byte[]? tlvPayload = null, int timeoutMs = 6000)
    {
        byte? cid = await EnsureClientIdAsync(serviceType).ConfigureAwait(false);
        if (cid == null) return null;

        ushort tx = ++_svcTxId;
        if (tx == 0) tx = ++_svcTxId;
        int payloadLen = tlvPayload?.Length ?? 0;

        // QMUX(6B) + Service SDU Header(7B: flags[1], txid[2], msgid[2], tlvlen[2]) + payload
        int totalLen = 6 + 7 + payloadLen;
        byte[] pkt = new byte[totalLen];
        pkt[0] = 0x01; // TF
        BinaryPrimitives.WriteUInt16LittleEndian(pkt.AsSpan(1, 2), (ushort)(totalLen - 1));
        pkt[3] = 0x00;
        pkt[4] = serviceType;
        pkt[5] = cid.Value;
        pkt[6] = 0x00; // Request
        BinaryPrimitives.WriteUInt16LittleEndian(pkt.AsSpan(7, 2), tx);
        BinaryPrimitives.WriteUInt16LittleEndian(pkt.AsSpan(9, 2), msgId);
        BinaryPrimitives.WriteUInt16LittleEndian(pkt.AsSpan(11, 2), (ushort)payloadLen);
        if (tlvPayload != null && payloadLen > 0)
            Buffer.BlockCopy(tlvPayload, 0, pkt, 13, payloadLen);

        var resp = await _wwan.SendRawQmiPacketAsync(pkt, timeoutMs).ConfigureAwait(false);
        if (_log.DebugEnabled)
        {
            if (resp == null)
                _log.Debug($"[QMI] Svc=0x{serviceType:X2} Msg=0x{msgId:X4} => NULL (超时/失败)");
            else
            {
                var tlvs = string.Join(", ", ParseTlvs(resp, 13).Select(x => $"0x{x.Type:X2}({x.Value.Length}B)"));
                _log.Debug($"[QMI] Svc=0x{serviceType:X2} Msg=0x{msgId:X4} => {resp.Length}B | TLVs=[{tlvs}] | Head={Convert.ToHexString(resp, 0, Math.Min(48, resp.Length))}");
            }
        }
        return resp;
    }

    public async Task<QmiRfSnapshot?> QueryFullSnapshotAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var snap = new QmiRfSnapshot();
            var diag = new StringBuilder();

            // 1. QMI_NAS_GET_SIGNAL_INFO (0x004F)
            var sigResp = await SendServiceRequestAsync(SVC_NAS, 0x004F).ConfigureAwait(false);
            if (sigResp != null && sigResp.Length >= 13)
            {
                ParseNasSignalInfo(sigResp, snap, diag);
            }

            // 2. QMI_NAS_GET_RF_BAND_INFO (0x0031)
            var bandResp = await SendServiceRequestAsync(SVC_NAS, 0x0031).ConfigureAwait(false);
            if (bandResp != null && bandResp.Length >= 13)
            {
                ParseNasRfBandInfo(bandResp, snap, diag);
            }

            // 3. QMI_NAS_GET_CELL_LOCATION_INFO (0x0043)
            var cellResp = await SendServiceRequestAsync(SVC_NAS, 0x0043).ConfigureAwait(false);
            if (cellResp != null && cellResp.Length >= 13)
            {
                ParseNasCellLocation(cellResp, snap);
            }

            // 4. QMI_WDS_GET_CURRENT_CHANNEL_RATE (0x0023)
            var rateResp = await SendServiceRequestAsync(SVC_WDS, 0x0023).ConfigureAwait(false);
            if (rateResp != null && rateResp.Length >= 13)
            {
                ParseWdsChannelRate(rateResp, snap);
            }

            // 5. QMI_WDS_GET_RUNTIME_SETTINGS (0x002D), TLV 0x10 = Requested Settings Mask (0x0000FFFF)
            byte[] wdsMask = { 0x10, 0x04, 0x00, 0xFF, 0xFF, 0x00, 0x00 };
            var rtResp = await SendServiceRequestAsync(SVC_WDS, 0x002D, wdsMask).ConfigureAwait(false);
            if (rtResp != null && rtResp.Length >= 13)
            {
                ParseWdsRuntimeSettings(rtResp, snap);
            }

            snap.RawDiagnostic = diag.ToString();
            return snap;
        }
        catch (Exception ex)
        {
            _log.Warn($"[QMI] 查询 5G 射频快照失败: {ex.Message}");
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 设置网络制式（5G+4G / 仅 5G / 仅 4G）及可选的 LTE / 5G NR 频段掩码。
    /// 传入空的频段列表表示不限制频段（恢复默认全频段）。
    /// </summary>
    public async Task<(bool Ok, string Message)> SetSelectionPreferenceAsync(
        PreferredRatMode ratMode,
        IReadOnlyCollection<int>? lteBands,
        IReadOnlyCollection<int>? nrBands,
        bool resetAllBands = false)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            using var ms = new MemoryStream();

            // TLV 0x11: Mode Preference (uint16)
            // Bit 4 (0x0010) = LTE, Bit 6 (0x0040) = NR5G, Bit 2/3 = GSM/UMTS
            ushort modePref = ratMode switch
            {
                PreferredRatMode.Nr5GOnly => 0x0040,
                PreferredRatMode.Lte4GOnly => 0x0010,
                _ => 0x005C // GSM + UMTS + LTE + NR5G
            };
            WriteTlvU16(ms, 0x11, modePref);

            // TLV 0x17: Change Duration = 0x01 (Permanent)
            ms.WriteByte(0x17);
            ms.WriteByte(0x01);
            ms.WriteByte(0x00);
            ms.WriteByte(0x01);

            if (resetAllBands)
            {
                // 优先读取基带实际硬件支持的 LTE / NR5G 频段能力，避免全 0xFF 触发基带 0x0003 (INTERNAL) 拒绝
                var (hwLteMask, hwNrBands) = await QueryHardwareBandCapabilitiesInternalAsync().ConfigureAwait(false);
                ulong lteResetMask = hwLteMask != 0 ? hwLteMask : 0x000001E0BBFFFFFFUL;
                var nrResetBands = hwNrBands.Count > 0
                    ? hwNrBands
                    : new List<int> { 1, 2, 3, 5, 7, 8, 12, 20, 25, 28, 38, 40, 41, 48, 66, 71, 77, 78, 79 };

                WriteTlvU64(ms, 0x15, lteResetMask);
                WriteNrBandMaskTlv(ms, 0x2F, nrResetBands, allEnabled: false); // NR5G SA Band Pref
                WriteNrBandMaskTlv(ms, 0x30, nrResetBands, allEnabled: false); // NR5G NSA Band Pref
            }
            else
            {
                if (lteBands != null && lteBands.Count > 0)
                {
                    ulong lteMask = 0;
                    foreach (int b in lteBands)
                        if (b >= 1 && b <= 64) lteMask |= 1UL << (b - 1);
                    if (lteMask != 0)
                        WriteTlvU64(ms, 0x15, lteMask);
                }

                if (nrBands != null && nrBands.Count > 0)
                {
                    // libqmi qmi-service-nas.json 标准：TLV 0x2F = NR5G SA Band Pref (64B), TLV 0x30 = NR5G NSA Band Pref (64B)
                    WriteNrBandMaskTlv(ms, 0x2F, nrBands, allEnabled: false);
                    WriteNrBandMaskTlv(ms, 0x30, nrBands, allEnabled: false);
                }
            }

            // QMI_NAS_SET_SYSTEM_SELECTION_PREFERENCE (0x0033)，切频时基带响应较慢，给 10 秒超时
            var resp = await SendServiceRequestAsync(SVC_NAS, 0x0033, ms.ToArray(), timeoutMs: 10000).ConfigureAwait(false);

            bool nrRejected = false;
            if (resp != null && resp.Length >= 13 && (resetAllBands || (nrBands != null && nrBands.Count > 0)))
            {
                foreach (var (t, v) in ParseTlvs(resp, 13))
                {
                    if (t == 0x02 && v.Length >= 4)
                    {
                        ushort res = BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(0, 2));
                        ushort err = BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(2, 2));
                        if (res != 0 && (err == 0x0001 || err == 0x0003 || err == 0x0030 || err == 0x004A))
                            nrRejected = true;
                    }
                }
            }

            // 若附带 NR5G 64B TLV 导致固件不识别/拒绝，自动回退为仅下发制式 + LTE 频段重试
            if ((resp == null || resp.Length < 13 || nrRejected) && (resetAllBands || (nrBands != null && nrBands.Count > 0)))
            {
                using var fallbackMs = new MemoryStream();
                WriteTlvU16(fallbackMs, 0x11, modePref);
                fallbackMs.Write(new byte[] { 0x17, 0x01, 0x00, 0x01 });
                if (!resetAllBands && lteBands != null && lteBands.Count > 0)
                {
                    ulong lteMask = 0;
                    foreach (int b in lteBands)
                        if (b >= 1 && b <= 64) lteMask |= 1UL << (b - 1);
                    if (lteMask != 0) WriteTlvU64(fallbackMs, 0x15, lteMask);
                }
                resp = await SendServiceRequestAsync(SVC_NAS, 0x0033, fallbackMs.ToArray(), timeoutMs: 10000).ConfigureAwait(false);
                if (resp != null && resp.Length >= 13)
                {
                    foreach (var (t, v) in ParseTlvs(resp, 13))
                    {
                        if (t == 0x02 && v.Length >= 4 && BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(0, 2)) == 0)
                            return (true, resetAllBands
                                ? "已恢复自动制式与全频段默认配置。"
                                : "制式/LTE 频段已下发（当前 OEM 固件不支持通过 TLV 0x2F/0x30 修改 NR5G 频段掩码，已自动跳过 NR 掩码）。");
                    }
                }
            }

            if (resp == null || resp.Length < 13)
            {
                if (_lastClientIdError == 0x0005)
                    return (false, "基带 QMI NAS 客户端 ID 已耗尽 (0x0005 CLIENT_IDS_EXHAUSTED)。请开关一次“飞行模式”或重启电脑释放旧版残留句柄（本版本退出时已自动回收，不会再耗尽）。");
                return (false, "未收到基带响应（超时 10s）。当前戴尔 OEM 固件可能拦截了 QMI_NAS_SET_SYSTEM_SELECTION_PREFERENCE 指令。");
            }

            foreach (var (t, v) in ParseTlvs(resp, 13))
            {
                if (t == 0x02 && v.Length >= 4) // QMI Result TLV
                {
                    ushort res = BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(0, 2));
                    ushort err = BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(2, 2));
                    if (res == 0)
                        return (true, "下发成功！基带正在按新制式/频段重新搜网。");
                    return (false, $"基带拒绝配置 (QMI Error=0x{err:X4})。部分 OEM 固件可能限制修改特定频段掩码。");
                }
            }
            return (true, "指令已提交至基带。");
        }
        catch (Exception ex)
        {
            return (false, $"下发异常: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<(ulong LteMask, List<int> NrBands)> QueryHardwareBandCapabilitiesInternalAsync()
    {
        ulong lteMask = 0;
        var nrBands = new List<int>();
        try
        {
            // QMI_DMS_GET_BAND_CAPABILITIES (0x0045)
            var resp = await SendServiceRequestAsync(SVC_DMS, 0x0045, timeoutMs: 3000).ConfigureAwait(false);
            if (resp != null && resp.Length >= 13)
            {
                foreach (var (t, v) in ParseTlvs(resp, 13))
                {
                    if (t == 0x10 && v.Length >= 8) // LTE Band Capability (uint64)
                        lteMask = BinaryPrimitives.ReadUInt64LittleEndian(v.AsSpan(0, 8));
                    else if (t == 0x13 && v.Length >= 2) // NR5G Band Capability (uint16 count + count * uint16 band)
                    {
                        int count = BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(0, 2));
                        for (int i = 0; i < count && 2 + i * 2 + 2 <= v.Length; i++)
                        {
                            ushort b = BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(2 + i * 2, 2));
                            if (b >= 1 && b <= 512) nrBands.Add(b);
                        }
                    }
                }
            }
        }
        catch { }
        return (lteMask, nrBands);
    }

    private static void ParseNasSignalInfo(byte[] resp, QmiRfSnapshot snap, StringBuilder diag)
    {
        foreach (var (t, v) in ParseTlvs(resp, 13))
        {
            if (t == 0x14 && v.Length >= 6) // LTE Signal Strength
            {
                sbyte rssi = unchecked((sbyte)v[0]);
                sbyte rsrq = unchecked((sbyte)v[1]);
                short rsrp = BinaryPrimitives.ReadInt16LittleEndian(v.AsSpan(2, 2));
                short snr = BinaryPrimitives.ReadInt16LittleEndian(v.AsSpan(4, 2));
                if (rsrp >= -150 && rsrp <= -30)
                {
                    snap.HasLte = true;
                    snap.LteRssiDbm = rssi;
                    snap.LteRsrqDb = rsrq;
                    snap.LteRsrpDbm = rsrp;
                    snap.LteSnrDb = Math.Round(snr * 0.1, 1);
                    diag.AppendLine($"LTE: RSRP={rsrp}dBm, RSRQ={rsrq}dB, SNR={snap.LteSnrDb}dB");
                }
            }
            else if (t == 0x17 && v.Length >= 4) // NR5G Signal Strength
            {
                short rsrp = BinaryPrimitives.ReadInt16LittleEndian(v.AsSpan(0, 2));
                short snr = BinaryPrimitives.ReadInt16LittleEndian(v.AsSpan(2, 2));
                if (rsrp >= -156 && rsrp <= -30)
                {
                    snap.HasNr = true;
                    snap.NrRsrpDbm = rsrp;
                    // 高通 X62 在 NR5G 短周期 DRX 休眠/未测量瞬间会上报 -200 (0xFF38, -20.0 dB) 或 -32768 (0x8000) 占位值，过滤掉避免波形异常下探
                    if (snr != -32768 && snr > -200 && snr <= 400)
                        snap.NrSinrDb = Math.Round(snr * 0.1, 1);
                    diag.AppendLine($"NR5G: RSRP={rsrp}dBm, SINR={snap.NrSinrDb}dB (raw={snr})");
                }
            }
            else if (t == 0x18 && v.Length >= 2) // NR5G RSRQ
            {
                short rsrq = BinaryPrimitives.ReadInt16LittleEndian(v.AsSpan(0, 2));
                if (rsrq >= -43 && rsrq <= 20)
                {
                    snap.HasNr = true;
                    snap.NrRsrqDb = rsrq;
                }
            }
        }
    }

    private static void ParseNasRfBandInfo(byte[] resp, QmiRfSnapshot snap, StringBuilder diag)
    {
        foreach (var (t, v) in ParseTlvs(resp, 13))
        {
            if (t == 0x01 && v.Length >= 1) // RF Band Info List
            {
                int count = v[0];
                int pos = 1;
                for (int i = 0; i < count && pos + 5 <= v.Length; i++)
                {
                    byte rat = v[pos];
                    ushort bandClass = BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(pos + 1, 2));
                    ushort channel = BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(pos + 3, 2));
                    pos += 5;

                    if (rat == 0x08) // LTE
                    {
                        snap.HasLte = true;
                        snap.LteBand = MapQmiLteBand(bandClass);
                        snap.LteEarfcn = channel;
                        diag.AppendLine($"Band LTE: {snap.LteBand} (class={bandClass}, ch={channel})");
                    }
                    else if (rat == 0x0C) // NR5G
                    {
                        snap.HasNr = true;
                        snap.NrBand = MapQmiNrBand(bandClass);
                        snap.NrArfcn = channel;
                        diag.AppendLine($"Band NR5G: {snap.NrBand} (class={bandClass}, ch={channel})");
                    }
                }
            }
            else if (t == 0x11 && v.Length >= 1) // Extended RF Band Info List (32-bit channel for NR-ARFCN!)
            {
                int count = v[0];
                int pos = 1;
                for (int i = 0; i < count && pos + 7 <= v.Length; i++)
                {
                    byte rat = v[pos];
                    ushort bandClass = BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(pos + 1, 2));
                    uint channel = BinaryPrimitives.ReadUInt32LittleEndian(v.AsSpan(pos + 3, 4));
                    pos += 7;

                    if (rat == 0x08)
                    {
                        snap.HasLte = true;
                        snap.LteEarfcn = channel;
                        snap.LteBand = channel > 0 ? MbimCellParser.EarfcnToLteBand(channel) : MapQmiLteBand(bandClass);
                    }
                    else if (rat == 0x0C)
                    {
                        snap.HasNr = true;
                        snap.NrArfcn = channel;
                        snap.NrBand = channel > 0 ? MbimCellParser.NrArfcnToBand(channel) : MapQmiNrBand(bandClass);
                    }
                }
            }
            else if (t == 0x12 && v.Length >= 1) // Bandwidth List (count[1] + rat[1] + bw[4])
            {
                int count = v[0];
                int pos = 1;
                for (int i = 0; i < count && pos + 5 <= v.Length; i++)
                {
                    byte rat = v[pos];
                    uint bw = BinaryPrimitives.ReadUInt32LittleEndian(v.AsSpan(pos + 1, 4));
                    pos += 5;
                    string bwStr = MapQmiBandwidth(bw);
                    if (rat == 0x08) snap.LteBandwidth = bwStr;
                    else if (rat == 0x0C) snap.NrBandwidth = bwStr;
                }
            }
        }
    }

    private static void ParseNasCellLocation(byte[] resp, QmiRfSnapshot snap)
    {
        foreach (var (t, v) in ParseTlvs(resp, 13))
        {
            // TLV 0x13: Intrafrequency LTE Info v2 (ue_in_idle[1], plmn[3], tac[2], global_cell_id[4], earfcn[2], serving_cell_id/PCI[2]...)
            if (t == 0x13 && v.Length >= 14)
            {
                snap.ServingTac = BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(4, 2));
                snap.ServingCellId = BinaryPrimitives.ReadUInt32LittleEndian(v.AsSpan(6, 4));
                snap.ServingPci = BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(12, 2));
            }
            // TLV 0x2E: NR5G ARFCN (uint32)
            else if (t == 0x2E && v.Length >= 4)
            {
                uint arfcn = BinaryPrimitives.ReadUInt32LittleEndian(v.AsSpan(0, 4));
                if (arfcn > 0)
                {
                    snap.HasNr = true;
                    snap.NrArfcn = arfcn;
                    if (string.IsNullOrEmpty(snap.NrBand) || snap.NrBand.StartsWith("NR-Band"))
                        snap.NrBand = MbimCellParser.NrArfcnToBand(arfcn);
                }
            }
            // TLV 0x2F: NR5G Serving Cell Info (plmn[3], tac[3], nci[8], pci[2], rsrp[2], ...)
            else if (t == 0x2F && v.Length >= 16)
            {
                snap.HasNr = true;
                uint tac24 = (uint)(v[3] | (v[4] << 8) | (v[5] << 16));
                ulong nci = BinaryPrimitives.ReadUInt64LittleEndian(v.AsSpan(6, 8));
                ushort pci = BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(14, 2));
                if (tac24 > 0 && tac24 != 0xFFFFFF) snap.ServingTac = tac24;
                if (nci > 0 && nci != ulong.MaxValue) snap.ServingCellId = nci;
                if (pci <= 1007) snap.ServingPci = pci;
            }
        }
    }

    private static void ParseWdsChannelRate(byte[] resp, QmiRfSnapshot snap)
    {
        foreach (var (t, v) in ParseTlvs(resp, 13))
        {
            if (t == 0x01 && v.Length >= 16)
            {
                uint maxTxBps = BinaryPrimitives.ReadUInt32LittleEndian(v.AsSpan(8, 4));
                uint maxRxBps = BinaryPrimitives.ReadUInt32LittleEndian(v.AsSpan(12, 4));
                if (maxTxBps > 0) snap.MaxTxMbps = Math.Round(maxTxBps / 1_000_000.0, 1);
                if (maxRxBps > 0) snap.MaxRxMbps = Math.Round(maxRxBps / 1_000_000.0, 1);
            }
            else if (t == 0x10 && v.Length >= 36) // 5G 64-bit Channel Rate Ex
            {
                ulong maxTxBps = BinaryPrimitives.ReadUInt64LittleEndian(v.AsSpan(20, 8));
                ulong maxRxBps = BinaryPrimitives.ReadUInt64LittleEndian(v.AsSpan(28, 8));
                if (maxTxBps > 0 && maxTxBps < 100_000_000_000UL) snap.MaxTxMbps = Math.Round(maxTxBps / 1_000_000.0, 1);
                if (maxRxBps > 0 && maxRxBps < 100_000_000_000UL) snap.MaxRxMbps = Math.Round(maxRxBps / 1_000_000.0, 1);
            }
        }

        // 读取 Windows WWAN 网卡精确上/下行协商链路速率 (GetIfEntry2) 及实时流量吞吐速率
        var rate = Helpers.WwanLinkSpeedHelper.QueryCurrent();
        snap.LiveRxMbps = rate.LiveRxMbps;
        snap.LiveTxMbps = rate.LiveTxMbps;
        if ((!snap.MaxRxMbps.HasValue || snap.MaxRxMbps.Value <= 0) && rate.LinkRxMbps.HasValue)
            snap.MaxRxMbps = rate.LinkRxMbps;
        if ((!snap.MaxTxMbps.HasValue || snap.MaxTxMbps.Value <= 0) && rate.LinkTxMbps.HasValue)
            snap.MaxTxMbps = rate.LinkTxMbps;
    }

    private static void ParseWdsRuntimeSettings(byte[] resp, QmiRfSnapshot snap)
    {
        foreach (var (t, v) in ParseTlvs(resp, 13))
        {
            if (t == 0x14 && v.Length > 0) // APN Name
                snap.Apn = Encoding.ASCII.GetString(v).TrimEnd('\0');
            else if (t == 0x1E && v.Length >= 4) // IPv4 Address (little endian)
                snap.IpAddress = $"{v[3]}.{v[2]}.{v[1]}.{v[0]}";
            else if (t == 0x29 && v.Length >= 4) // MTU
                snap.Mtu = BinaryPrimitives.ReadUInt32LittleEndian(v.AsSpan(0, 4));
            else if (t == 0x2B && v.Length >= 1) // 3GPP QoS QCI (if reported)
                snap.Qci = v[0];
        }
    }

    private static IEnumerable<(byte Type, byte[] Value)> ParseTlvs(byte[] data, int startOffset)
    {
        int pos = startOffset;
        while (pos + 3 <= data.Length)
        {
            byte t = data[pos];
            ushort len = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos + 1, 2));
            pos += 3;
            if (pos + len > data.Length) break;
            byte[] val = new byte[len];
            Buffer.BlockCopy(data, pos, val, 0, len);
            yield return (t, val);
            pos += len;
        }
    }

    private static void WriteTlvU16(Stream s, byte type, ushort val)
    {
        byte[] b = new byte[5];
        b[0] = type; b[1] = 2; b[2] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(3, 2), val);
        s.Write(b);
    }

    private static void WriteTlvU64(Stream s, byte type, ulong val)
    {
        byte[] b = new byte[11];
        b[0] = type; b[1] = 8; b[2] = 0;
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(3, 8), val);
        s.Write(b);
    }

    private static void WriteNrBandMaskTlv(Stream s, byte type, IReadOnlyCollection<int>? nrBands, bool allEnabled)
    {
        // QMI NR5G Band Pref: 8 x uint64 (64 bytes, 512 bits)
        byte[] mask = new byte[64];
        if (allEnabled)
        {
            Array.Fill(mask, (byte)0xFF);
        }
        else if (nrBands != null)
        {
            foreach (int b in nrBands)
            {
                if (b >= 1 && b <= 512)
                {
                    int bit = b - 1;
                    mask[bit / 8] |= (byte)(1 << (bit % 8));
                }
            }
        }
        s.WriteByte(type);
        s.WriteByte(64);
        s.WriteByte(0);
        s.Write(mask);
    }

    private static string MapQmiLteBand(ushort cls)
    {
        // QMI_NAS_ACTIVE_BAND_E_UTRA_OPERATING_BAND_1 = 120 (0x78)
        if (cls >= 120 && cls <= 163) return $"B{cls - 119}";
        return $"LTE-Band({cls})";
    }

    private static string MapQmiNrBand(ushort cls)
    {
        // QMI_NAS_ACTIVE_BAND_NR5G_BAND_1 = 250 (0xFA)
        if (cls >= 250 && cls <= 350) return $"n{cls - 249}";
        return $"NR-Band({cls})";
    }

    private static string MapQmiBandwidth(uint bw) => bw switch
    {
        0 => "1.4 MHz",
        1 => "3 MHz",
        2 => "5 MHz",
        3 => "10 MHz",
        4 => "15 MHz",
        5 => "20 MHz",
        6 => "40 MHz",
        7 => "50 MHz",
        8 => "60 MHz",
        9 => "80 MHz",
        10 => "100 MHz",
        11 => "200 MHz",
        12 => "400 MHz",
        13 => "25 MHz",
        14 => "30 MHz",
        15 => "70 MHz",
        16 => "90 MHz",
        17 => "100 MHz",
        18 => "200 MHz",
        19 => "400 MHz",
        _ => string.Empty
    };

    // ================= GNSS 卫星定位 (QMI LOC 0x10) =================

    public async Task<(bool Ok, string Message)> StartGnssAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // 0. QMI_LOC_SET_OPERATION_MODE (0x004A): TLV 0x01 = 1 (eQMI_LOC_OPER_MODE_DEFAULT: 启用 GNSS + A-GPS 加速)
            // 注意：之前误写为 5 (CELL_ID 仅基站模式)，导致不启动卫星搜索！
            byte[] opModeTlv = { 0x01, 0x04, 0x00, 0x01, 0x00, 0x00, 0x00 };
            await SendServiceRequestAsync(SVC_LOC, 0x004A, opModeTlv).ConfigureAwait(false);

            // 1. QMI_LOC_REG_EVENTS (0x0021): TLV 0x01 Event Mask (uint64) = 0x03 (bit0=PositionReport | bit1=GnssSatelliteInfo)
            using (var ms = new MemoryStream())
            {
                WriteTlvU64(ms, 0x01, 0x0000000000000003UL);
                await SendServiceRequestAsync(SVC_LOC, 0x0021, ms.ToArray()).ConfigureAwait(false);
            }

            // 2. QMI_LOC_START (0x0022):
            //    TLV 0x01 SessionId=1, TLV 0x10 FixRecurrence=1(Periodic),
            //    TLV 0x11 HorizontalAccuracy=3(HIGH), TLV 0x12 IntermediateReportState=1(ON 立即上报搜星进度),
            //    TLV 0x13 MinInterval=1000ms
            using var startMs = new MemoryStream();
            startMs.Write(new byte[] { 0x01, 0x01, 0x00, 0x01 });                   // SessionId = 1
            startMs.Write(new byte[] { 0x10, 0x04, 0x00, 0x01, 0x00, 0x00, 0x00 }); // Periodic
            startMs.Write(new byte[] { 0x11, 0x04, 0x00, 0x03, 0x00, 0x00, 0x00 }); // High Accuracy
            startMs.Write(new byte[] { 0x12, 0x04, 0x00, 0x01, 0x00, 0x00, 0x00 }); // Intermediate Report ON
            startMs.Write(new byte[] { 0x13, 0x04, 0x00, 0xE8, 0x03, 0x00, 0x00 }); // 1000ms
            var resp = await SendServiceRequestAsync(SVC_LOC, 0x0022, startMs.ToArray()).ConfigureAwait(false);
            if (resp == null || resp.Length < 13)
                return (false, "启动 GNSS 失败（未收到 QMI LOC 响应）。");

            _gnssActive = true;
            _latestGnss.SessionStatus = "正在搜星定位（室内建议靠近窗边）...";
            GnssUpdated?.Invoke(_latestGnss);
            return (true, "硬件 GNSS (GPS/北斗) 定位已启动，正在等待卫星信号...");
        }
        catch (Exception ex)
        {
            return (false, $"启动 GNSS 异常: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopGnssAsync()
    {
        _gnssActive = false; // 立即屏蔽后续系统广播，防止关闭后 UI 继续刷新
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            byte[] stopTlv = { 0x01, 0x01, 0x00, 0x01 }; // QMI_LOC_STOP (SessionId = 1)
            await SendServiceRequestAsync(SVC_LOC, 0x0023, stopTlv).ConfigureAwait(false);

            // 彻底退订 QMI_LOC 事件广播 (Event Mask = 0)
            using (var ms = new MemoryStream())
            {
                WriteTlvU64(ms, 0x01, 0UL);
                await SendServiceRequestAsync(SVC_LOC, 0x0021, ms.ToArray()).ConfigureAwait(false);
            }

            _latestGnss.SessionStatus = "已停止定位";
            GnssUpdated?.Invoke(_latestGnss);
        }
        catch { }
        finally { _gate.Release(); }
    }

    private void OnQmiIndication(byte[] pkt)
    {
        if (pkt.Length >= 13 && _log.DebugEnabled)
        {
            byte indSvc = pkt[4];
            ushort indMsg = BinaryPrimitives.ReadUInt16LittleEndian(pkt.AsSpan(9, 2));
            var indTlvs = string.Join(", ", ParseTlvs(pkt, 13).Select(x => $"0x{x.Type:X2}({x.Value.Length}B)"));
            _log.Debug($"[QMI-IND] Svc=0x{indSvc:X2} Msg=0x{indMsg:X4} Len={pkt.Length}B Active={_gnssActive} | TLVs=[{indTlvs}]");
        }
        if (!_gnssActive) return;
        try
        {
            // QMUX(6B): TF(1), Len(2), CtlFlags(1), SvcType(1), ClientId(1) + SDU(7B): Flags(1), Tx(2), MsgId(2), TlvLen(2)
            if (pkt.Length < 13) return;
            byte svc = pkt[4];
            if (svc != SVC_LOC) return;

            ushort msgId = BinaryPrimitives.ReadUInt16LittleEndian(pkt.AsSpan(9, 2));
            if (msgId == 0x0024) // QMI_LOC_EVENT_POSITION_REPORT_IND
            {
                foreach (var (t, v) in ParseTlvs(pkt, 13))
                {
                    if (t == 0x01 && v.Length >= 4)
                    {
                        uint st = BinaryPrimitives.ReadUInt32LittleEndian(v.AsSpan(0, 4));
                        _latestGnss.SessionStatus = st switch
                        {
                            0 => "已定位 (3D Fix)",
                            1 => "搜星中...",
                            2 => "定位超时/信号弱",
                            _ => $"状态 ({st})"
                        };
                    }
                    else if (t == 0x10 && v.Length >= 8) // Latitude (IEEE 754 double)
                        _latestGnss.Latitude = BitConverter.ToDouble(v, 0);
                    else if (t == 0x11 && v.Length >= 8) // Longitude (IEEE 754 double)
                        _latestGnss.Longitude = BitConverter.ToDouble(v, 0);
                    else if (t == 0x12 && v.Length >= 4) // Horizontal circular uncertainty (float m)
                        _latestGnss.AccuracyMeters = Math.Round(BitConverter.ToSingle(v, 0), 1);
                    else if (t == 0x18 && v.Length >= 4) // speedHorizontal (float m/s)
                    {
                        float mps = BitConverter.ToSingle(v, 0);
                        if (!float.IsNaN(mps) && mps >= 0 && mps < 500)
                        {
                            _latestGnss.SpeedMps = Math.Round(mps, 2);
                            _latestGnss.SpeedKmh = Math.Round(mps * 3.6, 1);
                        }
                    }
                    else if (t == 0x1A && v.Length >= 4) // altitudeWrtEllipsoid (float m)
                    {
                        float alt = BitConverter.ToSingle(v, 0);
                        if (!float.IsNaN(alt) && alt > -500 && alt < 20000 && !_latestGnss.AltitudeMeters.HasValue)
                            _latestGnss.AltitudeMeters = Math.Round(alt, 1);
                    }
                    else if (t == 0x1B && v.Length >= 4) // altitudeWrtMeanSeaLevel (float m, 优先显示海拔高度)
                    {
                        float alt = BitConverter.ToSingle(v, 0);
                        if (!float.IsNaN(alt) && alt > -500 && alt < 20000)
                            _latestGnss.AltitudeMeters = Math.Round(alt, 1);
                    }
                    else if (t == 0x20 && v.Length >= 4) // heading (float deg)
                    {
                        float hdg = BitConverter.ToSingle(v, 0);
                        if (!float.IsNaN(hdg) && hdg >= 0 && hdg <= 360)
                            _latestGnss.HeadingDeg = Math.Round(hdg, 2);
                    }
                    else if (t == 0x2C && v.Length >= 1) // gnssSvUsedList (1B count + count * uint16 SVID)
                    {
                        int usedCount = v[0];
                        _usedSvIds.Clear();
                        for (int i = 0; i < usedCount && 1 + i * 2 + 2 <= v.Length; i++)
                            _usedSvIds.Add(BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(1 + i * 2, 2)));
                        _latestGnss.SatellitesUsed = usedCount;
                    }
                }
                _latestGnss.Timestamp = DateTime.Now;
                GnssUpdated?.Invoke(_latestGnss);
            }
            else if (msgId == 0x0025) // QMI_LOC_EVENT_GNSS_SV_INFO_IND
            {
                var tlvs = ParseTlvs(pkt, 13).ToList();

                // 可选 TLV 0x13: basebandCnoList (1B count + count * 4B float dB-Hz)
                float[]? cnoList = null;
                foreach (var (t, v) in tlvs)
                {
                    if (t == 0x13 && v.Length >= 1)
                    {
                        int c = v[0];
                        if (1 + c * 4 <= v.Length)
                        {
                            cnoList = new float[c];
                            for (int i = 0; i < c; i++)
                                cnoList[i] = BitConverter.ToSingle(v, 1 + i * 4);
                        }
                    }
                }

                foreach (var (t, v) in tlvs)
                {
                    // 兼容传统 TLV 0x10 (28B/颗) 与 X62/新固件 TLV 0x11 (29B/颗)
                    if ((t == 0x10 || t == 0x11) && v.Length >= 1)
                    {
                        int count = v[0];
                        if (count <= 0) continue;

                        if (t == 0x11 && _log.DebugEnabled && !_loggedSvSample)
                        {
                            _loggedSvSample = true;
                            _log.Debug($"[QMI-SV] TLV 0x11 count={count} len={v.Length} stride={(v.Length - 1) / count} | Sample={Convert.ToHexString(v, 0, Math.Min(64, v.Length))}");
                        }

                        int stride = (v.Length - 1) / count;
                        if (stride < 28) continue;

                        int tracked = 0;
                        int usedInList = 0;
                        var systems = new HashSet<string>();
                        var satList = new List<QmiSatelliteItem>();
                        int pos = 1;

                        for (int i = 0; i < count && pos + 28 <= v.Length; i++)
                        {
                            uint validMask = BinaryPrimitives.ReadUInt32LittleEndian(v.AsSpan(pos, 4));
                            uint sys = BinaryPrimitives.ReadUInt32LittleEndian(v.AsSpan(pos + 4, 4));
                            ushort svId = BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(pos + 8, 2));
                            uint svStatus = BinaryPrimitives.ReadUInt32LittleEndian(v.AsSpan(pos + 11, 4));
                            byte svInfoMask = v[pos + 15];
                            float elev = BitConverter.ToSingle(v, pos + 16);
                            float azim = BitConverter.ToSingle(v, pos + 20);
                            float snr = BitConverter.ToSingle(v, pos + 24);
                            if ((snr <= 0 || snr > 99) && cnoList != null && i < cnoList.Length && cnoList[i] > 0 && cnoList[i] < 99)
                                snr = cnoList[i];

                            bool hasEph = (svInfoMask & 0x01) != 0;
                            bool hasAlm = (svInfoMask & 0x02) != 0;
                            bool used = _usedSvIds.Contains(svId) || (svInfoMask & 0x04) != 0;
                            bool isTracked = svStatus == 3 || snr > 0.5f;
                            if (isTracked) tracked++;
                            if (used) usedInList++;

                            // 结合标准 SVID 号段与 QMI LOC 枚举，精确识别所属星座
                            string sysName = svId switch
                            {
                                >= 201 and <= 263 => "北斗",
                                >= 301 and <= 336 => "Galileo",
                                >= 193 and <= 200 => "QZSS",
                                >= 65 and <= 96 => "GLONASS",
                                >= 401 and <= 414 => "NavIC",
                                >= 120 and <= 158 => "SBAS",
                                _ => sys switch
                                {
                                    1 => "GPS",
                                    2 => "Galileo",
                                    3 => "SBAS",
                                    4 => "北斗",
                                    5 => "GLONASS",
                                    6 => "北斗",
                                    7 => "QZSS",
                                    8 => "NavIC",
                                    _ => $"GNSS({sys})"
                                }
                            };
                            systems.Add(sysName);

                            string stText = used ? "★ 使用中" :
                                            svStatus == 3 ? "● 跟踪中" :
                                            svStatus == 2 ? "○ 搜索中" : "空闲";

                            bool elevOk = !float.IsNaN(elev) && elev >= 0 && elev <= 90 && ((validMask & 0x20) != 0 || elev > 0);
                            bool azimOk = !float.IsNaN(azim) && azim >= 0 && azim <= 360 && ((validMask & 0x40) != 0 || azim > 0);
                            double validElev = elevOk ? elev : 0;
                            double validAzim = azimOk ? azim : 0;

                            satList.Add(new QmiSatelliteItem
                            {
                                System = sysName,
                                SvId = svId,
                                Status = stText,
                                SnrValue = !float.IsNaN(snr) && snr > 0 && snr < 100 ? snr : 0,
                                SnrText = !float.IsNaN(snr) && snr > 0 && snr < 100 ? $"{snr:0.0}" : "-",
                                ElevationDeg = validElev,
                                AzimuthDeg = validAzim,
                                ElevationText = elevOk ? $"{validElev:0}°" : "-",
                                AzimuthText = azimOk ? $"{validAzim:0}°" : "-",
                                HasAlmanac = hasAlm,
                                HasEphemeris = hasEph,
                                UsedInFix = used
                            });

                            pos += stride;
                        }
                        _latestGnss.SatellitesInView = count;
                        _latestGnss.SatellitesTracked = tracked;
                        if (usedInList > 0) _latestGnss.SatellitesUsed = usedInList;
                        _latestGnss.Satellites = satList.OrderByDescending(s => s.UsedInFix).ThenByDescending(s => s.SnrValue).ToList();
                        if (systems.Count > 0)
                            _latestGnss.Constellations = string.Join(" / ", systems);
                    }
                }
                GnssUpdated?.Invoke(_latestGnss);
            }
        }
        catch { }
    }

    // ================= SIM / eSIM 卡槽 + SAR + 温度 + 发射功率 (UIM / SAR / TS / NAS) =================

    public async Task<QmiHardwareHealth> QueryHardwareHealthAsync()
    {
        var health = new QmiHardwareHealth();
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // 1. QMI_SAR_RF_GET_STATE (0x0002)
            var sarResp = await SendServiceRequestAsync(SVC_SAR, 0x0002).ConfigureAwait(false);
            if (sarResp != null && sarResp.Length >= 13)
            {
                foreach (var (t, v) in ParseTlvs(sarResp, 13))
                {
                    if (t == 0x10 && v.Length >= 4)
                    {
                        uint state = BinaryPrimitives.ReadUInt32LittleEndian(v.AsSpan(0, 4));
                        health.SarState = state == 0
                            ? LocalizationService.L("默认满功率 (Default)", "Default Full Power")
                            : LocalizationService.L($"SAR 限功档位 {state}", $"SAR Power Limit Level {state}");
                    }
                }
            }

            // 2. QMI_NAS_GET_TX_RX_INFO (0x005A): TLV 0x01 RadioIf = 0x0C (NR5G) 或 0x08 (LTE)
            foreach (byte rat in new byte[] { 0x0C, 0x08 })
            {
                byte[] ratTlv = { 0x01, 0x01, 0x00, rat };
                var txResp = await SendServiceRequestAsync(SVC_NAS, 0x005A, ratTlv).ConfigureAwait(false);
                if (txResp != null && txResp.Length >= 13)
                {
                    foreach (var (t, v) in ParseTlvs(txResp, 13))
                    {
                        // TLV 0x12 = TX Info: isInTraffic(1B), txPower(int32, 0.1 dBm)
                        if (t == 0x12 && v.Length >= 5 && v[0] == 1)
                        {
                            int txRaw = BinaryPrimitives.ReadInt32LittleEndian(v.AsSpan(1, 4));
                            if (txRaw > -600 && txRaw < 400)
                            {
                                health.TxPowerDbm = Math.Round(txRaw * 0.1, 1);
                                break;
                            }
                        }
                    }
                }
                if (health.TxPowerDbm.HasValue) break;
            }

            // 3. QMI_TS 芯片温度传感器 (0x0020 枚举 + 0x0021 读取前 3 个)
            var tsListResp = await SendServiceRequestAsync(SVC_TS, 0x0020).ConfigureAwait(false);
            if (tsListResp != null && tsListResp.Length >= 13)
            {
                var sensorNames = new List<string>();
                foreach (var (t, v) in ParseTlvs(tsListResp, 13))
                {
                    if (t == 0x10 && v.Length >= 2)
                    {
                        int count = v[0];
                        int pos = 1;
                        for (int i = 0; i < count && pos < v.Length; i++)
                        {
                            int slen = v[pos++];
                            if (pos + slen > v.Length) break;
                            sensorNames.Add(Encoding.ASCII.GetString(v, pos, slen));
                            pos += slen;
                        }
                    }
                }

                var tempReadings = new List<string>();
                foreach (var sname in sensorNames.Take(4))
                {
                    byte[] nameBytes = Encoding.ASCII.GetBytes(sname);
                    byte[] reqTlv = new byte[4 + nameBytes.Length];
                    reqTlv[0] = 0x01;
                    BinaryPrimitives.WriteUInt16LittleEndian(reqTlv.AsSpan(1, 2), (ushort)(1 + nameBytes.Length));
                    reqTlv[3] = (byte)nameBytes.Length;
                    Buffer.BlockCopy(nameBytes, 0, reqTlv, 4, nameBytes.Length);

                    var rep = await SendServiceRequestAsync(SVC_TS, 0x0021, reqTlv).ConfigureAwait(false);
                    if (rep != null && rep.Length >= 13)
                    {
                        foreach (var (rt, rv) in ParseTlvs(rep, 13))
                        {
                            if (rt == 0x10 && rv.Length >= 4)
                            {
                                float temp = BitConverter.ToSingle(rv, 0);
                                if (temp > -40 && temp < 130)
                                    tempReadings.Add($"{sname}: {temp:0.0}°C");
                            }
                        }
                    }
                }
                if (tempReadings.Count > 0)
                    health.Temperatures = string.Join("  |  ", tempReadings);
            }

            // 4. QMI_UIM_GET_SLOTS_STATUS (0x0047)
            var slotResp = await SendServiceRequestAsync(SVC_UIM, 0x0047).ConfigureAwait(false);
            if (slotResp != null && slotResp.Length >= 13)
            {
                foreach (var (t, v) in ParseTlvs(slotResp, 13))
                {
                    if (t == 0x10 && v.Length >= 1)
                    {
                        int count = v[0];
                        int pos = 1;
                        for (int i = 0; i < count && pos + 10 <= v.Length; i++)
                        {
                            uint physState = BinaryPrimitives.ReadUInt32LittleEndian(v.AsSpan(pos, 4));
                            uint cardErr = BinaryPrimitives.ReadUInt32LittleEndian(v.AsSpan(pos + 4, 4));
                            byte logicalSlot = v[pos + 8];
                            byte iccidLen = v[pos + 9];
                            pos += 10;
                            string iccid = "-";
                            if (iccidLen > 0 && pos + iccidLen <= v.Length)
                            {
                                iccid = DecodeBcdIccid(v, pos, iccidLen);
                                pos += iccidLen;
                            }
                            health.Slots.Add(new QmiSimSlotInfo
                            {
                                SlotNumber = i + 1,
                                PhysicalStatus = physState == 2
                                    ? LocalizationService.L("已插入/在位", "Present")
                                    : (physState == 1 ? LocalizationService.L("空槽", "Empty") : $"State({physState})"),
                                LogicalStatus = logicalSlot > 0
                                    ? LocalizationService.L($"已激活 (逻辑槽 {logicalSlot})", $"Active (Logical Slot {logicalSlot})")
                                    : LocalizationService.L("未激活", "Inactive"),
                                IsActive = logicalSlot > 0,
                                IccId = iccid
                            });
                        }
                    }
                }
            }

            // 5. QMI_UIM_GET_CARD_STATUS (0x002F) 简明 PIN 状态
            var cardResp = await SendServiceRequestAsync(SVC_UIM, 0x002F).ConfigureAwait(false);
            if (cardResp != null && cardResp.Length >= 13)
                health.PinStatus = "SIM/eSIM 卡状态正常 (UIM 已响应)";
        }
        catch (Exception ex)
        {
            _log.Debug($"[QMI] 查询硬件/卡槽状态异常: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
        return health;
    }

    public async Task<(bool Ok, string Message)> SwitchSimSlotAsync(int physicalSlotNumber)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // QMI_UIM_SWITCH_SLOT (0x0048): TLV 0x01 LogicalSlot(1B)=1, TLV 0x02 PhysicalSlot(4B)=slot
            // 切槽涉及 UICC 断电重枚举，给予 10 秒超时
            byte[] tlv = { 0x01, 0x01, 0x00, 0x01, 0x02, 0x04, 0x00, (byte)physicalSlotNumber, 0x00, 0x00, 0x00 };
            var resp = await SendServiceRequestAsync(SVC_UIM, 0x0048, tlv, timeoutMs: 10000).ConfigureAwait(false);
            if (resp == null || resp.Length < 13)
                return (false, "未收到 UIM 卡槽切换响应（超时 10s）。若目标卡槽未启用 eSIM 或戴尔固件由 Windows 管理卡槽，请在 Windows「设置 → 网络和 Internet → 手机网络」中切换 SIM/eSIM。");

            foreach (var (t, v) in ParseTlvs(resp, 13))
            {
                if (t == 0x02 && v.Length >= 4)
                {
                    ushort res = BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(0, 2));
                    ushort err = BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(2, 2));
                    if (res == 0)
                        return (true, $"✔ 已下发切换至卡槽 {physicalSlotNumber}，请等待数秒重新注网。");

                    string errText = err switch
                    {
                        0x001A => "NO_EFFECT (当前已经处于该卡槽)",
                        0x0047 => "INVALID_QMI_CMD (0x0047: X62 固件由 Windows 系统接管 eSIM 切槽，或卡槽 2 未写入 eSIM 配置文件；请在 Windows「设置 → 手机网络」中切换)",
                        0x004A => "NOT_SUPPORTED (当前固件不支持通过 QMI 切槽，请用 Windows 系统手机网络设置切换)",
                        0x0003 => "INTERNAL (目标卡槽无实体卡或无已下载的 eSIM 配置文件)",
                        0x0030 => "INVALID_ARG (卡槽编号无效)",
                        _ => $"QMI Error=0x{err:X4}"
                    };
                    return (false, $"切换卡槽被拒绝: {errText}");
                }
            }
            return (true, $"已请求切换至卡槽 {physicalSlotNumber}。");
        }
        catch (Exception ex)
        {
            return (false, $"切换卡槽异常: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    // ================= FCC 锁与硬件白名单只读检测 (QMI DMS 0x02) =================

    public async Task<string> ProbeFccLockAndWhitelistAsync()
    {
        var sb = new StringBuilder();
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // 1. QMI_DMS_GET_OPERATING_MODE (0x002D)
            string opModeStr = "未知";
            byte opModeVal = 0xFF;
            bool hwRestricted = false;
            ushort offlineReason = 0;

            var opResp = await SendServiceRequestAsync(SVC_DMS, 0x002D).ConfigureAwait(false);
            if (opResp != null && opResp.Length >= 13)
            {
                foreach (var (t, v) in ParseTlvs(opResp, 13))
                {
                    if (t == 0x01 && v.Length >= 1)
                    {
                        opModeVal = v[0];
                        opModeStr = opModeVal switch
                        {
                            0x00 => "Online (正常在线)",
                            0x01 => "Low Power Mode (低功耗 / 疑似 FCC 锁或飞行模式)",
                            0x02 => "Factory Test Mode",
                            0x03 => "Offline",
                            0x04 => "Resetting",
                            0x05 => "Shutting Down",
                            0x06 => "Persistent Low Power Mode (持久 LPM / FCC 锁定)",
                            0x07 => "Mode Only Low Power",
                            _ => $"模式 (0x{opModeVal:X2})"
                        };
                    }
                    else if (t == 0x10 && v.Length >= 2)
                        offlineReason = BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(0, 2));
                    else if (t == 0x11 && v.Length >= 1)
                        hwRestricted = v[0] != 0;
                }
            }

            // 2. QMI_DMS_GET_DEVICE_HARDWARE_REV (0x002C)
            string hwRev = "-";
            var hwResp = await SendServiceRequestAsync(SVC_DMS, 0x002C).ConfigureAwait(false);
            if (hwResp != null && hwResp.Length >= 13)
            {
                foreach (var (t, v) in ParseTlvs(hwResp, 13))
                {
                    if (t == 0x01 && v.Length > 0)
                        hwRev = Encoding.ASCII.GetString(v).TrimEnd('\0');
                }
            }

            // 3. 扫描本机 PCI/USB WWAN 硬件 ID 并匹配内置 FCC / OEM 特征库
            var hwIds = FindWwanPnpHardwareIds();
            string matchedProfile = MatchKnownWwanFccProfile(hwIds, _wwan.Status.Model);

            // 综合判定
            string fccConclusion = opModeVal switch
            {
                0x00 => "✔ 当前已解锁 / 处于 Online 在线状态（若该卡出厂带 FCC 锁，说明已被当前主机 OEM 驱动/服务自动解锁）。",
                0x01 or 0x06 => "⚠ 基带处于 Low Power Mode (LPM)：若未开启飞行模式，极大概率触发了 FCC 锁，需对应品牌 OEM FCC 解锁服务放行。",
                _ => $"当前运行模式: {opModeStr}。"
            };

            sb.AppendLine($"基带运行模式 (DMS): {opModeStr}");
            sb.AppendLine($"硬件受限标志: {(hwRestricted ? "是 (Restricted)" : "否")}  |  离线原因掩码: 0x{offlineReason:X4}  |  硬件版本: {hwRev}");
            sb.AppendLine($"FCC 特征库识别: {matchedProfile}");
            sb.AppendLine($"当前 FCC 状态: {fccConclusion}");
            if (hwIds.Count > 0)
            {
                sb.AppendLine("识别到的 WWAN 硬件标识 (用于核对主板白名单):");
                foreach (var id in hwIds.Take(3))
                    sb.AppendLine($"  • {id}");
            }
            else
            {
                sb.AppendLine("BIOS 白名单状态: 本机已正常枚举并使用该网卡，未触发当前主板 BIOS 白名单拦截。");
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine($"FCC 锁检测异常: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
        return sb.ToString().TrimEnd();
    }

    private static string MatchKnownWwanFccProfile(List<string> hwIds, string modelName)
    {
        string joined = (string.Join(" ", hwIds) + " " + modelName).ToUpperInvariant();

        if (joined.Contains("DW5932") || joined.Contains("E0D8") || joined.Contains("8213") || joined.Contains("T99W373"))
            return "Dell DW5932e / Foxconn T99W373 (Snapdragon X62 5G) | OEM: Dell | 出厂带 FCC 锁（戴尔主机自动解锁，换至非戴尔主机需解锁）";
        if (joined.Contains("DW5931") || joined.Contains("DW5930") || joined.Contains("T99W175") || joined.Contains("E0AB"))
            return "Dell DW5930e/DW5931e / Foxconn T99W175 (Snapdragon X55 5G) | OEM: Dell/Lenovo | 出厂带 FCC 锁";
        if (joined.Contains("DW5821") || joined.Contains("T77W968"))
            return "Dell DW5821e / Foxconn T77W968 (Snapdragon X20 LTE) | OEM: Dell | 出厂带 FCC 锁";
        if (joined.Contains("RM520N") || joined.Contains("2C7C") && joined.Contains("0801"))
            return "Quectel RM520N (Snapdragon X62 5G) | 公版/OEM | 视固件版本决定是否带 FCC 锁";
        if (joined.Contains("EM120R") || joined.Contains("EM05"))
            return "Quectel EM05/EM120R (LTE) | OEM: Lenovo/ThinkPad | 联想定制版通常带 FCC 锁";
        if (joined.Contains("FM350"))
            return "Fibocom FM350-GL (MTK T700 5G) | OEM: HP/Lenovo/Dell | 多数 OEM 版带 FCC 锁";
        if (joined.Contains("L860") || joined.Contains("L850"))
            return "Fibocom L850/L860-GL (Intel XMM) | OEM: Lenovo/HP/Dell | 带 FCC 锁";

        return $"未命中预设特征库（型号: {modelName}），以实际 DMS 运行模式为准";
    }

    // ================= SIM 运营商网络锁检测 (QMI UIM 0x0B + 固件区域解析) =================

    public async Task<string> ProbeCarrierSimLockAsync()
    {
        var sb = new StringBuilder();
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            bool anyLocked = false;
            var lockDetails = new List<string>();
            int parsedApps = 0;

            // QMI_UIM_GET_CARD_STATUS (0x002F)
            var resp = await SendServiceRequestAsync(SVC_UIM, 0x002F).ConfigureAwait(false);
            if (resp != null && resp.Length >= 13)
            {
                foreach (var (t, v) in ParseTlvs(resp, 13))
                {
                    if (t == 0x10 && v.Length >= 9) // Card Status TLV
                    {
                        int numCards = v[8];
                        int pos = 9;
                        for (int c = 0; c < numCards && pos + 6 <= v.Length; c++)
                        {
                            byte cardState = v[pos];
                            byte numApps = v[pos + 5]; // card_state(1)+upin_state(1)+upin_ret(1)+upuk_ret(1)+err_code(1)+num_app(1)
                            pos += 6;

                            for (int a = 0; a < numApps && pos + 13 <= v.Length; a++)
                            {
                                byte appType = v[pos];
                                byte appState = v[pos + 1];
                                byte persoState = v[pos + 2];
                                byte persoFeature = v[pos + 3];
                                byte persoRetries = v[pos + 4];
                                byte aidLen = v[pos + 6];
                                int appRecordSize = 7 + aidLen + 7; // header(7) + aid(aidLen) + upin/pin1/pin2(7)

                                if (appType is 1 or 2 or 3 or 4) // SIM / USIM / RUIM / CSIM
                                {
                                    parsedApps++;
                                    string appName = appType switch { 1 => "SIM", 2 => "USIM(4G/5G)", 3 => "RUIM", 4 => "CSIM", _ => $"App({appType})" };
                                    // QMI_UIM perso_state: 0=Unknown, 1=InProgress, 2=Ready(无锁), 3=CodeRequired, 4=PUKRequired, 5=PermanentlyBlocked
                                    if (persoState is 3 or 4 or 5)
                                    {
                                        anyLocked = true;
                                        string feat = persoFeature switch
                                        {
                                            0 => "运营商网络锁 (GW Network)",
                                            1 => "网络子集锁 (Network Subset)",
                                            2 => "服务商锁 (Service Provider)",
                                            3 => "企业锁 (Corporate)",
                                            4 => "SIM/UIM 绑定锁",
                                            _ => $"个性化锁({persoFeature})"
                                        };
                                        lockDetails.Add($"卡槽{c + 1} [{appName}]: ⚠ 已锁定 ({feat}，剩余解锁次数={persoRetries})");
                                    }
                                    else
                                    {
                                        string stateStr = persoState == 2 ? "已就绪 / 无运营商锁" : (appState == 7 ? "已就绪 / 无锁" : $"状态({persoState})");
                                        lockDetails.Add($"卡槽{c + 1} [{appName}]: ✔ {stateStr}");
                                    }
                                }
                                pos += Math.Max(14, appRecordSize);
                            }
                        }
                    }
                }
            }

            // 固件/MBN 运营商区域标识解析
            string fw = _wwan.Status.Firmware ?? "-";
            string fwTag = IdentifyFirmwareCarrierTag(fw);

            sb.AppendLine(anyLocked
                ? "运营商网络锁结论: ⚠ 检测到 SIM / 运营商网络锁（Personalization Locked）！"
                : (parsedApps > 0
                    ? "运营商网络锁结论: ✔ 未检测到运营商网络锁（无 SIM Lock，支持全网通换卡）。"
                    : "运营商网络锁结论: 未读取到激活的 SIM 应用（请确认 SIM/eSIM 已插入并就绪）。"));

            foreach (var d in lockDetails)
                sb.AppendLine($"  • {d}");

            sb.AppendLine($"当前固件版本: {fw.Trim()}");
            sb.AppendLine($"固件区域/认证标识: {fwTag}");
        }
        catch (Exception ex)
        {
            sb.AppendLine($"运营商锁检测异常: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
        return sb.ToString().TrimEnd();
    }

    private static string IdentifyFirmwareCarrierTag(string fw)
    {
        string u = fw.ToUpperInvariant();
        if (u.Contains(".CT.") || u.Contains("_CT_")) return "CT (中国电信认证/预设配置；注：仅代表预设 MBN 配置，不等同于锁死其他运营商)";
        if (u.Contains(".CU.") || u.Contains("_CU_")) return "CU (中国联通认证/预设配置)";
        if (u.Contains("CMCC")) return "CMCC (中国移动认证/预设配置)";
        if (u.Contains("ATT")) return "ATT (美国 AT&T 运营商配置)";
        if (u.Contains("VZW")) return "VZW (美国 Verizon 运营商配置)";
        if (u.Contains("TMO")) return "TMO (T-Mobile 运营商配置)";
        if (u.Contains("ROW") || u.Contains("GEN")) return "ROW / Generic (全球公开全网通配置)";
        return "通用 / 未标注特定运营商标识";
    }

    private static List<string> FindWwanPnpHardwareIds()
    {
        var results = new List<string>();
        try
        {
            using var netClass = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}");
            if (netClass == null) return results;

            foreach (var sub in netClass.GetSubKeyNames())
            {
                try
                {
                    using var k = netClass.OpenSubKey(sub);
                    string desc = k?.GetValue("DriverDesc")?.ToString() ?? "";
                    string inst = k?.GetValue("DeviceInstanceID")?.ToString() ?? "";
                    if (desc.Contains("Snapdragon", StringComparison.OrdinalIgnoreCase) ||
                        desc.Contains("DW59", StringComparison.OrdinalIgnoreCase) ||
                        desc.Contains("DW58", StringComparison.OrdinalIgnoreCase) ||
                        desc.Contains("WWAN", StringComparison.OrdinalIgnoreCase) ||
                        desc.Contains("Mobile Broadband", StringComparison.OrdinalIgnoreCase) ||
                        desc.Contains("Fibocom", StringComparison.OrdinalIgnoreCase) ||
                        desc.Contains("Quectel", StringComparison.OrdinalIgnoreCase) ||
                        desc.Contains("Qualcomm", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrWhiteSpace(inst))
                            results.Add($"{desc}  =>  {inst}");
                    }
                }
                catch { }
            }
        }
        catch { }
        return results;
    }

    // ================= 语音 / 通话测试 (QMI VOICE 0x09) =================

    public byte LastCallId { get; private set; } = 1;

    public async Task<string> ProbeVoiceCapabilityAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            byte? cid = await EnsureClientIdAsync(SVC_VOICE).ConfigureAwait(false);
            if (cid == null)
                return "结果: 基带未开放 QMI VOICE (0x09) 服务（戴尔 OEM 固件已禁用蜂窝语音协议栈，不支持打电话或来电监听）。";

            // QMI_VOICE_GET_ALL_CALL_INFO (0x002E)
            var resp = await SendServiceRequestAsync(SVC_VOICE, 0x002E).ConfigureAwait(false);
            if (resp == null || resp.Length < 13)
                return $"结果: 已分配 VOICE ClientID={cid}，但查询通话状态无响应。";

            return $"★ 基带支持 QMI VOICE (0x09) 服务！(ClientID={cid}, 响应={resp.Length}B)\n" +
                   "可在下方输入号码点击“拨号”实测，接通后测试扬声器与麦克风是否有声音。";
        }
        catch (Exception ex)
        {
            return $"语音探测异常: {ex.Message}";
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<(bool Ok, string Message)> DialVoiceCallAsync(string phoneNumber)
    {
        string num = new string(phoneNumber.Where(c => char.IsDigit(c) || c == '+' || c == '*' || c == '#').ToArray());
        if (string.IsNullOrEmpty(num))
            return (false, "请输入有效的电话号码。");

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            byte[] numBytes = Encoding.ASCII.GetBytes(num);

            // 方式 1：仅发送必填 TLV 0x01 (Calling Number)，由基带自动选择 VoLTE / VoNR / CS
            byte[] BuildDialTlv(byte? callType)
            {
                using var ms = new MemoryStream();
                ms.WriteByte(0x01);
                ms.WriteByte((byte)(numBytes.Length & 0xFF));
                ms.WriteByte((byte)((numBytes.Length >> 8) & 0xFF));
                ms.Write(numBytes);
                if (callType.HasValue)
                    ms.Write(new byte[] { 0x10, 0x01, 0x00, callType.Value });
                return ms.ToArray();
            }

            // 依次尝试：自动模式(无 TLV 0x10) -> VoIP/VoLTE (0x06)
            byte?[] attempts = { null, 0x06 };
            ushort lastErr = 0;

            foreach (var ct in attempts)
            {
                var resp = await SendServiceRequestAsync(SVC_VOICE, 0x0020, BuildDialTlv(ct)).ConfigureAwait(false);
                if (resp == null || resp.Length < 13)
                    return (false, "拨号无响应（基带可能超时或未响应 QMI_VOICE_DIAL_CALL）。");

                ushort errCode = 0;
                bool ok = false;
                byte? callId = null;

                foreach (var (t, v) in ParseTlvs(resp, 13))
                {
                    if (t == 0x02 && v.Length >= 4)
                    {
                        ushort res = BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(0, 2));
                        errCode = BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(2, 2));
                        ok = res == 0;
                    }
                    else if (t == 0x10 && v.Length >= 1)
                    {
                        callId = v[0];
                        LastCallId = v[0];
                    }
                }

                if (ok)
                    return (true, $"✔ 已发起拨号至 {num} (CallID={callId ?? LastCallId})！请听电脑扬声器/手机端是否响铃，测试完点“挂断”。");

                lastErr = errCode;
                if (errCode != 0x0030) break; // 非参数错误无需换参数重试
            }

            string errDesc = lastErr switch
            {
                0x0030 => "INVALID_ARG (0x0030: 基带拒绝语音呼叫参数，常见于数据卡固件关闭了 VoLTE/IMS 语音承载)",
                0x0046 => "INVALID_OPERATION (0x0046: 当前状态不支持拨号)",
                0x0047 => "CALL_FAILED (0x0047: 呼叫失败，未注册 VoLTE/VoNR IMS)",
                0x004A => "NOT_SUPPORTED (0x004A: 固件不支持蜂窝语音)",
                0x0052 => "NO_EFFECT (0x0052)",
                _ => $"QMI Error=0x{lastErr:X4}"
            };

            return (false, $"拨号被基带拒绝: {errDesc}");
        }
        catch (Exception ex)
        {
            return (false, $"拨号异常: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<(bool Ok, string Message)> AnswerVoiceCallAsync(byte? callId = null)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            byte id = callId ?? LastCallId;
            byte[] tlv = { 0x01, 0x01, 0x00, id }; // QMI_VOICE_ANSWER_CALL (0x0022)
            var resp = await SendServiceRequestAsync(SVC_VOICE, 0x0022, tlv).ConfigureAwait(false);
            if (resp == null || resp.Length < 13) return (false, "接听无响应。");

            foreach (var (t, v) in ParseTlvs(resp, 13))
            {
                if (t == 0x02 && v.Length >= 4)
                {
                    ushort res = BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(0, 2));
                    ushort err = BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(2, 2));
                    return res == 0
                        ? (true, $"✔ 已发送接听指令 (CallID={id})，请测试双方语音是否有声音。")
                        : (false, $"接听失败 (QMI Error=0x{err:X4})，可能当前无来电振铃。");
                }
            }
            return (true, $"已请求接听 (CallID={id})。");
        }
        catch (Exception ex)
        {
            return (false, $"接听异常: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<(bool Ok, string Message)> EndVoiceCallAsync(byte? callId = null)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            byte id = callId ?? LastCallId;
            byte[] tlv = { 0x01, 0x01, 0x00, id }; // QMI_VOICE_END_CALL (0x0021)
            var resp = await SendServiceRequestAsync(SVC_VOICE, 0x0021, tlv).ConfigureAwait(false);
            if (resp == null || resp.Length < 13) return (false, "挂断无响应。");

            foreach (var (t, v) in ParseTlvs(resp, 13))
            {
                if (t == 0x02 && v.Length >= 4)
                {
                    ushort res = BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(0, 2));
                    ushort err = BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(2, 2));
                    return res == 0
                        ? (true, $"✔ 已挂断通话 (CallID={id})。")
                        : (false, $"挂断返回 (QMI Error=0x{err:X4})，可能通话已结束。");
                }
            }
            return (true, $"已发送挂断指令 (CallID={id})。");
        }
        catch (Exception ex)
        {
            return (false, $"挂断异常: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string> QueryVoiceCallStateAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var resp = await SendServiceRequestAsync(SVC_VOICE, 0x002E).ConfigureAwait(false);
            if (resp == null || resp.Length < 13) return "查询通话状态无响应。";

            var lines = new List<string>();
            foreach (var (t, v) in ParseTlvs(resp, 13))
            {
                if (t == 0x10 && v.Length >= 1) // Call Info List
                {
                    int count = v[0];
                    int pos = 1;
                    for (int i = 0; i < count && pos + 8 <= v.Length; i++)
                    {
                        byte cid = v[pos];
                        byte state = v[pos + 1];
                        byte callType = v[pos + 2];
                        byte dir = v[pos + 3];
                        LastCallId = cid;
                        string stateStr = state switch
                        {
                            0x01 => "拨号中 (Originating)",
                            0x02 => "来电振铃 (Incoming)",
                            0x03 => "通话中 (Conversation)",
                            0x04 => "呼叫保持 (Hold)",
                            0x05 => "对方振铃中 (Alerting)",
                            0x06 => "等待接听 (Waiting)",
                            0x07 => "正在挂断 (Disconnecting)",
                            0x08 => "已结束 (End)",
                            _ => $"状态(0x{state:X2})"
                        };
                        string dirStr = dir == 1 ? "去电" : (dir == 2 ? "来电" : "");
                        lines.Add($"CallID={cid} [{dirStr}] {stateStr}");
                        pos += 8;
                    }
                }
            }
            return lines.Count > 0 ? "当前活跃通话: " + string.Join(" | ", lines) : "当前无活跃通话（空闲）。";
        }
        catch (Exception ex)
        {
            return $"查询通话状态异常: {ex.Message}";
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string DecodeBcdIccid(byte[] buf, int start, int len)
    {
        var sb = new StringBuilder(len * 2);
        for (int i = 0; i < len; i++)
        {
            byte b = buf[start + i];
            int lo = b & 0x0F;
            int hi = (b >> 4) & 0x0F;
            if (lo <= 9) sb.Append((char)('0' + lo));
            if (hi <= 9) sb.Append((char)('0' + hi));
        }
        return sb.Length > 0 ? sb.ToString() : "-";
    }
}
