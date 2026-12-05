using System.Windows;

namespace CanDataAnalyse.App.Online;

internal sealed record OnlineDeviceInfoField(string Label, string Value);

internal sealed record OnlineDeviceInfoPresentation(
    string Device,
    string Instance,
    string Adapter,
    string Channels,
    string HardwareType,
    string SerialNumber,
    string HardwareVersion,
    string FirmwareVersion,
    string DriverVersion,
    string InterfaceLibraryVersion,
    string Protocol,
    string PrimaryTimeSource,
    string PeriodicTransmit,
    string AdapterDiagnostic,
    IReadOnlyList<OnlineDeviceInfoField> IdentityFields,
    IReadOnlyList<OnlineDeviceInfoField> VersionFields,
    IReadOnlyList<OnlineDeviceInfoField> CapabilityFields);

public partial class OnlineDeviceInfoWindow : Window
{
    private readonly string clipboardText;

    internal OnlineDeviceInfoWindow(OnlineDeviceInfoPresentation presentation)
    {
        ArgumentNullException.ThrowIfNull(presentation);
        InitializeComponent();
        DataContext = presentation;
        clipboardText = string.Join(Environment.NewLine,
            presentation.IdentityFields.Concat(presentation.VersionFields).Concat(presentation.CapabilityFields)
                .Select(field => $"{field.Label}: {field.Value}"));
    }

    private void CopyAll_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(clipboardText); }
        catch (Exception error) { MessageBox.Show(this, error.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
}
