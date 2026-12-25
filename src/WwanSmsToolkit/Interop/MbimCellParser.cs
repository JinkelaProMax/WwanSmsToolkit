using System.Buffers.Binary;

namespace WwanSmsToolkit.Interop;

public class ParsedBaseStationsInfo
{
    public uint SystemType { get; set; }

    // 5G NR Serving Cell
    public bool HasNr { get; set; }
    public string NrBand { get; set; } = string.Empty;
    public uint NrArfcn { get; set; }
    public int? NrRsrpDbm { get; set; }
    public double? NrRsrqDb { get; set; }
    public double? NrSinrDb { get; set; }
    public uint? NrPci { get; set; }
    public uint? NrTac { get; set; }
    public ulong? NrNci { get; set; }

    // 4G LTE Serving Cell
    public bool HasLte { get; set; }
    public string LteBand { get; set; } = string.Empty;
    public uint LteEarfcn { get; set; }
    public int? LteRsrpDbm { get; set; }
    public int? LteRsrqDb { get; set; }
    public uint? LtePci { get; set; }
    public uint? LteTac { get; set; }
    public uint? LteCellId { get; set; }
}

/// <summary>
/// 微软官方 MBIMEx (MBB_UUID_BASIC_CONNECT_EXTENSIONS, CID=11 MBIM_CID_BASE_STATIONS_INFO)
/// 5G NR / 4G LTE 基站与射频信号解析器 + 3GPP Band 换算 + 科学 RSRP 信号百分比计算。
/// </summary>
public static class MbimCellParser
{
    public const string BasicConnectExtServiceUuid = "{3D01DCC5-FEF5-4D05-0D3A-BEF7058E9AAF}";
    public const uint CidBaseStationsInfo = 11;

