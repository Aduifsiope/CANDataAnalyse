using System.Runtime.InteropServices;
using System.Text;
using CanDataAnalyse.Devices.Errors;

namespace CanDataAnalyse.Devices.CanalystII;

internal static class CanalystNativeLibraryLocator
{
    public static string GetBundledPath() => Path.Combine(
        AppContext.BaseDirectory,
        "Devices",
        "CANalyst-II",
        "ControlCAN.dll");
}

internal sealed unsafe class CanalystNativeLibrary : ICanalystNativeApi
{
    private const uint DeviceType = 4;
    private const int MaximumDeviceCount = 50;
    private const uint NativeDisconnected = uint.MaxValue;

    private readonly nint _libraryHandle;
    private readonly OpenDeviceDelegate _openDevice;
    private readonly CloseDeviceDelegate _closeDevice;
    private readonly InitializeChannelDelegate _initializeChannel;
    private readonly ReadBoardInfoDelegate _readBoardInfo;
    private readonly GetReceiveCountDelegate _getReceiveCount;
    private readonly ChannelCommandDelegate _clearBuffer;
    private readonly ChannelCommandDelegate _startChannel;
    private readonly ChannelCommandDelegate _resetChannel;
    private readonly TransmitDelegate _transmit;
    private readonly ReceiveDelegate _receive;
    private readonly FindDevicesDelegate _findDevices;
    private bool _disposed;

    private CanalystNativeLibrary(nint libraryHandle)
    {
        _libraryHandle = libraryHandle;
        _openDevice = GetExport<OpenDeviceDelegate>("VCI_OpenDevice");
        _closeDevice = GetExport<CloseDeviceDelegate>("VCI_CloseDevice");
        _initializeChannel = GetExport<InitializeChannelDelegate>("VCI_InitCAN");
        _readBoardInfo = GetExport<ReadBoardInfoDelegate>("VCI_ReadBoardInfo");
        _getReceiveCount = GetExport<GetReceiveCountDelegate>("VCI_GetReceiveNum");
        _clearBuffer = GetExport<ChannelCommandDelegate>("VCI_ClearBuffer");
        _startChannel = GetExport<ChannelCommandDelegate>("VCI_StartCAN");
        _resetChannel = GetExport<ChannelCommandDelegate>("VCI_ResetCAN");
        _transmit = GetExport<TransmitDelegate>("VCI_Transmit");
        _receive = GetExport<ReceiveDelegate>("VCI_Receive");
        _findDevices = GetExport<FindDevicesDelegate>("VCI_FindUsbDevice2");
    }

    public static CanalystNativeLibrary Load(string libraryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(libraryPath);
        if (!Environment.Is64BitProcess)
        {
            throw CreateDriverException(
                "CANALYST_PROCESS_NOT_X64",
                "CANalyst-II requires the x64 application build.");
        }

        var fullPath = Path.GetFullPath(libraryPath);
        if (!File.Exists(fullPath))
        {
            throw CreateDriverException(
                "CANALYST_DLL_NOT_FOUND",
                $"CANalyst-II SDK library was not found at '{fullPath}'.");
        }

        nint handle = 0;
        try
        {
            handle = NativeLibrary.Load(fullPath);
            return new CanalystNativeLibrary(handle);
        }
        catch (Exception exception) when (exception is BadImageFormatException or
            DllNotFoundException or EntryPointNotFoundException)
        {
            if (handle != 0)
            {
                NativeLibrary.Free(handle);
            }

            throw CreateDriverException(
                $"CANALYST_{exception.GetType().Name.ToUpperInvariant()}",
                $"CANalyst-II SDK could not be loaded: {exception.Message}");
        }
    }

    public IReadOnlyList<CanalystBoardInfo> FindDevices()
    {
        ThrowIfDisposed();
        var nativeBoards = new CanalystBoardInfoNative[MaximumDeviceCount];
        uint count;
        fixed (CanalystBoardInfoNative* pointer = nativeBoards)
        {
            count = _findDevices(pointer);
        }

        if (count == NativeDisconnected)
        {
            throw CreateDriverException(
                "CANALYST_FIND_DISCONNECTED",
                "CANalyst-II device enumeration failed.");
        }

        if (count > MaximumDeviceCount)
        {
            throw CreateDriverException(
                $"CANALYST_FIND_COUNT_{count}",
                "CANalyst-II returned an invalid device count.");
        }

        var result = new CanalystBoardInfo[count];
        for (var index = 0; index < result.Length; index++)
        {
            result[index] = ToManagedBoard(index, nativeBoards[index]);
        }

        return result;
    }

