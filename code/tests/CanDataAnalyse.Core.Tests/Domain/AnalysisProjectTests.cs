using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.Tests.Domain;

public sealed class AnalysisProjectTests
{
    [Test]
    public void NewProjectStartsWithEmptySelectionAndOverlayMode()
    {
        var project = AnalysisProject.CreateEmpty();

        Assert.That(project.DbcFilePath, Is.Null);
        Assert.That(project.LogFilePath, Is.Null);
        Assert.That(project.CsvTemplatePath, Is.Null);
        Assert.That(project.SelectedSignals, Is.Empty);
        Assert.That(project.DisplayMode, Is.EqualTo(ChartDisplayMode.Overlay));
    }

    [Test]
    public void ProjectCopiesSelectedSignals()
    {
        var selectedSignals = new List<SelectedSignal>
        {
            new(0x123, CanFrameFormat.Standard, "VehicleStatus", "VehicleSpeed", "km/h", "#1f77b4", true)
        };

        var project = new AnalysisProject(
            DbcFilePath: "a.dbc",
            LogFilePath: "a.asc",
            CsvTemplatePath: null,
            SelectedSignals: selectedSignals,
            DisplayMode: ChartDisplayMode.StackedSignals);

        selectedSignals.Clear();

        Assert.That(project.SelectedSignals, Has.Count.EqualTo(1));
        Assert.That(project.SelectedSignals[0].SignalName, Is.EqualTo("VehicleSpeed"));
        Assert.That(project.DisplayMode, Is.EqualTo(ChartDisplayMode.StackedSignals));
    }
}
