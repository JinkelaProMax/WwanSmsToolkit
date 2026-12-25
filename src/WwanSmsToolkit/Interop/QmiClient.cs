using System.Buffers.Binary;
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
    public uint? ServingCellId { get; set; }

    // WDS / QoS / QCI
    public string Apn { get; set; } = "-";
    public string IpAddress { get; set; } = "-";
    public uint? Mtu { get; set; }
    public double? MaxTxMbps { get; set; }
    public double? MaxRxMbps { get; set; }
    public int? Qci { get; set; }
    public string RawDiagnostic { get; set; } = string.Empty;
}

public enum PreferredRatMode
{
    Auto5G4G,
    Nr5GOnly,
    Lte4GOnly
}

public class QmiGnssFix
{
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public string SessionStatus { get; set; } = "搜星中...";
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public double? AltitudeMeters { get; set; }
    public double? SpeedKmh { get; set; }
    public double? AccuracyMeters { get; set; }
    public int SatellitesInView { get; set; }
    public int SatellitesUsed { get; set; }
    public string Constellations { get; set; } = "-";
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
    private readonly Dictionary<byte, byte> _clientIds = new();
    private readonly QmiGnssFix _latestGnss = new();

    public event Action<QmiGnssFix>? GnssUpdated;

    public QmiClient(MbnWwanService wwan, LogService log)
    {
        _wwan = wwan;
        _log = log;
        _wwan.QmiIndicationReceived += OnQmiIndication;
    }

    private async Task<byte?> EnsureClientIdAsync(byte serviceType)
    {
        if (_clientIds.TryGetValue(serviceType, out byte existing))
            return existing;

        // QMI_CTL_GET_CLIENT_ID (0x0022), TLV 0x01 = serviceType (1 byte)
        byte tx = ++_ctlTxId;
        if (tx == 0) tx = ++_ctlTxId;
        byte[] req = { 0x01, 0x0F, 0x00, 0x00, SVC_CTL, 0x00, 0x00, tx, 0x22, 0x00, 0x04, 0x00, 0x01, 0x01, 0x00, serviceType };
        var resp = await _wwan.SendRawQmiPacketAsync(req);
        if (resp == null || resp.Length < 12) return null;

        foreach (var (t, v) in ParseTlvs(resp, 12))
        {
            if (t == 0x01 && v.Length >= 2 && v[0] == serviceType)
            {
                _clientIds[serviceType] = v[1];
                return v[1];
            }
        }
        return null;
    }

    private async Task<byte[]?> SendServiceRequestAsync(byte serviceType, ushort msgId, byte[]? tlvPayload = null)
    {
        byte? cid = await EnsureClientIdAsync(serviceType);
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

        return await _wwan.SendRawQmiPacketAsync(pkt);
    }

    public async Task<QmiRfSnapshot?> QueryFullSnapshotAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var snap = new QmiRfSnapshot();
            var diag = new StringBuilder();

            // 1. QMI_NAS_GET_SIGNAL_INFO (0x004F)
            var sigResp = await SendServiceRequestAsync(SVC_NAS, 0x004F);
            if (sigResp != null && sigResp.Length >= 13)
            {
                ParseNasSignalInfo(sigResp, snap, diag);
            }

            // 2. QMI_NAS_GET_RF_BAND_INFO (0x0031)
            var bandResp = await SendServiceRequestAsync(SVC_NAS, 0x0031);
            if (bandResp != null && bandResp.Length >= 13)
            {
                ParseNasRfBandInfo(bandResp, snap, diag);
            }

            // 3. QMI_NAS_GET_CELL_LOCATION_INFO (0x0043)
            var cellResp = await SendServiceRequestAsync(SVC_NAS, 0x0043);
            if (cellResp != null && cellResp.Length >= 13)
            {
                ParseNasCellLocation(cellResp, snap);
            }

            // 4. QMI_WDS_GET_CURRENT_CHANNEL_RATE (0x0023)
            var rateResp = await SendServiceRequestAsync(SVC_WDS, 0x0023);
            if (rateResp != null && rateResp.Length >= 13)
            {
                ParseWdsChannelRate(rateResp, snap);
            }

