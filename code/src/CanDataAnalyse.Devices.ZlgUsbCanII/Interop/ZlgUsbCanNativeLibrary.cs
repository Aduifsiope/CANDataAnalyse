using System.Runtime.InteropServices;
using System.Text;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Errors;

namespace CanDataAnalyse.Devices.ZlgUsbCanII;

internal static class ZlgUsbCanNativeLibraryLocator
{
    public static string GetBundledPath() => Path.Combine(
        AppContext.BaseDirectory,
        "Devices",
        "ZLG-USBCAN-II",
        "zlgcan.dll");
}

internal sealed unsafe class ZlgUsbCanNativeLibrary : IZlgUsbCanNativeApi
{
    private static readonly object RuntimeDirectoryGate = new();

    internal const uint StatusOk = 1;
    internal const uint StatusOnline = 2;
    internal const uint StatusOffline = 3;
    internal const uint InvalidReceiveCount = uint.MaxValue;
    private const int MaximumDeviceCount = 31;
    private const byte ClassicCanType = 0;

    private readonly nint _libraryHandle;
    private readonly IReadOnlyList<nint> _preloadedRuntimeHandles;
    private readonly string _runtimeDirectory;
    private readonly OpenDeviceDelegate _openDevice;
    private readonly CloseDeviceDelegate _closeDevice;
    private readonly GetDeviceInfoDelegate _getDeviceInfo;
    private readonly GetDeviceInfoExDelegate? _getDeviceInfoEx;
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
    private readonly SetValueDelegate _setValue;
    private bool _disposed;

    private ZlgUsbCanNativeLibrary(
        nint libraryHandle,
        IReadOnlyList<nint> preloadedRuntimeHandles,
        string runtimeDirectory)
    {
        _libraryHandle = libraryHandle;
        _preloadedRuntimeHandles = preloadedRuntimeHandles;
        _runtimeDirectory = runtimeDirectory;
        _openDevice = GetExport<OpenDeviceDelegate>("ZCAN_OpenDevice");
        _closeDevice = GetExport<CloseDeviceDelegate>("ZCAN_CloseDevice");
        _getDeviceInfo = GetExport<GetDeviceInfoDelegate>("ZCAN_GetDeviceInf");
        _getDeviceInfoEx = TryGetExport<GetDeviceInfoExDelegate>("ZCAN_GetDeviceInfoEx");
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
        _setValue = GetExport<SetValueDelegate>("ZCAN_SetValue");
    }

    public static ZlgUsbCanNativeLibrary Load(string libraryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(libraryPath);
        if (!Environment.Is64BitProcess)
        {
            throw CreateDriverException(
                "ZLG_PROCESS_NOT_X64",
                "ZLG USB CAN devices require the x64 application build.");
        }

        var fullPath = Path.GetFullPath(libraryPath);
        if (!File.Exists(fullPath))
        {
            throw CreateDriverException(
                "ZLG_DLL_NOT_FOUND",
                $"ZLG USB CAN SDK library was not found at '{fullPath}'.");
        }

        nint handle = 0;
        var preloadedHandles = new List<nint>();
        var runtimeDirectory = Path.GetDirectoryName(fullPath)!;
        lock (RuntimeDirectoryGate)
        {
            var previousDirectory = Environment.CurrentDirectory;
            try
            {
                Environment.CurrentDirectory = runtimeDirectory;
                PreloadRequiredRuntime(runtimeDirectory, preloadedHandles);
                handle = NativeLibrary.Load(fullPath);
                return new ZlgUsbCanNativeLibrary(handle, preloadedHandles, runtimeDirectory);
            }
            catch (CanDeviceOperationException)
            {
                if (handle != 0)
                {
                    NativeLibrary.Free(handle);
                }

                FreeHandles(preloadedHandles);
                throw;
            }
            catch (Exception exception) when (exception is BadImageFormatException or
                DllNotFoundException or EntryPointNotFoundException or FileLoadException)
            {
                if (handle != 0)
                {
                    NativeLibrary.Free(handle);
                }

                FreeHandles(preloadedHandles);
                throw CreateNativeLoadException("zlgcan.dll", exception);
            }
            finally
            {
                Environment.CurrentDirectory = previousDirectory;
            }
        }
    }

