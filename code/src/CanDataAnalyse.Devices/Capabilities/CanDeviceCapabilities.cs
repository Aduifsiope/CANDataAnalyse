using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Transmission;

namespace CanDataAnalyse.Devices.Capabilities;

[Flags]
public enum CanProtocolCapabilities
{
    None = 0,
    ClassicCan = 1,
    CanFd = 2,
}

public enum CanChannelMode
{
    Normal,
    ListenOnly,
    SelfReception,
}

public enum CanDeviceTimestampScope
{
    None,
    Unknown,
    Device,
    Channel,
}

public enum CanDeviceTimestampResetBehavior
{
    Unknown,
    DevicePowerCycle,
    DeviceOpen,
    ChannelStart,
}

public sealed record CanDeviceTimestampCapability
{
    private CanDeviceTimestampCapability(
        bool receiveTimestampAvailable,
        bool sendConfirmationTimestampAvailable,
        ulong tickDurationNumerator,
        ulong tickDurationDenominator,
        int counterBitWidth,
        ulong? counterModulus,
        CanDeviceTimestampScope scope,
        CanDeviceTimestampResetBehavior resetBehavior)
    {
        ReceiveTimestampAvailable = receiveTimestampAvailable;
        SendConfirmationTimestampAvailable = sendConfirmationTimestampAvailable;
        TickDurationNumerator = tickDurationNumerator;
        TickDurationDenominator = tickDurationDenominator;
        CounterBitWidth = counterBitWidth;
        CounterModulus = counterModulus;
        Scope = scope;
        ResetBehavior = resetBehavior;
    }

    public static CanDeviceTimestampCapability None { get; } = new(
        receiveTimestampAvailable: false,
        sendConfirmationTimestampAvailable: false,
        tickDurationNumerator: 0,
        tickDurationDenominator: 1,
        counterBitWidth: 0,
        counterModulus: null,
        scope: CanDeviceTimestampScope.None,
        resetBehavior: CanDeviceTimestampResetBehavior.Unknown);

    public bool ReceiveTimestampAvailable { get; }

    public bool SendConfirmationTimestampAvailable { get; }

    public ulong TickDurationNumerator { get; }

    public ulong TickDurationDenominator { get; }

    public int CounterBitWidth { get; }

    public ulong? CounterModulus { get; }

    public CanDeviceTimestampScope Scope { get; }

    public CanDeviceTimestampResetBehavior ResetBehavior { get; }

    public bool IsAvailable => ReceiveTimestampAvailable || SendConfirmationTimestampAvailable;

    public double SecondsPerTick => IsAvailable
        ? (double)TickDurationNumerator / TickDurationDenominator
        : double.NaN;

    public int FractionalSecondDigits => IsAvailable
        ? GetTerminatingDecimalDigits(TickDurationNumerator, TickDurationDenominator)
        : 0;

    public static CanDeviceTimestampCapability CreateCounter(
        bool receiveTimestampAvailable,
        bool sendConfirmationTimestampAvailable,
        ulong tickDurationNumerator,
        ulong tickDurationDenominator,
        int counterBitWidth,
        CanDeviceTimestampScope scope,
        CanDeviceTimestampResetBehavior resetBehavior,
        ulong? counterModulus = null)
    {
        if (!receiveTimestampAvailable && !sendConfirmationTimestampAvailable)
        {
            throw new ArgumentException("At least one timestamp direction must be available.");
        }

        if (tickDurationNumerator == 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tickDurationNumerator),
                "Timestamp tick duration must be a positive ratio.");
        }

        if (tickDurationDenominator == 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tickDurationDenominator),
                "Timestamp tick duration must be a positive ratio.");
        }

        if (counterBitWidth is < 1 or > 64)
        {
            throw new ArgumentOutOfRangeException(nameof(counterBitWidth));
        }

        if (counterModulus is 0 or 1)
        {
            throw new ArgumentOutOfRangeException(nameof(counterModulus));
        }

        if (counterModulus is { } declaredModulus &&
            counterBitWidth < 64 &&
            declaredModulus > (1UL << counterBitWidth))
        {
            throw new ArgumentOutOfRangeException(
                nameof(counterModulus),
                "Timestamp modulus cannot exceed the declared counter width.");
        }

        if (scope == CanDeviceTimestampScope.None)
        {
            throw new ArgumentOutOfRangeException(nameof(scope));
        }

        return new CanDeviceTimestampCapability(
            receiveTimestampAvailable,
            sendConfirmationTimestampAvailable,
            tickDurationNumerator,
            tickDurationDenominator,
            counterBitWidth,
            counterModulus,
            scope,
            resetBehavior);
    }

    private static int GetTerminatingDecimalDigits(ulong numerator, ulong denominator)
    {
        var divisor = GreatestCommonDivisor(numerator, denominator);
        var reducedDenominator = denominator / divisor;
        var twos = 0;
        var fives = 0;
        while (reducedDenominator % 2 == 0)
        {
            reducedDenominator /= 2;
            twos++;
        }

        while (reducedDenominator % 5 == 0)
        {
            reducedDenominator /= 5;
            fives++;
        }

        return reducedDenominator == 1
            ? Math.Clamp(Math.Max(twos, fives), 0, 9)
            : 9;
    }

    private static ulong GreatestCommonDivisor(ulong left, ulong right)
    {
        while (right != 0)
        {
            (left, right) = (right, left % right);
        }

        return left;
    }
}

