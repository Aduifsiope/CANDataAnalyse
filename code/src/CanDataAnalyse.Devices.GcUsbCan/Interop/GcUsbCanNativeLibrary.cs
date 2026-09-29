using System.Runtime.InteropServices;
using System.Text;
using CanDataAnalyse.Devices.Errors;

namespace CanDataAnalyse.Devices.GcUsbCan;

internal static class GcUsbCanNativeLibraryLocator
{
    public static string GetBundledPath() => Path.Combine(
        AppContext.BaseDirectory, "Devices", "GC-USBCAN", "ECanVci64.dll");
}

internal sealed unsafe class GcUsbCanNativeLibrary : IGcUsbCanNativeApi
{
    private readonly nint _library;
    private readonly nint _dependency;
    private readonly OpenDelegate _open;
    private readonly CloseDelegate _close;
    private readonly ReadBoardDelegate _readBoard;
    private readonly InitializeDelegate _initialize;
    private readonly ChannelCommandDelegate _clearBuffer;
    private readonly ChannelCommandDelegate _start;
    private readonly ChannelCommandDelegate _reset;
    private readonly ChannelCommandDelegate _getReceiveCount;
    private readonly ReceiveDelegate _receive;
    private readonly TransmitDelegate _transmit;
    private bool _disposed;

    private GcUsbCanNativeLibrary(nint library, nint dependency)
    {
        _library = library;
        _dependency = dependency;
        _open = Export<OpenDelegate>("OpenDevice");
        _close = Export<CloseDelegate>("CloseDevice");
        _readBoard = Export<ReadBoardDelegate>("ReadBoardInfo");
        _initialize = Export<InitializeDelegate>("InitCAN");
        _clearBuffer = Export<ChannelCommandDelegate>("ClearBuffer");
        _start = Export<ChannelCommandDelegate>("StartCAN");
        _reset = Export<ChannelCommandDelegate>("ResetCAN");
        _getReceiveCount = Export<ChannelCommandDelegate>("GetReceiveNum");
        _receive = Export<ReceiveDelegate>("Receive");
        _transmit = Export<TransmitDelegate>("Transmit");
    }

    public static GcUsbCanNativeLibrary Load(string libraryPath)
    {
        if (!Environment.Is64BitProcess)
        {
            throw DriverUnavailable("GC_PROCESS_NOT_X64", "GC USBCAN requires the x64 build.");
        }

        var fullPath = Path.GetFullPath(libraryPath);
        var dependencyPath = Path.Combine(Path.GetDirectoryName(fullPath)!, "CHUSBDLL64.dll");
        if (!File.Exists(fullPath) || !File.Exists(dependencyPath))
        {
            throw DriverUnavailable("GC_DLL_NOT_FOUND", "GC USBCAN SDK libraries are missing.");
        }

        nint dependency = 0;
        nint library = 0;
        try
        {
            dependency = NativeLibrary.Load(dependencyPath);
            library = NativeLibrary.Load(fullPath);
            return new GcUsbCanNativeLibrary(library, dependency);
        }
        catch (Exception exception) when (exception is BadImageFormatException or
            DllNotFoundException or EntryPointNotFoundException or FileLoadException)
        {
            if (library != 0)
            {
                NativeLibrary.Free(library);
            }

            if (dependency != 0)
            {
                NativeLibrary.Free(dependency);
            }

            throw DriverUnavailable(
                $"GC_{exception.GetType().Name.ToUpperInvariant()}",
                $"GC USBCAN SDK could not be loaded: {exception.Message}");
        }
    }

    public uint Open(uint deviceType, int deviceIndex)
    {
        ThrowIfDisposed();
        return _open(deviceType, CheckedIndex(deviceIndex), 0);
    }

    public uint Close(uint deviceType, int deviceIndex)
    {
        ThrowIfDisposed();
        return _close(deviceType, CheckedIndex(deviceIndex));
    }

    public uint ReadBoard(uint deviceType, int deviceIndex, out GcUsbCanBoardInfo board)
    {
        ThrowIfDisposed();
        var native = new GcUsbCanBoardInfoNative();
        var result = _readBoard(deviceType, CheckedIndex(deviceIndex), &native);
        board = new GcUsbCanBoardInfo(
            deviceType,
            deviceIndex,
            Decode(native.SerialNumber, 20),
            Decode(native.HardwareType, 40),
            NormalizeChannelCount(native.ChannelCount),
            native.HardwareVersion,
            native.FirmwareVersion,
            native.DriverVersion,
            native.InterfaceVersion);
        return result;
    }

    public uint Initialize(
        uint deviceType,
        int deviceIndex,
        int channelIndex,
        GcUsbCanInitNative configuration)
    {
        ThrowIfDisposed();
        return _initialize(deviceType, CheckedIndex(deviceIndex), CheckedIndex(channelIndex),
            &configuration);
    }

    public uint ClearBuffer(uint deviceType, int deviceIndex, int channelIndex) =>
        Command(_clearBuffer, deviceType, deviceIndex, channelIndex);

    public uint Start(uint deviceType, int deviceIndex, int channelIndex) =>
        Command(_start, deviceType, deviceIndex, channelIndex);

