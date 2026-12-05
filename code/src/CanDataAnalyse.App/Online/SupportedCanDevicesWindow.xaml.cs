using System.Windows;
using CanDataAnalyse.Devices.Capabilities;

namespace CanDataAnalyse.App.Online;

internal sealed record SupportedCanDeviceRow(
    string Adapter,
    string Model,
    int Channels,
    string Protocols,
    string Features);

public partial class SupportedCanDevicesWindow : Window
{
    internal SupportedCanDevicesWindow(IReadOnlyList<CanSupportedDeviceType> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        InitializeComponent();
        DevicesGrid.ItemsSource = devices.Select(device => new SupportedCanDeviceRow(
            device.AdapterName,
            device.ModelName,
            device.ChannelCount,
            FormatProtocols(device.Protocols),
            FormatFeatures(device))).ToArray();
    }

    private static string FormatProtocols(CanProtocolCapabilities protocols) =>
        protocols.HasFlag(CanProtocolCapabilities.CanFd) ? "Classic CAN / CAN FD" : "Classic CAN";

    private static string FormatFeatures(CanSupportedDeviceType device)
    {
        var features = new List<string>();
        if (device.SupportsTermination) features.Add("每通道 120Ω 终端电阻");
        if (!string.IsNullOrWhiteSpace(device.Notes)) features.Add(device.Notes);
        return features.Count == 0 ? "--" : string.Join("；", features.Distinct());
    }
}
