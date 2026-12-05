using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Time;
using CanDataAnalyse.Devices.Transmission;

namespace CanDataAnalyse.Devices.ZlgUsbCanII;

public sealed class ZlgUsbCanIIDeviceProvider : ICanDeviceProvider, IDisposable
{
    public const string AdapterType = "zlg-usbcan-ii";

    private readonly object _gate = new();
    private readonly Func<IZlgUsbCanNativeApi> _nativeFactory;
    private readonly IHostClock _clock;
    private readonly HashSet<(uint DeviceType, int DeviceIndex)> _openDevices = new();
    private readonly Dictionary<(uint DeviceType, int DeviceIndex), nint> _rollbackDevices = new();
    private IZlgUsbCanNativeApi? _native;
    private bool _disposed;

    public ZlgUsbCanIIDeviceProvider()
        : this(new SystemHostClock())
    {
    }

    public ZlgUsbCanIIDeviceProvider(IHostClock clock)
        : this(
            () => ZlgUsbCanNativeLibrary.Load(ZlgUsbCanNativeLibraryLocator.GetBundledPath()),
            clock)
    {
    }

    internal ZlgUsbCanIIDeviceProvider(IZlgUsbCanNativeApi native)
        : this(native, new SystemHostClock())
    {
    }

    internal ZlgUsbCanIIDeviceProvider(IZlgUsbCanNativeApi native, IHostClock clock)
        : this(() => native, clock)
    {
        _native = native ?? throw new ArgumentNullException(nameof(native));
    }

    private ZlgUsbCanIIDeviceProvider(
        Func<IZlgUsbCanNativeApi> nativeFactory,
        IHostClock clock)
    {
        _nativeFactory = nativeFactory ?? throw new ArgumentNullException(nameof(nativeFactory));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public CanAdapterDescriptor Adapter { get; } = new(AdapterType, "ZLG USB CAN");

    public IReadOnlyList<CanSupportedDeviceType> SupportedDeviceTypes { get; } =
    [
        new(AdapterType, "ZLG USB CAN", "USBCAN-II", 2,
            CanProtocolCapabilities.ClassicCan, false),
        new(AdapterType, "ZLG USB CAN", "USBCANFD-200U", 2,
            CanProtocolCapabilities.ClassicCan | CanProtocolCapabilities.CanFd, true,
            "CAN FD 数据域最高 5 Mbps。"),
    ];

    public ValueTask<IReadOnlyList<CanDeviceDescriptor>> EnumerateAsync(
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
        ObjectDisposedException.ThrowIf(_disposed, this);
        IReadOnlyList<CanDeviceDescriptor> devices = GetNativeLocked().FindDevices()
            .Select(CreateDescriptor)
            .ToArray();
        return ValueTask.FromResult(devices);
        }
    }

    public ValueTask<ICanDeviceConnection> OpenAsync(
        CanDeviceDescriptor device,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(device);
        cancellationToken.ThrowIfCancellationRequested();
        if (!StringComparer.Ordinal.Equals(device.AdapterType, AdapterType) ||
            !TryParseDeviceIdentity(
                device.DeviceInstanceId,
                out var profile,
                out var deviceIndex))
        {
            return ValueTask.FromException<ICanDeviceConnection>(CreateException(
                CanDeviceErrorCode.DeviceNotFound,
                "ZLG_INVALID_DEVICE_ID",
                "The selected device does not belong to the ZLG USB CAN adapter.",
                false));
        }

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var identity = (profile.DeviceType, deviceIndex);
            if (_openDevices.Contains(identity))
            {
                return ValueTask.FromException<ICanDeviceConnection>(CreateException(
                    CanDeviceErrorCode.DeviceBusy,
                    "ZLG_DEVICE_BUSY",
                    $"The selected ZLG {profile.ModelName} device is already open.",
                    true));
            }

            var native = GetNativeLocked();
            var deviceHandle = native.OpenDevice(profile, deviceIndex);
            if (deviceHandle == 0)
            {
                return ValueTask.FromException<ICanDeviceConnection>(CreateException(
                    CanDeviceErrorCode.DeviceNotFound,
                    "ZLG_OPEN_INVALID_HANDLE",
                    $"ZLG {profile.ModelName} could not be opened.",
                    true));
            }

            _openDevices.Add(identity);
            _rollbackDevices.Add(identity, deviceHandle);
            try
            {
            var infoResult = native.ReadDeviceInfo(
                deviceHandle,
                profile,
                deviceIndex,
                out var boardInfo);
            if (infoResult != ZlgUsbCanNativeLibrary.StatusOk)
            {
                throw CreateException(
                    CanDeviceErrorCode.InternalError,
                    $"ZLG_READ_DEVICE_INFO_{infoResult:X8}",
                    $"ZLG {profile.ModelName} device information could not be read.",
                    true);
            }

            var openedDevice = CreateDescriptor(boardInfo);
            if (!StringComparer.Ordinal.Equals(
                    device.DeviceInstanceId,
                    openedDevice.DeviceInstanceId))
            {
                throw CreateException(
                    CanDeviceErrorCode.DeviceNotFound,
                    "ZLG_DEVICE_CHANGED",
                    "The selected ZLG device changed after enumeration. Refresh the device list.",
                    true);
            }

            ICanDeviceConnection connection = new ZlgUsbCanIIDeviceConnection(
                native,
                profile,
                deviceIndex,
                deviceHandle,
                openedDevice,
                _clock,
                ReleaseDevice);
            _rollbackDevices.Remove(identity);
            return ValueTask.FromResult(connection);
            }
            catch
            {
                CloseRollbackDevice(identity);
                throw;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            foreach (var identity in _rollbackDevices.Keys.ToArray()) CloseRollbackDevice(identity);
            _disposed = true;
            if (_openDevices.Count == 0)
            {
                _native?.Dispose();
                _native = null;
            }
        }
    }

