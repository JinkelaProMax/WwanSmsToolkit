using System.Runtime.InteropServices;

namespace WwanSmsToolkit.Interop;

// 精确对齐 C:\Windows\System32\wwanapi.dll 官方 TypeLib ({DCBBBAB6-0001-4BBB-AAEE-338E368AF6FA})

public enum MBN_READY_STATE : uint
{
    MBN_READY_STATE_OFF = 0,
    MBN_READY_STATE_INITIALIZED = 1,
    MBN_READY_STATE_SIM_NOT_INSERTED = 2,
    MBN_READY_STATE_BAD_SIM = 3,
    MBN_READY_STATE_FAILURE = 4,
    MBN_READY_STATE_NOT_ACTIVATED = 5,
    MBN_READY_STATE_DEVICE_LOCKED = 6,
    MBN_READY_STATE_NO_ESIM_PROFILE = 7
}

public enum MBN_REGISTER_STATE : uint
{
    MBN_REGISTER_STATE_NONE = 0,
    MBN_REGISTER_STATE_DEREGISTERED = 1,
    MBN_REGISTER_STATE_SEARCHING = 2,
    MBN_REGISTER_STATE_HOME = 3,
    MBN_REGISTER_STATE_ROAMING = 4,
    MBN_REGISTER_STATE_PARTNER = 5,
    MBN_REGISTER_STATE_DENIED = 6
}

public enum MBN_REGISTER_MODE : uint
{
    MBN_REGISTER_MODE_NONE = 0,
    MBN_REGISTER_MODE_AUTOMATIC = 1,
    MBN_REGISTER_MODE_MANUAL = 2
}

[Flags]
public enum MBN_DATA_CLASS : uint
{
    MBN_DATA_CLASS_NONE = 0x00000000,
    MBN_DATA_CLASS_GPRS = 0x00000001,
    MBN_DATA_CLASS_EDGE = 0x00000002,
    MBN_DATA_CLASS_UMTS = 0x00000004,
    MBN_DATA_CLASS_HSDPA = 0x00000008,
    MBN_DATA_CLASS_HSUPA = 0x00000010,
    MBN_DATA_CLASS_LTE = 0x00000020,
    MBN_DATA_CLASS_5G_NSA = 0x00000040,
    MBN_DATA_CLASS_5G_SA = 0x00000080,
    MBN_DATA_CLASS_1XRTT = 0x00010000,
    MBN_DATA_CLASS_1XEVDO = 0x00020000,
    MBN_DATA_CLASS_1XEVDO_REVA = 0x00040000,
    MBN_DATA_CLASS_1XEVDV = 0x00080000,
    MBN_DATA_CLASS_3XRTT = 0x00100000,
    MBN_DATA_CLASS_1XEVDO_REVB = 0x00200000,
    MBN_DATA_CLASS_UMB = 0x00400000,
    MBN_DATA_CLASS_CUSTOM = 0x80000000
}

public enum MBN_RADIO : uint
{
    MBN_RADIO_OFF = 0,
    MBN_RADIO_ON = 1
}

public enum MBN_SMS_FORMAT : uint
{
    MBN_SMS_FORMAT_NONE = 0,
    MBN_SMS_FORMAT_PDU = 1,
    MBN_SMS_FORMAT_TEXT = 2
}

public enum MBN_SMS_FLAG : uint
{
    MBN_SMS_FLAG_ALL = 0,
    MBN_SMS_FLAG_INDEX = 1,
    MBN_SMS_FLAG_NEW = 2,
    MBN_SMS_FLAG_OLD = 3,
    MBN_SMS_FLAG_SENT = 4,
    MBN_SMS_FLAG_DRAFT = 5
}

public enum MBN_MSG_STATUS : uint
{
    MBN_MSG_STATUS_NEW = 0,
    MBN_MSG_STATUS_OLD = 1,
    MBN_MSG_STATUS_DRAFT = 2,
    MBN_MSG_STATUS_SENT = 3
}

[StructLayout(LayoutKind.Sequential)]
public struct MBN_SMS_FILTER
{
    public MBN_SMS_FLAG flag;
    public uint messageIndex;
}

[StructLayout(LayoutKind.Sequential)]
public struct MBN_SMS_STATUS_INFO
{
    public uint flag;
    public uint messageIndex;
}