    public uint OpenDevice(int deviceIndex)
    {
        ThrowIfDisposed();
        return _openDevice(DeviceType, CheckedIndex(deviceIndex), 0);
    }

    public uint CloseDevice(int deviceIndex)
    {
        ThrowIfDisposed();
        return _closeDevice(DeviceType, CheckedIndex(deviceIndex));
    }

    public uint ReadBoardInfo(int deviceIndex, out CanalystBoardInfo boardInfo)
    {
        ThrowIfDisposed();
        var native = new CanalystBoardInfoNative();
        var result = _readBoardInfo(DeviceType, CheckedIndex(deviceIndex), &native);
        boardInfo = ToManagedBoard(deviceIndex, native);
        return result;
    }

    public uint InitializeChannel(
        int deviceIndex,
        int channelIndex,
        CanalystInitConfiguration configuration)
    {
        ThrowIfDisposed();
        var native = new CanalystInitConfigNative
        {
            AcceptanceCode = configuration.AcceptanceCode,
            AcceptanceMask = configuration.AcceptanceMask,
            Filter = configuration.Filter,
            Timing0 = configuration.Timing0,
            Timing1 = configuration.Timing1,
            Mode = configuration.Mode,
        };
        return _initializeChannel(
            DeviceType,
            CheckedIndex(deviceIndex),
            CheckedIndex(channelIndex),
            &native);
    }

    public uint ClearBuffer(int deviceIndex, int channelIndex)
    {
        ThrowIfDisposed();
        return _clearBuffer(DeviceType, CheckedIndex(deviceIndex), CheckedIndex(channelIndex));
    }

    public uint StartChannel(int deviceIndex, int channelIndex)
    {
        ThrowIfDisposed();
        return _startChannel(DeviceType, CheckedIndex(deviceIndex), CheckedIndex(channelIndex));
    }

    public uint ResetChannel(int deviceIndex, int channelIndex)
    {
        ThrowIfDisposed();
        return _resetChannel(DeviceType, CheckedIndex(deviceIndex), CheckedIndex(channelIndex));
    }

    public uint GetReceiveCount(int deviceIndex, int channelIndex)
    {
        ThrowIfDisposed();
        return _getReceiveCount(
            DeviceType,
            CheckedIndex(deviceIndex),
            CheckedIndex(channelIndex));
    }

    public CanalystReceiveResult Receive(
        int deviceIndex,
        int channelIndex,
        int capacity,
        int waitTimeMilliseconds)
    {
        ThrowIfDisposed();
        if (capacity is < 1 or > 2500)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        var nativeFrames = new CanalystCanObjectNative[capacity];
        uint result;
        fixed (CanalystCanObjectNative* pointer = nativeFrames)
        {
            result = _receive(
                DeviceType,
                CheckedIndex(deviceIndex),
                CheckedIndex(channelIndex),
                pointer,
                checked((uint)capacity),
                waitTimeMilliseconds);
        }

        if (result == NativeDisconnected || result == 0)
        {
            return new CanalystReceiveResult(result, Array.Empty<CanalystCanObject>());
        }

        if (result > capacity)
        {
            throw CreateDriverException(
                $"CANALYST_RECEIVE_COUNT_{result}",
                "CANalyst-II returned more frames than the supplied receive buffer.");
        }

        var frames = new CanalystCanObject[result];
        for (var index = 0; index < frames.Length; index++)
        {
            frames[index] = ToManagedFrame(nativeFrames[index]);
        }

        return new CanalystReceiveResult(result, frames);
    }

