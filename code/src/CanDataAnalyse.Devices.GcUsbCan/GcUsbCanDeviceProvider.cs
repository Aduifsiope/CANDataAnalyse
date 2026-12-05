using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Time;
using CanDataAnalyse.Devices.Transmission;

namespace CanDataAnalyse.Devices.GcUsbCan;

public sealed class GcUsbCanDeviceProvider : ICanDeviceProvider, IDisposable
{
    public const string AdapterType = "gc-usbcan";
    internal const uint UsbCanI = 3;
    internal const uint UsbCanII = 4;
    private const int MaximumProbeIndex = 3;

    private readonly object _gate = new();
    private readonly Func<IGcUsbCanNativeApi> _nativeFactory;
    private readonly IHostClock _clock;
    private readonly HashSet<(uint Type, int Index)> _openDevices = new();
    private readonly HashSet<(uint Type, int Index)> _rollbackDevices = new();
    private IGcUsbCanNativeApi? _native;
    private bool _disposed;

    public GcUsbCanDeviceProvider()
        : this(new SystemHostClock())
    {
    }

    public GcUsbCanDeviceProvider(IHostClock clock)
        : this(() => GcUsbCanNativeLibrary.Load(GcUsbCanNativeLibraryLocator.GetBundledPath()),
            clock)
    {
    }

    internal GcUsbCanDeviceProvider(IGcUsbCanNativeApi native, IHostClock clock)
        : this(() => native, clock)
    {
        _native = native;
    }

    private GcUsbCanDeviceProvider(Func<IGcUsbCanNativeApi> nativeFactory, IHostClock clock)
    {
        _nativeFactory = nativeFactory ?? throw new ArgumentNullException(nameof(nativeFactory));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public CanAdapterDescriptor Adapter { get; } = new(AdapterType, "Guangcheng USBCAN");

    public IReadOnlyList<CanSupportedDeviceType> SupportedDeviceTypes { get; } =
    [
        new(AdapterType, "Guangcheng USBCAN", "GCAN USBCAN-I", 1,
            CanProtocolCapabilities.ClassicCan, false),
        new(AdapterType, "Guangcheng USBCAN", "GCAN USBCAN-II", 2,
            CanProtocolCapabilities.ClassicCan, false),
    ];

    public ValueTask<IReadOnlyList<CanDeviceDescriptor>> EnumerateAsync(
        CancellationToken cancellationToken)
    {
        var devices = new List<CanDeviceDescriptor>();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var native = GetNative();
            foreach (var type in new[] { UsbCanI, UsbCanII })
            {
                for (var index = 0; index <= MaximumProbeIndex; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (_openDevices.Contains((type, index)))
                    {
                        continue;
                    }

                    if (native.Open(type, index) != 1)
                    {
                        break;
                    }

                    _openDevices.Add((type, index));
                    _rollbackDevices.Add((type, index));
                    GcUsbCanBoardInfo board;
                    uint readResult;
                    try
                    {
                        readResult = native.ReadBoard(type, index, out board!);
                    }
                    finally
                    {
                        CloseRollbackDevice(type, index);
                    }

                    if (readResult != 1 || board.ChannelCount != ChannelCount(type))
                    {
                        continue;
                    }

                    devices.Add(CreateDescriptor(board));
                }
            }
        }

        return ValueTask.FromResult<IReadOnlyList<CanDeviceDescriptor>>(devices);
    }