[StructLayout(LayoutKind.Sequential)]
public struct MBN_INTERFACE_CAPS
{
    public uint cellularClass;
    public uint voiceClass;
    public uint dataClass;
    [MarshalAs(UnmanagedType.BStr)] public string customDataClass;
    public uint gsmBandClass;
    public uint cdmaBandClass;
    [MarshalAs(UnmanagedType.BStr)] public string customBandClass;
    public uint smsCaps;
    public uint controlCaps;
    [MarshalAs(UnmanagedType.BStr)] public string deviceID;
    [MarshalAs(UnmanagedType.BStr)] public string manufacturer;
    [MarshalAs(UnmanagedType.BStr)] public string model;
    [MarshalAs(UnmanagedType.BStr)] public string firmwareInfo;
}

[StructLayout(LayoutKind.Sequential)]
public struct MBN_PROVIDER
{
    [MarshalAs(UnmanagedType.BStr)] public string providerID;
    public uint providerState;
    [MarshalAs(UnmanagedType.BStr)] public string providerName;
    public uint dataClass;
}

[ComImport, Guid("BDFEE05B-4418-11DD-90ED-001C257CCFF1")]
public class MbnInterfaceManagerClass { }

[ComImport, Guid("DCBBBAB6-201B-4BBB-AAEE-338E368AF6FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMbnInterfaceManager
{
    [PreserveSig]
    int GetInterface([MarshalAs(UnmanagedType.LPWStr)] string interfaceID, out IMbnInterface mbnInterface);

    [PreserveSig]
    int GetInterfaces([MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UNKNOWN)] out object[] mbnInterfaces);
}

[ComImport, Guid("DCBBBAB6-2001-4BBB-AAEE-338E368AF6FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMbnInterface
{
    [PreserveSig] int get_InterfaceID([MarshalAs(UnmanagedType.BStr)] out string interfaceID);
    [PreserveSig] int GetInterfaceCapability(out MBN_INTERFACE_CAPS interfaceCaps);
    [PreserveSig] int GetSubscriberInformation(out IMbnSubscriberInformation subscriberInformation);
    [PreserveSig] int GetReadyState(out MBN_READY_STATE readyState);
    [PreserveSig] int InEmergencyMode(out bool emergencyMode);
    [PreserveSig] int GetHomeProvider(out MBN_PROVIDER homeProvider);
    [PreserveSig] int GetPreferredProviders([MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_RECORD)] out MBN_PROVIDER[] preferredProviders);
    [PreserveSig] int SetPreferredProviders([MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_RECORD)] MBN_PROVIDER[] preferredProviders, out uint requestID);
    [PreserveSig] int GetVisibleProviders(out uint age, [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_RECORD)] out MBN_PROVIDER[] visibleProviders);
    [PreserveSig] int ScanNetwork(out uint requestID);
    [PreserveSig] int GetConnection(out IntPtr mbnConnection);
}

