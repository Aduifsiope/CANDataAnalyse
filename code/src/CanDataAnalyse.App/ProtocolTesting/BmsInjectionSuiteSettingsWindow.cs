using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Injection;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class BmsInjectionSuiteSettingsWindow : Window
{
    internal TextBox DeviationBox { get; } = ProtocolTestUi.Box(number: true);
    internal TextBox ConsecutiveBox { get; } = ProtocolTestUi.Box(number: true);
    private readonly TextBlock error = new() { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap };

    internal BmsInjectionSuiteSettingsWindow(TestInjectionDataAvailability policy)
    {
        Title = "用例集设置"; Width = 560; Height = 300; MinWidth = 440; MinHeight = 270;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Resources.MergedDictionaries.Add(new() { Source = new Uri("/CanDataAnalyse.App;component/Resources/IconButtons.xaml", UriKind.Relative) });
        ProtocolTestUi.AttachFallback(this);
        DeviationBox.Text = ProtocolTestUi.Numeric(policy.AllowedPeriodDeviationPercent);
        ConsecutiveBox.Text = policy.ConsecutiveExceededIntervals.ToString(CultureInfo.InvariantCulture);
        DeviationBox.ToolTip = "报文间隔达到周期 × (1 + 此百分比 / 100) 时累计超限；未设置 DBC 周期时按 100 ms。";
        ConsecutiveBox.ToolTip = "连续超限达到该次数才报告周期不足，正常间隔清零；长期停报按缺失周期累计。";
        var root = new DockPanel { Margin = new(18) };
        var commands = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 12, 0, 0) };
        var cancel = ProtocolTestUi.Button("Common.Cancel", ButtonIcon.Cancel); cancel.IsCancel = true;
        var apply = ProtocolTestUi.Button("Test.ApplySettings", ButtonIcon.Apply); apply.IsDefault = true;
        apply.Click += (_, _) => { if (TryRead(out _)) DialogResult = true; };
        commands.Children.Add(cancel); commands.Children.Add(apply); DockPanel.SetDock(commands, Dock.Bottom); root.Children.Add(commands);
        DockPanel.SetDock(error, Dock.Bottom); root.Children.Add(error);
        var fields = new StackPanel();
        fields.Children.Add(new TextBlock { Text = "报文数据充分性（所有测试项共用）", FontWeight = FontWeights.SemiBold, FontSize = 16, Margin = new(0, 0, 0, 16) });
        fields.Children.Add(ProtocolTestUi.Row("Injection.Availability.Deviation", DeviationBox, 150));
        fields.Children.Add(ProtocolTestUi.Row("Injection.Availability.Consecutive", ConsecutiveBox, 150));
        root.Children.Add(fields); Content = root;
    }

    internal bool TryRead(out TestInjectionDataAvailability policy)
    {
        var valid = TryReadPolicy(DeviationBox.Text, ConsecutiveBox.Text, out policy, out var message);
        error.Text = message;
        return valid;
    }

    internal static bool TryReadPolicy(string deviationText, string consecutiveText,
        out TestInjectionDataAvailability policy, out string validationError)
    {
        policy = new();
        if (!ProtocolTestUi.Number(deviationText, out var percent) || !double.IsFinite(percent) || percent < 0 ||
            !int.TryParse(consecutiveText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) || count < 1)
        { validationError = "周期延迟容差须为非负数，连续超限次数须为正整数。"; return false; }
        policy = new() { AllowedPeriodDeviationPercent = percent, ConsecutiveExceededIntervals = count };
        try { _ = new BmsInjectionMessageCadence(policy, 100, 0); }
        catch (Exception exception) when (exception is ArgumentException or OverflowException or FormatException)
        { validationError = "周期延迟容差超出可表示范围。"; return false; }
        validationError = ""; return true;
    }
}
