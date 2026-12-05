using System.Runtime.InteropServices;
using System.Text;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Errors;

namespace CanDataAnalyse.Devices.ChuangXinUsbCanFd;

internal static class ChuangXinUsbCanFdNativeLibraryLocator
{
    public static string GetBundledPath() => Path.Combine(
        AppContext.BaseDirectory,
        "Devices",
        "ChuangXin-USBCANFD",
        "ControlCANFD.dll");
}

internal sealed unsafe class ChuangXinUsbCanFdNativeLibrary : IChuangXinUsbCanFdNativeApi
{
    private static readonly object RuntimeDirectoryGate = new();

    internal const uint StatusOk = 1;
    internal const uint StatusOnline = 2;
    internal const uint StatusOffline = 3;
    internal const uint InvalidReceiveCount = uint.MaxValue;
    private const int MaximumDeviceCount = 64;
    private const byte ClassicCanType = 0;
    private const uint CanFdIsoStandard = 0;

    private readonly nint _libraryHandle;
    private readonly string _runtimeDirectory;
    private readonly FindUsbDevicesDelegate _findUsbDevices;
    private readonly OpenDeviceDelegate _openDevice;
    private readonly CloseDeviceDelegate _closeDevice;
    private readonly GetDeviceInfoDelegate _getDeviceInfo;
    private readonly InitializeChannelDelegate _initializeChannel;
    private readonly ChannelCommandDelegate _startChannel;
    private readonly ChannelCommandDelegate _resetChannel;
    private readonly ChannelCommandDelegate _clearBuffer;
    private readonly IsDeviceOnlineDelegate _isDeviceOnline;
    private readonly GetReceiveCountDelegate _getReceiveCount;
    private readonly ReceiveDelegate _receive;
    private readonly ReceiveCanFdDelegate _receiveCanFd;
    private readonly TransmitDelegate _transmit;
    private readonly TransmitCanFdDelegate _transmitCanFd;
    private readonly SetChannelValueDelegate _setArbitrationBitrate;
    private readonly SetChannelValueDelegate _setDataBitrate;
    private readonly SetChannelValueDelegate _setCanFdStandard;
    private readonly SetChannelValueDelegate _setTermination;
    private bool _disposed;

    private ChuangXinUsbCanFdNativeLibrary(
        nint libraryHandle,
        string runtimeDirectory)
    {
        _libraryHandle = libraryHandle;
        _runtimeDirectory = runtimeDirectory;
        _findUsbDevices = GetExport<FindUsbDevicesDelegate>("ZCAN_FindUsbDevice");
        _openDevice = GetExport<OpenDeviceDelegate>("ZCAN_OpenDevice");
        _closeDevice = GetExport<CloseDeviceDelegate>("ZCAN_CloseDevice");
        _getDeviceInfo = GetExport<GetDeviceInfoDelegate>("ZCAN_GetDeviceInf");
        _initializeChannel = GetExport<InitializeChannelDelegate>("ZCAN_InitCAN");
        _startChannel = GetExport<ChannelCommandDelegate>("ZCAN_StartCAN");
        _resetChannel = GetExport<ChannelCommandDelegate>("ZCAN_ResetCAN");
        _clearBuffer = GetExport<ChannelCommandDelegate>("ZCAN_ClearBuffer");
        _isDeviceOnline = GetExport<IsDeviceOnlineDelegate>("ZCAN_IsDeviceOnLine");
        _getReceiveCount = GetExport<GetReceiveCountDelegate>("ZCAN_GetReceiveNum");
        _receive = GetExport<ReceiveDelegate>("ZCAN_Receive");
        _receiveCanFd = GetExport<ReceiveCanFdDelegate>("ZCAN_ReceiveFD");
        _transmit = GetExport<TransmitDelegate>("ZCAN_Transmit");
        _transmitCanFd = GetExport<TransmitCanFdDelegate>("ZCAN_TransmitFD");
        _setArbitrationBitrate = GetExport<SetChannelValueDelegate>("ZCAN_SetAbitBaud");
        _setDataBitrate = GetExport<SetChannelValueDelegate>("ZCAN_SetDbitBaud");
        _setCanFdStandard = GetExport<SetChannelValueDelegate>("ZCAN_SetCANFDStandard");
        _setTermination = GetExport<SetChannelValueDelegate>("ZCAN_SetResistanceEnable");
    }

