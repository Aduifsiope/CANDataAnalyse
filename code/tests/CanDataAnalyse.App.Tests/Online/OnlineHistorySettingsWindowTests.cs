using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.Online;

namespace CanDataAnalyse.App.Tests.Online;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class OnlineHistorySettingsWindowTests
{
    [Test]
    public void FirstPageShowsCan1AndCan2TogetherBeforeDisplayAndRecording()
    {
        var window = new OnlineHistorySettingsWindow(OnlineHistorySetting.StreamCapacity, 100_000);
        window.ConfigureRecording(new OnlineAscRecordingPreferences(1000, 1000, 60), true);
        window.ShowChannels(2);
        try
        {
            var tabs = (TabControl)window.FindName("SettingsTabs");
            Assert.Multiple(() =>
            {
                Assert.That(tabs.SelectedItem, Is.SameAs(window.FindName("ChannelsTab")));
                Assert.That(tabs.Items.IndexOf(window.FindName("ChannelsTab")), Is.EqualTo(0));
                Assert.That(tabs.Items.IndexOf(window.FindName("DisplayTab")), Is.EqualTo(1));
                Assert.That(tabs.Items.IndexOf(window.FindName("RecordingTab")), Is.EqualTo(2));
                Assert.That(((FrameworkElement)window.FindName("Can1Section")).Visibility, Is.EqualTo(Visibility.Visible));
                Assert.That(((FrameworkElement)window.FindName("Can2Section")).Visibility, Is.EqualTo(Visibility.Visible));
                Assert.That(window.FirstChannel, Is.Not.SameAs(window.SecondChannel));
            });
        }
        finally { window.Close(); }
    }

    [Test]
    public async Task ChannelCommandPreventsDuplicateClicksAndClosingBeforeCompletion()
    {
        var window = new OnlineHistorySettingsWindow(OnlineHistorySetting.StreamCapacity, 100_000);
        var completion = new TaskCompletionSource<CanDataAnalyse.Devices.Errors.CanOperationResult>();
        window.FirstChannel.ConfigureCommands(() => completion.Task,
            () => Task.FromResult(CanDataAnalyse.Devices.Errors.CanOperationResult.Success()),
            () => (true, false, "Ready"));
        var pending = window.FirstChannel.StartAsync();
        try
        {
            Assert.That(window.HasChannelOperation, Is.True);
            Assert.That(((Button)window.FindName("SaveSettingsButton")).IsEnabled, Is.False);
            Assert.That(((Button)window.FindName("CancelSettingsButton")).IsEnabled, Is.False);
            Assert.That((await window.FirstChannel.StartAsync()).Succeeded, Is.False);
            var closing = new System.ComponentModel.CancelEventArgs();
            typeof(OnlineHistorySettingsWindow).GetMethod("Window_Closing",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(window, [window, closing]);
            Assert.That(closing.Cancel, Is.True);
        }
        finally
        {
            completion.TrySetResult(CanDataAnalyse.Devices.Errors.CanOperationResult.Success());
            await pending;
            window.Close();
        }
    }

    [Test]
    public void ConsoleConfigurationContainsDisplayAndRecordingWithoutApplyingCanceledChanges()
    {
        var preferences = new OnlineAscRecordingPreferences(1000, 1000, 60);
        var window = new OnlineHistorySettingsWindow(OnlineHistorySetting.StreamCapacity, 100_000);
        window.ConfigureRecording(preferences, true);
        try
        {
            Assert.That(((TabItem)window.FindName("RecordingTab")).Visibility, Is.EqualTo(Visibility.Visible));
            var panel = (OnlineRecordingSettingsPanel)window.FindName("RecordingPanel");
            ((TextBox)panel.FindName("MinimumFreeBox")).Text = "2000";
            Assert.That(window.RecordingPreferences, Is.EqualTo(preferences));
            Assert.That(window.ValidateValue(), Is.True);
            Assert.That(window.RecordingPreferences!.MinimumFreeMegabytes, Is.EqualTo(2000));
        }
        finally { window.Close(); }
    }

    [TestCase(true, "0", false)]
    [TestCase(true, "1", true)]
    [TestCase(true, "240", true)]
    [TestCase(true, "241", false)]
    [TestCase(false, "9999", false)]
    [TestCase(false, "10000", true)]
    [TestCase(false, "500000", true)]
    [TestCase(false, "500001", false)]
    [TestCase(false, "99999999999999999999", false)]
    public void SettingsValidateOnlyTheirOwnParameter(bool chart, string text, bool valid)
    {
        var window = new OnlineHistorySettingsWindow(chart
            ? OnlineHistorySetting.ChartDuration : OnlineHistorySetting.StreamCapacity, chart ? 30 : 100_000);
        try
        {
            ((TextBox)window.FindName("ValueBox")).Text = text;
            Assert.That(window.ValidateValue(), Is.EqualTo(valid));
            Assert.That(((TextBlock)window.FindName("ErrorText")).Visibility,
                Is.EqualTo(valid ? Visibility.Collapsed : Visibility.Visible));
            Assert.That(window.Value, Is.EqualTo(valid ? int.Parse(text) : chart ? 30 : 100_000));
        }
        finally { window.Close(); }
    }

    [Test]
    public void MainConfigurationSetsChartHistoryBeforeAnyDeviceIsConnected()
    {
        var main = new MainWindow();
        var settings = main.CreateMainSettings();
        try
        {
            Assert.That(main.FindName("MainSettingsButton"), Is.Not.Null);
            Assert.That(settings.Value, Is.EqualTo(30));
            ((TextBox)settings.FindName("ValueBox")).Text = "240";
            Assert.That(settings.ValidateValue(), Is.True);
            main.ApplyChartHistoryDuration(settings.Value);
            var reopened = main.CreateMainSettings();
            try { Assert.That(reopened.Value, Is.EqualTo(240)); }
            finally { reopened.Close(); }
        }
        finally { settings.Close(); main.Close(); }
    }

    [TestCase(340, 11)]
    [TestCase(620, 21)]
    public void PageSizeUsesTheMeasuredBodyInsteadOfReservingTwoEmptyRows(int height, int expectedRows)
    {
        var grid = new DataGrid
        {
            Width = 500, Height = height, RowHeight = 28,
            HeadersVisibility = DataGridHeadersVisibility.Column, AutoGenerateColumns = false,
            CanUserAddRows = false, ItemsSource = Enumerable.Range(1, 100).ToArray()
        };
        grid.Columns.Add(new DataGridTextColumn { Header = "Sequence", Binding = new System.Windows.Data.Binding(".") });
        ScrollViewer.SetVerticalScrollBarVisibility(grid, ScrollBarVisibility.Disabled);
        var host = new Window { Content = grid, SizeToContent = SizeToContent.WidthAndHeight };
        try
        {
            host.Show();
            host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            grid.UpdateLayout();
            Assert.That(OnlineCanWorkspaceControl.VisibleRowCapacity(grid), Is.EqualTo(expectedRows));
        }
        finally { host.Close(); }
    }
}
