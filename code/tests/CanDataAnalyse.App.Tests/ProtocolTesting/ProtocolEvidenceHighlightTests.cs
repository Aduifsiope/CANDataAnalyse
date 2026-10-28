using System.IO;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class ProtocolEvidenceHighlightTests
{
    [TestCase(TestComparison.GreaterOrEqual, 59.9, 60, 0, false)]
    [TestCase(TestComparison.GreaterOrEqual, 60, 60, 0, true)]
    [TestCase(TestComparison.Greater, 60, 60, 0, false)]
    [TestCase(TestComparison.Greater, 60.1, 60, 0, true)]
    [TestCase(TestComparison.Less, 60, 60, 0, false)]
    [TestCase(TestComparison.Less, 59.9, 60, 0, true)]
    [TestCase(TestComparison.LessOrEqual, 60.1, 60, 0, false)]
    [TestCase(TestComparison.LessOrEqual, 60, 60, 0, true)]
    [TestCase(TestComparison.Equal, 59.8, 60, .1, false)]
    [TestCase(TestComparison.Equal, 59.9, 60, .1, true)]
    [TestCase(TestComparison.NotEqual, 59.9, 60, .1, false)]
    [TestCase(TestComparison.NotEqual, 59.8, 60, .1, true)]
    public void ArbitrarilyNamedRulesHighlightOnlyValidNonmatchingValues(TestComparison comparison, double actual, double expected, double tolerance, bool matches)
        => Exercise(comparison, actual, expected, tolerance, matches, false, false);

    [TestCase(false)]
    [TestCase(true)]
    public void EnumHighlightUsesRawValueNotScaledNumericValue(bool matches) => Exercise(TestComparison.Equal, matches ? 1 : 2, 1, 0, matches, true, false);

    [Test]
    public void ExpiredNonmatchingValueDoesNotBecomeARedViolation() => Exercise(TestComparison.GreaterOrEqual, 59.9, 60, 0, false, false, true);

    private static void Exercise(TestComparison comparison, double actual, double expected, double tolerance, bool matches, bool enumeration, bool expired)
        => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var root = Path.Combine(Path.GetTempPath(), "formal-evidence-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var dbc = Path.Combine(root, "arbitrary.dbc"); var asc = Path.Combine(root, "independent.asc");
        await File.WriteAllTextAsync(dbc, "BO_ 256 Request: 8 ECU\n SG_ A : 0|8@1+ (1,0) [0|255] \"\" ECU\nBO_ 257 Response: 8 ECU\n" +
            (enumeration ? " SG_ B : 0|16@1+ (2,3) [0|1000] \"\" ECU\nVAL_ 257 B 0 \"off\" 1 \"on\";\n"
                : " SG_ B : 0|16@1+ (0.1,0) [0|6553.5] \"V\" ECU\n"));
        var raw = checked((ushort)Math.Round(actual * (enumeration ? 1 : 10)));
        await File.WriteAllTextAsync(asc, $"base hex timestamps absolute\n0.99 1 100 Rx d 1 00\n0.995 1 101 Rx d 2 {raw & 255:X2} {raw >> 8:X2}\n1 1 100 Rx d 1 01\n");
        var window = new ProtocolTestWindow();
        try
        {
            window.SetDefinition(new() { Name = "Customer case " + Guid.NewGuid(), Rules = [new()
            {
                Name = "Customer rule " + Guid.NewGuid(),
                Trigger = new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Request", "A", ""), Value = TestOperand.Numeric(1) },
                Target = new() { Signal = new(0x101, CanFrameFormat.Standard, null, "Response", "B", enumeration ? "" : "V"), Comparison = comparison,
                    Value = enumeration ? TestOperand.Enum((long)expected, "on") : TestOperand.Numeric(expected), Tolerance = TestOperand.Numeric(tolerance),
                    DataValidity = expired ? new() { Mode = TestDataValidityMode.Manual, ManualMilliseconds = 1 } : new() }
            }] });
            await window.LoadDbcAsync(dbc); window.SetInput(asc); await window.SaveDocumentAsync(Path.Combine(root, "customer.cantest.json"));
            var run = await window.RunTestsAsync(Path.Combine(root, "run"));
            Assert.That(run.Summary.Verdict, Is.EqualTo(expired ? ProtocolRunVerdict.Indeterminate : matches ? ProtocolRunVerdict.Pass : ProtocolRunVerdict.Fail));
            var box = (RichTextBox)window.FindName("EvidenceText");
            var target = TargetTable(box);
            foreach (var key in new[] { "Test.Comparison", "Test.ExpectedValue", "Test.ActualValue" })
            {
                var row = target.RowGroups[0].Rows.Cast<TableRow>().Single(row => CellText(row.Cells[0]).TrimEnd(':', '：') == ProtocolTestUi.Text(key));
                var red = ((SolidColorBrush)row.Cells[1].Foreground).Color == Colors.Firebrick;
                Assert.That(red, Is.EqualTo(!expired && !matches), key);
                if (red) Assert.That(((SolidColorBrush)row.Cells[0].Foreground).Color, Is.EqualTo(Colors.Firebrick));
            }
            var text = ProtocolResultPresentationTests.Text(box);
            Assert.That(text, Does.Not.Contain("之后恢复也不能").And.Not.Contain("即使之后").And.Not.Contain("为什么得到这个结果"));
            Assert.That(text, Does.Contain("判定依据"));
            await window.OpenResultsAsync(run.DirectoryPath);
            Assert.That(ProtocolResultPresentationTests.Text(box), Is.EqualTo(text));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); Directory.Delete(root, true); }
    });

    internal static Table TargetTable(RichTextBox box)
    {
        var blocks = box.Document.Blocks.Cast<Block>().ToArray();
        var section = Array.FindIndex(blocks, block => block is Paragraph paragraph && new TextRange(paragraph.ContentStart, paragraph.ContentEnd).Text.Trim() == ProtocolTestUi.Text("Test.Target"));
        Assert.That(section, Is.GreaterThanOrEqualTo(0)); return (Table)blocks[section + 1];
    }
    internal static string CellText(TableCell cell) => new TextRange(cell.ContentStart, cell.ContentEnd).Text.Trim();
}
