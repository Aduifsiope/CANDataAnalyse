using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;

namespace CanDataAnalyse.Core.Tests.LogParsing;

public sealed class AscCompatibilityCorpusTests
{
    [TestCase("real/python-can/test_data/issue_1256.asc", 1457, 0, 0, 0, 0)]
    [TestCase("real/python-can/test_data/issue_1299.asc", 3, 0, 0, 0, 1)]
    [TestCase("real/python-can/test_data/logfile.asc", 12, 2, 3, 4, 1)]
    [TestCase("real/python-can/test_data/logfile_errorframes.asc", 7, 0, 2, 3, 0)]
    [TestCase("real/python-can/test_data/single_frame.asc", 0, 0, 0, 0, 1)]
    [TestCase("real/python-can/test_data/single_frame_us_locale.asc", 1, 0, 0, 0, 0)]
    [TestCase("real/python-can/test_data/test_CanErrorFrames.asc", 0, 0, 0, 4, 0)]
    [TestCase("real/python-can/test_data/test_CanFdMessage.asc", 3, 3, 0, 0, 0)]
    [TestCase("real/python-can/test_data/test_CanFdMessage64.asc", 2, 2, 0, 0, 0)]
    [TestCase("real/python-can/test_data/test_CanFdRemoteMessage.asc", 0, 0, 0, 0, 1)]
    [TestCase("real/python-can/test_data/test_CanMessage.asc", 2, 0, 0, 0, 0)]
    [TestCase("real/python-can/test_data/test_CanRemoteMessage.asc", 0, 0, 3, 0, 0)]
    [TestCase("synthetic/by_version/10.0/v10_0_trigger_condition.asc", 1, 0, 0, 1, 0)]
    [TestCase("synthetic/by_version/7.0/v7_0_version_header.asc", 2, 0, 0, 0, 0)]
    [TestCase("synthetic/by_version/7.1/v7_1_split_relative.asc", 2, 0, 0, 0, 0)]
    [TestCase("synthetic/by_version/7.2/v7_2_decimal_relative.asc", 2, 0, 1, 1, 0)]
    [TestCase("synthetic/by_version/7.5/v7_5_length_bitcount.asc", 2, 0, 0, 1, 0)]
    [TestCase("synthetic/by_version/8.0/v8_0_numeric_id.asc", 2, 0, 1, 0, 0)]
    [TestCase("synthetic/by_version/8.1/v8_1_canfd_brs.asc", 2, 2, 0, 0, 0)]
    [TestCase("synthetic/by_version/8.2/v8_2_millisecond_header.asc", 2, 0, 0, 0, 0)]
    [TestCase("synthetic/by_version/8.5/v8_5_iso_canfd_ext_timing_rtr.asc", 2, 2, 1, 0, 0)]
    [TestCase("synthetic/by_version/pre-7.0/pre_7_0_classic_trigger.asc", 2, 0, 1, 1, 0)]
    public async Task ParsesExpectedCanContentAcrossVectorAscVersions(
        string relativePath,
        int expectedDataFrames,
        int expectedCanFdFrames,
        int expectedRemoteFrames,
        int expectedErrorFrames,
        int expectedErrorLines)
    {
        var path = FindCorpusFile(relativePath);
        var frames = new List<CanFrame>();

        var summary = await new AscLogFrameParser().ParseAsync(
            new LogParseRequest(path),
            (frame, _) =>
            {
                frames.Add(frame);
                return ValueTask.CompletedTask;
            });

        Assert.Multiple(() =>
        {
            Assert.That(summary.Status, Is.EqualTo(LogParseStatus.Completed));
            Assert.That(summary.DataFrames, Is.EqualTo(expectedDataFrames));
            Assert.That(summary.RemoteFrames, Is.EqualTo(expectedRemoteFrames));
            Assert.That(summary.ErrorFrames, Is.EqualTo(expectedErrorFrames));
            Assert.That(summary.ErrorLines, Is.EqualTo(expectedErrorLines));
            Assert.That(frames, Has.Count.EqualTo(expectedDataFrames));
            Assert.That(summary.CanFdDataFrames, Is.EqualTo(expectedCanFdFrames));
            Assert.That(summary.ClassicDataFrames, Is.EqualTo(
                expectedDataFrames - expectedCanFdFrames));
            Assert.That(frames.Count(frame => frame.Protocol == CanProtocolType.CanFd),
                Is.EqualTo(expectedCanFdFrames));
            Assert.That(frames.All(frame => double.IsFinite(frame.TimestampSeconds)), Is.True);
        });
    }

    [TestCase("real/python-can/test_data/issue_1256.asc", 2014, 5, 27, 16, 9, 35, 0, 0.019968)]
    [TestCase("real/python-can/test_data/logfile.asc", 2017, 9, 30, 15, 6, 13, 191, 3.098426)]
    [TestCase("synthetic/by_version/7.1/v7_1_split_relative.asc", 2008, 6, 18, 10, 30, 0, 0, 0.010)]
    [TestCase("synthetic/by_version/7.2/v7_2_decimal_relative.asc", 2008, 9, 8, 14, 0, 0, 0, 0.100)]
    [TestCase("synthetic/by_version/8.2/v8_2_millisecond_header.asc", 2015, 5, 14, 10, 44, 52, 480, 0.001)]
    public async Task UsesAscHeaderAsAbsoluteStartTime(
        string relativePath,
        int year,
        int month,
        int day,
        int hour,
        int minute,
        int second,
        int millisecond,
        double firstFrameOffsetSeconds)
    {
        var path = FindCorpusFile(relativePath);
        CanFrame? firstFrame = null;

        await new AscLogFrameParser().ParseAsync(
            new LogParseRequest(path),
            (frame, _) =>
            {
                firstFrame ??= frame;
                return ValueTask.CompletedTask;
            });

        var expectedStart = new DateTime(
            year,
            month,
            day,
            hour,
            minute,
            second,
            millisecond,
            DateTimeKind.Unspecified);
        var expectedTimestamp = LogTimestampResolver.ToUnixSeconds(
            LogTimestampResolver.ToLocalOffset(
                expectedStart.AddSeconds(firstFrameOffsetSeconds)));

        Assert.That(firstFrame, Is.Not.Null);
        Assert.That(
            firstFrame!.TimestampSeconds,
            Is.EqualTo(expectedTimestamp).Within(0.000_001));
    }

    [Test]
    public void RecognizesEveryDateHeaderInCompatibilityCorpus()
    {
        var root = FindCorpusRoot();
        var files = Directory.GetFiles(root, "*.asc", SearchOption.AllDirectories);
        var failures = new List<string>();

        foreach (var path in files)
        {
            var header = File.ReadLines(path).FirstOrDefault();
            var resolver = LogTimestampResolver.ForAsc(path, System.Text.Encoding.UTF8);
            if (header is null || !resolver.TrySetAscHeader(header))
            {
                failures.Add(Path.GetRelativePath(root, path));
            }
        }

        Assert.Multiple(() =>
        {
            Assert.That(files, Has.Length.EqualTo(22));
            Assert.That(failures, Is.Empty);
        });
    }

    private static string FindCorpusFile(string relativePath)
    {
        var segments = relativePath.Split('/');
        return Path.Combine(new[] { FindCorpusRoot() }.Concat(segments).ToArray());
    }

    private static string FindCorpusRoot()
    {
        var current = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(
                current.FullName,
                "assets",
                "asc-samples",
                "Vector_ASC_Sample_Library");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("找不到 ASC 兼容性样本库。");
    }
}
