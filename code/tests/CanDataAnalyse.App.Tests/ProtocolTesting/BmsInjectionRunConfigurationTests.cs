using System.IO;
using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Virtual;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class BmsInjectionRunConfigurationTests
{
    [Test]
    public void AllCellVoltagePreviewUsesOneCommandAndDisplaysProtocolMillivolts() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync();
        var definition = input.Model.Document.Definition; var item = definition.InjectionSuite!.Tests[0];
        item = item with { Steps = [item.Steps[0] with { ParameterId = BmsInjectionRequest.SetAllCellVoltagesCommandId }] };
        input.Model.Document.Edit(definition with { InjectionSuite = definition.InjectionSuite with { Tests = [item] } });
        var dialog = new BmsInjectionRunConfigurationWindow(input.Model);
        try
        {
            var voltage = dialog.OverridesControl.InjectionControl("Voltage");
            voltage.Enabled.IsChecked = true; voltage.Value.Text = "3.7";
            Assert.That(await dialog.PreviewAsync(), Is.True);
            Assert.That(dialog.PreviewRows, Has.Count.EqualTo(1));
            Assert.That(dialog.PreviewRows[0].Parameter, Is.EqualTo("全部单体电压（0xFFFE）"));
            Assert.That(dialog.PreviewRows[0].Value, Is.EqualTo("3700 mV"));
            Assert.That(dialog.PreviewRows[0].Payload, Is.EqualTo("FE FF 74 0E 00 00 00 XX"));
            Assert.That(input.Scenario.SendCallCount, Is.Zero);
        }
        finally { dialog.Close(); }
    });

    [Test]
    public void RunConfigurationOffersOptionalOverridesAndEncodingPreview() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync();
        var dialog = new BmsInjectionRunConfigurationWindow(input.Model);
        try
        {
            Assert.That(dialog.FindName("InjectionOverridePanel"), Is.InstanceOf<FrameworkElement>());
            Assert.That(dialog.FindName("InjectionPreviewTable"), Is.InstanceOf<FrameworkElement>());
            Assert.That(dialog.OutputBox.IsReadOnly, Is.True);
            Assert.That(dialog.OutputBox.Text, Is.EqualTo(Path.Combine(AppContext.BaseDirectory, "ProtocolTests", "Results")));
            Assert.That(input.Scenario.SendCallCount, Is.Zero);
            Assert.That(input.Composition.Workspace.RecordingSnapshot, Is.Null);
        }
        finally { dialog.Close(); }
    });

    [Test]
    public void PreviewAndRequestUseEffectiveValuesWithoutChangingDefaultsOrSending() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync();
        var definition = input.Model.Document.Definition;
        var before = TestCaseSerializer.Serialize(definition);
        var dialog = new BmsInjectionRunConfigurationWindow(input.Model);
        try
        {
            dialog.OutputBox.Text = Path.Combine(input.Root, "not-created");
            var voltage = dialog.OverridesControl.InjectionControl("Voltage");
            var gap = dialog.OverridesControl.BusinessControl("Gap");
            Assert.That(voltage.Enabled.IsChecked, Is.Not.True); Assert.That(voltage.Value.IsEnabled, Is.False);
            voltage.Enabled.IsChecked = gap.Enabled.IsChecked = true;
            voltage.Value.Text = "1.234"; gap.Value.NumberBox.Text = "200";
            Assert.That(await dialog.PreviewAsync(), Is.True);
            Assert.That(dialog.Request, Is.Null);
            Assert.That(dialog.PreviewRows, Has.Count.EqualTo(2));
            Assert.That(dialog.PreviewRows[0].Payload, Is.EqualTo("01 01 D2 04 00 00 00 XX"));
            Assert.That(dialog.PreviewRows[0].Value, Is.EqualTo("1234 mV"));
            Assert.That(dialog.PreviewRows[1].Payload, Is.EqualTo("01 02 85 FF FF FF 00 XX"));
            Assert.That(dialog.PreviewRows[1].Value, Does.Contain("-12.3"));
            Assert.That(dialog.PreviewRows.All(row => row.FrameId == "0x18FF7AE5"), Is.True);
            Assert.That(await dialog.ValidateAsync(), Is.True);
            var request = dialog.Request!;
            Assert.That(request.InjectionOverrides!["Voltage"], Is.EqualTo(1.234m));
            Assert.That(request.ParameterOverrides!["Gap"].Number, Is.EqualTo(200));
            voltage.Value.Text = "2.345";
            Assert.That(dialog.Request, Is.Null); Assert.That(dialog.PreviewRows, Is.Empty);
            Assert.That(request.InjectionOverrides["Voltage"], Is.EqualTo(1.234m));
            Assert.That(TestCaseSerializer.Serialize(definition), Is.EqualTo(before));
            Assert.That(Directory.Exists(dialog.OutputBox.Text), Is.False);
            Assert.That(input.Scenario.SendCallCount, Is.Zero);
            Assert.That(input.Composition.Workspace.RecordingSnapshot, Is.Null);
        }
        finally { dialog.Close(); }
    });

    [TestCase("2.0001")]
    [TestCase("2.00000000000000000000000000001")]
    [TestCase("6")]
    [TestCase("-1")]
    [TestCase("NaN")]
    [TestCase("1e-100")]
    [TestCase("79228162514264337593543950336")]
    public void CheckedInvalidInjectionOverrideBlocksPreviewAndStart(string value) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync();
        var dialog = new BmsInjectionRunConfigurationWindow(input.Model);
        try
        {
            var control = dialog.OverridesControl.InjectionControl("Voltage");
            control.Value.Text = value;
            Assert.That(await dialog.ValidateAsync(), Is.True, "Unchecked text cannot override the saved default.");
            control.Enabled.IsChecked = true;
            Assert.That(await dialog.PreviewAsync(), Is.False);
            Assert.That(await dialog.ValidateAsync(), Is.False);
            Assert.That(dialog.Request, Is.Null); Assert.That(dialog.PreviewRows, Is.Empty);
            Assert.That(input.Scenario.SendCallCount, Is.Zero);
        }
        finally { dialog.Close(); }
    });

    [TestCase("-1")]
    [TestCase("1000")]
    [TestCase("NaN")]
    public void InvalidTimingOverridesCannotStart(string value) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync();
        var dialog = new BmsInjectionRunConfigurationWindow(input.Model);
        try
        {
            var control = dialog.OverridesControl.BusinessControl("Gap");
            control.Enabled.IsChecked = true; control.Value.NumberBox.Text = value;
            Assert.That(await dialog.ValidateAsync(), Is.False); Assert.That(dialog.Request, Is.Null);
        }
        finally { dialog.Close(); }
    });

    [Test]
    public void ValidOverrideCannotConcealInvalidSavedDefault() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync();
        var definition = input.Model.Document.Definition;
        input.Model.Document.Edit(definition with { InjectionSuite = definition.InjectionSuite! with
            { Parameters = [definition.InjectionSuite.Parameters[0] with { DefaultValue = 2.0001m }] } });
        var dialog = new BmsInjectionRunConfigurationWindow(input.Model);
        try
        {
            var control = dialog.OverridesControl.InjectionControl("Voltage");
            control.Enabled.IsChecked = true; control.Value.Text = "2";
            Assert.That(await dialog.ValidateAsync(), Is.False); Assert.That(dialog.Request, Is.Null);
        }
        finally { dialog.Close(); }
    });

    [Test]
    public void RawCancelSelectionAndStoppedSourcePreviewUseTheFormalPlan() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync();
        var definition = input.Model.Document.Definition;
        var selected = new TestInjectionDefinition { Name = "Raw and cancel", Steps =
            [new() { ParameterId = 0x0301, Value = new() { RawBytes = new byte[] { 1, 0, 0, 0 } } },
                new() { ParameterId = 0x0201, Operation = TestInjectionOperation.Cancel }] };
        selected = selected with { Response = new() { TriggerStepId = selected.Steps[0].Id,
            Target = definition.InjectionSuite!.Tests[0].Response!.Target, ResponseMilliseconds = TestOperand.Numeric(100) } };
        input.Model.Document.Edit(definition with { InjectionSuite = definition.InjectionSuite! with
            { Tests = definition.InjectionSuite.Tests.Append(selected).ToArray() } });
        var dialog = new BmsInjectionRunConfigurationWindow(input.Model, [selected.Id]);
        try
        {
            await input.Composition.Workspace.StopChannelAsync(0);
            Assert.That(await dialog.PreviewAsync(), Is.True, "Compilation is pure even after the source stops.");
            Assert.That(dialog.PreviewRows.Select(row => row.Test).Distinct(), Is.EqualTo(new[] { selected.Name }));
            Assert.That(dialog.PreviewRows[0].Payload, Is.EqualTo("01 03 01 00 00 00 00 XX"));
            Assert.That(dialog.PreviewRows[0].Value, Is.EqualTo("1"));
            Assert.That(dialog.PreviewRows[1].Payload, Is.EqualTo("01 02 00 00 00 00 01 XX"));
            Assert.That(await dialog.ValidateAsync(), Is.False); Assert.That(dialog.Request, Is.Null);
        }
        finally { dialog.Close(); }
    });

    [Test]
    public void IncompleteSessionExplainsTheCauseAndBlocksStartWithoutSending() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync();
        var dialog = new BmsInjectionRunConfigurationWindow(input.Model);
        try
        {
            var session = input.Composition.Workspace.ActiveSession!;
            session.ReportTimeContinuityLost();
            Assert.That(await dialog.ValidateAsync(), Is.False);
            Assert.That(dialog.Request, Is.Null);
            var start = (Button)typeof(BmsInjectionRunConfigurationWindow)
                .GetField("start", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(dialog)!;
            Assert.That(start.IsEnabled, Is.False, "An incomplete session must keep confirmation disabled.");
            Assert.That(((TextBlock)dialog.FindName("InjectionRunError")).Text,
                Does.Contain("系统休眠或恢复").And.Contain("重新连接"));
            Assert.That(await dialog.PreviewAsync(), Is.True, "Offline preview does not require a healthy session.");
            Assert.That(start.IsEnabled, Is.False, "Preview must not re-enable confirmation for an incomplete session.");
            Assert.That(session.GetSnapshot().Integrity, Is.EqualTo(CanSessionIntegrity.TimeContinuityLost));
            Assert.That(input.Scenario.SendCallCount, Is.Zero);
            Assert.That(input.Composition.Workspace.RecordingSnapshot, Is.Null);
        }
        finally { dialog.Close(); }
    });

    [Test]
    public void ClosingPendingValidationDoesNotPublishARequest() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync();
        var dialog = new BmsInjectionRunConfigurationWindow(input.Model);
        var pending = dialog.ValidateAsync(); dialog.Close();
        Assert.That(await pending, Is.False); Assert.That(dialog.Request, Is.Null);
        Assert.That(input.Scenario.SendCallCount, Is.Zero);
    });

    [TestCase(false)]
    [TestCase(true)]
    public void LosingTheSourceDuringValidationCannotPublishARequest(bool disconnect) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync();
        var dialog = new BmsInjectionRunConfigurationWindow(input.Model);
        try
        {
            var pending = dialog.ValidateAsync();
            var stopping = disconnect ? input.Composition.Workspace.DisconnectAsync() : input.Composition.Workspace.StopChannelAsync(0);
            Assert.That(await pending, Is.False);
            await stopping;
            Assert.That(dialog.Request, Is.Null);
            Assert.That(input.Scenario.SendCallCount, Is.Zero);
        }
        finally { dialog.Close(); }
    });

    [Test]
    public void NumericAndDbcEnumBusinessOverridesRetainTheirTypes() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync();
        var dbc = Path.Combine(input.Root, "enum.dbc");
        await File.WriteAllTextAsync(dbc, "BO_ 256 Status: 1 ECU\n SG_ Fault : 0|8@1+ (1,0) [0|255] \"\" ECU\nVAL_ 256 Fault 0 \"Off\" 1 \"On\";\n");
        Assert.That(await input.Model.LoadDbcAsync(dbc, true), Is.True);
        var original = input.Model.Document.Definition;
        var signal = original.InjectionSuite!.Tests[0].Response!.Target.Signal;
        input.Model.Document.Edit(original with { Parameters = original.Parameters.Concat(new TestParameterDefinition[]
            { new() { Name = "ExpectedFault", Type = TestParameterType.DbcEnum, EnumSignal = signal, DefaultValue = TestOperand.Enum(0, "Off") },
                new() { Name = "Threshold", Type = TestParameterType.Number, Unit = "V", DefaultValue = TestOperand.Numeric(60), Minimum = 0, Maximum = 100 } }).ToArray(),
            InjectionSuite = original.InjectionSuite with { Tests = original.InjectionSuite.Tests.Select(test => test with
                { Response = test.Response! with { Target = test.Response.Target with { Value = TestOperand.Reference("ExpectedFault") } } }).ToArray() } });
        var dialog = new BmsInjectionRunConfigurationWindow(input.Model);
        try
        {
            var fault = dialog.OverridesControl.BusinessControl("ExpectedFault");
            var threshold = dialog.OverridesControl.BusinessControl("Threshold");
            fault.Enabled.IsChecked = threshold.Enabled.IsChecked = true;
            fault.Value.EnumBox.SelectedIndex = 1; threshold.Value.NumberBox.Text = "62.5";
            Assert.That(await dialog.ValidateAsync(), Is.True);
            Assert.That(dialog.Request!.ParameterOverrides!["ExpectedFault"].Enumeration!.RawValue, Is.EqualTo(1));
            Assert.That(dialog.Request.ParameterOverrides["Threshold"].Number, Is.EqualTo(62.5));
            Assert.That(input.Model.Document.Definition.Parameters.Single(p => p.Name == "ExpectedFault").DefaultValue.Enumeration!.RawValue, Is.Zero);
        }
        finally { dialog.Close(); }
    });

    [TestCase(false)]
    [TestCase(true)]
    public void PreviewedOverridesReachRealSoftwareRuntimeAndSavedSnapshot(bool millivolts) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync();
        var scale = millivolts ? 1000m : 1m;
        if (millivolts)
        {
            var definition = input.Model.Document.Definition;
            input.Model.Document.Edit(definition with { InjectionSuite = definition.InjectionSuite! with
            { Parameters = [definition.InjectionSuite.Parameters[0] with { Unit = "mV", DefaultValue = 2000m, Minimum = 0m, Maximum = 5000m }] } });
        }
        await input.Model.Document.SaveAsync(Path.Combine(input.Root, "source.cantest.json"));
        input.Scenario.SendSubmitted = (send, _) =>
        {
            var reply = send.Frame.Data.ToArray(); reply[6] = 0;
            input.Scenario.EnqueueReceiveBatch(0,
                [CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [1]).WithDeviceTimestamp(0),
                    CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, reply).WithDeviceTimestamp(0)]);
        };
        var dialog = new BmsInjectionRunConfigurationWindow(input.Model);
        try
        {
            dialog.OutputBox.Text = Path.Combine(input.Root, "results");
            var voltage = dialog.OverridesControl.InjectionControl("Voltage");
            var gap = dialog.OverridesControl.BusinessControl("Gap");
            voltage.Enabled.IsChecked = gap.Enabled.IsChecked = true;
            voltage.Value.Text = (1.234m * scale).ToString(); gap.Value.NumberBox.Text = "0";
            Assert.That(await dialog.PreviewAsync(), Is.True);
            Assert.That(await dialog.PreviewAsync(), Is.True);
            Assert.That(dialog.PreviewRows[0].Value, Is.EqualTo("1234 mV"));
            Assert.That(await dialog.ValidateAsync(), Is.True);
            var request = dialog.Request!;
            var saved = await input.Model.RunInjectionAsync(request with
                { RecordingOptions = new(Path.Combine(request.ResultDirectory, "evidence.asc"), MinimumFreeBytes: 0) }).WaitAsync(TimeSpan.FromSeconds(8));
            Assert.That(saved.IsFinalized, Is.True);
            Assert.That(saved.Execution.End, Is.EqualTo(BmsInjectionSuiteEnd.Completed));
            var steps = saved.Execution.Tests.Single().Steps;
            Assert.That(steps.Select(step => step.Execution.Request!.Sequence), Is.EqualTo(new byte[] { 0, 1 }),
                "Pure preview must not reserve or consume runtime request sequences.");
            Assert.That(steps[0].Execution.Request!.RawValue, Is.EqualTo(1234));
            var effective = await new TestCaseFileStore().LoadAsync(Path.Combine(request.ResultDirectory, "case.snapshot.json"));
            Assert.That(effective.InjectionSuite!.Parameters[0].DefaultValue, Is.EqualTo(1.234m * scale));
            Assert.That(effective.Parameters[0].DefaultValue.Number, Is.Zero);
            Assert.That(input.Model.Document.Definition.InjectionSuite!.Parameters[0].DefaultValue, Is.EqualTo(2m * scale));
            Assert.That(input.Model.Document.Definition.Parameters[0].DefaultValue.Number, Is.EqualTo(25));
            await input.Model.OpenInjectionResultsAsync(request.ResultDirectory);
            Assert.That(input.Model.OpenedInjectionDefinition!.InjectionSuite!.Parameters[0].DefaultValue, Is.EqualTo(1.234m * scale));
        }
        finally { dialog.Close(); }
    });

    [TestCase(false, 820, 620)]
    [TestCase(false, 620, 460)]
    [TestCase(true, 620, 460)]
    public void ConfigurationAndPreviewRenderAtSupportedSizes(bool english, int width, int height) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await Input.CreateAsync();
        ProtocolTestWindowTests.LoadStylesAndLanguage(english);
        var dialog = new BmsInjectionRunConfigurationWindow(input.Model);
        var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m26-parameters"); Directory.CreateDirectory(output);
        try
        {
            var suffix = (english ? "en-" : "zh-") + width;
            ProtocolTestWindowTests.Render(dialog, width, height, Path.Combine(output, "run-overrides-" + suffix + ".png"));
            Assert.That(dialog.OverridesControl.ActualWidth, Is.GreaterThan(450));
            var voltage = dialog.OverridesControl.InjectionControl("Voltage");
            var checkPoint = voltage.Enabled.TranslatePoint(new Point(), dialog.OverridesControl);
            var valuePoint = voltage.Value.TranslatePoint(new Point(), dialog.OverridesControl);
            Assert.That(checkPoint.X, Is.GreaterThan(dialog.OverridesControl.ActualWidth / 2));
            Assert.That(valuePoint.X, Is.GreaterThan(checkPoint.X));
            Assert.That(valuePoint.X + voltage.Value.ActualWidth, Is.LessThanOrEqualTo(dialog.OverridesControl.ActualWidth));
            Assert.That(await dialog.PreviewAsync(), Is.True);
            var tabs = ((DockPanel)dialog.Content).Children.OfType<TabControl>().Single(); tabs.SelectedIndex = 1;
            ProtocolTestWindowTests.Render(dialog, width, height, Path.Combine(output, "encoding-" + suffix + ".png"));
            Assert.That(dialog.PreviewTable.ActualHeight, Is.GreaterThan(140));
            Assert.That(dialog.PreviewTable.Columns.Take(2).Cast<DataGridTextColumn>()
                .Select(column => ((System.Windows.Data.Binding)column.Binding).Path.Path),
                Is.EqualTo(new[] { nameof(BmsInjectionEncodingPreview.FrameId), nameof(BmsInjectionEncodingPreview.Payload) }));
            Assert.That(dialog.PreviewTable.Columns.Select(c => c.Header?.ToString()).Any(t => t!.Contains("[Missing:")), Is.False);
        }
        finally { dialog.Close(); ProtocolTestWindowTests.LoadStylesAndLanguage(false); }
    });

    private sealed class Input : IAsyncDisposable
    {
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "m26-run-options-" + Guid.NewGuid().ToString("N"));
        internal OnlineCanCompositionRoot Composition { get; private set; } = null!;
        internal VirtualDeviceScenario Scenario { get; private set; } = null!;
        internal ProtocolTestWorkspaceModel Model { get; private set; } = null!;

        internal static async Task<Input> CreateAsync()
        {
            ProtocolTestWindowTests.LoadStylesAndLanguage(false);
            var input = new Input(); Directory.CreateDirectory(input.Root);
            var dbc = Path.Combine(input.Root, "input.dbc");
            await File.WriteAllTextAsync(dbc, "BO_ 256 Status: 1 ECU\n SG_ Fault : 0|8@1+ (1,0) [0|255] \"\" ECU\n");
            var capabilities = new CanDeviceCapabilities(2, CanProtocolCapabilities.ClassicCan,
                new HashSet<CanChannelMode> { CanChannelMode.Normal }, CanBitrateCapabilities.Fixed([500_000]),
                CanDeviceTimestampCapability.CreateCounter(true, true, 1, 1000, 32,
                    CanDeviceTimestampScope.Device, CanDeviceTimestampResetBehavior.DeviceOpen));
            input.Scenario = new("run-options", capabilities);
            input.Composition = OnlineCanCompositionRoot.Create([new VirtualCanDeviceProvider(input.Scenario)], clock: input.Scenario.Clock);
            var workspace = input.Composition.Workspace;
            Assert.That((await workspace.ConnectAsync((await workspace.EnumerateAsync()).Single())).Succeeded, Is.True);
            Assert.That((await workspace.ConfigureAndStartChannelAsync(new(0, CanProtocolType.ClassicCan,
                500_000, null, CanChannelMode.Normal))).Succeeded, Is.True);
            input.Model = new(onlineWorkspace: workspace);
            var step = new TestInjectionStep { ParameterId = 0x0101, Value = new() { Parameter = "Voltage" } };
            input.Model.Document.New(new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "Named injection values",
                Parameters = [new() { Name = "Gap", Type = TestParameterType.Duration, Unit = "ms", DefaultValue = TestOperand.Numeric(25), Minimum = 0, Maximum = 500 }],
                InjectionSuite = new() { Parameters = [new() { Name = "Voltage", Unit = "V", DefaultValue = 2m, Minimum = 0m, Maximum = 5m }],
                    Tests = [new() { Name = "Cell undervoltage", Steps = [step,
                        new() { ParameterId = 0x0201, Value = new() { PhysicalValue = -12.3m }, DelayAfterPreviousMilliseconds = TestOperand.Reference("Gap") }],
                        Response = new() { TriggerStepId = step.Id, ResponseMilliseconds = TestOperand.Numeric(100), Target = new()
                            { Signal = new(256, CanFrameFormat.Standard, null, "Status", "Fault", ""), Value = TestOperand.Numeric(1) } } }] } });
            Assert.That(await input.Model.LoadDbcAsync(dbc), Is.True);
            var preflight = BmsInjectionSuitePreflight.Prepare(input.Model.Document.Definition, input.Model.Database!, input.Model.DbcHash!);
            Assert.That(preflight.Issues, Is.Empty, string.Join("; ", preflight.Issues.Select(i => i.Code + ":" + i.FieldPath)));
            return input;
        }

        public async ValueTask DisposeAsync()
        {
            await Model.DisposeAsync(); await Composition.DisposeAsync(); Directory.Delete(Root, true);
        }
    }
}