[ComImport, Guid("459ECC43-BCF5-11DC-A8A8-001321F1405F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMbnSubscriberInformation
{
    [PreserveSig] int get_SubscriberID([MarshalAs(UnmanagedType.BStr)] out string subscriberID);
    [PreserveSig] int get_SimIccID([MarshalAs(UnmanagedType.BStr)] out string simIccID);
    [PreserveSig] int get_TelephoneNumbers([MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_BSTR)] out string[] telephoneNumbers);
}

[ComImport, Guid("DCBBBAB6-2003-4BBB-AAEE-338E368AF6FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMbnSignal
{
    [PreserveSig] int GetSignalStrength(out uint signalStrength);
    [PreserveSig] int GetSignalError(out uint signalError);
}

[ComImport, Guid("DCBBBAB6-2009-4BBB-AAEE-338E368AF6FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMbnRegistration
{
    [PreserveSig] int GetRegisterState(out MBN_REGISTER_STATE registerState);
    [PreserveSig] int GetRegisterMode(out MBN_REGISTER_MODE registerMode);
    [PreserveSig] int GetProviderID([MarshalAs(UnmanagedType.BStr)] out string providerID);
    [PreserveSig] int GetProviderName([MarshalAs(UnmanagedType.BStr)] out string providerName);
    [PreserveSig] int GetRoamingText([MarshalAs(UnmanagedType.BStr)] out string roamingText);
    [PreserveSig] int GetAvailableDataClasses(out uint availableDataClasses);
    [PreserveSig] int GetCurrentDataClass(out uint currentDataClass);
    [PreserveSig] int GetRegistrationNetworkError(out uint registrationNetworkError);
    [PreserveSig] int GetPacketAttachNetworkError(out uint packetAttachNetworkError);
    [PreserveSig] int SetRegisterMode(MBN_REGISTER_MODE registerMode, [MarshalAs(UnmanagedType.LPWStr)] string providerID, uint dataClass, out uint requestID);
}

[ComImport, Guid("DCCCCAB6-201F-4BBB-AAEE-338E368AF6FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMbnRadio
{
    [PreserveSig] int get_SoftwareRadioState(out MBN_RADIO softwareRadioState);
    [PreserveSig] int get_HardwareRadioState(out MBN_RADIO hardwareRadioState);
    [PreserveSig] int SetSoftwareRadioState(MBN_RADIO radioState, out uint requestID);
}

[ComImport, Guid("DCBBBAB6-2012-4BBB-AAEE-338E368AF6FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMbnSmsConfiguration
{
    [PreserveSig] int get_ServiceCenterAddress([MarshalAs(UnmanagedType.BStr)] out string scAddress);
    [PreserveSig] int put_ServiceCenterAddress([MarshalAs(UnmanagedType.LPWStr)] string scAddress);
    [PreserveSig] int get_MaxMessageIndex(out uint index);
    [PreserveSig] int get_CdmaShortMsgSize(out uint shortMsgSize);
    [PreserveSig] int get_SmsFormat(out MBN_SMS_FORMAT smsFormat);
    [PreserveSig] int put_SmsFormat(MBN_SMS_FORMAT smsFormat);
}

[ComImport, Guid("DCBBBAB6-2013-4BBB-AAEE-338E368AF6FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMbnSmsReadMsgPdu
{
    [PreserveSig] int get_Index(out uint index);
    [PreserveSig] int get_Status(out MBN_MSG_STATUS status);
    [PreserveSig] int get_PduData([MarshalAs(UnmanagedType.BStr)] out string pduData);
    [PreserveSig] int get_Message([MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UI1)] out byte[] message);
}

[ComImport, Guid("DCBBBAB6-2015-4BBB-AAEE-338E368AF6FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMbnSms
{
    [PreserveSig] int GetSmsConfiguration(out IMbnSmsConfiguration smsConfiguration);
    [PreserveSig] int SetSmsConfiguration(IMbnSmsConfiguration smsConfiguration, out uint requestID);
    [PreserveSig] int SmsSendPdu([MarshalAs(UnmanagedType.LPWStr)] string pduData, byte size, out uint requestID);
    [PreserveSig] int SmsSendCdma([MarshalAs(UnmanagedType.LPWStr)] string address, uint encoding, uint language, uint sizeInCharacters, [MarshalAs(UnmanagedType.LPWStr)] string message, out uint requestID);
    [PreserveSig] int SmsSendCdmaPdu([MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UI1)] byte[] message, out uint requestID);
    [PreserveSig] int SmsRead(ref MBN_SMS_FILTER smsFilter, MBN_SMS_FORMAT smsFormat, out uint requestID);
    [PreserveSig] int SmsDelete(ref MBN_SMS_FILTER smsFilter, out uint requestID);
    [PreserveSig] int GetSmsStatus(out MBN_SMS_STATUS_INFO smsStatusInfo);
}

[ComImport, Guid("DCBBBAB6-2016-4BBB-AAEE-338E368AF6FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMbnSmsEvents
{
    [PreserveSig] int OnSmsConfigurationChange(IMbnSms sms);
    [PreserveSig] int OnSetSmsConfigurationComplete(IMbnSms sms, uint requestID, int status);
    [PreserveSig] int OnSmsSendComplete(IMbnSms sms, uint requestID, int status);
    [PreserveSig] int OnSmsReadComplete(
        IMbnSms sms,
        MBN_SMS_FORMAT smsFormat,
        [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UNKNOWN)] object[] readMsgs,
        bool moreMsgs,
        uint requestID,
        int status);
    [PreserveSig] int OnSmsNewClass0Message(IMbnSms sms, MBN_SMS_FORMAT smsFormat, [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UNKNOWN)] object[] readMsgs);
    [PreserveSig] int OnSmsDeleteComplete(IMbnSms sms, uint requestID, int status);
    [PreserveSig] int OnSmsStatusChange(IMbnSms sms);
}

[ComImport, Guid("DCBBBAB6-2004-4BBB-AAEE-338E368AF6FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMbnSignalEvents
{
    [PreserveSig] int OnSignalStateChange(IMbnSignal newInterface);
}

[ComImport, Guid("DCBBBAB6-200A-4BBB-AAEE-338E368AF6FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMbnRegistrationEvents
{
    [PreserveSig] int OnRegisterModeAvailable(IMbnRegistration newInterface);
    [PreserveSig] int OnRegisterStateChange(IMbnRegistration newInterface);
    [PreserveSig] int OnPacketServiceStateChange(IMbnRegistration newInterface);
    [PreserveSig] int OnSetRegisterModeComplete(IMbnRegistration newInterface, uint requestID, int status);
}

// ================= MBIM Device Services COM 接口（精准对齐 wwanapi.dll TypeLib） =================

[StructLayout(LayoutKind.Sequential)]
public struct MBN_DEVICE_SERVICE
{
    [MarshalAs(UnmanagedType.BStr)] public string deviceServiceID;
    public int dataWriteSupported;
    public int dataReadSupported;
}

[ComImport, Guid("2269DAA3-2A9F-4165-A501-CE00A6F7A75B")]
public class MbnDeviceServicesManagerClass { }

[ComImport, Guid("20A26258-6811-4478-AC1D-13324E45E41C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMbnDeviceServicesManager
{
    [PreserveSig]
    int GetDeviceServicesContext([MarshalAs(UnmanagedType.LPWStr)] string networkInterfaceID, out IMbnDeviceServicesContext mbnDevicesContext);
}

[ComImport, Guid("FC5AC347-1592-4068-80BB-6A57580150D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMbnDeviceServicesContext
{
    [PreserveSig]
    int EnumerateDeviceServices([MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_RECORD)] out MBN_DEVICE_SERVICE[] deviceServices);

    [PreserveSig]
    int GetDeviceService([MarshalAs(UnmanagedType.LPWStr)] string deviceServiceID, out IMbnDeviceService mbnDeviceService);

    [PreserveSig] int get_MaxCommandSize(out uint maxCommandSize);
    [PreserveSig] int get_MaxDataSize(out uint maxDataSize);
}

[ComImport, Guid("B3BB9A71-DC70-4BE9-A4DA-7886AE8B191B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMbnDeviceService
{
    [PreserveSig] int QuerySupportedCommands(out uint requestID);
    [PreserveSig] int OpenCommandSession(out uint requestID);
    [PreserveSig] int CloseCommandSession(out uint requestID);

    [PreserveSig]
    int SetCommand(
        uint commandID,
        [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UI1)] byte[] deviceServiceSetData,
        out uint requestID);

    [PreserveSig]
    int QueryCommand(
        uint commandID,
        [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UI1)] byte[] deviceServiceQueryData,
        out uint requestID);

    [PreserveSig] int OpenDataSession(out uint requestID);
    [PreserveSig] int CloseDataSession(out uint requestID);

    [PreserveSig]
    int WriteData(
        [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UI1)] byte[] deviceServiceData,
        out uint requestID);

    [PreserveSig] int get_InterfaceID([MarshalAs(UnmanagedType.BStr)] out string interfaceID);
    [PreserveSig] int get_DeviceServiceID([MarshalAs(UnmanagedType.BStr)] out string deviceServiceID);
    [PreserveSig] int get_IsCommandSessionOpen(out int value);
    [PreserveSig] int get_IsDataSessionOpen(out int value);
}

[ComImport, Guid("0A900C19-6824-4E97-B76E-CF239D0CA642"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMbnDeviceServicesEvents
{
    [PreserveSig]
    int OnQuerySupportedCommandsComplete(
        IMbnDeviceService deviceService,
        [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UI4)] uint[] commandIDList,
        int status,
        uint requestID);

    [PreserveSig] int OnOpenCommandSessionComplete(IMbnDeviceService deviceService, int status, uint requestID);
    [PreserveSig] int OnCloseCommandSessionComplete(IMbnDeviceService deviceService, int status, uint requestID);

    [PreserveSig]
    int OnSetCommandComplete(
        IMbnDeviceService deviceService,
        uint responseID,
        [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UI1)] byte[] deviceServiceData,
        int status,
        uint requestID);

    [PreserveSig]
    int OnQueryCommandComplete(
        IMbnDeviceService deviceService,
        uint responseID,
        [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UI1)] byte[] deviceServiceData,
        int status,
        uint requestID);

    [PreserveSig]
    int OnEventNotification(
        IMbnDeviceService deviceService,
        uint eventID,
        [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UI1)] byte[] deviceServiceData);

    [PreserveSig] int OnOpenDataSessionComplete(IMbnDeviceService deviceService, int status, uint requestID);
    [PreserveSig] int OnCloseDataSessionComplete(IMbnDeviceService deviceService, int status, uint requestID);
    [PreserveSig] int OnWriteDataComplete(IMbnDeviceService deviceService, int status, uint requestID);

    [PreserveSig]
    int OnReadData(
        IMbnDeviceService deviceService,
        [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UI1)] byte[] deviceServiceData);

    [PreserveSig] int OnInterfaceStateChange([MarshalAs(UnmanagedType.LPWStr)] string interfaceID, uint stateChange);
}
