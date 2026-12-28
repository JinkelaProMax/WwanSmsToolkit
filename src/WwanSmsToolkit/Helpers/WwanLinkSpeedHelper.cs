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
    private static DateTime _lastSampleTime = DateTime.MinValue;
    private static long _lastRxBytes;
    private static long _lastTxBytes;
    private static string _lastAdapterId = string.Empty;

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

    public static WwanLinkRateSnapshot QueryCurrent()
    {
        try
        {
            NetworkInterface? wwan = null;
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                bool isWwan = ni.NetworkInterfaceType is NetworkInterfaceType.Wwanpp or NetworkInterfaceType.Wwanpp2
                           || ni.Description.Contains("Snapdragon", StringComparison.OrdinalIgnoreCase)
                           || ni.Description.Contains("DW59", StringComparison.OrdinalIgnoreCase)
                           || ni.Description.Contains("Mobile Broadband", StringComparison.OrdinalIgnoreCase)
                           || ni.Description.Contains("WWAN", StringComparison.OrdinalIgnoreCase);
                if (isWwan)
                {
                    wwan = ni;
                    break;
                }
            }
            if (wwan == null) return default;

            double? linkRx = wwan.Speed > 0 ? Math.Round(wwan.Speed / 1_000_000.0, 0) : null;
            double? linkTx = null;

            // 通过 Win32 GetIfEntry2 获取与 Windows「蜂窝网络 状态」完全一致的上行/下行协商速率
            try
            {
                int idx = wwan.GetIPProperties().GetIPv4Properties()?.Index ?? 0;
                if (idx > 0)
                {
                    var row = new MIB_IF_ROW2 { InterfaceIndex = (uint)idx };
                    if (GetIfEntry2(ref row) == 0)
                    {
                        if (row.ReceiveLinkSpeed > 0 && row.ReceiveLinkSpeed < ulong.MaxValue)
                            linkRx = Math.Round(row.ReceiveLinkSpeed / 1_000_000.0, 0);
                        if (row.TransmitLinkSpeed > 0 && row.TransmitLinkSpeed < ulong.MaxValue)
                            linkTx = Math.Round(row.TransmitLinkSpeed / 1_000_000.0, 0);
                    }
                }
            }
            catch { }

            // 计算实时吞吐速率 (Mbps)
            double? liveRx = null;
            double? liveTx = null;
            try
            {
                var stats = wwan.GetIPStatistics();
                var now = DateTime.UtcNow;
                if (_lastAdapterId == wwan.Id && _lastSampleTime != DateTime.MinValue)
                {
                    double dt = (now - _lastSampleTime).TotalSeconds;
                    if (dt >= 0.3 && dt <= 60)
                    {
                        long dRx = Math.Max(0, stats.BytesReceived - _lastRxBytes);
                        long dTx = Math.Max(0, stats.BytesSent - _lastTxBytes);
                        liveRx = Math.Round(dRx * 8.0 / (dt * 1_000_000.0), 1);
                        liveTx = Math.Round(dTx * 8.0 / (dt * 1_000_000.0), 1);
                    }
                }
                _lastAdapterId = wwan.Id;
                _lastRxBytes = stats.BytesReceived;
                _lastTxBytes = stats.BytesSent;
                _lastSampleTime = now;
            }
            catch { }

            return new WwanLinkRateSnapshot(liveRx, liveTx, linkRx, linkTx);
        }
        catch
        {
            return default;
        }
    }
}