    public static ChuangXinUsbCanFdNativeLibrary Load(string libraryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(libraryPath);
        if (!Environment.Is64BitProcess)
        {
            throw CreateDriverException(
                "CHUANGXIN_PROCESS_NOT_X64",
                "CHUANGXIN USB CAN devices require the x64 application build.");
        }

        var fullPath = Path.GetFullPath(libraryPath);
        if (!File.Exists(fullPath))
        {
            throw CreateDriverException(
                "CHUANGXIN_DLL_NOT_FOUND",
                $"CHUANGXIN USB CAN SDK library was not found at '{fullPath}'.");
        }

        nint handle = 0;
        var runtimeDirectory = Path.GetDirectoryName(fullPath)!;
        lock (RuntimeDirectoryGate)
        {
            var previousDirectory = Environment.CurrentDirectory;
            try
            {
                Environment.CurrentDirectory = runtimeDirectory;
                handle = NativeLibrary.Load(fullPath);
                return new ChuangXinUsbCanFdNativeLibrary(handle, runtimeDirectory);
            }
            catch (CanDeviceOperationException)
            {
                if (handle != 0)
                {
                    NativeLibrary.Free(handle);
                }

                throw;
            }
            catch (Exception exception) when (exception is BadImageFormatException or
                DllNotFoundException or EntryPointNotFoundException or FileLoadException)
            {
                if (handle != 0)
                {
                    NativeLibrary.Free(handle);
                }

                throw CreateNativeLoadException("ControlCANFD.dll", exception);
            }
            finally
            {
                Environment.CurrentDirectory = previousDirectory;
            }
        }
    }

    public IReadOnlyList<ChuangXinUsbCanFdBoardInfo> FindDevices()
    {
        ThrowIfDisposed();
        var nativeDevices = new ChuangXinUsbCanFdDeviceInfoNative[MaximumDeviceCount];
        uint count;
        fixed (ChuangXinUsbCanFdDeviceInfoNative* pointer = nativeDevices)
        {
            using var runtimeDirectory = EnterRuntimeDirectory();
            count = _findUsbDevices(pointer);
        }
        if (count > MaximumDeviceCount)
        {
            throw CreateDriverException(
                $"CHUANGXIN_ENUMERATE_COUNT_{count}",
                "创芯科技 SDK 返回的设备数量超过枚举缓冲区容量。");
        }
        return Enumerable.Range(0, checked((int)count))
            .Select(index => ToManagedBoard(
                ChuangXinUsbCanFdDeviceProfile.UsbCanFd200U,
                index,
                nativeDevices[index]))
            .ToArray();
    }