    public uint Reset(uint deviceType, int deviceIndex, int channelIndex) =>
        Command(_reset, deviceType, deviceIndex, channelIndex);

    public uint GetReceiveCount(uint deviceType, int deviceIndex, int channelIndex) =>
        Command(_getReceiveCount, deviceType, deviceIndex, channelIndex);

    public GcUsbCanReceiveResult Receive(
        uint deviceType,
        int deviceIndex,
        int channelIndex,
        int capacity)
    {
        ThrowIfDisposed();
        if (capacity is < 1 or > 2500)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        var buffer = new GcUsbCanFrameNative[capacity];
        uint count;
        fixed (GcUsbCanFrameNative* pointer = buffer)
        {
            count = _receive(deviceType, CheckedIndex(deviceIndex), CheckedIndex(channelIndex),
                pointer, checked((uint)capacity), 0);
        }

        if (count == uint.MaxValue || count == 0)
        {
            return new GcUsbCanReceiveResult(count, Array.Empty<GcUsbCanFrame>());
        }

        if (count > capacity)
        {
            throw DriverUnavailable("GC_RECEIVE_COUNT_INVALID", "GC USBCAN returned too many frames.");
        }

        var frames = new GcUsbCanFrame[count];
        for (var index = 0; index < frames.Length; index++)
        {
            frames[index] = ToManagedFrame(buffer[index]);
        }

        return new GcUsbCanReceiveResult(count, frames);
    }

    public uint Transmit(uint deviceType, int deviceIndex, int channelIndex, GcUsbCanFrame frame)
    {
        ThrowIfDisposed();
        if (frame.DataLength > 8 || frame.Data.Count > 8)
        {
            throw new ArgumentOutOfRangeException(nameof(frame));
        }

        var native = new GcUsbCanFrameNative
        {
            Id = frame.Id,
            RemoteFlag = frame.IsRemote ? (byte)1 : (byte)0,
            ExtendedFlag = frame.IsExtended ? (byte)1 : (byte)0,
            DataLength = frame.DataLength,
        };
        for (var index = 0; index < frame.Data.Count; index++)
        {
            native.Data[index] = frame.Data[index];
        }

        return _transmit(deviceType, CheckedIndex(deviceIndex), CheckedIndex(channelIndex),
            &native, 1);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        NativeLibrary.Free(_library);
        NativeLibrary.Free(_dependency);
    }

    private uint Command(ChannelCommandDelegate operation, uint deviceType,
        int deviceIndex, int channelIndex)
    {
        ThrowIfDisposed();
        return operation(deviceType, CheckedIndex(deviceIndex), CheckedIndex(channelIndex));
    }

    private T Export<T>(string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_library, name));

    private static string Decode(byte* pointer, int capacity)
    {
        var length = 0;
        while (length < capacity && pointer[length] != 0)
        {
            length++;
        }

        return Encoding.ASCII.GetString(pointer, length).Trim();
    }

    internal static GcUsbCanFrame ToManagedFrame(GcUsbCanFrameNative native)
    {
        if (native.TimeFlag > 1 || native.RemoteFlag > 1 || native.ExtendedFlag > 1 ||
            native.DataLength > 8)
        {
            throw new CanDeviceOperationException(new CanDeviceError(
                CanDeviceErrorCode.ReceiveFailed,
                "GC_RECEIVE_FRAME_INVALID",
                "GC USBCAN returned an invalid Classic CAN frame.",
                false));
        }

        var length = native.RemoteFlag == 1 ? 0 : native.DataLength;
        var data = new byte[length];
        for (var offset = 0; offset < length; offset++)
        {
            data[offset] = native.Data[offset];
        }

        return new GcUsbCanFrame(
            native.Id, native.Timestamp, native.TimeFlag == 1, native.RemoteFlag == 1,
            native.ExtendedFlag == 1, native.DataLength, data);
    }

    // The connected GCAN unit reports ASCII '2' here despite the SDK declaring a BYTE count.
    internal static byte NormalizeChannelCount(byte raw) => raw switch
    {
        (byte)'1' => 1,
        (byte)'2' => 2,
        _ => raw,
    };

    private static uint CheckedIndex(int index) => index >= 0
        ? checked((uint)index)
        : throw new ArgumentOutOfRangeException(nameof(index));

    private static CanDeviceOperationException DriverUnavailable(string code, string message) =>
        new(new CanDeviceError(CanDeviceErrorCode.DriverUnavailable, code, message, false));

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint OpenDelegate(uint deviceType, uint deviceIndex, uint reserved);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint CloseDelegate(uint deviceType, uint deviceIndex);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReadBoardDelegate(uint deviceType, uint deviceIndex,
        GcUsbCanBoardInfoNative* board);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint InitializeDelegate(uint deviceType, uint deviceIndex,
        uint channelIndex, GcUsbCanInitNative* configuration);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ChannelCommandDelegate(uint deviceType, uint deviceIndex,
        uint channelIndex);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReceiveDelegate(uint deviceType, uint deviceIndex, uint channelIndex,
        GcUsbCanFrameNative* frames, uint capacity, int waitMilliseconds);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint TransmitDelegate(uint deviceType, uint deviceIndex, uint channelIndex,
        GcUsbCanFrameNative* frames, uint count);
}
