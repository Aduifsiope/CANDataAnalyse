using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class ProtocolNewVersionWindow : Window
{
    public TextBox VersionBox { get; } = ProtocolTestUi.Box();
    public string Version => VersionBox.Text.Trim();
    private readonly TextBlock error = new() { TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.Firebrick };
    private readonly TestCaseDefinition source;
    public ProtocolNewVersionWindow(TestCaseDefinition source)
    {
        this.source = source;
        Width = 450; SizeToContent = SizeToContent.Height; MinWidth = 360; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(TitleProperty, "Test.NewVersion");
        Resources.MergedDictionaries.Add(new() { Source = new Uri("/CanDataAnalyse.App;component/Resources/IconButtons.xaml", UriKind.Relative) });
        ProtocolTestUi.AttachFallback(this);
        var body = new StackPanel { Margin = new(18) };
        body.Children.Add(ProtocolTestUi.Row("Test.CurrentVersion", new TextBlock { Text = source.UserVersion, VerticalAlignment = VerticalAlignment.Center }));
        body.Children.Add(ProtocolTestUi.Row("Test.NewVersion", VersionBox)); body.Children.Add(error);
        var commands = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 14, 0, 0) };
        var cancel = ProtocolTestUi.Button("Common.Cancel", ButtonIcon.Cancel); cancel.IsCancel = true;
        var save = ProtocolTestUi.Button("Test.Save", ButtonIcon.Save); save.IsDefault = true;
        save.Click += (_, _) => { if (ValidateVersion()) DialogResult = true; };
        commands.Children.Add(cancel); commands.Children.Add(save); body.Children.Add(commands); Content = body;
    }
    internal bool ValidateVersion()
    {
        try { TestCaseIdentity.NewVersion(source, Version); error.Text = string.Empty; return true; }
        catch (ArgumentException) { error.Text = ProtocolTestUi.Text("Test.VersionMustDiffer"); return false; }
    }
}
