using System.Threading;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class ProtocolOperandParameterRefreshTests
{
    [Test]
    public void UpdatingDurationChoicesPreservesUnfinishedTextAndDoesNotRaiseEdits() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        var editor = new ProtocolOperandEditor(TestOperand.Numeric(100), TestParameterType.Duration, null, []);
        editor.NumberBox.Text = "1e"; var edits = 0; editor.Edited += (_, _) => edits++;
        editor.UpdateParameterDeclarations([
            Parameter("等待", TestParameterType.Duration, "ms"), Parameter("普通数值", TestParameterType.Number, "ms"),
            Parameter("秒", TestParameterType.Duration, "s")]);
        Assert.That(editor.ParameterBox.Items.Cast<object>().Select(item => item.ToString()), Is.EqualTo(new[] { "等待" }));
        Assert.That(editor.NumberBox.Text, Is.EqualTo("1e")); Assert.That(editor.ModeBox.SelectedValue, Is.EqualTo("Fixed"));
        Assert.That(edits, Is.Zero);
        editor.ModeBox.SelectedValue = "Parameter"; editor.ParameterBox.SelectedValue = "等待";
        Assert.That(editor.TryRead(out var operand), Is.True); Assert.That(operand.Parameter, Is.EqualTo("等待"));
        return Task.CompletedTask;
    });

    [Test]
    public void AReferenceThatBecomesIncompatibleRemainsVisibleAndCanBeRepaired() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        var editor = new ProtocolOperandEditor(TestOperand.Reference("等待"), TestParameterType.Duration, null,
            [Parameter("等待", TestParameterType.Duration, "ms")]);
        var edits = 0; editor.Edited += (_, _) => edits++;
        editor.UpdateParameterDeclarations([Parameter("等待", TestParameterType.Number, "ms")]);
        Assert.That(editor.ParameterBox.SelectedValue, Is.EqualTo("等待"));
        Assert.That(editor.ParameterBox.SelectedItem.ToString(), Does.Contain(ProtocolTestUi.Text("Test.Unresolved")));
        editor.UpdateParameterDeclarations([Parameter("等待", TestParameterType.Duration, "ms")]);
        Assert.That(editor.ParameterBox.SelectedItem.ToString(), Is.EqualTo("等待")); Assert.That(edits, Is.Zero);
        return Task.CompletedTask;
    });

    [Test]
    public void NumericChoicesContinueToRespectTheTargetSignalUnitAfterUpdating() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        var signal = new CanSignalDefinition("Voltage", 0, 8, SignalByteOrder.Intel, false, 1, 0, 0, 255, "V", [], []);
        var message = new CanMessageDefinition(256, CanFrameFormat.Standard, "Status", 8, "BMS", [signal]);
        var choice = new ProtocolSignalChoice(new(256, CanFrameFormat.Standard, null, "Status", "Voltage", "V"), message, signal);
        var editor = new ProtocolConditionEditor(new() { Signal = choice.Reference }, [choice], []);
        editor.ValueEditor.NumberBox.Text = "未完成输入";
        editor.UpdateParameterDeclarations([Parameter("期望电压", TestParameterType.Number, "V"),
            Parameter("期望电流", TestParameterType.Number, "A"), Parameter("等待", TestParameterType.Duration, "ms")]);
        Assert.That(editor.ValueEditor.ParameterBox.Items.Cast<object>().Select(item => item.ToString()), Is.EqualTo(new[] { "期望电压" }));
        Assert.That(editor.ValueEditor.NumberBox.Text, Is.EqualTo("未完成输入"));
        return Task.CompletedTask;
    });

    private static TestParameterDefinition Parameter(string name, TestParameterType type, string unit) =>
        new() { Name = name, Type = type, Unit = unit, DefaultValue = TestOperand.Numeric(100) };
}
