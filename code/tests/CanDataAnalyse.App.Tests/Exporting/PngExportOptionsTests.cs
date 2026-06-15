using CanDataAnalyse.App.Exporting;

namespace CanDataAnalyse.App.Tests.Exporting;

public sealed class PngExportOptionsTests
{
    [TestCase(0, 100)]
    [TestCase(100, 0)]
    [TestCase(-1, 100)]
    [TestCase(100, -1)]
    public void ConstructorRejectsNonPositiveDimensions(int width, int height)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new PngExportOptions(width, height));
    }

    [Test]
    public void FullHdUsesExpectedDimensions()
    {
        Assert.That(
            PngExportOptions.FullHd,
            Is.EqualTo(new PngExportOptions(1920, 1080)));
    }
}
