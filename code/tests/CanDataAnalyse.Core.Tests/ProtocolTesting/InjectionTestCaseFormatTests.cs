using System.Text;
using System.Text.Json.Nodes;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class InjectionTestCaseFormatTests
{
    [Test]
    public void NewFormatRoundTripsExactValuesAndStableStepReferences()
    {
        var step = new TestInjectionStep { ParameterId = 0x0101, Value = new() { PhysicalValue = 2.000m } };
        var definition = new TestCaseDefinition
        {
            FormatVersion = TestCaseDefinition.InjectionFormatVersion,
            InjectionSuite = new() { Tests = [new() { Name = "Undervoltage", Preparation = [
                new() { ParameterId = 0x0101, Value = new() { PhysicalValue = 3.600m } }],
                Steps = [step], Response = new() { TriggerStepId = step.Id } }] }
        };
        var bytes = TestCaseSerializer.Serialize(definition);
        var loaded = TestCaseSerializer.Deserialize(bytes);
        Assert.That(loaded.InjectionSuite!.Tests[0].Preparation[0].Value!.PhysicalValue, Is.EqualTo(3.600m));
        Assert.That(loaded.InjectionSuite.Tests[0].Response!.TriggerStepId, Is.EqualTo(step.Id));
        Assert.That(TestCaseSerializer.Serialize(loaded), Is.EqualTo(bytes));
        Assert.That(Encoding.UTF8.GetString(bytes), Does.Not.Contain("SubmissionTime"));
    }

    [Test]
    public void LegacyMigrationCopiesExactNumbersAndAssignsStableResponseIdsWithoutChangingAnchor()
    {
        var source = Fixture();
        var json = JsonNode.Parse(TestCaseSerializer.Serialize(source))!.AsObject();
        json["FormatVersion"] = 2;
        var test = json["InjectionSuite"]!["Tests"]![0]!.AsObject();
        var check = test["Responses"]![0]!.DeepClone().AsObject();
        check.Remove("Id");
        test.Remove("Responses");
        test["Response"] = check;
        var exact = "3.600000000000000000000000001";
        test["Steps"]![0]!["Value"]!["PhysicalValue"] = JsonNode.Parse(exact);
        var old = Encoding.UTF8.GetBytes(json.ToJsonString());
        Assert.Throws<InvalidDataException>(() => TestCaseSerializer.Deserialize(old));
        var converted = TestCaseSerializer.ConvertLegacyInjectionCase(old);
        Assert.That(TestCaseSerializer.ConvertLegacyInjectionCase(old), Is.EqualTo(converted));
        Assert.That(Encoding.UTF8.GetString(converted), Does.Contain(exact));
        var migrated = TestCaseSerializer.Deserialize(converted).InjectionSuite!.Tests.Single();
        Assert.That(migrated.Id, Is.EqualTo(source.InjectionSuite!.Tests.Single().Id));
        Assert.That(migrated.Responses.Single().TriggerStepId, Is.EqualTo(migrated.Steps.Single().Id));

        var newJson = JsonNode.Parse(converted)!.AsObject();
        newJson["InjectionSuite"]!["Tests"]![0]!["Response"] = check.DeepClone();
        Assert.Throws<InvalidDataException>(() => TestCaseSerializer.Deserialize(Encoding.UTF8.GetBytes(newJson.ToJsonString())));
    }

    [Test]
    public void LegacySerializationRemainsByteForByteUnchanged()
    {
        var source = new TestCaseDefinition { Id = Guid.Parse("11111111-1111-1111-1111-111111111111") };
        const string expected = """
            {
              "FormatVersion": 1,
              "Id": "11111111-1111-1111-1111-111111111111",
              "Name": "",
              "Description": "",
              "UserVersion": "1.0",
              "Dbc": null,
              "EvidenceBeforeMilliseconds": 0,
              "EvidenceAfterMilliseconds": 0,
              "Parameters": [],
              "Rules": []
            }
            """;
        Assert.That(Encoding.UTF8.GetString(TestCaseSerializer.Serialize(source)).Replace("\r\n", "\n"),
            Is.EqualTo(expected.Replace("\r\n", "\n")));
        Assert.That(TestCaseSerializer.Deserialize(TestCaseSerializer.Serialize(source)).InjectionSuite, Is.Null);
    }

    [TestCase(TestAssertionMode.ImmediateState)]
    [TestCase(TestAssertionMode.TimedResponse)]
    [TestCase(TestAssertionMode.ContinuousConstraint)]
    [TestCase(TestAssertionMode.ContinuousHold)]
    public void ExplicitUpgradePreservesObservationRulesWithoutAddingInjections(TestAssertionMode mode)
    {
        var source = new TestCaseDefinition { Rules = [new() { AssertionMode = mode,
            HoldMilliseconds = TestOperand.Numeric(20), ContinuousMilliseconds = TestOperand.Numeric(30),
            ResponseMilliseconds = TestOperand.Numeric(40) }] };
        var before = TestCaseSerializer.Serialize(source);
        var upgraded = TestCaseIdentity.UpgradeToInjectionFormat(source);
        Assert.Multiple(() =>
        {
            Assert.That(upgraded.FormatVersion, Is.EqualTo(TestCaseDefinition.InjectionFormatVersion));
            Assert.That(upgraded.InjectionSuite, Is.Null);
            Assert.That(upgraded.Rules.Single().Id, Is.EqualTo(source.Rules.Single().Id));
            Assert.That(TestCaseSerializer.Serialize(source), Is.EqualTo(before));
            Assert.That(TestCaseSerializer.Serialize(upgraded with { FormatVersion = 1 }), Is.EqualTo(before));
        });
    }

    [Test]
    public void IndependentCopyRemapsEveryIdentityAndTheResponseAnchor()
    {
        var source = Fixture();
        var copy = TestCaseIdentity.CopyAsIndependent(source);
        var old = source.InjectionSuite!.Tests.Single();
        var item = copy.InjectionSuite!.Tests.Single();
        Assert.Multiple(() =>
        {
            Assert.That(copy.Id, Is.Not.EqualTo(source.Id));
            Assert.That(item.Id, Is.Not.EqualTo(old.Id));
            Assert.That(item.Preparation[0].Id, Is.Not.EqualTo(old.Preparation[0].Id));
            Assert.That(item.Steps[0].Id, Is.Not.EqualTo(old.Steps[0].Id));
            Assert.That(item.Response!.TriggerStepId, Is.EqualTo(item.Steps[0].Id));
            Assert.That(item.Preparation[0].Value!.PhysicalValue, Is.EqualTo(3.6m));
        });
    }

    [Test]
    public void SnapshotOwnsInjectionCollectionsIncludingRawBytes()
    {
        byte[] raw = [1, 2, 3, 4];
        TestInjectionStep[] steps = [new() { ParameterId = 0x0301, Value = new() { RawBytes = raw } }];
        TestInjectionDefinition[] tests = [new() { Steps = steps }];
        var source = Fixture() with { InjectionSuite = new() { Tests = tests } };
        var frozen = TestCaseSnapshot.Detach(source);
        raw[0] = 99;
        steps[0] = new();
        tests[0] = new();
        Assert.That(frozen.InjectionSuite!.Tests[0].Steps[0].Value!.RawBytes, Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
        Assert.Throws<NotSupportedException>(() => ((IList<byte>)frozen.InjectionSuite.Tests[0].Steps[0].Value!.RawBytes!).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<TestInjectionDefinition>)frozen.InjectionSuite.Tests).Clear());
    }

    [TestCase("missing-step-id")]
    [TestCase("missing-operation")]
    [TestCase("missing-enabled")]
    [TestCase("null-steps")]
    [TestCase("unknown-field")]
    [TestCase("numeric-operation")]
    [TestCase("unknown-operation")]
    [TestCase("overflow-value")]
    [TestCase("legacy-injection")]
    public void MalformedV2FilesAreRejectedRatherThanDefaulted(string boundary)
    {
        var root = JsonNode.Parse(TestCaseSerializer.Serialize(Fixture()))!;
        var item = root["InjectionSuite"]!["Tests"]![0]!;
        var step = item["Steps"]![0]!;
        switch (boundary)
        {
            case "missing-step-id": step.AsObject().Remove("Id"); break;
            case "missing-operation": step.AsObject().Remove("Operation"); break;
            case "missing-enabled": item.AsObject().Remove("Enabled"); break;
            case "null-steps": item["Steps"] = null; break;
            case "unknown-field": step["RetryCount"] = 3; break;
            case "numeric-operation": step["Operation"] = 0; break;
            case "unknown-operation": step["Operation"] = "Restore"; break;
            case "overflow-value": step["Value"]!["PhysicalValue"] = 1e40; break;
            case "legacy-injection": root["FormatVersion"] = 1; break;
        }
        Assert.Throws<InvalidDataException>(() => { TestCaseSerializer.Deserialize(Encoding.UTF8.GetBytes(root.ToJsonString())); });
    }

    [Test]
    public void DuplicateNestedPropertyIsRejected()
    {
        var json = Encoding.UTF8.GetString(TestCaseSerializer.Serialize(Fixture()));
        json = json.Replace("\"Operation\": \"Set\"", "\"Operation\": \"Set\", \"Operation\": \"Cancel\"");
        Assert.Throws<InvalidDataException>(() => TestCaseSerializer.Deserialize(Encoding.UTF8.GetBytes(json)));
    }

    [TestCase("2.00000000000000000000000000001")]
    [TestCase("1e-50")]
    [TestCase("79228162514264337593543950335.1")]
    public void JsonInjectionNumbersCannotBeSilentlyRoundedBeforeProtocolValidation(string literal)
    {
        var json = JsonNode.Parse(TestCaseSerializer.Serialize(Fixture()))!;
        json["InjectionSuite"]!["Tests"]![0]!["Steps"]![0]!["Value"]!["PhysicalValue"] = JsonNode.Parse(literal);
        Assert.Throws<InvalidDataException>(() => TestCaseSerializer.Deserialize(Encoding.UTF8.GetBytes(json.ToJsonString())));
    }

    [TestCase("2e0")]
    [TestCase("2.0000000000000000000000000000000000")]
    [TestCase("2000e-3")]
    public void ExactEquivalentJsonDecimalsAreAccepted(string literal)
    {
        var json = JsonNode.Parse(TestCaseSerializer.Serialize(Fixture()))!;
        json["InjectionSuite"]!["Tests"]![0]!["Steps"]![0]!["Value"]!["PhysicalValue"] = JsonNode.Parse(literal);
        var loaded = TestCaseSerializer.Deserialize(Encoding.UTF8.GetBytes(json.ToJsonString()));
        Assert.That(loaded.InjectionSuite!.Tests[0].Steps[0].Value!.PhysicalValue, Is.EqualTo(2m));
    }

    [Test]
    public void LegacyNumberReadingRemainsCompatibleWithPriorDoubleBehavior()
    {
        var json = JsonNode.Parse(TestCaseSerializer.Serialize(new TestCaseDefinition()))!;
        json["EvidenceBeforeMilliseconds"] = JsonNode.Parse("1.00000000000000001");
        Assert.That(TestCaseSerializer.Deserialize(Encoding.UTF8.GetBytes(json.ToJsonString())).EvidenceBeforeMilliseconds, Is.EqualTo(1d));
    }

    [Test]
    public void ExistingExecutionCannotSilentlyIgnoreVersionTwoInjections()
    {
        var error = Assert.Throws<ProtocolTestConfigurationException>(() => new ProtocolTestExecution(Fixture(),
            new CanDatabase([]), new string('a', 64), (_, _) => ValueTask.CompletedTask));
        Assert.That(error!.Issues.Select(i => i.Code), Does.Contain("FORMAT_VERSION_UNSUPPORTED"));
    }

    [Test]
    public async Task SaveHistoryAndRecoveryRetainV2AndOriginalByteIdentity()
    {
        var directory = Path.Combine(Path.GetTempPath(), "m26-format-" + Guid.NewGuid().ToString("N"));
        try
        {
            var files = new TestCaseFileStore();
            var revisions = new TestCaseRevisionStore(Path.Combine(directory, "recovery"));
            var path = Path.Combine(directory, "suite.cantest.json");
            var source = Fixture();
            await revisions.SaveAsync(path, source);
            var saved = await files.LoadWithIdentityAsync(path);
            Assert.That(saved.Source.ContentHash, Is.EqualTo(TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(path))));
            await revisions.SaveAsync(path, source with { Name = "Edited" });
            var history = await revisions.GetHistoryAsync(path);
            Assert.That(TestCaseSerializer.Serialize(history.Single().Definition), Is.EqualTo(TestCaseSerializer.Serialize(source)));
            await revisions.WriteRecoveryAsync(source.Id, path, 2, source);
            var recovery = await revisions.GetRecoveryAsync();
            Assert.That(recovery.Failures, Is.Empty);
            Assert.That(recovery.Drafts.Single().Definition.InjectionSuite!.Tests.Single().Response!.TriggerStepId,
                Is.EqualTo(source.InjectionSuite!.Tests.Single().Steps[0].Id));
            var bomBytes = Encoding.UTF8.GetPreamble().Concat(TestCaseSerializer.Serialize(source)).ToArray();
            await File.WriteAllBytesAsync(path, bomBytes);
            var loaded = await files.LoadWithIdentityAsync(path);
            Assert.That(loaded.Source.ContentHash, Is.EqualTo(TestCaseSerializer.ContentHash(bomBytes)));
            Assert.That(loaded.Source.ContentHash, Is.Not.EqualTo(TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(loaded.Definition))));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    private static TestCaseDefinition Fixture()
    {
        var step = new TestInjectionStep { ParameterId = 0x0101, Value = new() { PhysicalValue = 2m } };
        return new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "Undervoltage suite", InjectionSuite = new() { Tests = [new()
        {
            Name = "Cell 1 undervoltage",
            Preparation = [new() { ParameterId = 0x0101, Value = new() { PhysicalValue = 3.6m } }],
            Steps = [step], Response = new() { TriggerStepId = step.Id }
        }] } };
    }
}