public sealed class CanBitrateCapabilities
{
    private readonly HashSet<int> _arbitrationBitrates;
    private readonly HashSet<int> _dataBitrates;
    private readonly CanBitrateRange? _arbitrationRange;
    private readonly CanBitrateRange? _dataRange;
    private readonly Func<CanProtocolType, int, int?, bool>? _customValidator;

    private CanBitrateCapabilities(
        IEnumerable<int> arbitrationBitrates,
        IEnumerable<int> dataBitrates,
        CanBitrateRange? arbitrationRange = null,
        CanBitrateRange? dataRange = null,
        Func<CanProtocolType, int, int?, bool>? customValidator = null)
    {
        _arbitrationBitrates = ValidateBitrates(
            arbitrationBitrates,
            nameof(arbitrationBitrates),
            allowEmpty: arbitrationRange is not null || customValidator is not null);
        _dataBitrates = ValidateBitrates(dataBitrates, nameof(dataBitrates), allowEmpty: true);
        _arbitrationRange = arbitrationRange;
        _dataRange = dataRange;
        _customValidator = customValidator;
    }

    public IReadOnlySet<int> ArbitrationBitrates => _arbitrationBitrates;

    public IReadOnlySet<int> DataBitrates => _dataBitrates;

    public static CanBitrateCapabilities Fixed(
        IEnumerable<int> arbitrationBitrates,
        IEnumerable<int>? dataBitrates = null) =>
        new(arbitrationBitrates, dataBitrates ?? Array.Empty<int>());

    public static CanBitrateCapabilities Range(
        CanBitrateRange arbitrationRange,
        CanBitrateRange? dataRange = null) =>
        new(
            Array.Empty<int>(),
            Array.Empty<int>(),
            arbitrationRange ?? throw new ArgumentNullException(nameof(arbitrationRange)),
            dataRange);

    public static CanBitrateCapabilities Custom(
        Func<CanProtocolType, int, int?, bool> validator) =>
        new(
            Array.Empty<int>(),
            Array.Empty<int>(),
            customValidator: validator ?? throw new ArgumentNullException(nameof(validator)));

    public bool Supports(CanProtocolType protocol, int arbitrationBitrate, int? dataBitrate)
    {
        if (_customValidator is not null)
        {
            return _customValidator(protocol, arbitrationBitrate, dataBitrate);
        }

        if (!_arbitrationBitrates.Contains(arbitrationBitrate) &&
            !(_arbitrationRange?.Contains(arbitrationBitrate) ?? false))
        {
            return false;
        }

        return protocol switch
        {
            CanProtocolType.ClassicCan => dataBitrate is null,
            CanProtocolType.CanFd => dataBitrate is > 0 &&
                (_dataBitrates.Contains(dataBitrate.Value) ||
                    (_dataRange?.Contains(dataBitrate.Value) ?? false)),
            _ => false,
        };
    }

    private static HashSet<int> ValidateBitrates(
        IEnumerable<int> values,
        string parameterName,
        bool allowEmpty = false)
    {
        ArgumentNullException.ThrowIfNull(values);
        var result = values.ToHashSet();
        if ((!allowEmpty && result.Count == 0) || result.Any(value => value <= 0))
        {
            throw new ArgumentException("Bitrates must contain positive values.", parameterName);
        }

        return result;
    }
}

public sealed record CanBitrateRange
{
    public CanBitrateRange(int minimum, int maximum)
    {
        if (minimum <= 0 || maximum < minimum)
        {
            throw new ArgumentOutOfRangeException(nameof(minimum));
        }

        Minimum = minimum;
        Maximum = maximum;
    }

    public int Minimum { get; }

    public int Maximum { get; }

    public bool Contains(int value) => value >= Minimum && value <= Maximum;
}

