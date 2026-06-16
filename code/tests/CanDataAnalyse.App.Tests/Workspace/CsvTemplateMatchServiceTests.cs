using CanDataAnalyse.App.Workspace;
using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.App.Tests.Workspace;

public sealed class CsvTemplateMatchServiceTests
{
    [Test]
    public async Task StartsValidationForCsvLogAndUpdatesController()
    {
        var controller = new MainWorkspaceController();
        controller.SetLog("sample.csv", CsvTemplate.CreateCurrentSampleTemplate(), "sample.cantemplate");
        var service = new CsvTemplateMatchService(
            controller,
            (_, _, _) => CsvTemplateMatchResult.Passed(10, 10, Array.Empty<CsvTemplateMatchIssue>()));

        service.StartIfNeeded();
        await WaitForAsync(() => controller.CsvTemplateMatch.Status == CsvTemplateMatchStatus.Passed);

        Assert.That(controller.CsvTemplateMatch.SuccessfulRows, Is.EqualTo(10));
    }

    [Test]
    public void ReportsValidatingImmediately()
    {
        var controller = new MainWorkspaceController();
        controller.SetLog("sample.csv", CsvTemplate.CreateCurrentSampleTemplate(), "sample.cantemplate");
        using var gate = new ManualResetEventSlim();
        var service = new CsvTemplateMatchService(
            controller,
            (_, _, token) =>
            {
                gate.Wait(token);
                return CsvTemplateMatchResult.Passed(1, 1, Array.Empty<CsvTemplateMatchIssue>());
            });

        service.StartIfNeeded();

        Assert.That(controller.CsvTemplateMatch.Status, Is.EqualTo(CsvTemplateMatchStatus.Validating));
        gate.Set();
    }

    [Test]
    public async Task CancelSetsCanceledState()
    {
        var controller = new MainWorkspaceController();
        controller.SetLog("sample.csv", CsvTemplate.CreateCurrentSampleTemplate(), "sample.cantemplate");
        using var gate = new ManualResetEventSlim();
        var service = new CsvTemplateMatchService(
            controller,
            (_, _, token) =>
            {
                gate.Wait(token);
                return CsvTemplateMatchResult.Passed(1, 1, Array.Empty<CsvTemplateMatchIssue>());
            });

        service.StartIfNeeded();
        service.Cancel();
        await WaitForAsync(() => controller.CsvTemplateMatch.Status == CsvTemplateMatchStatus.Canceled);

        Assert.That(controller.CsvTemplateMatch.Status, Is.EqualTo(CsvTemplateMatchStatus.Canceled));
    }

    [Test]
    public async Task CanceledValidationResultIsNotOverwrittenByLateCompletion()
    {
        var controller = new MainWorkspaceController();
        controller.SetLog("sample.csv", CsvTemplate.CreateCurrentSampleTemplate(), "sample.cantemplate");
        using var gate = new ManualResetEventSlim();
        var service = new CsvTemplateMatchService(
            controller,
            (_, _, _) =>
            {
                gate.Wait();
                return CsvTemplateMatchResult.Passed(1, 1, Array.Empty<CsvTemplateMatchIssue>());
            });

        service.StartIfNeeded();
        service.Cancel();
        await WaitForAsync(() => controller.CsvTemplateMatch.Status == CsvTemplateMatchStatus.Canceled);
        gate.Set();
        await Task.Delay(100);

        Assert.That(controller.CsvTemplateMatch.Status, Is.EqualTo(CsvTemplateMatchStatus.Canceled));
    }

    [Test]
    public void AscLogDoesNotStartValidation()
    {
        var controller = new MainWorkspaceController();
        controller.SetLog("sample.asc", null, null);
        var called = false;
        var service = new CsvTemplateMatchService(
            controller,
            (_, _, _) =>
            {
                called = true;
                return CsvTemplateMatchResult.Passed(1, 1, Array.Empty<CsvTemplateMatchIssue>());
            });

        service.StartIfNeeded();

        Assert.Multiple(() =>
        {
            Assert.That(called, Is.False);
            Assert.That(controller.CsvTemplateMatch.Status, Is.EqualTo(CsvTemplateMatchStatus.NotValidated));
        });
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail("Timed out waiting for condition.");
            }

            await Task.Delay(20);
        }
    }
}
