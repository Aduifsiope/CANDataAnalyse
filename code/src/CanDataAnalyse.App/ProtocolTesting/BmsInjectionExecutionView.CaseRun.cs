using System.Windows;
using System.Windows.Controls;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed partial class BmsInjectionExecutionView
{
    private bool canRunCase;
    internal event Action<Guid>? RunRequested;

    internal void SetRunAvailability(bool enabled)
    {
        canRunCase = enabled;
        RefreshRunButtons();
    }

    private void RefreshRunButtons()
    {
        foreach (var row in cases.Items.OfType<CaseRow>())
        {
            var selected = ReferenceEquals(row, cases.SelectedItem);
            var visible = RunRequested is null ? Visibility.Collapsed : selected ? Visibility.Visible : Visibility.Hidden;
            row.SetRunState(visible, RunRequested is not null && canRunCase && selected && !duplicateTestIds.Contains(row.Id) &&
                OriginallyEnabled(row.Id));
        }
    }

    private void RunCase_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { DataContext: CaseRow row } || !row.RunEnabled || !ReferenceEquals(row, cases.SelectedItem) || !canRunCase) return;
        RunRequested?.Invoke(row.Id);
    }
}
