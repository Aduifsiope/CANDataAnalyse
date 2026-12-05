using System.IO;
using System.Text.Json;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Virtual;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

public sealed class BmsInjectionRunResourcesTests
{
    private string root = null!;
    private string dbcPath = null!;
    private OnlineCanCompositionRoot composition = null!;
    private VirtualDeviceScenario scenario = null!;
    private BmsInjectionRunRequest request = null!;
    private OnlineCanWorkspaceService Workspace => composition.Workspace;

    [SetUp]
    public async Task SetUp()
    {
        root = Path.Combine(Path.GetTempPath(), "m26-resources-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        dbcPath = Path.Combine(root, "input.dbc");
        await File.WriteAllTextAsync(dbcPath,
            "BO_ 256 Status: 1 ECU\n SG_ Fault : 0|8@1+ (1,0) [0|255] \"\" ECU\n");
        var hash = TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbcPath));
        var capabilities = new CanDeviceCapabilities(2, CanProtocolCapabilities.ClassicCan,
            new HashSet<CanChannelMode> { CanChannelMode.Normal }, CanBitrateCapabilities.Fixed([500_000]),
            CanDeviceTimestampCapability.CreateCounter(true, true, 1, 1000, 32,
                CanDeviceTimestampScope.Device, CanDeviceTimestampResetBehavior.DeviceOpen));
        scenario = new("m26-resources", capabilities);
        composition = OnlineCanCompositionRoot.Create([new VirtualCanDeviceProvider(scenario)], clock: scenario.Clock);
        Assert.That((await Workspace.ConnectAsync((await Workspace.EnumerateAsync()).Single())).Succeeded, Is.True);
        Assert.That((await Workspace.ConfigureAndStartChannelAsync(new(0, CanProtocolType.ClassicCan,
            500_000, null, CanChannelMode.Normal))).Succeeded, Is.True);
        var step = new TestInjectionStep { ParameterId = 0x0101, Value = new() { PhysicalValue = 2m } };
        var definition = new TestCaseDefinition { FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "Resource contract", Dbc = new("input.dbc", hash),
            InjectionSuite = new() { Tests = [new() { Name = "Undervoltage", Steps = [step], Response = new()
            { TriggerStepId = step.Id, Target = new() { Signal = new(256, CanFrameFormat.Standard, null, "Status", "Fault", ""),
                Value = TestOperand.Numeric(1) }, ResponseMilliseconds = TestOperand.Numeric(100) } }] } };
        request = new(definition, dbcPath, Path.Combine(root, "result"), Workspace.ActiveSession!.SessionId, 0)
        { RecordingOptions = new(Path.Combine(root, "evidence.asc"), MinimumFreeBytes: 0) };
    }

    [TearDown]
    public async Task TearDown()
    {
        await composition.DisposeAsync();
        Directory.Delete(root, true);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task PreparationSecuresFilesAndRecordingWithoutSendingAndRespectsManualOwnership(bool manual)
    {
        if (manual) Assert.That((await Workspace.StartRecordingAsync(new(Path.Combine(root, "manual.asc"), MinimumFreeBytes: 0))).Succeeded, Is.True);
        var resources = await BmsInjectionRunResources.PrepareAsync(Workspace, request);
        try
        {
            Assert.That(resources.HealthError(), Is.Null);
            Assert.That(resources.RecordingLease.OwnsRecording, Is.EqualTo(!manual));
            Assert.That(Workspace.RecordingSnapshot!.OwnerTestRunId, Is.EqualTo(manual ? null : resources.RunId));
            Assert.That(TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(Path.Combine(resources.DirectoryPath, "dbc.snapshot.dbc"))),
                Is.EqualTo(resources.Plan.DbcHash));
            Assert.That(File.Exists(Path.Combine(resources.DirectoryPath, "case.snapshot.json")), Is.True);
            Assert.That(File.Exists(Path.Combine(resources.DirectoryPath, "injection-items.jsonl")), Is.True);
            Assert.Throws<IOException>(() => File.Open(dbcPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite).Dispose());
            Assert.That(scenario.SendCallCount, Is.Zero);
        }
        finally { await resources.DisposeAsync(); }
        Assert.That(Workspace.RecordingSnapshot!.IsRecording, Is.EqualTo(manual));
        Assert.That(Workspace.ActiveSession!.GetSnapshot().Channels[0].State, Is.EqualTo(CanChannelState.Running));
        using var writable = File.Open(dbcPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
    }

    [Test]
    public async Task ChangedSourceIsRejectedBeforeCreatingResultsOrRecording()
    {
        var path = Path.Combine(root, "source.cantest.json");
        await File.WriteAllBytesAsync(path, TestCaseSerializer.Serialize(request.Definition));
        var source = new ProtocolCaseSource(path, TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(path)));
        await File.AppendAllTextAsync(path, " ");
        var error = Assert.ThrowsAsync<InvalidDataException>(async () => await BmsInjectionRunResources.PrepareAsync(Workspace, request with { SourceCase = source }));
        Assert.That(error!.Message, Is.EqualTo("TEST_SOURCE_CASE_CHANGED"));
        Assert.That(Directory.Exists(request.ResultDirectory), Is.False);
        Assert.That(Workspace.RecordingSnapshot, Is.Null);
        Assert.That(scenario.SendCallCount, Is.Zero);
    }

    [Test]
    public async Task RawSourceHashIsDistinctFromExecutionSnapshotAndOriginalFileIsRetained()
    {
        var path = Path.Combine(root, "source.cantest.json");
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(TestCaseSerializer.Serialize(request.Definition)).Concat(new byte[] { 32 }).ToArray();
        await File.WriteAllBytesAsync(path, bytes);
        var source = new ProtocolCaseSource(path, TestCaseSerializer.ContentHash(bytes));
        await using var resources = await BmsInjectionRunResources.PrepareAsync(Workspace, request with { SourceCase = source });
        Assert.That(await File.ReadAllBytesAsync(Path.Combine(resources.DirectoryPath, "case.source.json")), Is.EqualTo(bytes));
        using var metadata = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(resources.DirectoryPath, "injection-run.json")));
        Assert.That(metadata.RootElement.GetProperty("SourceCase").GetProperty("ContentHash").GetString(), Is.EqualTo(source.ContentHash));
        Assert.That(metadata.RootElement.GetProperty("ExecutionSnapshotHash").GetString(), Is.EqualTo(resources.Plan.ExecutionSnapshotHash));
        Assert.That(source.ContentHash, Is.Not.EqualTo(resources.Plan.ExecutionSnapshotHash));
        Assert.Throws<IOException>(() => File.Open(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite).Dispose());
    }

    [Test]
    public async Task AnInvalidLaterStepRejectsTheEntireSuiteBeforeRecording()
    {
        var item = request.Definition.InjectionSuite!.Tests[0];
        var invalid = item with { Id = Guid.NewGuid(), Steps = [new() { ParameterId = 0xFFFF, Value = new() { PhysicalValue = 2m } }] };
        var definition = request.Definition with { InjectionSuite = request.Definition.InjectionSuite with { Tests = [item, invalid] } };
        Assert.ThrowsAsync<InvalidDataException>(async () => await BmsInjectionRunResources.PrepareAsync(Workspace, request with { Definition = definition }));
        Assert.That(Workspace.RecordingSnapshot, Is.Null);
        Assert.That(Directory.Exists(request.ResultDirectory), Is.False);
        Assert.That(scenario.SendCallCount, Is.Zero);
    }

    [Test]
    public async Task ResultCreationFailureReleasesFileLocksAndDoesNotAcquireRecording()
    {
        Assert.ThrowsAsync<IOException>(async () => await BmsInjectionRunResources.PrepareAsync(Workspace, request, files: new FailedFiles()));
        Assert.That(Workspace.RecordingSnapshot, Is.Null);
        Assert.That(scenario.SendCallCount, Is.Zero);
        using var writable = File.Open(dbcPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        Assert.That(File.Exists(Path.Combine(request.ResultDirectory, "injection-writer.lock")), Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task CancelAfterAcquiringRecordingReleasesOnlyTheOwnedRecording(bool manual)
    {
        if (manual) Assert.That((await Workspace.StartRecordingAsync(new(Path.Combine(root, "manual.asc"), MinimumFreeBytes: 0))).Succeeded, Is.True);
        using var stop = new CancellationTokenSource();
        void Changed(object? sender, EventArgs args) { if (Workspace.RecordingSnapshot?.IsRecording == true) stop.Cancel(); }
        Workspace.StateChanged += Changed;
        try { Assert.CatchAsync<OperationCanceledException>(async () => await BmsInjectionRunResources.PrepareAsync(Workspace, request, stop.Token)); }
        finally { Workspace.StateChanged -= Changed; }
        Assert.That(Workspace.RecordingSnapshot!.IsRecording, Is.EqualTo(manual));
        Assert.That(scenario.SendCallCount, Is.Zero);
        using var writable = File.Open(dbcPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
    }

    [Test]
    public async Task ExistingResultsAreNotOverwritten()
    {
        Directory.CreateDirectory(request.ResultDirectory);
        var path = Path.Combine(request.ResultDirectory, "existing.txt");
        await File.WriteAllTextAsync(path, "preserve");
        Assert.ThrowsAsync<IOException>(async () => await BmsInjectionRunResources.PrepareAsync(Workspace, request));
        Assert.That(await File.ReadAllTextAsync(path), Is.EqualTo("preserve"));
        Assert.That(Workspace.RecordingSnapshot, Is.Null);
    }

    [Test]
    public async Task RecordingLossIsLatchedEvenAfterAnotherRecordingStarts()
    {
        var resources = await BmsInjectionRunResources.PrepareAsync(Workspace, request);
        await Workspace.ReleaseTestRecordingAsync(resources.RecordingLease);
        Assert.That(resources.HealthError(), Is.EqualTo("INJECTION_RECORDING_UNAVAILABLE"));
        Assert.That((await Workspace.StartRecordingAsync(new(Path.Combine(root, "replacement.asc"), MinimumFreeBytes: 0))).Succeeded, Is.True);
        Assert.That(resources.HealthError(), Is.EqualTo("INJECTION_RECORDING_UNAVAILABLE"));
        Assert.ThrowsAsync<IOException>(async () => await resources.DisposeAsync());
        Assert.That(Workspace.RecordingSnapshot!.IsRecording, Is.True, "Cleanup cannot stop the replacement recording.");
        using var writable = File.Open(dbcPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
    }

    [Test]
    public async Task AnotherTestsRecordingIsNeitherAdoptedNorStopped()
    {
        var owner = Guid.NewGuid();
        var acquisition = await Workspace.AcquireTestRecordingAsync(owner, new(Path.Combine(root, "other.asc"), MinimumFreeBytes: 0));
        Assert.That(acquisition.Succeeded, Is.True);
        Assert.ThrowsAsync<IOException>(async () => await BmsInjectionRunResources.PrepareAsync(Workspace, request));
        Assert.That(Workspace.RecordingSnapshot!.OwnerTestRunId, Is.EqualTo(owner));
        Assert.That(Workspace.RecordingSnapshot.IsRecording, Is.True);
        Assert.That(scenario.SendCallCount, Is.Zero);
        using var writable = File.Open(dbcPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task MetadataWriteFailureAfterAcquisitionUnwindsOnlyOwnedResources(bool manual)
    {
        if (manual) Assert.That((await Workspace.StartRecordingAsync(new(Path.Combine(root, "manual.asc"), MinimumFreeBytes: 0))).Succeeded, Is.True);
        Assert.ThrowsAsync<IOException>(async () => await BmsInjectionRunResources.PrepareAsync(Workspace, request, files: new FailMetadataFiles()));
        Assert.That(Workspace.RecordingSnapshot!.IsRecording, Is.EqualTo(manual));
        Assert.That(File.Exists(Path.Combine(request.ResultDirectory, "injection-writer.lock")), Is.False);
        Assert.That(scenario.SendCallCount, Is.Zero);
        using var writable = File.Open(dbcPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
    }

    [Test]
    public async Task AValidButDifferentSourceCannotBeAttachedToThisExecution()
    {
        var path = Path.Combine(root, "unrelated.cantest.json");
        var bytes = TestCaseSerializer.Serialize(request.Definition with { Id = Guid.NewGuid(), Name = "Different saved case" });
        await File.WriteAllBytesAsync(path, bytes);
        var source = new ProtocolCaseSource(path, TestCaseSerializer.ContentHash(bytes));
        var error = Assert.ThrowsAsync<InvalidDataException>(async () => await BmsInjectionRunResources.PrepareAsync(Workspace, request with { SourceCase = source }));
        Assert.That(error!.Message, Is.EqualTo("INJECTION_SOURCE_IDENTITY_MISMATCH"));
        Assert.That(Workspace.RecordingSnapshot, Is.Null);
        Assert.That(Directory.Exists(request.ResultDirectory), Is.False);
        using var writable = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
    }

    [Test]
    public async Task DbcHashChangesRejectTheSuiteAndReleaseTheDbcLock()
    {
        await File.AppendAllTextAsync(dbcPath, "\n");
        Assert.ThrowsAsync<InvalidDataException>(async () => await BmsInjectionRunResources.PrepareAsync(Workspace, request));
        Assert.That(Directory.Exists(request.ResultDirectory), Is.False);
        Assert.That(Workspace.RecordingSnapshot, Is.Null);
        using var writable = File.Open(dbcPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task AStaleSessionOrStoppedChannelIsRejectedBeforeFileCreation(bool stopped)
    {
        if (stopped) await Workspace.StopChannelAsync(0);
        var input = stopped ? request : request with { SessionId = Guid.NewGuid() };
        Assert.ThrowsAsync<InvalidDataException>(async () => await BmsInjectionRunResources.PrepareAsync(Workspace, input));
        Assert.That(Directory.Exists(request.ResultDirectory), Is.False);
        Assert.That(Workspace.RecordingSnapshot, Is.Null);
        Assert.That(scenario.SendCallCount, Is.Zero);
    }

    [Test]
    public async Task RepeatedDisposalCompletesOnceAndDoesNotMakeResourcesHealthyAgain()
    {
        var resources = await BmsInjectionRunResources.PrepareAsync(Workspace, request);
        var first = resources.DisposeAsync().AsTask();
        var second = resources.DisposeAsync().AsTask();
        await Task.WhenAll(first, second);
        Assert.That(resources.HealthError(), Is.EqualTo("INJECTION_RESOURCES_CLOSED"));
        await resources.DisposeAsync();
        Assert.That(Workspace.RecordingSnapshot!.IsRecording, Is.False);
    }

    [Test]
    public async Task RecordingReleaseSuccessCannotHideAnIncompleteRecording()
    {
        var resources = await BmsInjectionRunResources.PrepareAsync(Workspace, request);
        scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [1])
            .WithDeviceTimestamp(10)], knownDeviceDrops: 1);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (Workspace.RecordingSnapshot is not { IsComplete: false })
            await Task.Delay(1, timeout.Token);
        Assert.That(Workspace.RecordingSnapshot!.IsRecording, Is.True,
            "An integrity alert must be latched without abandoning valid queued evidence.");
        Assert.ThrowsAsync<IOException>(async () => await resources.DisposeAsync());
        Assert.That(Workspace.RecordingSnapshot!.IsRecording, Is.False);
        Assert.That(File.Exists(Path.Combine(request.ResultDirectory, "injection-writer.lock")), Is.False);
        using var writable = File.Open(dbcPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
    }

    [Test]
    public async Task UnsavedEditsPreserveTheLoadedSourceButExecuteTheEditedSnapshot()
    {
        var path = Path.Combine(root, "editable.cantest.json");
        var bytes = TestCaseSerializer.Serialize(request.Definition);
        await File.WriteAllBytesAsync(path, bytes);
        var document = new ProtocolTestDocument();
        await document.LoadAsync(path);
        document.Edit(document.Definition with { Name = "Unsaved edited case" });
        Assert.That(document.IsDirty, Is.True);
        await using var resources = await BmsInjectionRunResources.PrepareAsync(Workspace,
            request with { Definition = document.Definition, SourceCase = document.SourceCase });
        Assert.That(resources.Plan.OriginalDefinition.Name, Is.EqualTo("Unsaved edited case"));
        Assert.That(await File.ReadAllBytesAsync(Path.Combine(resources.DirectoryPath, "case.source.json")), Is.EqualTo(bytes));
        Assert.That(TestCaseSerializer.Deserialize(await File.ReadAllBytesAsync(Path.Combine(resources.DirectoryPath, "case.snapshot.json"))).Name,
            Is.EqualTo("Unsaved edited case"));
    }

    private sealed class FailMetadataFiles : IProtocolResultFileFactory
    {
        public Stream CreateNew(string path) => Path.GetFileName(path) == "injection-run.json"
            ? throw new IOException("metadata unavailable")
            : new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
    }

    private sealed class FailedFiles : IProtocolResultFileFactory
    { public Stream CreateNew(string path) => throw new IOException("disk unavailable"); }
}