    public IReadOnlyList<ZlgUsbCanBoardInfo> FindDevices()
    {
        ThrowIfDisposed();
        var result = new List<ZlgUsbCanBoardInfo>();
        foreach (var profile in ZlgUsbCanDeviceProfile.Supported)
        {
            for (var deviceIndex = 0; deviceIndex < MaximumDeviceCount; deviceIndex++)
            {
                var handle = OpenDevice(profile, deviceIndex);
                if (handle == 0)
                {
                    break;
                }

                try
                {
                    if (ReadDeviceInfo(handle, profile, deviceIndex, out var boardInfo) == StatusOk)
                    {
                        result.Add(boardInfo);
                    }
                }
                finally
                {
                    var closeResult = CloseDevice(handle);
                    if (closeResult != StatusOk)
                    {
                        throw CreateDriverException(
                            $"ZLG_ENUMERATE_CLOSE_{closeResult:X8}",
                            $"ZLG {profile.ModelName} failed to close after device discovery.");
                    }
                }
            }
        }

        return result;
    }

    public nint OpenDevice(ZlgUsbCanDeviceProfile profile, int deviceIndex)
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
        ZlgUsbCanDeviceProfile profile,
        int deviceIndex,
        out ZlgUsbCanBoardInfo boardInfo)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(profile);
        var handle = CheckedHandle(deviceHandle);
        if (_getDeviceInfoEx is not null)
        {
            var extended = new ZlgUsbCanDeviceInfoExNative();
            var extendedResult = _getDeviceInfoEx(handle, &extended);
            if (extendedResult == StatusOk)
            {
                boardInfo = ToManagedBoard(profile, deviceIndex, extended);
                return extendedResult;
            }
        }

        var legacy = new ZlgUsbCanDeviceInfoNative();
        var result = _getDeviceInfo(handle, &legacy);
        boardInfo = ToManagedBoard(profile, deviceIndex, legacy);
        return result;
    }

    public uint SetBaudRate(
        nint deviceHandle,
        ZlgUsbCanDeviceProfile profile,
        int channelIndex,
        int bitrate)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(profile);
        if (bitrate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(bitrate));
        }

        return SetIntegerValue(
            deviceHandle,
            channelIndex,
            profile.BitrateProperty,
            bitrate);
    }

    public uint SetDataBitrate(
        nint deviceHandle,
        ZlgUsbCanDeviceProfile profile,
        int channelIndex,
        int bitrate)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(profile);
        if (!profile.SupportsCanFd || bitrate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(bitrate));
        }

        return SetIntegerValue(deviceHandle, channelIndex, "canfd_dbit_baud_rate", bitrate);
    }

    public uint SetProtocol(
        nint deviceHandle,
        ZlgUsbCanDeviceProfile profile,
        int channelIndex,
        CanProtocolType protocol)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(profile);
        if (!profile.SupportsCanFd)
        {
            return protocol == CanProtocolType.ClassicCan ? StatusOk : 0;
        }

        return SetIntegerValue(
            deviceHandle,
            channelIndex,
            "protocol",
            protocol == CanProtocolType.CanFd ? 1 : 0);
    }

    public uint SetTermination(
        nint deviceHandle,
        ZlgUsbCanDeviceProfile profile,
        int channelIndex,
        bool enabled)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(profile);
        if (!profile.SupportsTermination)
        {
            return 0;
        }

        return SetIntegerValue(deviceHandle, channelIndex, "initenal_resistance", enabled ? 1 : 0);
    }

    private uint SetIntegerValue(
        nint deviceHandle,
        int channelIndex,
        string property,
        int integerValue)
    {
        var path = Encoding.ASCII.GetBytes($"{CheckedIndex(channelIndex)}/{property}\0");
        var value = Encoding.ASCII.GetBytes($"{integerValue}\0");
        fixed (byte* pathPointer = path)
        fixed (byte* valuePointer = value)
        {
            using var runtimeDirectory = EnterRuntimeDirectory();
            return _setValue(CheckedHandle(deviceHandle), pathPointer, valuePointer);
        }
    }

    public nint InitializeChannel(
        nint deviceHandle,
        ZlgUsbCanDeviceProfile profile,
        int channelIndex,
        ZlgUsbCanInitConfiguration configuration)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(profile);
        var native = new ZlgUsbCanChannelInitConfigNative
        {
            CanType = profile.ControllerType,
            AcceptanceCode = configuration.AcceptanceCode,
            AcceptanceMask = configuration.AcceptanceMask,
        };
        if (profile.ControllerType == ClassicCanType)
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

    public ZlgUsbCanReceiveResult Receive(
        nint channelHandle,
        int capacity,
        int waitTimeMilliseconds)
    {
        ThrowIfDisposed();
        if (capacity is < 1 or > 2500)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        var nativeFrames = new ZlgUsbCanReceiveDataNative[capacity];
        uint result;
        fixed (ZlgUsbCanReceiveDataNative* pointer = nativeFrames)
        {
            result = _receive(
                CheckedHandle(channelHandle),
                pointer,
                checked((uint)capacity),
                waitTimeMilliseconds);
        }

        if (result is 0 or InvalidReceiveCount)
        {
            return new ZlgUsbCanReceiveResult(result, Array.Empty<ZlgUsbCanObject>());
        }

        if (result > capacity)
        {
            throw CreateDriverException(
                $"ZLG_RECEIVE_COUNT_{result}",
                "ZLG USB CAN SDK returned more frames than the supplied receive buffer.");
        }

        var frames = new ZlgUsbCanObject[result];
        for (var index = 0; index < frames.Length; index++)
        {
            frames[index] = ToManagedFrame(nativeFrames[index]);
        }

        return new ZlgUsbCanReceiveResult(result, frames);
    }

    public ZlgUsbCanFdReceiveResult ReceiveCanFd(
        nint channelHandle,
        int capacity,
        int waitTimeMilliseconds)
    {
        ThrowIfDisposed();
        if (capacity is < 1 or > 2500)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        var nativeFrames = new ZlgUsbCanFdReceiveDataNative[capacity];
        uint result;
        fixed (ZlgUsbCanFdReceiveDataNative* pointer = nativeFrames)
        {
            result = _receiveCanFd(
                CheckedHandle(channelHandle),
                pointer,
                checked((uint)capacity),
                waitTimeMilliseconds);
        }

        if (result is 0 or InvalidReceiveCount)
        {
            return new ZlgUsbCanFdReceiveResult(result, Array.Empty<ZlgUsbCanFdObject>());
        }

        if (result > capacity)
        {
            throw CreateDriverException(
                $"ZLG_RECEIVE_FD_COUNT_{result}",
                "ZLG USB CAN SDK returned more CAN FD frames than the supplied receive buffer.");
        }

        var frames = new ZlgUsbCanFdObject[result];
        for (var index = 0; index < frames.Length; index++)
        {
            frames[index] = ToManagedCanFdFrame(nativeFrames[index]);
        }

        return new ZlgUsbCanFdReceiveResult(result, frames);
    }

    public uint Transmit(nint channelHandle, IReadOnlyList<ZlgUsbCanObject> frames)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(frames);
        if (frames.Count is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(frames));
        }

        var nativeFrames = new ZlgUsbCanTransmitDataNative[frames.Count];
        for (var index = 0; index < frames.Count; index++)
        {
            nativeFrames[index] = ToNativeFrame(frames[index]);
        }

        fixed (ZlgUsbCanTransmitDataNative* pointer = nativeFrames)
        {
            return _transmit(
                CheckedHandle(channelHandle),
                pointer,
                checked((uint)nativeFrames.Length));
        }
    }

    public uint TransmitCanFd(nint channelHandle, IReadOnlyList<ZlgUsbCanFdObject> frames)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(frames);
        if (frames.Count is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(frames));
        }

        var nativeFrames = new ZlgUsbCanFdTransmitDataNative[frames.Count];
        for (var index = 0; index < frames.Count; index++)
        {
            nativeFrames[index] = ToNativeCanFdFrame(frames[index]);
        }

        fixed (ZlgUsbCanFdTransmitDataNative* pointer = nativeFrames)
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
        FreeHandles(_preloadedRuntimeHandles);
    }

    private static void PreloadRequiredRuntime(
        string runtimeDirectory,
        ICollection<nint> handles)
    {
        var kernelDirectory = Path.Combine(runtimeDirectory, "kerneldlls");
        // dll_cfg.ini maps each supported device type to its own x64 component.
        // CANDevCore.dll in this archive is PE32 and is not part of either path.
        foreach (var fileName in ZlgUsbCanDeviceProfile.Supported
                     .Select(profile => profile.RuntimeComponent)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var path = Path.Combine(kernelDirectory, fileName);
            if (!File.Exists(path))
            {
                throw CreateDriverException(
                    "ZLG_RUNTIME_COMPONENT_MISSING",
                    $"Required ZLG runtime component was not found: {path}");
            }

            try
            {
                handles.Add(NativeLibrary.Load(path));
            }
            catch (Exception exception) when (exception is BadImageFormatException or
                DllNotFoundException or EntryPointNotFoundException or FileLoadException)
            {
                throw CreateNativeLoadException(fileName, exception);
            }
        }
    }

    private static void FreeHandles(IEnumerable<nint> handles)
    {
        foreach (var handle in handles.Reverse())
        {
            NativeLibrary.Free(handle);
        }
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

    private static ZlgUsbCanBoardInfo ToManagedBoard(
        ZlgUsbCanDeviceProfile profile,
        int deviceIndex,
        ZlgUsbCanDeviceInfoNative native)
    {
        byte* serialPointer = native.SerialNumber;
        byte* hardwarePointer = native.HardwareType;
        return new ZlgUsbCanBoardInfo(
            profile,
            deviceIndex,
            DecodeFixedString(serialPointer, 20),
            DecodeFixedString(hardwarePointer, 40),
            native.ChannelCount,
            FormatPackedVersion(native.HardwareVersion),
            FormatPackedVersion(native.FirmwareVersion),
            FormatPackedVersion(native.DriverVersion),
            FormatPackedVersion(native.InterfaceVersion));
    }

    private static ZlgUsbCanBoardInfo ToManagedBoard(
        ZlgUsbCanDeviceProfile profile,
        int deviceIndex,
        ZlgUsbCanDeviceInfoExNative native)
    {
        byte* deviceNamePointer = native.DeviceName;
        byte* hardwarePointer = native.HardwareType;
        byte* serialPointer = native.SerialNumber;
        var hardware = DecodeFixedString(hardwarePointer, 40);
        if (string.IsNullOrWhiteSpace(hardware))
        {
            hardware = DecodeFixedString(deviceNamePointer, 128);
        }

        return new ZlgUsbCanBoardInfo(
            profile,
            deviceIndex,
            DecodeFixedString(serialPointer, 20),
            hardware,
            native.CanChannelCount,
            FormatVersion(native.HardwareVersion),
            FormatVersion(native.FirmwareVersion),
            FormatVersion(native.DriverVersion),
            FormatVersion(native.LibraryVersion));
    }

    private static ZlgUsbCanObject ToManagedFrame(ZlgUsbCanReceiveDataNative native)
    {
        var length = Math.Min(native.Frame.DataLength, (byte)8);
        var data = new byte[length];
        for (var index = 0; index < data.Length; index++)
        {
            data[index] = native.Frame.Data[index];
        }

        return new ZlgUsbCanObject(
            native.Frame.CanId,
            native.Frame.DataLength,
            data,
            native.Timestamp);
    }

    private static ZlgUsbCanTransmitDataNative ToNativeFrame(ZlgUsbCanObject frame)
    {
        if (frame.DataLength is < 0 or > 8 || frame.Data.Count > 8)
        {
            throw new ArgumentOutOfRangeException(nameof(frame));
        }

        var native = new ZlgUsbCanTransmitDataNative
        {
            Frame = new ZlgUsbCanFrameNative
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

    private static ZlgUsbCanFdObject ToManagedCanFdFrame(ZlgUsbCanFdReceiveDataNative native)
    {
        var length = Math.Min(native.Frame.DataLength, (byte)64);
        var data = new byte[length];
        for (var index = 0; index < data.Length; index++)
        {
            data[index] = native.Frame.Data[index];
        }

        return new ZlgUsbCanFdObject(
            native.Frame.CanId,
            native.Frame.DataLength,
            data,
            native.Frame.Flags,
            native.Timestamp);
    }

    private static ZlgUsbCanFdTransmitDataNative ToNativeCanFdFrame(ZlgUsbCanFdObject frame)
    {
        if (frame.DataLength is < 0 or > 64 || frame.Data.Count != frame.DataLength)
        {
            throw new ArgumentOutOfRangeException(nameof(frame));
        }

        var native = new ZlgUsbCanFdTransmitDataNative
        {
            Frame = new ZlgUsbCanFdFrameNative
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

    private static string FormatVersion(ZlgUsbCanVersionNative version) =>
        $"{version.Major}.{version.Minor}.{version.Patch}";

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
            BadImageFormatException => "ZLG_RUNTIME_ARCHITECTURE_MISMATCH",
            DllNotFoundException => "ZLG_RUNTIME_DEPENDENCY_MISSING",
            EntryPointNotFoundException => "ZLG_RUNTIME_ENTRYPOINT_MISSING",
            _ => "ZLG_RUNTIME_LOAD_FAILED",
        };
        return CreateDriverException(
            code,
            $"ZLG USB CAN adapter could not load '{component}'. Install the matching x64 " +
            $"official ZLG driver/runtime package. Native loader detail: {exception.Message}");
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
        ZlgUsbCanDeviceInfoNative* deviceInfo);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint GetDeviceInfoExDelegate(
        nint deviceHandle,
        ZlgUsbCanDeviceInfoExNative* deviceInfo);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate nint InitializeChannelDelegate(
        nint deviceHandle,
        uint channelIndex,
        ZlgUsbCanChannelInitConfigNative* configuration);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ChannelCommandDelegate(nint channelHandle);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint IsDeviceOnlineDelegate(nint deviceHandle);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint GetReceiveCountDelegate(nint channelHandle, byte frameType);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReceiveDelegate(
        nint channelHandle,
        ZlgUsbCanReceiveDataNative* frames,
        uint capacity,
        int waitTimeMilliseconds);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReceiveCanFdDelegate(
        nint channelHandle,
        ZlgUsbCanFdReceiveDataNative* frames,
        uint capacity,
        int waitTimeMilliseconds);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint TransmitDelegate(
        nint channelHandle,
        ZlgUsbCanTransmitDataNative* frames,
        uint count);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint TransmitCanFdDelegate(
        nint channelHandle,
        ZlgUsbCanFdTransmitDataNative* frames,
        uint count);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint SetValueDelegate(
        nint deviceHandle,
        byte* path,
        void* value);
}
