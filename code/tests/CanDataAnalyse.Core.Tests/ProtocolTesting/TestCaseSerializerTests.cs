using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

public sealed class TestCaseSerializerTests
{
    [Test]
    public void RoundTripsCompleteRuleAndRetainsUserAndDbcText()
    {
        var (definition, _) = TestCaseValidatorTests.Fixture();
        definition = definition with { Name = "电池测试", Rules = [definition.Rules[0] with
        {
            AssertionMode = TestAssertionMode.TimedResponse, HoldMilliseconds = TestOperand.Numeric(10),
            ResponseMilliseconds = TestOperand.Reference("Delay"), ResponseSatisfaction = TestResponseSatisfaction.EnterExpectedValue,
            RetriggerPolicy = TestRetriggerPolicy.Restart, Preconditions = [definition.Rules[0].Trigger]
        }], Parameters = [new() { Name = "Delay", Type = TestParameterType.Duration, Unit = "ms", DefaultValue = TestOperand.Numeric(50) }] };
        var bytes = TestCaseSerializer.Serialize(definition);
        var loaded = TestCaseSerializer.Deserialize(bytes);
        Assert.Multiple(() =>
        {
            Assert.That(loaded.Name, Is.EqualTo("电池测试"));
            Assert.That(loaded.Id, Is.EqualTo(definition.Id));
            Assert.That(loaded.Rules[0].Id, Is.EqualTo(definition.Rules[0].Id));
            Assert.That(loaded.Rules[0].Preconditions, Has.Count.EqualTo(1));
            Assert.That(loaded.Rules[0].Target.Value.Enumeration, Is.EqualTo(new TestEnumValue(0, "Off")));
            Assert.That(loaded.Rules[0].ResponseMilliseconds!.Parameter, Is.EqualTo("Delay"));
            Assert.That(loaded.Rules[0].RetriggerPolicy, Is.EqualTo(TestRetriggerPolicy.Restart));
            Assert.That(TestCaseSerializer.Serialize(loaded), Is.EqualTo(bytes));
            Assert.That(Encoding.UTF8.GetString(bytes), Does.Contain("TimedResponse"));
        });
    }

