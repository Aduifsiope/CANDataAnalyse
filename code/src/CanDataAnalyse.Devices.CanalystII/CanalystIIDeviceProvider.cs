using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Time;
using CanDataAnalyse.Devices.Transmission;

namespace CanDataAnalyse.Devices.CanalystII;

public sealed class CanalystIIDeviceProvider : ICanDeviceProvider, IDisposable
{
    public const string AdapterType = "canalyst-ii";

    private static readonly CanDeviceCapabilities Capabilities = new(
        channelCount: 2,
        protocols: CanProtocolCapabilities.ClassicCan,
        channelModes: new HashSet<CanChannelMode>
        {
            CanChannelMode.Normal,
            CanChannelMode.ListenOnly,
            CanChannelMode.SelfReception,
        },
        bitrates: CanBitrateCapabilities.Fixed(new[]
        {
            20_000,
            33_333,
            40_000,
            50_000,
            66_666,
            80_000,
            83_333,
            100_000,
            125_000,
            200_000,
            250_000,
            400_000,
            500_000,
            666_000,
            800_000,
            1_000_000,
        }),
        deviceTimestamp: CanDeviceTimestampCapability.CreateCounter(
            receiveTimestampAvailable: true,
            sendConfirmationTimestampAvailable: false,
            tickDurationNumerator: 1,
            tickDurationDenominator: 10_000,
            counterBitWidth: 32,
            scope: CanDeviceTimestampScope.Unknown,
            resetBehavior: CanDeviceTimestampResetBehavior.DevicePowerCycle),
        softwarePeriodicTransmit: new SoftwarePeriodicTransmitCapability(
            TimeSpan.FromMilliseconds(10),
            TimeSpan.FromHours(1),
            TimeSpan.FromMilliseconds(1),
            32,
            VerifiedMaximumJitter: null,
            VerificationNote: "Pending controlled-bus jitter verification."),
        transmitQueueCapacity: 256);

    private readonly object _gate = new();
    private readonly Func<ICanalystNativeApi> _nativeFactory;
    private readonly IHostClock _clock;
    private readonly HashSet<int> _openDeviceIndexes = new();
    private ICanalystNativeApi? _native;
    private bool _disposed;

    public CanalystIIDeviceProvider()
        : this(new SystemHostClock())
    {
    }

    public CanalystIIDeviceProvider(IHostClock clock)
        : this(
            () => CanalystNativeLibrary.Load(CanalystNativeLibraryLocator.GetBundledPath()),
            clock)
    {
    }

    internal CanalystIIDeviceProvider(ICanalystNativeApi native)
        : this(native, new SystemHostClock())
    {
    }

    internal CanalystIIDeviceProvider(ICanalystNativeApi native, IHostClock clock)
        : this(() => native, clock)
    {
        _native = native ?? throw new ArgumentNullException(nameof(native));
    }

