using CanDataAnalyse.App.Workspace;
using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.App.Tests.Workspace;

public sealed class MainWorkspaceCsvDiscoveryTests
{
    [Test]
    public void CurrentMatchedDiscoveryInstallsTemplateAndPassedMatch()
    {
        var controller = new MainWorkspaceController();
        controller.SetLog("sample.csv", null, null);
        var revision = controller.WorkspaceRevision;
        controller.BeginCsvTemplateDiscovery();
        var template = CsvTemplate.CreateCurrentSampleTemplate();
        var match = CsvTemplateMatchResult.Passed(
            100,
            98,
            Array.Empty<CsvTemplateMatchIssue>());
        var candidate = new CsvTemplateCandidateResult(
            "auto.cantemplate",
            "auto",
            template,
            true,
            match,
            null);
        var result = new CsvTemplateDiscoveryResult(
            CsvTemplateDiscoveryStatus.Matched,
            candidate,
            Array.Empty<CsvTemplateCandidateResult>(),
            [candidate]);

        var applied = controller.ApplyCsvTemplateDiscoveryResult(
            result,
            revision);

        Assert.Multiple(() =>
        {
            Assert.That(applied, Is.True);
            Assert.That(controller.CsvTemplate, Is.SameAs(template));
            Assert.That(controller.CsvTemplatePath, Is.EqualTo("auto.cantemplate"));
            Assert.That(
                controller.CsvTemplateMatch.Status,
                Is.EqualTo(CsvTemplateMatchStatus.Passed));
        });
    }

    [Test]
    public void StaleDiscoveryCannotOverwriteNewCsv()
    {
        var controller = new MainWorkspaceController();
        controller.SetLog("old.csv", null, null);
        var oldRevision = controller.WorkspaceRevision;
        controller.SetLog("new.csv", null, null);
        var candidate = new CsvTemplateCandidateResult(
            "old.cantemplate",
            "old",
            CsvTemplate.CreateCurrentSampleTemplate(),
            true,
            CsvTemplateMatchResult.Passed(
                1,
                1,
                Array.Empty<CsvTemplateMatchIssue>()),
            null);

        var applied = controller.ApplyCsvTemplateDiscoveryResult(
            new CsvTemplateDiscoveryResult(
                CsvTemplateDiscoveryStatus.Matched,
                candidate,
                Array.Empty<CsvTemplateCandidateResult>(),
                [candidate]),
            oldRevision);

        Assert.Multiple(() =>
        {
            Assert.That(applied, Is.False);
            Assert.That(controller.CsvTemplate, Is.Null);
        });
    }
}