    public uint Transmit(
        int deviceIndex,
        int channelIndex,
        IReadOnlyList<CanalystCanObject> frames)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(frames);
        if (frames.Count is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(frames));
        }

        var nativeFrames = new CanalystCanObjectNative[frames.Count];
        for (var index = 0; index < frames.Count; index++)
        {
            nativeFrames[index] = ToNativeFrame(frames[index]);
        }

        fixed (CanalystCanObjectNative* pointer = nativeFrames)
        {
            return _transmit(
                DeviceType,
                CheckedIndex(deviceIndex),
                CheckedIndex(channelIndex),
                pointer,
                checked((uint)nativeFrames.Length));
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        NativeLibrary.Free(_libraryHandle);
    }

    private T GetExport<T>(string name)
        where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_libraryHandle, name));

    private static CanalystBoardInfo ToManagedBoard(
        int deviceIndex,
        CanalystBoardInfoNative native)
    {
        string serial;
        string hardware;
        byte* serialPointer = native.SerialNumber;
        byte* hardwarePointer = native.HardwareType;
        serial = DecodeFixedString(serialPointer, 20);
        hardware = DecodeFixedString(hardwarePointer, 40);

        return new CanalystBoardInfo(
            deviceIndex,
            serial,
            hardware,
            native.ChannelCount,
            native.HardwareVersion,
            native.FirmwareVersion,
            native.DriverVersion,
            native.InterfaceVersion);
    }

    private static CanalystCanObject ToManagedFrame(CanalystCanObjectNative native)
    {
        var length = native.RemoteFlag == 1
            ? 0
            : Math.Min(native.DataLength, (byte)8);
        var data = new byte[length];
        for (var index = 0; index < data.Length; index++)
        {
            data[index] = native.Data[index];
        }

        return new CanalystCanObject(
            native.Id,
            native.Timestamp,
            native.TimeFlag == 1,
            native.SendType,
            native.RemoteFlag == 1,
            native.ExtendedFlag == 1,
            native.DataLength,
            data);
    }

    private static CanalystCanObjectNative ToNativeFrame(CanalystCanObject frame)
    {
        if (frame.DataLength is < 0 or > 8 || frame.Data.Count > 8)
        {
            throw new ArgumentOutOfRangeException(nameof(frame));
        }

        var native = new CanalystCanObjectNative
        {
            Id = frame.Id,
            Timestamp = frame.Timestamp,
            TimeFlag = frame.HasTimestamp ? (byte)1 : (byte)0,
            SendType = frame.SendType,
            RemoteFlag = frame.IsRemote ? (byte)1 : (byte)0,
            ExtendedFlag = frame.IsExtended ? (byte)1 : (byte)0,
            DataLength = checked((byte)frame.DataLength),
        };
        for (var index = 0; index < frame.Data.Count; index++)
        {
            native.Data[index] = frame.Data[index];
        }

        return native;
    }

    private static string DecodeFixedString(byte* pointer, int length)
    {
        var actualLength = 0;
        while (actualLength < length && pointer[actualLength] != 0)
        {
            actualLength++;
        }

        return Encoding.ASCII.GetString(pointer, actualLength).Trim();
    }

    private static uint CheckedIndex(int index) => index >= 0
        ? checked((uint)index)
        : throw new ArgumentOutOfRangeException(nameof(index));

    private static CanDeviceOperationException CreateDriverException(
        string adapterErrorCode,
        string message) =>
        new(new CanDeviceError(
            CanDeviceErrorCode.DriverUnavailable,
            adapterErrorCode,
            message,
            false));

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint OpenDeviceDelegate(uint deviceType, uint deviceIndex, uint reserved);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint CloseDeviceDelegate(uint deviceType, uint deviceIndex);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint InitializeChannelDelegate(
        uint deviceType,
        uint deviceIndex,
        uint channelIndex,
        CanalystInitConfigNative* configuration);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReadBoardInfoDelegate(
        uint deviceType,
        uint deviceIndex,
        CanalystBoardInfoNative* boardInfo);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint GetReceiveCountDelegate(
        uint deviceType,
        uint deviceIndex,
        uint channelIndex);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ChannelCommandDelegate(
        uint deviceType,
        uint deviceIndex,
        uint channelIndex);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint TransmitDelegate(
        uint deviceType,
        uint deviceIndex,
        uint channelIndex,
        CanalystCanObjectNative* frames,
        uint count);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReceiveDelegate(
        uint deviceType,
        uint deviceIndex,
        uint channelIndex,
        CanalystCanObjectNative* frames,
        uint capacity,
        int waitTimeMilliseconds);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint FindDevicesDelegate(CanalystBoardInfoNative* boardInfos);
}
