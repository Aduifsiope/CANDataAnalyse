using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class BmsInjectionTimingToleranceEditor : UserControl
{
    internal CheckBox EnabledBox { get; } = new() { Content = "误差时间（ms）", VerticalAlignment = VerticalAlignment.Center };
    internal TextBox ValueBox { get; } = ProtocolTestUi.Box(number: true);
    private readonly TextBlock source = new() { FontSize = 12, Foreground = SystemColors.GrayTextBrush, Margin = new(0, 4, 0, 0) };
    private bool automatic, loading;
    private double defaultMilliseconds;
    internal event EventHandler? Edited;

    internal BmsInjectionTimingToleranceEditor(TestInjectionResponse response)
    {
        automatic = response.TimingToleranceMilliseconds is null;
        EnabledBox.IsChecked = response.UseTimingTolerance;
        ValueBox.Text = ProtocolTestUi.Numeric(response.TimingToleranceMilliseconds);
        ValueBox.Width = 120; ValueBox.Margin = new(8, 0, 0, 0);
        ValueBox.ToolTip = "允许区间为响应期限 ± 误差时间，含两个边界。清空数值恢复报文周期 × 2 的默认值。";
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(EnabledBox); row.Children.Add(ValueBox);
        var body = new StackPanel(); body.Children.Add(row); body.Children.Add(source); Content = body;
        void Toggle() { ValueBox.IsEnabled = EnabledBox.IsChecked == true; source.Visibility = ValueBox.IsEnabled ? Visibility.Visible : Visibility.Collapsed; Edited?.Invoke(this, EventArgs.Empty); }
        EnabledBox.Checked += (_, _) => Toggle(); EnabledBox.Unchecked += (_, _) => Toggle();
        ValueBox.TextChanged += (_, _) => { if (loading) return; automatic = string.IsNullOrWhiteSpace(ValueBox.Text); Edited?.Invoke(this, EventArgs.Empty); };
        ValueBox.LostFocus += (_, _) => { if (automatic) ShowDefault(); };
        Toggle();
    }

    internal void UpdateDefault(ProtocolSignalChoice? signal)
    {
        defaultMilliseconds = (signal?.Message.CycleTime?.Milliseconds ?? 100) * 2;
        source.Text = $"默认：{(signal?.Message.CycleTime is null ? "100 ms 默认周期" : "DBC 报文周期")} × 2 = {ProtocolTestUi.Numeric(defaultMilliseconds)} ms";
        if (automatic) ShowDefault();
    }

    private void ShowDefault()
    {
        loading = true; ValueBox.Text = ProtocolTestUi.Numeric(defaultMilliseconds); loading = false;
    }

    internal bool TryRead(out double? value, IDictionary<string, string>? recovery = null, string path = "")
    {
        value = null;
        if (automatic) return true;
        if (ProtocolTestUi.Number(ValueBox.Text, out var number) && double.IsFinite(number) && number >= 0)
        { value = number; return true; }
        if (recovery is not null) recovery[path] = ValueBox.Text;
        return EnabledBox.IsChecked != true || recovery is not null;
    }

    internal void RestoreRecovery(IReadOnlyDictionary<string, string> fields, string path)
    { if (fields.TryGetValue(path, out var text)) ValueBox.Text = text; }
}
