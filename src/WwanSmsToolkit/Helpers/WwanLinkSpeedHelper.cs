using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace WwanSmsToolkit.Helpers;

public readonly record struct WwanLinkRateSnapshot(
    double? LiveRxMbps,
    double? LiveTxMbps,
    double? LinkRxMbps,
    double? LinkTxMbps);

/// <summary>
/// 读取 Windows WWAN 蜂窝网卡的精确上/下行协商链路速率（GetIfEntry2）以及实时吞吐速率（字节差分）。
/// </summary>
public static class WwanLinkSpeedHelper
{
    private const uint IfOperStatusUp = 1;

    private static readonly object _lock = new();
    private static DateTime _lastSampleTime = DateTime.MinValue;
    private static DateTime _lastAdapterProbeUtc = DateTime.MinValue;
    private static ulong _lastRxBytes;
    private static ulong _lastTxBytes;
    private static uint _cachedIfIndex;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MIB_IF_ROW2
    {
        public ulong InterfaceLuid;
        public uint InterfaceIndex;
        public Guid InterfaceGuid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)]
        public string Alias;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)]
        public string Description;
        public uint PhysicalAddressLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] PhysicalAddress;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] PermanentPhysicalAddress;
        public uint Mtu;
        public uint Type;
        public uint TunnelType;
        public uint MediaType;
        public uint PhysicalMediumType;
        public uint AccessType;
        public uint DirectionType;
        public byte InterfaceAndOperStatusFlags;
        public uint OperStatus;
        public uint AdminStatus;
        public uint MediaConnectState;
        public Guid NetworkGuid;
        public uint ConnectionType;
        public ulong TransmitLinkSpeed;
        public ulong ReceiveLinkSpeed;
        public ulong InOctets;
        public ulong InUcastPkts;
        public ulong InNUcastPkts;
        public ulong InDiscards;
        public ulong InErrors;
        public ulong InUnknownProtos;
        public ulong InUcastOctets;
        public ulong InMulticastOctets;
        public ulong InBroadcastOctets;
        public ulong OutOctets;
        public ulong OutUcastPkts;
        public ulong OutNUcastPkts;
        public ulong OutDiscards;
        public ulong OutErrors;
        public ulong OutUcastOctets;
        public ulong OutMulticastOctets;
        public ulong OutBroadcastOctets;
        public ulong OutQLen;
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern int GetIfEntry2(ref MIB_IF_ROW2 row);

    private static uint FindWwanInterfaceIndex()
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            bool isWwan = ni.NetworkInterfaceType is NetworkInterfaceType.Wwanpp or NetworkInterfaceType.Wwanpp2
                       || ni.Description.Contains("Snapdragon", StringComparison.OrdinalIgnoreCase)
                       || ni.Description.Contains("DW59", StringComparison.OrdinalIgnoreCase)
                       || ni.Description.Contains("Mobile Broadband", StringComparison.OrdinalIgnoreCase)
                       || ni.Description.Contains("WWAN", StringComparison.OrdinalIgnoreCase);
            if (!isWwan) continue;

            try
            {
                int idx = ni.GetIPProperties().GetIPv4Properties()?.Index ?? 0;
                if (idx > 0) return (uint)idx;
            }
            catch { }
        }
        return 0;
    }

    public static WwanLinkRateSnapshot QueryCurrent()
    {
        lock (_lock)
        {
            try
            {
                var now = DateTime.UtcNow;

                // 优先走零分配的 GetIfEntry2 快速路径；仅在未缓存或网卡状态失效时重新枚举网卡列表
                if (_cachedIfIndex != 0)
                {
                    var row = new MIB_IF_ROW2 { InterfaceIndex = _cachedIfIndex };
                    if (GetIfEntry2(ref row) == 0 && row.OperStatus == IfOperStatusUp)
                        return BuildSnapshotFromRow(row, now);

                    _cachedIfIndex = 0;
                    _lastSampleTime = DateTime.MinValue;
                }

                if ((now - _lastAdapterProbeUtc).TotalSeconds < 5)
                    return default;
                _lastAdapterProbeUtc = now;

                uint idx = FindWwanInterfaceIndex();
                if (idx == 0) return default;

                var freshRow = new MIB_IF_ROW2 { InterfaceIndex = idx };
                if (GetIfEntry2(ref freshRow) != 0 || freshRow.OperStatus != IfOperStatusUp)
                    return default;

                _cachedIfIndex = idx;
                _lastSampleTime = DateTime.MinValue;
                return BuildSnapshotFromRow(freshRow, now);
            }
            catch
            {
                return default;
            }
        }
    }

    private static WwanLinkRateSnapshot BuildSnapshotFromRow(in MIB_IF_ROW2 row, DateTime now)
    {
        double? linkRx = (row.ReceiveLinkSpeed > 0 && row.ReceiveLinkSpeed < ulong.MaxValue)
            ? Math.Round(row.ReceiveLinkSpeed / 1_000_000.0, 0)
            : null;
        double? linkTx = (row.TransmitLinkSpeed > 0 && row.TransmitLinkSpeed < ulong.MaxValue)
            ? Math.Round(row.TransmitLinkSpeed / 1_000_000.0, 0)
            : null;

        double? liveRx = null;
        double? liveTx = null;
        if (_lastSampleTime != DateTime.MinValue)
        {
            double dt = (now - _lastSampleTime).TotalSeconds;
            if (dt >= 0.3 && dt <= 60)
            {
                ulong dRx = row.InOctets >= _lastRxBytes ? row.InOctets - _lastRxBytes : 0;
                ulong dTx = row.OutOctets >= _lastTxBytes ? row.OutOctets - _lastTxBytes : 0;
                liveRx = Math.Round(dRx * 8.0 / (dt * 1_000_000.0), 1);
                liveTx = Math.Round(dTx * 8.0 / (dt * 1_000_000.0), 1);
            }
        }

        _lastRxBytes = row.InOctets;
        _lastTxBytes = row.OutOctets;
        _lastSampleTime = now;

        return new WwanLinkRateSnapshot(liveRx, liveTx, linkRx, linkTx);
    }
}