    private CanalystIIDeviceProvider(
        Func<ICanalystNativeApi> nativeFactory,
        IHostClock clock)
    {
        _nativeFactory = nativeFactory ?? throw new ArgumentNullException(nameof(nativeFactory));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public CanAdapterDescriptor Adapter { get; } = new(AdapterType, "CANalyst-II");

    public ValueTask<IReadOnlyList<CanDeviceDescriptor>> EnumerateAsync(
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<CanDeviceDescriptor> devices = GetNative().FindDevices()
            .Select(CreateDescriptor)
            .ToArray();
        return ValueTask.FromResult(devices);
    }

    public ValueTask<ICanDeviceConnection> OpenAsync(
        CanDeviceDescriptor device,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(device);
        cancellationToken.ThrowIfCancellationRequested();
        if (!StringComparer.Ordinal.Equals(device.AdapterType, AdapterType) ||
            !TryParseDeviceIndex(device.DeviceInstanceId, out var deviceIndex))
        {
            return ValueTask.FromException<ICanDeviceConnection>(CreateException(
                CanDeviceErrorCode.DeviceNotFound,
                "CANALYST_INVALID_DEVICE_ID",
                "The selected device does not belong to the CANalyst-II adapter.",
                false));
        }

        ICanalystNativeApi native;
        lock (_gate)
        {
            if (_openDeviceIndexes.Contains(deviceIndex))
            {
                return ValueTask.FromException<ICanDeviceConnection>(CreateException(
                    CanDeviceErrorCode.DeviceBusy,
                    "CANALYST_DEVICE_BUSY",
                    "The selected CANalyst-II device is already open.",
                    true));
            }

            native = GetNativeLocked();
            var openResult = native.OpenDevice(deviceIndex);
            if (openResult != 1)
            {
                return ValueTask.FromException<ICanDeviceConnection>(CreateNativeException(
                    openResult,
                    "OPEN",
                    "CANalyst-II could not be opened."));
            }

            var infoResult = native.ReadBoardInfo(deviceIndex, out var boardInfo);
            if (infoResult != 1)
            {
                _ = native.CloseDevice(deviceIndex);
                return ValueTask.FromException<ICanDeviceConnection>(CreateNativeException(
                    infoResult,
                    "READ_BOARD_INFO",
                    "CANalyst-II board information could not be read."));
            }

            _openDeviceIndexes.Add(deviceIndex);
            ICanDeviceConnection connection = new CanalystIIDeviceConnection(
                native,
                deviceIndex,
                CreateDescriptor(boardInfo),
                _clock,
                ReleaseDeviceIndex);
            return ValueTask.FromResult(connection);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        lock (_gate)
        {
            _native?.Dispose();
            _native = null;
            _openDeviceIndexes.Clear();
        }
    }

    private static CanDeviceDescriptor CreateDescriptor(CanalystBoardInfo board)
    {
        var serial = string.IsNullOrWhiteSpace(board.SerialNumber)
            ? $"index-{board.DeviceIndex}"
            : board.SerialNumber.Trim();
        var hardware = string.IsNullOrWhiteSpace(board.HardwareType)
            ? "CANalyst-II"
            : board.HardwareType.Trim();
        return new CanDeviceDescriptor(
            AdapterType,
            $"{AdapterType}:{board.DeviceIndex}:{serial}",
            $"{hardware} [{serial}]",
            Capabilities,
            new CanDeviceVersionInfo(
                hardware,
                serial,
                FormatVersion(board.HardwareVersion),
                FormatVersion(board.FirmwareVersion),
                FormatVersion(board.DriverVersion),
                FormatVersion(board.InterfaceVersion)));
    }

    private static string FormatVersion(ushort version) =>
        $"{version >> 8:X}.{version & 0xFF:X2}";

    private ICanalystNativeApi GetNative()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return GetNativeLocked();
        }
    }

    private ICanalystNativeApi GetNativeLocked() => _native ??= _nativeFactory();

    private void ReleaseDeviceIndex(int deviceIndex)
    {
        lock (_gate)
        {
            _openDeviceIndexes.Remove(deviceIndex);
        }
    }

    private static bool TryParseDeviceIndex(string instanceId, out int deviceIndex)
    {
        deviceIndex = -1;
        var parts = instanceId.Split(':', 3, StringSplitOptions.None);
        return parts.Length == 3 &&
            StringComparer.Ordinal.Equals(parts[0], AdapterType) &&
            int.TryParse(parts[1], out deviceIndex) &&
            deviceIndex >= 0;
    }

    private static CanDeviceOperationException CreateNativeException(
        uint result,
        string operation,
        string message) =>
        CreateException(
            result == uint.MaxValue
                ? CanDeviceErrorCode.DeviceDisconnected
                : CanDeviceErrorCode.InternalError,
            $"CANALYST_{operation}_{result:X8}",
            message,
            result != uint.MaxValue);

    private static CanDeviceOperationException CreateException(
        CanDeviceErrorCode code,
        string adapterErrorCode,
        string message,
        bool recoverable) =>
        new(new CanDeviceError(code, adapterErrorCode, message, recoverable));
}