    public static byte[] BuildBaseStationsInfoRequest(bool includeNrCount = true)
    {
        // MBIM_BASE_STATIONS_INFO_REQ:
        // MaxGSMCount(0), MaxUMTSCount(0), MaxTDSCDMACount(0), MaxLTECount(4), MaxCDMACount(0), [MaxNRCount(4)]
        byte[] buf = new byte[includeNrCount ? 24 : 20];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(12, 4), 4);
        if (includeNrCount)
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(20, 4), 4);
        return buf;
    }

    public static ParsedBaseStationsInfo ParseBaseStationsInfo(byte[] data)
    {
        var info = new ParsedBaseStationsInfo();
        if (data == null || data.Length < 36) return info;

        info.SystemType = ReadU32(data, 0);

        // LTE Serving Cell (Offset 28, Size 32)
        uint lteOffset = ReadU32(data, 28);
        uint lteSize = ReadU32(data, 32);
        if (lteOffset > 0 && lteSize >= 32 && lteOffset + lteSize <= data.Length)
        {
            ParseLteServingCell(data, (int)lteOffset, (int)lteSize, info);
        }

        // 5G NR Serving Cells (Offset 76, Size 80) - MBIMEx 3.0
        if (data.Length >= 84)
        {
            uint nrOffset = ReadU32(data, 76);
            uint nrSize = ReadU32(data, 80);
            if (nrOffset > 0 && nrSize >= 12 && nrOffset + nrSize <= data.Length)
            {
                ParseNrServingCells(data, (int)nrOffset, (int)nrSize, info);
            }
        }

        return info;
    }

    private static void ParseLteServingCell(byte[] data, int offset, int size, ParsedBaseStationsInfo info)
    {
        uint cellId = ReadU32(data, offset + 8);
        uint earfcn = ReadU32(data, offset + 12);
        uint pci = ReadU32(data, offset + 16);
        uint tac = ReadU32(data, offset + 20);
        int rawRsrp = ReadI32(data, offset + 24);
        int rawRsrq = ReadI32(data, offset + 28);

        if (earfcn == 0xFFFFFFFF && pci == 0xFFFFFFFF && rawRsrp == -1) return;

        info.HasLte = true;
        if (cellId != 0xFFFFFFFF) info.LteCellId = cellId;
        if (pci != 0xFFFFFFFF) info.LtePci = pci;
        if (tac != 0xFFFFFFFF) info.LteTac = tac;

        if (earfcn != 0xFFFFFFFF)
        {
            info.LteEarfcn = earfcn;
            info.LteBand = EarfcnToLteBand(earfcn);
        }

        // 兼容直接 dBm (-140..-44) 或 3GPP 标度 (0..97 -> val - 140)
        if (rawRsrp >= -150 && rawRsrp <= -30)
            info.LteRsrpDbm = rawRsrp;
        else if (rawRsrp >= 0 && rawRsrp <= 97)
            info.LteRsrpDbm = rawRsrp - 140;

        if (rawRsrq >= -30 && rawRsrq <= 0)
            info.LteRsrqDb = rawRsrq;
        else if (rawRsrq >= 0 && rawRsrq <= 34)
            info.LteRsrqDb = (rawRsrq / 2) - 20;
    }

    private static void ParseNrServingCells(byte[] data, int offset, int size, ParsedBaseStationsInfo info)
    {
        uint count = ReadU32(data, offset);
        if (count == 0 || count > 32) return;

        // OL_PAIR_LIST 在 offset + 4
        if (offset + 4 + 8 > data.Length) return;
        uint elemOffset = ReadU32(data, offset + 4);
        uint elemSize = ReadU32(data, offset + 8);

        // 不同基带固件中 elemOffset 可能相对于 NRServingCells 块起点或整个响应包起点
        int entryPos = (offset + (int)elemOffset + (int)elemSize <= data.Length && elemSize >= 32)
            ? offset + (int)elemOffset
            : (elemOffset + elemSize <= data.Length && elemSize >= 32 ? (int)elemOffset : -1);

        if (entryPos < 0 || entryPos + 32 > data.Length) return;

        ulong nci = ReadU64(data, entryPos + 8);
        uint pci = ReadU32(data, entryPos + 16);
        uint nrarfcn = ReadU32(data, entryPos + 20);
        uint tac = ReadU32(data, entryPos + 24);
        uint rawRsrp = ReadU32(data, entryPos + 28);
        uint rawRsrq = entryPos + 36 <= data.Length ? ReadU32(data, entryPos + 32) : 0xFFFFFFFF;
        uint rawSinr = entryPos + 40 <= data.Length ? ReadU32(data, entryPos + 36) : 0xFFFFFFFF;

        if (nrarfcn == 0xFFFFFFFF && pci == 0xFFFFFFFF && rawRsrp == 0xFFFFFFFF) return;

        info.HasNr = true;
        if (nci != 0xFFFFFFFFFFFFFFFF && nci != 0xFFFFFFFF) info.NrNci = nci;
        if (pci != 0xFFFFFFFF) info.NrPci = pci;
        if (tac != 0xFFFFFFFF) info.NrTac = tac;

        if (nrarfcn != 0xFFFFFFFF)
        {
            info.NrArfcn = nrarfcn;
            info.NrBand = NrArfcnToBand(nrarfcn);
        }

        // WWAN_NR_SERVING_CELLS_INFO: RSRP 0..127 -> -156..-29 dBm; 也兼容有符号 dBm
        int signedRsrp = unchecked((int)rawRsrp);
        if (signedRsrp >= -156 && signedRsrp <= -30)
            info.NrRsrpDbm = signedRsrp;
        else if (rawRsrp <= 127)
            info.NrRsrpDbm = (int)rawRsrp - 156;

        if (rawRsrq != 0xFFFFFFFF)
        {
            int signedRsrq = unchecked((int)rawRsrq);
            if (signedRsrq >= -43 && signedRsrq <= 20)
                info.NrRsrqDb = signedRsrq;
            else if (rawRsrq <= 127)
                info.NrRsrqDb = Math.Round((rawRsrq * 0.5) - 43.0, 1);
        }

        if (rawSinr != 0xFFFFFFFF)
        {
            int signedSinr = unchecked((int)rawSinr);
            if (signedSinr >= -23 && signedSinr <= 40)
                info.NrSinrDb = signedSinr;
            else if (rawSinr <= 127)
                info.NrSinrDb = Math.Round((rawSinr * 0.5) - 23.0, 1);
        }
    }

    /// <summary>
    /// 科学计算 4G LTE / 5G NR 信号百分比（对齐 Windows 11 体感：-125 dBm = 0%，-75 dBm = 100%）。
    /// -98 dBm 约为 54%（3格），-88 dBm 约为 74%（4格），-78 dBm 约为 94%（满格）。
    /// </summary>
    public static int RsrpDbmToPercent(int rsrpDbm)
    {
        if (rsrpDbm <= -125) return 0;
        if (rsrpDbm >= -75) return 100;
        return (int)Math.Round((rsrpDbm + 125.0) * 100.0 / 50.0);
    }

    /// <summary>
    /// 当驱动未返回扩展 RSRP 时，针对 4G/5G 使用 Windows 11 标准非线性 RSSI(0..31) 估算 RSRP(dBm) 与百分比。
    /// </summary>
    public static (int EstimatedRsrpDbm, int Percent) EstimateLteNrFromRawRssi(uint rawRssi)
    {
        if (rawRssi == 0 || rawRssi == 99) return (-125, 0);
        int estDbm = Math.Clamp(-113 + (int)rawRssi * 2, -125, -51);
        return (estDbm, RsrpDbmToPercent(estDbm));
    }

    /// <summary>3GPP TS 38.104 常见 5G NR-ARFCN 到 Band 换算（重点覆盖国内三大运营商及全球主流频段）</summary>
    public static string NrArfcnToBand(uint arfcn) => arfcn switch
    {
        >= 620000 and <= 653333 => "n78 (3.5GHz)",
        >= 499200 and <= 537999 => "n41 (2.6GHz)",
        >= 693334 and <= 733333 => "n79 (4.9GHz)",
        >= 653334 and <= 680000 => "n77 (3.7GHz)",
        >= 422000 and <= 434000 => "n1 (2100MHz)",
        >= 361000 and <= 376000 => "n3 (1800MHz)",
        >= 151600 and <= 160600 => "n28 (700MHz)",
        >= 173800 and <= 178800 => "n5 (850MHz)",
        >= 185000 and <= 192000 => "n8 (900MHz)",
        >= 524000 and <= 538000 => "n7 (2600MHz)",
        >= 460000 and <= 480000 => "n40 (2300MHz)",
        _ => $"NR({arfcn})"
    };

    /// <summary>3GPP TS 36.101 常见 4G LTE EARFCN 到 Band 换算</summary>
    public static string EarfcnToLteBand(uint earfcn) => earfcn switch
    {
        <= 599 => "B1",
        >= 1200 and <= 1949 => "B3",
        >= 2400 and <= 2649 => "B5",
        >= 2750 and <= 3449 => "B7",
        >= 3450 and <= 3799 => "B8",
        >= 6150 and <= 6449 => "B20",
        >= 9210 and <= 9659 => "B28",
        >= 36200 and <= 36349 => "B34",
        >= 37750 and <= 38249 => "B38",
        >= 38250 and <= 38649 => "B39",
        >= 38650 and <= 39649 => "B40",
        >= 39650 and <= 41589 => "B41",
        _ => $"LTE({earfcn})"
    };

    /// <summary>3GPP TS 38.104 标准 NR-ARFCN 转精确中心频率 (MHz)</summary>
    public static double? NrArfcnToFreqMhz(uint arfcn)
    {
        if (arfcn == 0) return null;
        if (arfcn < 600000) return Math.Round(arfcn * 0.005, 1);                          // 0 - 3000 MHz
        if (arfcn < 2016667) return Math.Round(3000.0 + (arfcn - 600000) * 0.015, 1);     // 3000 - 24250 MHz
        if (arfcn <= 3279165) return Math.Round(24250.08 + (arfcn - 2016667) * 0.06, 1);  // mmWave
        return null;
    }

    /// <summary>3GPP TS 36.101 常见 LTE EARFCN 转下行中心频率 (MHz)</summary>
    public static double? EarfcnToFreqMhz(uint earfcn) => earfcn switch
    {
        <= 599 => Math.Round(2110.0 + 0.1 * earfcn, 1),
        >= 1200 and <= 1949 => Math.Round(1805.0 + 0.1 * (earfcn - 1200), 1),
        >= 2400 and <= 2649 => Math.Round(869.0 + 0.1 * (earfcn - 2400), 1),
        >= 2750 and <= 3449 => Math.Round(2620.0 + 0.1 * (earfcn - 2750), 1),
        >= 3450 and <= 3799 => Math.Round(925.0 + 0.1 * (earfcn - 3450), 1),
        >= 9210 and <= 9659 => Math.Round(758.0 + 0.1 * (earfcn - 9210), 1),
        >= 37750 and <= 38249 => Math.Round(2570.0 + 0.1 * (earfcn - 37750), 1),
        >= 38250 and <= 38649 => Math.Round(1880.0 + 0.1 * (earfcn - 38250), 1),
        >= 38650 and <= 39649 => Math.Round(2300.0 + 0.1 * (earfcn - 38650), 1),
        >= 39650 and <= 41589 => Math.Round(2496.0 + 0.1 * (earfcn - 39650), 1),
        _ => null
    };

    private static uint ReadU32(byte[] buf, int off) => BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(off, 4));
    private static int ReadI32(byte[] buf, int off) => BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(off, 4));
    private static ulong ReadU64(byte[] buf, int off) => BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(off, 8));
}
