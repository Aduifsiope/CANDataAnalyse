using System.Windows;

namespace CanDataAnalyse.App.ProtocolTesting;

public partial class ProtocolTestWindow
{
    private ProtocolTestHelpWindow? helpWindow;
    private void Help_Click(object sender, RoutedEventArgs e)
    {
        if (helpWindow is not null) { helpWindow.Activate(); return; }
        helpWindow = new() { Owner = this };
        helpWindow.Closed += (_, _) => helpWindow = null;
        helpWindow.Show();
    }
}
