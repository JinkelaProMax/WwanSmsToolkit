using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace WwanSmsToolkit.Models;

public class WwanDeviceStatus : INotifyPropertyChanged
{
    private bool _isConnected;
    private string _interfaceId = string.Empty;
    private string _manufacturer = "未检测到设备";
    private string _model = "-";
    private string _firmware = "-";
    private string _deviceId = "-";
    private string _subscriberId = "-";
    private string _simIccId = "-";
    private string _phoneNumber = "-";
    private string _providerName = "无服务";
    private string _providerId = "-";
    private string _dataClass = "无";
    private string _registerState = "未注册";
    private string _readyState = "未就绪";
    private string _radioState = "未知";
    private int _signalStrengthPercent;
    private uint _rawRssi;
    private string _smsStoreStatus = "-";

    // 真实 5G NR / 4G LTE 射频参数
    private bool _hasLiveCellMetrics;
    private string _nrBand = string.Empty;
    private uint _nrArfcn;
    private int? _nrRsrpDbm;
    private double? _nrRsrqDb;
    private double? _nrSinrDb;
    private uint? _nrPci;
    private uint? _nrTac;
    private ulong? _nrNci;

    private string _lteBand = string.Empty;
    private uint _lteEarfcn;
    private int? _lteRsrpDbm;
    private int? _lteRsrqDb;
    private uint? _ltePci;
    private uint? _lteTac;
    private uint? _lteCellId;

    private int? _effectiveRsrpDbm;
    private bool _isRsrpEstimated;

    public bool IsConnected { get => _isConnected; set => SetField(ref _isConnected, value); }
    public string InterfaceId { get => _interfaceId; set => SetField(ref _interfaceId, value); }
    public string Manufacturer { get => _manufacturer; set => SetField(ref _manufacturer, value); }
    public string Model { get => _model; set => SetField(ref _model, value); }
    public string Firmware { get => _firmware; set => SetField(ref _firmware, value); }
    public string DeviceId { get => _deviceId; set => SetField(ref _deviceId, value); }
    public string SubscriberId { get => _subscriberId; set => SetField(ref _subscriberId, value); }
    public string SimIccId { get => _simIccId; set => SetField(ref _simIccId, value); }
    public string PhoneNumber { get => _phoneNumber; set => SetField(ref _phoneNumber, value); }
    public string ProviderName { get => _providerName; set => SetField(ref _providerName, value); }
    public string ProviderId { get => _providerId; set => SetField(ref _providerId, value); }
    public string DataClass { get => _dataClass; set => SetField(ref _dataClass, value); }
    public string RegisterState { get => _registerState; set => SetField(ref _registerState, value); }
    public string ReadyState { get => _readyState; set => SetField(ref _readyState, value); }
    public string RadioState { get => _radioState; set => SetField(ref _radioState, value); }
    public int SignalStrengthPercent { get => _signalStrengthPercent; set => SetField(ref _signalStrengthPercent, value); }
    public uint RawRssi { get => _rawRssi; set => SetField(ref _rawRssi, value); }
    public string SmsStoreStatus { get => _smsStoreStatus; set => SetField(ref _smsStoreStatus, value); }

    public bool HasLiveCellMetrics { get => _hasLiveCellMetrics; set => SetField(ref _hasLiveCellMetrics, value); }
    public string NrBand { get => _nrBand; set => SetField(ref _nrBand, value); }
    public uint NrArfcn { get => _nrArfcn; set => SetField(ref _nrArfcn, value); }
    public int? NrRsrpDbm { get => _nrRsrpDbm; set => SetField(ref _nrRsrpDbm, value); }
    public double? NrRsrqDb { get => _nrRsrqDb; set => SetField(ref _nrRsrqDb, value); }
    public double? NrSinrDb { get => _nrSinrDb; set => SetField(ref _nrSinrDb, value); }
    public uint? NrPci { get => _nrPci; set => SetField(ref _nrPci, value); }
    public uint? NrTac { get => _nrTac; set => SetField(ref _nrTac, value); }
    public ulong? NrNci { get => _nrNci; set => SetField(ref _nrNci, value); }

    public string LteBand { get => _lteBand; set => SetField(ref _lteBand, value); }
    public uint LteEarfcn { get => _lteEarfcn; set => SetField(ref _lteEarfcn, value); }
    public int? LteRsrpDbm { get => _lteRsrpDbm; set => SetField(ref _lteRsrpDbm, value); }
    public int? LteRsrqDb { get => _lteRsrqDb; set => SetField(ref _lteRsrqDb, value); }
    public uint? LtePci { get => _ltePci; set => SetField(ref _ltePci, value); }
    public uint? LteTac { get => _lteTac; set => SetField(ref _lteTac, value); }
    public uint? LteCellId { get => _lteCellId; set => SetField(ref _lteCellId, value); }

    public int? EffectiveRsrpDbm { get => _effectiveRsrpDbm; set => SetField(ref _effectiveRsrpDbm, value); }
    public bool IsRsrpEstimated { get => _isRsrpEstimated; set => SetField(ref _isRsrpEstimated, value); }

    public string BandSummary
    {
        get
        {
            string nrShort = string.IsNullOrEmpty(NrBand) ? "" : NrBand.Split(' ')[0];
            if (!string.IsNullOrEmpty(nrShort) && !string.IsNullOrEmpty(LteBand))
                return $"{nrShort}+{LteBand}";
            if (!string.IsNullOrEmpty(nrShort)) return nrShort;
            if (!string.IsNullOrEmpty(LteBand)) return LteBand;
            return string.Empty;
        }
    }

    public string StatusBarRfDetails
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(BandSummary))
                parts.Add(BandSummary);
            if (NrRsrpDbm.HasValue)
                parts.Add($"NR {NrRsrpDbm.Value} dBm");
            else if (LteRsrpDbm.HasValue)
                parts.Add($"LTE {LteRsrpDbm.Value} dBm");
            else if (EffectiveRsrpDbm.HasValue)
                parts.Add($"≈{EffectiveRsrpDbm.Value} dBm");

            if (NrSinrDb.HasValue)
                parts.Add($"SINR {NrSinrDb.Value:0.#} dB");
            else if (NrRsrqDb.HasValue)
                parts.Add($"RSRQ {NrRsrqDb.Value:0.#} dB");
            else if (LteRsrqDb.HasValue)
                parts.Add($"RSRQ {LteRsrqDb.Value} dB");

            return string.Join(" · ", parts);
        }
    }

    public string SignalBarsText => SignalStrengthPercent switch
    {
        >= 80 => "\uE870", // 5 bars (SignalBars5)
        >= 60 => "\uE86F", // 4 bars (SignalBars4)
        >= 40 => "\uE86E", // 3 bars (SignalBars3)
        >= 20 => "\uE86D", // 2 bars (SignalBars2)
        > 0 => "\uE86C",   // 1 bar  (SignalBars1)
        _ => "\uE871"      // No signal (SignalNotConnected)
    };

    public event PropertyChangedEventHandler? PropertyChanged;
    private void SetField<T>(ref T field, T value, [CallerMemberName] string? prop = null)
    {
        if (!EqualityComparer<T>.Default.Equals(field, value))
        {
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
            if (prop == nameof(SignalStrengthPercent))
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SignalBarsText)));
        }
    }
}

public class StatusKeyValueItem
{
    public string Category { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}
