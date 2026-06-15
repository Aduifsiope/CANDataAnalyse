using CanDataAnalyse.App.Exporting;

namespace CanDataAnalyse.App.Tests.Exporting;

public sealed class PngExportFileDefaultsTests
{
    [Test]
    public void CreateUsesLogDirectoryStemAndTimestamp()
    {
        var result = PngExportFileDefaults.Create(
            @"D:\logs\temp2.csv",
            new DateTimeOffset(
                2026,
                6,
                15,
                14,
                5,
                6,
                TimeSpan.FromHours(8)));

        Assert.Multiple(() =>
        {
            Assert.That(result.InitialDirectory, Is.EqualTo(@"D:\logs"));
            Assert.That(
                result.FileName,
                Is.EqualTo("temp2_曲线_20260615_140506.png"));
        });
    }

    [Test]
    public void CreateUsesFallbackWhenLogPathIsMissing()
    {
        var result = PngExportFileDefaults.Create(
            null,
            new DateTimeOffset(
                2026,
                6,
                15,
                14,
                5,
                6,
                TimeSpan.FromHours(8)));

        Assert.Multiple(() =>
        {
            Assert.That(result.InitialDirectory, Is.Null);
            Assert.That(
                result.FileName,
                Is.EqualTo("CAN日志_曲线_20260615_140506.png"));
        });
    }

    [Test]
    public void CreateRemovesInvalidFileNameCharactersFromLogStem()
    {
        var result = PngExportFileDefaults.Create(
            @"D:\logs\temp:2.csv",
            new DateTimeOffset(
                2026,
                6,
                15,
                14,
                5,
                6,
                TimeSpan.FromHours(8)));

        Assert.That(
            result.FileName,
            Is.EqualTo("temp2_曲线_20260615_140506.png"));
    }
}
