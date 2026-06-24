using System.IO;
using CanDataAnalyse.App.Workspace;
using CanDataAnalyse.Core.LogParsing;

namespace CanDataAnalyse.App.Tests.Workspace;

public sealed class LogFollowControllerTests
{
    [Test]
    public async Task Skips_poll_when_previous_poll_is_running()
    {
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var controller = new LogFollowController(async token =>
        {
            started.SetResult();
            await release.Task.WaitAsync(token);
            return new LogTailReadResult(Array.Empty<string>(), 0);
        });

        var first = controller.PollOnceAsync();
        await started.Task;
        var second = await controller.PollOnceAsync();
        release.SetResult();
        await first;

        Assert.Multiple(() =>
        {
            Assert.That(second.SkippedBecauseBusy, Is.True);
            Assert.That(controller.Status, Is.EqualTo(LogFollowStatus.WaitingForData));
        });
    }

    [Test]
    public async Task Pause_stops_polling_without_clearing_sources()
    {
        var controller = new LogFollowController(_ =>
            Task.FromResult(new LogTailReadResult(new[] { "line" }, 5)));
        await controller.PollOnceAsync();

        controller.Pause();
        var pausedPoll = await controller.PollOnceAsync();

        Assert.Multiple(() =>
        {
            Assert.That(controller.Status, Is.EqualTo(LogFollowStatus.Paused));
            Assert.That(controller.HasReadData, Is.True);
            Assert.That(pausedPoll.SkippedBecausePaused, Is.True);
        });
    }

    [Test]
    public async Task Stop_cancels_polling_and_keeps_current_loaded_files()
    {
        var controller = new LogFollowController(_ =>
            Task.FromResult(new LogTailReadResult(new[] { "line" }, 5)));
        await controller.PollOnceAsync();

        controller.Stop();

        Assert.Multiple(() =>
        {
            Assert.That(controller.Status, Is.EqualTo(LogFollowStatus.Stopped));
            Assert.That(controller.HasReadData, Is.True);
        });
    }

    [Test]
    public async Task Temporary_read_failure_waits_for_next_poll()
    {
        var attempts = 0;
        var controller = new LogFollowController(_ =>
        {
            attempts++;
            if (attempts == 1)
            {
                throw new IOException("locked");
            }

            return Task.FromResult(new LogTailReadResult(new[] { "line" }, 5));
        });

        var failedPoll = await controller.PollOnceAsync();
        var nextPoll = await controller.PollOnceAsync();

        Assert.Multiple(() =>
        {
            Assert.That(failedPoll.ReadResult, Is.Not.Null);
            Assert.That(failedPoll.ReadResult!.Lines, Is.Empty);
            Assert.That(failedPoll.ReadResult.Message, Does.Contain("暂时不可读"));
            Assert.That(nextPoll.ReadResult!.Lines, Is.EqualTo(new[] { "line" }));
            Assert.That(controller.HasReadData, Is.True);
        });
    }
}
