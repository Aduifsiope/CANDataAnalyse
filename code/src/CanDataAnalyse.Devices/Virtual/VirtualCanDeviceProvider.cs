using CanDataAnalyse.Devices.Adapters;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;

namespace CanDataAnalyse.Devices.Virtual;

public sealed class VirtualCanDeviceProvider : ICanDeviceProvider
{
    public const string AdapterType = "virtual";

    private readonly object _gate = new();
    private readonly Dictionary<string, VirtualDeviceScenario> _scenarios;
    private readonly HashSet<string> _openDevices = new(StringComparer.Ordinal);

    public VirtualCanDeviceProvider(params VirtualDeviceScenario[] scenarios)
    {
        ArgumentNullException.ThrowIfNull(scenarios);
        _scenarios = scenarios.ToDictionary(
            scenario => scenario.DeviceInstanceId,
            StringComparer.Ordinal);
    }

    public CanAdapterDescriptor Adapter { get; } = new(AdapterType, "Virtual CAN adapter");

    public ValueTask<IReadOnlyList<CanDeviceDescriptor>> EnumerateAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<CanDeviceDescriptor> devices = _scenarios.Values
            .Select(CreateDescriptor)
            .ToArray();
        return ValueTask.FromResult(devices);
    }

    public ValueTask<ICanDeviceConnection> OpenAsync(
        CanDeviceDescriptor device,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (device.AdapterType != AdapterType ||
                !_scenarios.TryGetValue(device.DeviceInstanceId, out var scenario))
            {
                throw CreateException(CanDeviceErrorCode.DeviceNotFound, "VIRTUAL_NOT_FOUND");
            }

            if (!_openDevices.Add(device.DeviceInstanceId))
            {
                throw CreateException(CanDeviceErrorCode.DeviceBusy, "VIRTUAL_BUSY");
            }

            ICanDeviceConnection connection = new VirtualCanDeviceConnection(
                CreateDescriptor(scenario),
                scenario,
                () => Release(device.DeviceInstanceId));
            return ValueTask.FromResult(connection);
        }
    }

    private static CanDeviceDescriptor CreateDescriptor(VirtualDeviceScenario scenario) =>
        new(AdapterType, scenario.DeviceInstanceId, scenario.DisplayName, scenario.Capabilities);

    private void Release(string deviceInstanceId)
    {
        lock (_gate)
        {
            _openDevices.Remove(deviceInstanceId);
        }
    }

    private static CanDeviceOperationException CreateException(
        CanDeviceErrorCode code,
        string adapterCode) =>
        new(new CanDeviceError(code, adapterCode, "Virtual device operation failed.", false));
}