    public ValueTask<ICanDeviceConnection> OpenAsync(
        CanDeviceDescriptor device,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryParseIdentity(device.DeviceInstanceId, out var type, out var index) ||
            device.AdapterType != AdapterType)
        {
            return ValueTask.FromException<ICanDeviceConnection>(Error(
                CanDeviceErrorCode.DeviceNotFound, "GC_INVALID_DEVICE_ID",
                "The selected device does not belong to the GC USBCAN adapter."));
        }

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_openDevices.Contains((type, index)))
            {
                return ValueTask.FromException<ICanDeviceConnection>(Error(
                    CanDeviceErrorCode.DeviceBusy, "GC_DEVICE_BUSY",
                    "The selected GC USBCAN device is already open."));
            }

            var native = GetNative();
            if (native.Open(type, index) != 1)
            {
                return ValueTask.FromException<ICanDeviceConnection>(Error(
                    CanDeviceErrorCode.DeviceNotFound, "GC_OPEN_FAILED",
                    "GC USBCAN could not be opened."));
            }

            _openDevices.Add((type, index));
            _rollbackDevices.Add((type, index));
            try
            {
            var readResult = native.ReadBoard(type, index, out var board);
            if (readResult != 1 || board.ChannelCount != ChannelCount(type))
            {
                throw Error(CanDeviceErrorCode.InternalError, "GC_BOARD_INFO_INVALID",
                    "GC USBCAN board information is unavailable or inconsistent.");
            }

            var actual = CreateDescriptor(board);
            if (!StringComparer.Ordinal.Equals(actual.DeviceInstanceId, device.DeviceInstanceId))
                throw Error(CanDeviceErrorCode.DeviceNotFound, "GC_DEVICE_CHANGED",
                    "The selected GC device changed after enumeration. Refresh the device list.");
            ICanDeviceConnection connection = new GcUsbCanDeviceConnection(
                native, type, index, actual, _clock, ReleaseDevice);
            _rollbackDevices.Remove((type, index));
            return ValueTask.FromResult(connection);
            }
            catch
            {
                CloseRollbackDevice(type, index);
                throw;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            foreach (var identity in _rollbackDevices.ToArray()) CloseRollbackDevice(identity.Type, identity.Index);
            _disposed = true;
            if (_openDevices.Count == 0)
            {
                _native?.Dispose();
                _native = null;
            }
        }
    }

    private void CloseRollbackDevice(uint type, int index)
    {
        try
        {
            if (_native!.Close(type, index) == 1)
            {
                _rollbackDevices.Remove((type, index));
                _openDevices.Remove((type, index));
                return;
            }
        }
        catch (Exception exception)
        {
            throw Error(CanDeviceErrorCode.CloseFailed, "GC_OPEN_ROLLBACK_CLOSE_FAILED", exception.Message);
        }
        throw Error(CanDeviceErrorCode.CloseFailed, "GC_OPEN_ROLLBACK_CLOSE_FAILED",
            "The failed open attempt still owns the device. Retry disposal.");
    }

    private static CanDeviceDescriptor CreateDescriptor(GcUsbCanBoardInfo board)
    {
        var model = board.DeviceType == UsbCanI ? "USBCAN-I" : "USBCAN-II";
        var serial = string.IsNullOrWhiteSpace(board.SerialNumber)
            ? $"index-{board.DeviceIndex}"
            : board.SerialNumber;
        var hardware = string.IsNullOrWhiteSpace(board.HardwareType)
            ? $"Guangcheng {model}"
            : board.HardwareType;
        return new CanDeviceDescriptor(
            AdapterType,
            $"{AdapterType}:{board.DeviceType}:{board.DeviceIndex}:{serial}",
            $"GCAN {model} ({hardware}) [{serial}]",
            CreateCapabilities(board.ChannelCount, board.DeviceType),
            new CanDeviceVersionInfo(
                hardware, serial,
                FormatVersion(board.HardwareVersion),
                FormatVersion(board.FirmwareVersion),
                FormatVersion(board.DriverVersion),
                FormatVersion(board.InterfaceVersion)));
    }

    private static CanDeviceCapabilities CreateCapabilities(int channelCount, uint deviceType) => new(
        channelCount,
        CanProtocolCapabilities.ClassicCan,
        new HashSet<CanChannelMode>
        {
            CanChannelMode.Normal,
            CanChannelMode.ListenOnly,
            CanChannelMode.SelfReception,
        },
        CanBitrateCapabilities.Fixed(GcUsbCanBitrateTable.Supported),
        CanDeviceTimestampCapability.CreateCounter(
            receiveTimestampAvailable: true,
            sendConfirmationTimestampAvailable: false,
            tickDurationNumerator: 1,
            // Captured USBCAN-II frames advance about 200,000 ticks per 200 ms.
            tickDurationDenominator: deviceType == UsbCanII ? 1_000_000UL : 10_000UL,
            counterBitWidth: 32,
            scope: CanDeviceTimestampScope.Unknown,
            resetBehavior: CanDeviceTimestampResetBehavior.Unknown),
        softwarePeriodicTransmit: new SoftwarePeriodicTransmitCapability(
            TimeSpan.FromMilliseconds(10),
            TimeSpan.FromHours(1),
            TimeSpan.FromMilliseconds(1),
            32,
            VerifiedMaximumJitter: null,
            VerificationNote: "Pending controlled-bus jitter verification for GC USBCAN."));

    private IGcUsbCanNativeApi GetNative() => _native ??= _nativeFactory();

    private void ReleaseDevice(uint type, int index)
    {
        lock (_gate)
        {
            _openDevices.Remove((type, index));
            if (_disposed && _openDevices.Count == 0)
            {
                _native?.Dispose();
                _native = null;
            }
        }
    }

    private static int ChannelCount(uint type) => type == UsbCanI ? 1 : 2;

    private static bool TryParseIdentity(string identity, out uint type, out int index)
    {
        type = 0;
        index = -1;
        var parts = identity.Split(':', 4);
        return parts.Length == 4 && parts[0] == AdapterType &&
            uint.TryParse(parts[1], out type) && type is UsbCanI or UsbCanII &&
            int.TryParse(parts[2], out index) && index >= 0;
    }

    private static string FormatVersion(ushort version) =>
        $"{version >> 8:X}.{version & 0xFF:X2}";

    private static CanDeviceOperationException Error(CanDeviceErrorCode code,
        string adapterCode, string message) =>
        new(new CanDeviceError(code, adapterCode, message, false));
}
