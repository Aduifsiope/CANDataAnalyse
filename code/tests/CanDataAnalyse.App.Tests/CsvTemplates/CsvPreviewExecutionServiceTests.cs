using CanDataAnalyse.App.CsvTemplates;
using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.App.Tests.CsvTemplates;

public sealed class CsvPreviewExecutionServiceTests
{
    [Test]
    public async Task ParseAsyncDoesNotBlockCallerWhileParserIsRunning()
    {
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var service = new CsvPreviewExecutionService((_, _, _, token) =>
        {
            started.SetResult();
            release.Wait(token);
            return new CsvPreviewResult(0, 0, 0, [], []);
        });

        var task = service.ParseAsync("sample.csv", CreateTemplate(), 100);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.That(task.IsCompleted, Is.False);
        release.Set();
        Assert.That(await task, Is.Not.Null);
    }

    private static CsvTemplate CreateTemplate() =>
        new(
            "preview",
            CsvFileEncoding.Utf8,
            ",",
            1,
            new CsvColumnMappings(1, 2, 3, 4),
            CsvTimestampFormat.RelativeNumber,
            CsvCanIdFormat.Hexadecimal,
            CsvDlcFormat.DecimalOrHexadecimal,
            CsvDataFormat.SingleColumnHexBytes);
}