    public nint OpenDevice(ChuangXinUsbCanFdDeviceProfile profile, int deviceIndex)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(profile);
        using var runtimeDirectory = EnterRuntimeDirectory();
        return _openDevice(profile.DeviceType, CheckedIndex(deviceIndex), 0);
    }

    public uint CloseDevice(nint deviceHandle)
    {
        ThrowIfDisposed();
        return _closeDevice(CheckedHandle(deviceHandle));
    }

    public uint ReadDeviceInfo(
        nint deviceHandle,
        ChuangXinUsbCanFdDeviceProfile profile,
        int deviceIndex,
        out ChuangXinUsbCanFdBoardInfo boardInfo)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(profile);
        var legacy = new ChuangXinUsbCanFdDeviceInfoNative();
        var result = _getDeviceInfo(CheckedHandle(deviceHandle), &legacy);
        boardInfo = ToManagedBoard(profile, deviceIndex, legacy);
        return result;
    }

    public uint SetBaudRate(
        nint deviceHandle,
        ChuangXinUsbCanFdDeviceProfile profile,
        int channelIndex,
        int bitrate)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(profile);
        if (bitrate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(bitrate));
        }

        using var runtimeDirectory = EnterRuntimeDirectory();
        return _setArbitrationBitrate(
            CheckedHandle(deviceHandle), CheckedIndex(channelIndex), checked((uint)bitrate));
    }

    public uint SetDataBitrate(
        nint deviceHandle,
        ChuangXinUsbCanFdDeviceProfile profile,
        int channelIndex,
        int bitrate)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(profile);
        if (!profile.SupportsCanFd || bitrate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(bitrate));
        }

        using var runtimeDirectory = EnterRuntimeDirectory();
        return _setDataBitrate(
            CheckedHandle(deviceHandle), CheckedIndex(channelIndex), checked((uint)bitrate));
    }

    public uint SetProtocol(
        nint deviceHandle,
        ChuangXinUsbCanFdDeviceProfile profile,
        int channelIndex,
        CanProtocolType protocol)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(profile);
        if (protocol == CanProtocolType.ClassicCan) return StatusOk;
        using var runtimeDirectory = EnterRuntimeDirectory();
        return _setCanFdStandard(
            CheckedHandle(deviceHandle), CheckedIndex(channelIndex), CanFdIsoStandard);
    }

    public uint SetTermination(
        nint deviceHandle,
        ChuangXinUsbCanFdDeviceProfile profile,
        int channelIndex,
        bool enabled)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(profile);
        if (!profile.SupportsTermination)
        {
            return 0;
        }

        using var runtimeDirectory = EnterRuntimeDirectory();
        return _setTermination(
            CheckedHandle(deviceHandle), CheckedIndex(channelIndex), enabled ? 1u : 0u);
    }

    public nint InitializeChannel(
        nint deviceHandle,
        ChuangXinUsbCanFdDeviceProfile profile,
        int channelIndex,
        ChuangXinUsbCanFdInitConfiguration configuration)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(profile);
        var native = new ChuangXinUsbCanFdChannelInitConfigNative
        {
            CanType = configuration.Protocol == CanProtocolType.CanFd ? 1u : ClassicCanType,
            AcceptanceCode = configuration.AcceptanceCode,
            AcceptanceMask = configuration.AcceptanceMask,
        };
        if (configuration.Protocol == CanProtocolType.ClassicCan)
        {
            native.CanFilter = configuration.Filter;
            native.CanMode = configuration.Mode;
        }
        else
        {
            native.CanFdFilter = configuration.Filter;
            native.CanFdMode = configuration.Mode;
        }
        using var runtimeDirectory = EnterRuntimeDirectory();
        return _initializeChannel(
            CheckedHandle(deviceHandle),
            CheckedIndex(channelIndex),
            &native);
    }

    public uint ClearBuffer(nint channelHandle)
    {
        ThrowIfDisposed();
        return _clearBuffer(CheckedHandle(channelHandle));
    }

    public uint StartChannel(nint channelHandle)
    {
        ThrowIfDisposed();
        return _startChannel(CheckedHandle(channelHandle));
    }

    public uint ResetChannel(nint channelHandle)
    {
        ThrowIfDisposed();
        return _resetChannel(CheckedHandle(channelHandle));
    }

    public uint IsDeviceOnline(nint deviceHandle)
    {
        ThrowIfDisposed();
        return _isDeviceOnline(CheckedHandle(deviceHandle));
    }

    public uint GetReceiveCount(nint channelHandle, CanProtocolType protocol)
    {
        ThrowIfDisposed();
        return _getReceiveCount(
            CheckedHandle(channelHandle),
            protocol == CanProtocolType.CanFd ? (byte)1 : ClassicCanType);
    }

    public ChuangXinUsbCanFdReceiveResult Receive(
        nint channelHandle,
        int capacity,
        int waitTimeMilliseconds)
    {
        ThrowIfDisposed();
        if (capacity is < 1 or > 2500)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        var nativeFrames = new ChuangXinUsbCanFdReceiveDataNative[capacity];
        uint result;
        fixed (ChuangXinUsbCanFdReceiveDataNative* pointer = nativeFrames)
        {
            result = _receive(
                CheckedHandle(channelHandle),
                pointer,
                checked((uint)capacity),
                waitTimeMilliseconds);
        }

        if (result is 0 or InvalidReceiveCount)
        {
            return new ChuangXinUsbCanFdReceiveResult(result, Array.Empty<ChuangXinUsbCanFdObject>());
        }

        if (result > capacity)
        {
            throw CreateDriverException(
                $"CHUANGXIN_RECEIVE_COUNT_{result}",
                "CHUANGXIN USB CAN SDK returned more frames than the supplied receive buffer.");
        }

        var frames = new ChuangXinUsbCanFdObject[result];
        for (var index = 0; index < frames.Length; index++)
        {
            frames[index] = ToManagedFrame(nativeFrames[index]);
        }

        return new ChuangXinUsbCanFdReceiveResult(result, frames);
    }

    public ChuangXinCanFdReceiveResult ReceiveCanFd(
        nint channelHandle,
        int capacity,
        int waitTimeMilliseconds)
    {
        ThrowIfDisposed();
        if (capacity is < 1 or > 2500)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        var nativeFrames = new ChuangXinCanFdReceiveDataNative[capacity];
        uint result;
        fixed (ChuangXinCanFdReceiveDataNative* pointer = nativeFrames)
        {
            result = _receiveCanFd(
                CheckedHandle(channelHandle),
                pointer,
                checked((uint)capacity),
                waitTimeMilliseconds);
        }

        if (result is 0 or InvalidReceiveCount)
        {
            return new ChuangXinCanFdReceiveResult(result, Array.Empty<ChuangXinCanFdObject>());
        }

        if (result > capacity)
        {
            throw CreateDriverException(
                $"CHUANGXIN_RECEIVE_FD_COUNT_{result}",
                "CHUANGXIN USB CAN SDK returned more CAN FD frames than the supplied receive buffer.");
        }

        var frames = new ChuangXinCanFdObject[result];
        for (var index = 0; index < frames.Length; index++)
        {
            frames[index] = ToManagedCanFdFrame(nativeFrames[index]);
        }

        return new ChuangXinCanFdReceiveResult(result, frames);
    }

    public uint Transmit(nint channelHandle, IReadOnlyList<ChuangXinUsbCanFdObject> frames)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(frames);
        if (frames.Count is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(frames));
        }

        var nativeFrames = new ChuangXinUsbCanFdTransmitDataNative[frames.Count];
        for (var index = 0; index < frames.Count; index++)
        {
            nativeFrames[index] = ToNativeFrame(frames[index]);
        }

        fixed (ChuangXinUsbCanFdTransmitDataNative* pointer = nativeFrames)
        {
            return _transmit(
                CheckedHandle(channelHandle),
                pointer,
                checked((uint)nativeFrames.Length));
        }
    }

    public uint TransmitCanFd(nint channelHandle, IReadOnlyList<ChuangXinCanFdObject> frames)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(frames);
        if (frames.Count is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(frames));
        }

        var nativeFrames = new ChuangXinCanFdTransmitDataNative[frames.Count];
        for (var index = 0; index < frames.Count; index++)
        {
            nativeFrames[index] = ToNativeCanFdFrame(frames[index]);
        }

        fixed (ChuangXinCanFdTransmitDataNative* pointer = nativeFrames)
        {
            return _transmitCanFd(
                CheckedHandle(channelHandle),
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

    private RuntimeDirectoryScope EnterRuntimeDirectory() =>
        new(_runtimeDirectory);

    private T GetExport<T>(string name)
        where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_libraryHandle, name));

    private T? TryGetExport<T>(string name)
        where T : Delegate =>
        NativeLibrary.TryGetExport(_libraryHandle, name, out var address)
            ? Marshal.GetDelegateForFunctionPointer<T>(address)
            : null;

    private static ChuangXinUsbCanFdBoardInfo ToManagedBoard(
        ChuangXinUsbCanFdDeviceProfile profile,
        int deviceIndex,
        ChuangXinUsbCanFdDeviceInfoNative native)
    {
        byte* serialPointer = native.SerialNumber;
        byte* hardwarePointer = native.HardwareType;
        return new ChuangXinUsbCanFdBoardInfo(
            profile,
            deviceIndex,
            DecodeFixedString(serialPointer, 21),
            DecodeFixedString(hardwarePointer, 40),
            native.ChannelCount,
            FormatPackedVersion(native.HardwareVersion),
            FormatPackedVersion(native.FirmwareVersion),
            FormatPackedVersion(native.DriverVersion),
            FormatPackedVersion(native.InterfaceVersion));
    }

    private static ChuangXinUsbCanFdObject ToManagedFrame(ChuangXinUsbCanFdReceiveDataNative native)
    {
        var length = Math.Min(native.Frame.DataLength, (byte)8);
        var data = new byte[length];
        for (var index = 0; index < data.Length; index++)
        {
            data[index] = native.Frame.Data[index];
        }

        return new ChuangXinUsbCanFdObject(
            native.Frame.CanId,
            native.Frame.DataLength,
            data,
            native.Timestamp);
    }

    private static ChuangXinUsbCanFdTransmitDataNative ToNativeFrame(ChuangXinUsbCanFdObject frame)
    {
        if (frame.DataLength is < 0 or > 8 || frame.Data.Count > 8)
        {
            throw new ArgumentOutOfRangeException(nameof(frame));
        }

        var native = new ChuangXinUsbCanFdTransmitDataNative
        {
            Frame = new ChuangXinUsbCanFdFrameNative
            {
                CanId = frame.CanId,
                DataLength = checked((byte)frame.DataLength),
            },
            TransmitType = frame.TransmitType,
        };
        for (var index = 0; index < frame.Data.Count; index++)
        {
            native.Frame.Data[index] = frame.Data[index];
        }

        return native;
    }

    private static ChuangXinCanFdObject ToManagedCanFdFrame(ChuangXinCanFdReceiveDataNative native)
    {
        var length = Math.Min(native.Frame.DataLength, (byte)64);
        var data = new byte[length];
        for (var index = 0; index < data.Length; index++)
        {
            data[index] = native.Frame.Data[index];
        }

        return new ChuangXinCanFdObject(
            native.Frame.CanId,
            native.Frame.DataLength,
            data,
            native.Frame.Flags,
            native.Timestamp);
    }

    private static ChuangXinCanFdTransmitDataNative ToNativeCanFdFrame(ChuangXinCanFdObject frame)
    {
        if (frame.DataLength is < 0 or > 64 || frame.Data.Count != frame.DataLength)
        {
            throw new ArgumentOutOfRangeException(nameof(frame));
        }

        var native = new ChuangXinCanFdTransmitDataNative
        {
            Frame = new ChuangXinCanFdFrameNative
            {
                CanId = frame.CanId,
                DataLength = checked((byte)frame.DataLength),
                Flags = frame.Flags,
            },
            TransmitType = frame.TransmitType,
        };
        for (var index = 0; index < frame.Data.Count; index++)
        {
            native.Frame.Data[index] = frame.Data[index];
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

    private static string FormatPackedVersion(ushort version) =>
        $"{version >> 8:X}.{version & 0xFF:X2}";

    private static uint CheckedIndex(int index) => index >= 0
        ? checked((uint)index)
        : throw new ArgumentOutOfRangeException(nameof(index));

    private static nint CheckedHandle(nint handle) => handle != 0
        ? handle
        : throw new ArgumentOutOfRangeException(nameof(handle));

    private static CanDeviceOperationException CreateDriverException(
        string adapterErrorCode,
        string message) =>
        new(new CanDeviceError(
            CanDeviceErrorCode.DriverUnavailable,
            adapterErrorCode,
            message,
            false));

    private static CanDeviceOperationException CreateNativeLoadException(
        string component,
        Exception exception)
    {
        var code = exception switch
        {
            BadImageFormatException => "CHUANGXIN_RUNTIME_ARCHITECTURE_MISMATCH",
            DllNotFoundException => "CHUANGXIN_RUNTIME_DEPENDENCY_MISSING",
            EntryPointNotFoundException => "CHUANGXIN_RUNTIME_ENTRYPOINT_MISSING",
            _ => "CHUANGXIN_RUNTIME_LOAD_FAILED",
        };
        return CreateDriverException(
            code,
            $"CHUANGXIN USB CAN adapter could not load '{component}'. Install the matching x64 " +
            $"official CHUANGXIN driver/runtime package. Native loader detail: {exception.Message}");
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private sealed class RuntimeDirectoryScope : IDisposable
    {
        private readonly string _previousDirectory;
        private bool _disposed;

        public RuntimeDirectoryScope(string runtimeDirectory)
        {
            Monitor.Enter(RuntimeDirectoryGate);
            try
            {
                _previousDirectory = Environment.CurrentDirectory;
                Environment.CurrentDirectory = runtimeDirectory;
            }
            catch
            {
                Monitor.Exit(RuntimeDirectoryGate);
                throw;
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            Environment.CurrentDirectory = _previousDirectory;
            _disposed = true;
            Monitor.Exit(RuntimeDirectoryGate);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate nint OpenDeviceDelegate(uint deviceType, uint deviceIndex, uint reserved);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint CloseDeviceDelegate(nint deviceHandle);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint GetDeviceInfoDelegate(
        nint deviceHandle,
        ChuangXinUsbCanFdDeviceInfoNative* deviceInfo);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint FindUsbDevicesDelegate(ChuangXinUsbCanFdDeviceInfoNative* devices);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate nint InitializeChannelDelegate(
        nint deviceHandle,
        uint channelIndex,
        ChuangXinUsbCanFdChannelInitConfigNative* configuration);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ChannelCommandDelegate(nint channelHandle);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint IsDeviceOnlineDelegate(nint deviceHandle);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint GetReceiveCountDelegate(nint channelHandle, byte frameType);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReceiveDelegate(
        nint channelHandle,
        ChuangXinUsbCanFdReceiveDataNative* frames,
        uint capacity,
        int waitTimeMilliseconds);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReceiveCanFdDelegate(
        nint channelHandle,
        ChuangXinCanFdReceiveDataNative* frames,
        uint capacity,
        int waitTimeMilliseconds);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint TransmitDelegate(
        nint channelHandle,
        ChuangXinUsbCanFdTransmitDataNative* frames,
        uint count);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint TransmitCanFdDelegate(
        nint channelHandle,
        ChuangXinCanFdTransmitDataNative* frames,
        uint count);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint SetChannelValueDelegate(
        nint deviceHandle,
        uint channelIndex,
        uint value);
}