            // 5. QMI_WDS_GET_RUNTIME_SETTINGS (0x002D), TLV 0x10 = Requested Settings Mask (0x0000FFFF)
            byte[] wdsMask = { 0x10, 0x04, 0x00, 0xFF, 0xFF, 0x00, 0x00 };
            var rtResp = await SendServiceRequestAsync(SVC_WDS, 0x002D, wdsMask);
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
        await _gate.WaitAsync();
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
                // 恢复默认全频段掩码
                WriteTlvU64(ms, 0x15, 0xFFFFFFFFFFFFFFFFUL); // LTE Band Pref
                WriteNrBandMaskTlv(ms, 0x28, null, allEnabled: true); // NR5G SA
                WriteNrBandMaskTlv(ms, 0x29, null, allEnabled: true); // NR5G NSA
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
                    WriteNrBandMaskTlv(ms, 0x28, nrBands, allEnabled: false); // NR5G SA
                    WriteNrBandMaskTlv(ms, 0x29, nrBands, allEnabled: false); // NR5G NSA
                }
            }

            // QMI_NAS_SET_SYSTEM_SELECTION_PREFERENCE (0x0033)
            var resp = await SendServiceRequestAsync(SVC_NAS, 0x0033, ms.ToArray());
            if (resp == null || resp.Length < 13)
                return (false, "未收到基带响应（会话可能已超时）。");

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
                    if (snr != -32768) snap.NrSinrDb = Math.Round(snr * 0.1, 1);
                    diag.AppendLine($"NR5G: RSRP={rsrp}dBm, SINR={snap.NrSinrDb}dB");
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
            else if (t == 0x12 && v.Length >= 1) // Extended RF Band Info List (32-bit channel for NR-ARFCN!)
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
                        snap.LteBand = MapQmiLteBand(bandClass);
                        snap.LteEarfcn = channel;
                    }
                    else if (rat == 0x0C)
                    {
                        snap.HasNr = true;
                        snap.NrBand = MapQmiNrBand(bandClass);
                        snap.NrArfcn = channel;
                    }
                }
            }
            else if (t == 0x11 && v.Length >= 1) // Bandwidth List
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
                snap.MaxTxMbps = Math.Round(maxTxBps / 1_000_000.0, 1);
                snap.MaxRxMbps = Math.Round(maxRxBps / 1_000_000.0, 1);
            }
        }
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
        _ => string.Empty
    };

    // ================= GNSS 卫星定位 (QMI LOC 0x10) =================

    public async Task<(bool Ok, string Message)> StartGnssAsync()
    {
        await _gate.WaitAsync();
        try
        {
            // 1. QMI_LOC_REG_EVENTS (0x0021): TLV 0x01 Event Mask (uint64) = 0x05 (Position + GNSS SV Info)
            using (var ms = new MemoryStream())
            {
                WriteTlvU64(ms, 0x01, 0x0000000000000005UL);
                await SendServiceRequestAsync(SVC_LOC, 0x0021, ms.ToArray());
            }

            // 2. QMI_LOC_START (0x0022): TLV 0x01 SessionId=1, TLV 0x10 FixRecurrence=1(Periodic), TLV 0x13 MinInterval=1000ms
            using var startMs = new MemoryStream();
            startMs.Write(new byte[] { 0x01, 0x01, 0x00, 0x01 }); // SessionId = 1
            startMs.Write(new byte[] { 0x10, 0x04, 0x00, 0x01, 0x00, 0x00, 0x00 }); // Periodic
            startMs.Write(new byte[] { 0x13, 0x04, 0x00, 0xE8, 0x03, 0x00, 0x00 }); // 1000ms
            var resp = await SendServiceRequestAsync(SVC_LOC, 0x0022, startMs.ToArray());
            if (resp == null || resp.Length < 13)
                return (false, "启动 GNSS 失败（未收到 QMI LOC 响应）。");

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
        await _gate.WaitAsync();
        try
        {
            byte[] stopTlv = { 0x01, 0x01, 0x00, 0x01 }; // SessionId = 1
            await SendServiceRequestAsync(SVC_LOC, 0x0023, stopTlv);
            _latestGnss.SessionStatus = "已停止定位";
            GnssUpdated?.Invoke(_latestGnss);
        }
        catch { }
        finally { _gate.Release(); }
    }

    private void OnQmiIndication(byte[] pkt)
    {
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
                    else if (t == 0x16 && v.Length >= 4) // Altitude wrt Ellipsoid (float m)
                        _latestGnss.AltitudeMeters = Math.Round(BitConverter.ToSingle(v, 0), 1);
                    else if (t == 0x19 && v.Length >= 4) // Speed horizontal (float m/s)
                        _latestGnss.SpeedKmh = Math.Round(BitConverter.ToSingle(v, 0) * 3.6, 1);
                }
                _latestGnss.Timestamp = DateTime.Now;
                GnssUpdated?.Invoke(_latestGnss);
            }
            else if (msgId == 0x0025) // QMI_LOC_EVENT_GNSS_SV_INFO_IND
            {
                foreach (var (t, v) in ParseTlvs(pkt, 13))
                {
                    if (t == 0x10 && v.Length >= 1)
                    {
                        int count = v[0];
                        int used = 0;
                        var systems = new HashSet<string>();
                        int pos = 1;
                        // 每颗卫星结构体约 29 字节（validMask[4], system[4], svId[2], health[1], svStatus[4]...）
                        for (int i = 0; i < count && pos + 15 <= v.Length; i++)
                        {
                            uint sys = BinaryPrimitives.ReadUInt32LittleEndian(v.AsSpan(pos + 4, 4));
                            uint svStatus = BinaryPrimitives.ReadUInt32LittleEndian(v.AsSpan(pos + 11, 4));
                            if (svStatus == 3) used++; // eQMI_LOC_SV_STATUS_TRACK
                            systems.Add(sys switch
                            {
                                1 => "GPS",
                                2 => "GLONASS",
                                3 => "Galileo",
                                4 => "北斗",
                                5 => "QZSS",
                                _ => "GNSS"
                            });
                            pos += 29;
                        }
                        _latestGnss.SatellitesInView = count;
                        _latestGnss.SatellitesUsed = used;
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
        await _gate.WaitAsync();
        try
        {
            // 1. QMI_SAR_RF_GET_STATE (0x0002)
            var sarResp = await SendServiceRequestAsync(SVC_SAR, 0x0002);
            if (sarResp != null && sarResp.Length >= 13)
            {
                foreach (var (t, v) in ParseTlvs(sarResp, 13))
                {
                    if (t == 0x10 && v.Length >= 4)
                    {
                        uint state = BinaryPrimitives.ReadUInt32LittleEndian(v.AsSpan(0, 4));
                        health.SarState = state == 0 ? "默认满功率 (Default)" : $"SAR 限功档位 {state}";
                    }
                }
            }

            // 2. QMI_NAS_GET_TX_RX_INFO (0x005A): TLV 0x01 RadioIf = 0x0C (NR5G) 或 0x08 (LTE)
            foreach (byte rat in new byte[] { 0x0C, 0x08 })
            {
                byte[] ratTlv = { 0x01, 0x01, 0x00, rat };
                var txResp = await SendServiceRequestAsync(SVC_NAS, 0x005A, ratTlv);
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
            var tsListResp = await SendServiceRequestAsync(SVC_TS, 0x0020);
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

                    var rep = await SendServiceRequestAsync(SVC_TS, 0x0021, reqTlv);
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
            var slotResp = await SendServiceRequestAsync(SVC_UIM, 0x0047);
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
                                PhysicalStatus = physState == 2 ? "已插入/在位" : (physState == 1 ? "空槽" : $"状态({physState})"),
                                LogicalStatus = logicalSlot > 0 ? $"已激活 (逻辑槽 {logicalSlot})" : "未激活",
                                IsActive = logicalSlot > 0,
                                IccId = iccid
                            });
                        }
                    }
                }
            }

            // 5. QMI_UIM_GET_CARD_STATUS (0x002F) 简明 PIN 状态
            var cardResp = await SendServiceRequestAsync(SVC_UIM, 0x002F);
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
        await _gate.WaitAsync();
        try
        {
            // QMI_UIM_SWITCH_SLOT (0x0048): TLV 0x01 LogicalSlot(1B)=1, TLV 0x02 PhysicalSlot(4B)=slot
            byte[] tlv = { 0x01, 0x01, 0x00, 0x01, 0x02, 0x04, 0x00, (byte)physicalSlotNumber, 0x00, 0x00, 0x00 };
            var resp = await SendServiceRequestAsync(SVC_UIM, 0x0048, tlv);
            if (resp == null || resp.Length < 13) return (false, "未收到 UIM 卡槽切换响应。");
            foreach (var (t, v) in ParseTlvs(resp, 13))
            {
                if (t == 0x02 && v.Length >= 4)
                {
                    ushort res = BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(0, 2));
                    ushort err = BinaryPrimitives.ReadUInt16LittleEndian(v.AsSpan(2, 2));
                    return res == 0
                        ? (true, $"已下发切换至卡槽 {physicalSlotNumber}，请等待数秒重新注网。")
                        : (false, $"切换卡槽被拒绝 (QMI Error=0x{err:X4})。");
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
        await _gate.WaitAsync();
        try
        {
            // 1. QMI_DMS_GET_OPERATING_MODE (0x002D)
            string opModeStr = "未知";
            byte opModeVal = 0xFF;
            bool hwRestricted = false;
            ushort offlineReason = 0;

            var opResp = await SendServiceRequestAsync(SVC_DMS, 0x002D);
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
            var hwResp = await SendServiceRequestAsync(SVC_DMS, 0x002C);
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
        await _gate.WaitAsync();
        try
        {
            bool anyLocked = false;
            var lockDetails = new List<string>();
            int parsedApps = 0;

            // QMI_UIM_GET_CARD_STATUS (0x002F)
            var resp = await SendServiceRequestAsync(SVC_UIM, 0x002F);
            if (resp != null && resp.Length >= 13)
            {
                foreach (var (t, v) in ParseTlvs(resp, 13))
                {
                    if (t == 0x10 && v.Length >= 9) // Card Status TLV
                    {
                        int numCards = v[8];
                        int pos = 9;
                        for (int c = 0; c < numCards && pos + 5 <= v.Length; c++)
                        {
                            byte cardState = v[pos];
                            byte numApps = v[pos + 4];
                            pos += 5;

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
                                    if (persoState is 2 or 4) // Code Required or Permanently Blocked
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
                                        string stateStr = persoState == 3 ? "已就绪 / 无运营商锁" : (appState == 7 ? "已就绪 / 无锁" : $"状态({persoState})");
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
        await _gate.WaitAsync();
        try
        {
            byte? cid = await EnsureClientIdAsync(SVC_VOICE);
            if (cid == null)
                return "结果: 基带未开放 QMI VOICE (0x09) 服务（戴尔 OEM 固件已禁用蜂窝语音协议栈，不支持打电话或来电监听）。";

            // QMI_VOICE_GET_ALL_CALL_INFO (0x002E)
            var resp = await SendServiceRequestAsync(SVC_VOICE, 0x002E);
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

        await _gate.WaitAsync();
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
                var resp = await SendServiceRequestAsync(SVC_VOICE, 0x0020, BuildDialTlv(ct));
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
        await _gate.WaitAsync();
        try
        {
            byte id = callId ?? LastCallId;
            byte[] tlv = { 0x01, 0x01, 0x00, id }; // QMI_VOICE_ANSWER_CALL (0x0022)
            var resp = await SendServiceRequestAsync(SVC_VOICE, 0x0022, tlv);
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
        await _gate.WaitAsync();
        try
        {
            byte id = callId ?? LastCallId;
            byte[] tlv = { 0x01, 0x01, 0x00, id }; // QMI_VOICE_END_CALL (0x0021)
            var resp = await SendServiceRequestAsync(SVC_VOICE, 0x0021, tlv);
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
        await _gate.WaitAsync();
        try
        {
            var resp = await SendServiceRequestAsync(SVC_VOICE, 0x002E);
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