public sealed record CanDeviceCapabilities
{
    public CanDeviceCapabilities(
        int channelCount,
        CanProtocolCapabilities protocols,
        IReadOnlySet<CanChannelMode> channelModes,
        CanBitrateCapabilities bitrates,
        CanDeviceTimestampCapability deviceTimestamp,
        SoftwarePeriodicTransmitCapability? softwarePeriodicTransmit = null,
        int transmitQueueCapacity = 256,
        bool supportsTermination = false)
    {
        if (channelCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(channelCount));
        }

        if (protocols == CanProtocolCapabilities.None)
        {
            throw new ArgumentOutOfRangeException(nameof(protocols));
        }

        ArgumentNullException.ThrowIfNull(channelModes);
        if (channelModes.Count == 0)
        {
            throw new ArgumentException("At least one channel mode is required.", nameof(channelModes));
        }

        if (transmitQueueCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(transmitQueueCapacity));
        }

        ChannelCount = channelCount;
        Protocols = protocols;
        ChannelModes = new HashSet<CanChannelMode>(channelModes);
        Bitrates = bitrates ?? throw new ArgumentNullException(nameof(bitrates));
        DeviceTimestamp = deviceTimestamp ?? throw new ArgumentNullException(nameof(deviceTimestamp));
        SoftwarePeriodicTransmit = softwarePeriodicTransmit;
        TransmitQueueCapacity = transmitQueueCapacity;
        SupportsTermination = supportsTermination;
    }

    public int ChannelCount { get; }

    public CanProtocolCapabilities Protocols { get; }

    public IReadOnlySet<CanChannelMode> ChannelModes { get; }

    public CanBitrateCapabilities Bitrates { get; }

    public CanDeviceTimestampCapability DeviceTimestamp { get; }

    public SoftwarePeriodicTransmitCapability? SoftwarePeriodicTransmit { get; }

    public int TransmitQueueCapacity { get; }

    public bool SupportsTermination { get; }

    public CanOperationResult Validate(CanChannelConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        if (configuration.ChannelIndex < 0 || configuration.ChannelIndex >= ChannelCount)
        {
            return CanOperationResult.Failure(CanDeviceErrorCode.ChannelOutOfRange);
        }

        var requiredProtocol = configuration.Protocol == CanProtocolType.CanFd
            ? CanProtocolCapabilities.CanFd
            : CanProtocolCapabilities.ClassicCan;
        if (!Protocols.HasFlag(requiredProtocol) ||
            !ChannelModes.Contains(configuration.Mode) ||
            !Bitrates.Supports(
                configuration.Protocol,
                configuration.ArbitrationBitrate,
                configuration.DataBitrate) ||
            (configuration.TerminationEnabled is not null && !SupportsTermination) ||
            (configuration.AcceptanceFilter is not null &&
                !Enum.IsDefined(configuration.AcceptanceFilter.Mode)))
        {
            return CanOperationResult.Failure(CanDeviceErrorCode.ConfigurationNotSupported);
        }

        return CanOperationResult.Success();
    }
}

public sealed record CanAdapterDescriptor(string AdapterType, string DisplayName);

public sealed record CanDeviceDescriptor(
    string AdapterType,
    string DeviceInstanceId,
    string DisplayName,
    CanDeviceCapabilities Capabilities,
    CanDeviceVersionInfo? VersionInfo = null);

public sealed record CanDeviceVersionInfo(
    string HardwareType,
    string SerialNumber,
    string HardwareVersion,
    string FirmwareVersion,
    string DriverVersion,
    string InterfaceLibraryVersion,
    string AdapterDiagnostic = "");

public enum CanAcceptanceFilterMode
{
    AllFrameFormats = 1,
    StandardOnly = 2,
    ExtendedOnly = 3,
}

public sealed record CanAcceptanceFilter(
    uint AcceptanceCode,
    uint AcceptanceMask,
    CanAcceptanceFilterMode Mode = CanAcceptanceFilterMode.AllFrameFormats)
{
    public static CanAcceptanceFilter AcceptAll { get; } = new(0, uint.MaxValue);
}

public sealed record CanChannelConfiguration(
    int ChannelIndex,
    CanProtocolType Protocol,
    int ArbitrationBitrate,
    int? DataBitrate,
    CanChannelMode Mode,
    CanAcceptanceFilter? AcceptanceFilter = null,
    bool? TerminationEnabled = null);

public sealed record CanSupportedDeviceType(
    string AdapterType,
    string AdapterName,
    string ModelName,
    int ChannelCount,
    CanProtocolCapabilities Protocols,
    bool SupportsTermination,
    string Notes = "");
