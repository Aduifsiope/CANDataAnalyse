using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.ProtocolTesting;

internal enum ProtocolRevisionAction { Restore, SaveCopy, Discard }

internal sealed class ProtocolRevisionWindow : Window
{
    internal DataGrid RevisionGrid { get; } = new()
    { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, SelectionMode = DataGridSelectionMode.Single };
    public TestCaseRevision? SelectedRevision => (RevisionGrid.SelectedItem as RevisionRow)?.Revision;
    public ProtocolRevisionAction Action { get; private set; }
    public ProtocolRevisionWindow(IReadOnlyList<TestCaseRevision> revisions, bool recovery)
    {
        Width = 920; Height = 470; MinWidth = 620; MinHeight = 330; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(TitleProperty, recovery ? "Test.RecoveryDrafts" : "Test.VersionHistory");
        Resources.MergedDictionaries.Add(new() { Source = new Uri("/CanDataAnalyse.App;component/Resources/IconButtons.xaml", UriKind.Relative) });
        ProtocolTestUi.AttachFallback(this);
        var body = new DockPanel { Margin = new(16) };
        var commands = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 12, 0, 0) };
        AddCommand("Test.Restore", ButtonIcon.Refresh, ProtocolRevisionAction.Restore);
        AddCommand("Test.SaveRevisionCopy", ButtonIcon.Save, ProtocolRevisionAction.SaveCopy);
        if (recovery) AddCommand("Test.IgnoreDraft", ButtonIcon.Delete, ProtocolRevisionAction.Discard);
        var cancel = ProtocolTestUi.Button("Common.Cancel", ButtonIcon.Cancel); cancel.IsCancel = true; commands.Children.Add(cancel);
        DockPanel.SetDock(commands, Dock.Bottom); body.Children.Add(commands);
        AddColumn("Test.CaseName", "Name", 180);
        AddColumn("Test.Version", "Version", 80);
        AddColumn(recovery ? "Test.DraftTime" : "Test.ArchiveTime", "Captured", 165);
        AddColumn("Test.FormalTime", "Formal", 165);
        AddColumn("Test.OriginalFile", "Original", 1, true);
        RevisionGrid.ItemsSource = revisions.Select(r => new RevisionRow(r, recovery)).ToArray();
        RevisionGrid.SelectedIndex = revisions.Count == 0 ? -1 : 0;
        body.Children.Add(RevisionGrid); Content = body;

        void AddCommand(string key, string glyph, ProtocolRevisionAction action)
        {
            var button = ProtocolTestUi.Button(key, glyph);
            button.IsEnabled = revisions.Count > 0;
            button.Click += (_, _) => { if (SelectedRevision is null) return; Action = action; DialogResult = true; };
            commands.Children.Add(button);
        }
        void AddColumn(string key, string binding, double width, bool star = false)
        {
            var column = new DataGridTextColumn { Header = ProtocolTestUi.Text(key), Binding = new Binding(binding),
                Width = new DataGridLength(width, star ? DataGridLengthUnitType.Star : DataGridLengthUnitType.Pixel), MinWidth = 90 };
            var textStyle = new Style(typeof(TextBlock));
            textStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            textStyle.Setters.Add(new Setter(ToolTipProperty, new Binding(binding))); column.ElementStyle = textStyle;
            RevisionGrid.Columns.Add(column);
        }
    }
    private sealed record RevisionRow(TestCaseRevision Revision, bool Recovery)
    {
        public string Name => Revision.Definition.Name;
        public string Version => Revision.Definition.UserVersion;
        public string Captured => Revision.CapturedUtc.LocalDateTime.ToString("G", CultureInfo.CurrentCulture);
        public string Formal => (Recovery ? Revision.CurrentOriginalModifiedUtc : Revision.OriginalModifiedUtc)?.LocalDateTime.ToString("G", CultureInfo.CurrentCulture) ?? "--";
        public string Original => Revision.OriginalPath ?? ProtocolTestUi.Text("Test.New");
    }
}
