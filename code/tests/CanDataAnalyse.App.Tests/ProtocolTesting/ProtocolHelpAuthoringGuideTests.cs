using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

public sealed class ProtocolHelpAuthoringGuideTests
{
    [TestCase(AppLanguage.SimplifiedChinese)]
    [TestCase(AppLanguage.English)]
    public async Task BundledGuideMatchesTheShippedDocumentAndItsExampleRunsAsDocumented(AppLanguage language)
    {
        var guide = ProtocolTestAuthoringGuide.Load(language);
        var source = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "docs", "protocol-testing",
            "case-authoring-guide." + language.ToCultureName() + ".md");
        Assert.That(guide, Is.EqualTo(await File.ReadAllTextAsync(source)));
        var shipped = Path.Combine(TestContext.CurrentContext.TestDirectory, "Help", "ProtocolTesting", Path.GetFileName(source));
        Assert.That(await File.ReadAllTextAsync(shipped), Is.EqualTo(guide));
        var dbc = CodeBlock(guide, "dbc");
        var json = CodeBlock(guide, "json");
        var asc = CodeBlock(guide, "asc");
        var definition = TestCaseSerializer.Deserialize(Encoding.UTF8.GetBytes(json));
        var hash = TestCaseSerializer.ContentHash(Encoding.UTF8.GetBytes(dbc));
        Assert.That(definition.Dbc!.Sha256, Is.EqualTo(hash), "The guide must document the actual example bytes, not a placeholder hash.");

        var root = Path.Combine(Path.GetTempPath(), "protocol-help-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var dbcPath = Path.Combine(root, "example.dbc"); var ascPath = Path.Combine(root, "example.asc");
            await File.WriteAllTextAsync(dbcPath, dbc, new UTF8Encoding(false));
            await File.WriteAllTextAsync(ascPath, asc, new UTF8Encoding(false));
            var parsed = new CustomDbcParser().ParseFile(dbcPath);
            Assert.That(parsed.Diagnostics, Is.Empty);
            Assert.That(ProtocolRunConfigurationValidator.Validate(definition, parsed.Database, hash), Is.Empty);
            var results = new List<ProtocolAssertionResult>();
            var summary = await new OfflineProtocolTestRunner().RunAsync(definition, dbcPath, new(ascPath),
                (result, _) => { results.Add(result); return ValueTask.CompletedTask; });
            Assert.Multiple(() =>
            {
                Assert.That(summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed));
                Assert.That(summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
                Assert.That(summary.Rules.Single().TriggerCount, Is.EqualTo(1));
                Assert.That(results, Has.Count.EqualTo(1));
                Assert.That(results.Single().TriggerSeconds, Is.EqualTo(0.01m));
                Assert.That(results.Single().DeadlineSeconds, Is.EqualTo(0.11m));
                Assert.That(results.Single().ActualResponseMilliseconds, Is.EqualTo(100m));
                Assert.That(results.Single().Target!.NumericValue, Is.EqualTo(60m));
                Assert.That(results.Single().TriggerSource.FirstLine, Is.EqualTo(6));
                Assert.That(results.Single().Target!.Source.FirstLine, Is.EqualTo(8));
            });

            await File.WriteAllTextAsync(ascPath, asc.Replace("0.110000", "0.110001", StringComparison.Ordinal));
            results.Clear();
            var late = await new OfflineProtocolTestRunner().RunAsync(definition, dbcPath, new(ascPath),
                (result, _) => { results.Add(result); return ValueTask.CompletedTask; });
            Assert.That(late.Verdict, Is.EqualTo(ProtocolRunVerdict.Fail));
            Assert.That(results.Single().Verdict, Is.EqualTo(ProtocolAssertionVerdict.Violation));
        }
        finally { Directory.Delete(root, true); }
    }

    [Test]
    public void BothLanguagesUseTheSameExecutableExamples()
    {
        var chinese = ProtocolTestAuthoringGuide.Load(AppLanguage.SimplifiedChinese);
        var english = ProtocolTestAuthoringGuide.Load(AppLanguage.English);
        foreach (var kind in new[] { "dbc", "json", "asc" })
            Assert.That(CodeBlock(chinese, kind), Is.EqualTo(CodeBlock(english, kind)), kind);
    }

    private static string CodeBlock(string guide, string language)
    {
        var matches = Regex.Matches(guide.Replace("\r\n", "\n", StringComparison.Ordinal),
            "(?m)^```" + Regex.Escape(language) + "\n([\\s\\S]*?)^```[ \\t]*$", RegexOptions.CultureInvariant);
        Assert.That(matches, Has.Count.EqualTo(1), "Exactly one runnable " + language + " example is required.");
        return matches[0].Groups[1].Value;
    }
}