    private void CloseRollbackDevice((uint DeviceType, int DeviceIndex) identity)
    {
        try
        {
            if (_native!.CloseDevice(_rollbackDevices[identity]) == ZlgUsbCanNativeLibrary.StatusOk)
            {
                _rollbackDevices.Remove(identity);
                _openDevices.Remove(identity);
                return;
            }
        }
        catch (Exception exception)
        {
            throw CreateException(CanDeviceErrorCode.CloseFailed, "ZLG_OPEN_ROLLBACK_CLOSE_FAILED", exception.Message, true);
        }
        throw CreateException(CanDeviceErrorCode.CloseFailed, "ZLG_OPEN_ROLLBACK_CLOSE_FAILED",
            "The failed open attempt still owns the device. Retry disposal.", true);
    }

    private static CanDeviceDescriptor CreateDescriptor(ZlgUsbCanBoardInfo board)
    {
        var capabilities = CreateCapabilities(board.Profile);
        var serial = string.IsNullOrWhiteSpace(board.SerialNumber)
            ? $"index-{board.DeviceIndex}"
            : board.SerialNumber.Trim();
        var hardware = string.IsNullOrWhiteSpace(board.HardwareType)
            ? $"ZLG {board.Profile.ModelName}"
            : board.HardwareType.Trim();
        var diagnostic = board.ChannelCount == capabilities.ChannelCount
            ? string.Empty
            : $"SDK reported {board.ChannelCount} CAN channel(s); M22B expects two.";
        return new CanDeviceDescriptor(
            AdapterType,
            $"{AdapterType}:{board.Profile.DeviceType}:{board.DeviceIndex}:{serial}",
            $"{hardware} [{serial}]",
            capabilities,
            new CanDeviceVersionInfo(
                hardware,
                serial,
                board.HardwareVersion,
                board.FirmwareVersion,
                board.DriverVersion,
                board.InterfaceVersion,
                diagnostic));
    }

    private static CanDeviceCapabilities CreateCapabilities(ZlgUsbCanDeviceProfile profile) =>
        new(
            channelCount: 2,
            protocols: profile.SupportsCanFd
                ? CanProtocolCapabilities.ClassicCan | CanProtocolCapabilities.CanFd
                : CanProtocolCapabilities.ClassicCan,
            channelModes: new HashSet<CanChannelMode>
            {
                CanChannelMode.Normal,
                CanChannelMode.ListenOnly,
            },
            bitrates: CanBitrateCapabilities.Fixed(
                profile.ArbitrationBitrates,
                profile.DataBitrates),
            deviceTimestamp: CanDeviceTimestampCapability.CreateCounter(
                receiveTimestampAvailable: true,
                sendConfirmationTimestampAvailable: false,
                tickDurationNumerator: 1,
                tickDurationDenominator: 1_000_000,
                counterBitWidth: 64,
                scope: CanDeviceTimestampScope.Unknown,
                resetBehavior: CanDeviceTimestampResetBehavior.Unknown),
            softwarePeriodicTransmit: new SoftwarePeriodicTransmitCapability(
                TimeSpan.FromMilliseconds(10),
                TimeSpan.FromHours(1),
                TimeSpan.FromMilliseconds(1),
                32,
                VerifiedMaximumJitter: null,
                VerificationNote:
                    $"Pending controlled-bus jitter verification for ZLG {profile.ModelName}."),
            transmitQueueCapacity: 256,
            supportsTermination: profile.SupportsTermination);

    private IZlgUsbCanNativeApi GetNative()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return GetNativeLocked();
        }
    }

    private IZlgUsbCanNativeApi GetNativeLocked() => _native ??= _nativeFactory();

    private void ReleaseDevice(uint deviceType, int deviceIndex)
    {
        lock (_gate)
        {
            _openDevices.Remove((deviceType, deviceIndex));
            if (_disposed && _openDevices.Count == 0)
            {
                _native?.Dispose();
                _native = null;
            }
        }
    }

    private static bool TryParseDeviceIdentity(
        string instanceId,
        out ZlgUsbCanDeviceProfile profile,
        out int deviceIndex)
    {
        profile = null!;
        deviceIndex = -1;
        var parts = instanceId.Split(':', 4, StringSplitOptions.None);
        return parts.Length == 4 &&
            StringComparer.Ordinal.Equals(parts[0], AdapterType) &&
            uint.TryParse(parts[1], out var deviceType) &&
            ZlgUsbCanDeviceProfile.TryGet(deviceType, out profile) &&
            int.TryParse(parts[2], out deviceIndex) &&
            deviceIndex >= 0;
    }

    private static CanDeviceOperationException CreateException(
        CanDeviceErrorCode code,
        string adapterErrorCode,
        string message,
        bool recoverable) =>
        new(new CanDeviceError(code, adapterErrorCode, message, recoverable));
}
