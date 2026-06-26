using CanDataAnalyse.App.Exporting;

namespace CanDataAnalyse.App.Tests.Exporting;

public sealed class ExcelExportFileDefaultsTests
{
    [Test]
    public void CreateUsesLogDirectoryStemAndTimestamp()
    {
        var result = ExcelExportFileDefaults.Create(
            @"D:\logs\temp2.csv",
            new DateTimeOffset(
                2026,
                6,
                25,
                9,
                10,
                11,
                TimeSpan.FromHours(8)));

        Assert.Multiple(() =>
        {
            Assert.That(result.InitialDirectory, Is.EqualTo(@"D:\logs"));
            Assert.That(result.FileName, Is.EqualTo("temp2_解析数据_20260625_091011.xlsx"));
        });
    }

    [Test]
    public void CreateUsesFallbackWhenLogPathIsMissing()
    {
        var result = ExcelExportFileDefaults.Create(
            null,
            new DateTimeOffset(
                2026,
                6,
                25,
                9,
                10,
                11,
                TimeSpan.FromHours(8)));

        Assert.That(result.FileName, Is.EqualTo("CAN日志_解析数据_20260625_091011.xlsx"));
    }
}