    [Test]
    public void LanguageAndCultureDoNotChangeBytesOrHash()
    {
        var (definition, _) = TestCaseValidatorTests.Fixture();
        var oldCulture = CultureInfo.CurrentCulture;
        var oldUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("zh-CN");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-CN");
            var first = TestCaseSerializer.Serialize(definition);
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            var second = TestCaseSerializer.Serialize(definition);
            Assert.That(second, Is.EqualTo(first));
            Assert.That(TestCaseSerializer.ContentHash(second), Is.EqualTo(TestCaseSerializer.ContentHash(first)));
        }
        finally
        {
            CultureInfo.CurrentCulture = oldCulture;
            CultureInfo.CurrentUICulture = oldUi;
        }
    }

    [Test]
    public void IncompleteDraftCanRoundTripWithoutSemanticValidation()
    {
        var draft = new TestCaseDefinition { Rules = [new TestRuleDefinition()] };
        var loaded = TestCaseSerializer.Deserialize(TestCaseSerializer.Serialize(draft));
        Assert.That(loaded.Rules[0].Trigger.Signal, Is.Null);
        Assert.That(loaded.Rules[0].Id, Is.EqualTo(draft.Rules[0].Id));
    }

    [TestCase("FutureField")]
    [TestCase("Name")]
    public void UnknownAndDuplicatePropertiesAreRejected(string property)
    {
        var json = Encoding.UTF8.GetString(TestCaseSerializer.Serialize(new TestCaseDefinition()));
        json = json.Insert(1, $"\"{property}\":\"unexpected\",");
        Assert.Throws<InvalidDataException>(() => TestCaseSerializer.Deserialize(Encoding.UTF8.GetBytes(json)));
    }

    [TestCase(0)]
    [TestCase(2)]
    [TestCase(4)]
    public void UnsupportedVersionsCannotBeSilentlyLoaded(int version)
    {
        var node = JsonNode.Parse(TestCaseSerializer.Serialize(new TestCaseDefinition()))!.AsObject();
        node["FormatVersion"] = version;
        Assert.Throws<InvalidDataException>(() => TestCaseSerializer.Deserialize(Encoding.UTF8.GetBytes(node.ToJsonString())));
    }

    [TestCase("FormatVersion")]
    [TestCase("Id")]
    public void MissingFormatOrIdentityDoesNotGenerateNewIdentityDuringLoad(string property)
    {
        var node = JsonNode.Parse(TestCaseSerializer.Serialize(new TestCaseDefinition()))!.AsObject();
        node.Remove(property);
        Assert.Throws<InvalidDataException>(() => TestCaseSerializer.Deserialize(Encoding.UTF8.GetBytes(node.ToJsonString())));
    }

    [Test]
    public void NestedUnknownCodesNullCollectionsAndInvalidUtf8AreRejected()
    {
        var draft = new TestCaseDefinition { Rules = [new TestRuleDefinition()] };
        foreach (var action in new Action<JsonObject>[]
        {
            n => n["Rules"]![0]!["AssertionMode"] = "UnknownAssertion",
            n => n["Rules"]![0]!["TriggerMode"] = 0,
            n => n["Rules"]![0]!["TriggerMode"] = "999",
            n => n["Rules"]![0]!["Future"] = true,
            n => n["Rules"]![0]!.AsObject().Remove("Id"),
            n => n["Rules"] = null,
            n => n["Rules"]![0]!["Preconditions"] = null,
            n => n["Rules"]![0]!["Trigger"] = null
        })
        {
            var node = JsonNode.Parse(TestCaseSerializer.Serialize(draft))!.AsObject();
            action(node);
            Assert.Throws<InvalidDataException>(() => TestCaseSerializer.Deserialize(Encoding.UTF8.GetBytes(node.ToJsonString())));
        }
        Assert.Throws<InvalidDataException>(() => TestCaseSerializer.Deserialize([0xFF, 0xFE]));
    }

    [Test]
    public void Utf8BomIsAcceptedAndInvalidObjectShapesAreNot()
    {
        var bytes = TestCaseSerializer.Serialize(new TestCaseDefinition());
        var loaded = TestCaseSerializer.Deserialize(new byte[] { 0xEF, 0xBB, 0xBF }.Concat(bytes).ToArray());
        Assert.That(loaded.FormatVersion, Is.EqualTo(1));
        foreach (var json in new[] { "[]", "null", "{}", "{\"FormatVersion\":\"1\"}", "{\"FormatVersion\":1,\"Id\":null}" })
            Assert.Throws<InvalidDataException>(() => TestCaseSerializer.Deserialize(Encoding.UTF8.GetBytes(json)));
    }

    [Test]
    public void CopiesDetachCallerOwnedCollections()
    {
        var pre = new List<TestSignalCondition> { new() };
        var rules = new List<TestRuleDefinition> { new() { Preconditions = pre } };
        var parameters = new List<TestParameterDefinition> { new() };
        var source = new TestCaseDefinition { Rules = rules, Parameters = parameters };
        var version = TestCaseIdentity.NewVersion(source, "2.0");
        var copy = TestCaseIdentity.CopyAsIndependent(source);
        pre.Clear(); rules.Clear(); parameters.Clear();
        Assert.Multiple(() =>
        {
            Assert.That(version.Rules, Has.Count.EqualTo(1));
            Assert.That(copy.Rules, Has.Count.EqualTo(1));
            Assert.That(version.Parameters, Has.Count.EqualTo(1));
            Assert.That(copy.Rules[0].Preconditions, Has.Count.EqualTo(1));
            Assert.That(version.Rules[0].Preconditions, Has.Count.EqualTo(1));
        });
    }
}
