using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Errors;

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

public enum CanDeviceTimestampCapability
{
    None,
    Counter,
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
        CanDeviceTimestampCapability deviceTimestamp)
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

        ChannelCount = channelCount;
        Protocols = protocols;
        ChannelModes = new HashSet<CanChannelMode>(channelModes);
        Bitrates = bitrates ?? throw new ArgumentNullException(nameof(bitrates));
        DeviceTimestamp = deviceTimestamp;
    }

    public int ChannelCount { get; }

    public CanProtocolCapabilities Protocols { get; }

    public IReadOnlySet<CanChannelMode> ChannelModes { get; }

    public CanBitrateCapabilities Bitrates { get; }

    public CanDeviceTimestampCapability DeviceTimestamp { get; }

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
                configuration.DataBitrate))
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
    CanDeviceCapabilities Capabilities);

public sealed record CanChannelConfiguration(
    int ChannelIndex,
    CanProtocolType Protocol,
    int ArbitrationBitrate,
    int? DataBitrate,
    CanChannelMode Mode);
