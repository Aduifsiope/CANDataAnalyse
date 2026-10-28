using System.IO;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

public sealed class ProtocolSourceExcerptTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task SyntheticSourcePreviewKeepsItsExactPositionAndReportsChangedEvidence(bool changed)
    {
        var path = Path.Combine(Path.GetTempPath(), "source-" + Guid.NewGuid().ToString("N") + ".asc");
        try
        {
            await File.WriteAllTextAsync(path, "date Tue Oct 13 10:00:00 2026\nbase hex timestamps absolute\ninternal events logged\n1 1 100 Rx d 1 01\n1.01 1 101 Rx d 1 02");
            var hash = TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(path));
            if (changed) await File.WriteAllTextAsync(path, (await File.ReadAllTextAsync(path)).Replace("d 1 01", "d 1 09"));
            var preview = await ProtocolSourceExcerpt.LoadAsync(new(path, 4, 4, 4), hash);
            Assert.That(preview.HashMatches, Is.EqualTo(!changed));
            Assert.That(preview.Text, Does.Contain("> 4: 1 1 100 Rx d 1 " + (changed ? "09" : "01")));
            Assert.That(preview.Text, Does.Contain("  5: 1.01 1 101 Rx d 1 02"));
        }
        finally { File.Delete(path); }
    }
    [Test]
    public async Task MissingFrozenHashCannotBeReportedAsVerifiedEvidence()
    {
        var path = Path.Combine(Path.GetTempPath(), "unverified-" + Guid.NewGuid().ToString("N") + ".asc");
        try
        {
            await File.WriteAllTextAsync(path, "1 1 100 Rx d 1 01");
            var preview = await ProtocolSourceExcerpt.LoadAsync(new(path, 1, 1, 1), null);
            Assert.That(preview.HashMatches, Is.Null);
        }
        finally { File.Delete(path); }
    }
    [Test]
    public async Task OversizedSourceLineIsExplicitlyTruncatedWithinThePreviewBudget()
    {
        var path = Path.Combine(Path.GetTempPath(), "bounded-" + Guid.NewGuid().ToString("N") + ".asc");
        try
        {
            await File.WriteAllTextAsync(path, "1 1 100 Rx d 1 01 " + new string('X', 200000));
            var preview = await ProtocolSourceExcerpt.LoadAsync(new(path, 1, 1, 1), null);
            Assert.That(preview.Truncated, Is.True);
            Assert.That(preview.Text.Length, Is.LessThanOrEqualTo(128 * 1024));
        }
        finally { File.Delete(path); }
    }
    [Test]
    public async Task MissingLinePositionCannotProduceAnEmptyVerifiedPreview()
    {
        var path = Path.Combine(Path.GetTempPath(), "missing-line-" + Guid.NewGuid().ToString("N") + ".asc");
        try
        {
            await File.WriteAllTextAsync(path, "1 1 100 Rx d 1 01");
            Assert.ThrowsAsync<InvalidDataException>(async () => await ProtocolSourceExcerpt.LoadAsync(new(path, 999, 999, 999), null));
        }
        finally { File.Delete(path); }
    }
}
