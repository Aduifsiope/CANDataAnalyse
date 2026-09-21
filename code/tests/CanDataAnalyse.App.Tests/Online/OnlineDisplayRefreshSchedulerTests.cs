using System.Windows.Threading;
using CanDataAnalyse.App.Online;

namespace CanDataAnalyse.App.Tests.Online;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class OnlineDisplayRefreshSchedulerTests
{
    [Test]
    public void BurstNotificationsProduceOnePendingRefresh()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var calls = 0;
        using var scheduler = new OnlineDisplayRefreshScheduler(dispatcher, () => calls++);
        scheduler.SetEnabled(true);
        Task.Run(() =>
        {
            for (var i = 0; i < 10_000; i++) scheduler.Request();
        }).GetAwaiter().GetResult();
        dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.That(calls, Is.EqualTo(1));
    }

    [Test]
    public void HiddenWindowDoesNotRefreshAndShowingItRequestsTheLatestState()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var calls = 0;
        using var scheduler = new OnlineDisplayRefreshScheduler(dispatcher, () => calls++);
        scheduler.SetEnabled(true);
        scheduler.SetEnabled(false);
        scheduler.Request();
        dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.That(calls, Is.Zero);
        scheduler.SetEnabled(true);
        dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.That(calls, Is.EqualTo(1));
    }

    [Test]
    public void ArrivalDuringRefreshIsNotLost()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var calls = 0;
        var loop = new DispatcherFrame();
        OnlineDisplayRefreshScheduler scheduler = null!;
        using (scheduler = new OnlineDisplayRefreshScheduler(dispatcher, () =>
        {
            if (++calls == 1) scheduler.Request();
            else loop.Continue = false;
        }))
        {
            var timeout = new DispatcherTimer(DispatcherPriority.Send, dispatcher)
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            timeout.Tick += (_, _) => loop.Continue = false;
            timeout.Start();
            try
            {
                scheduler.SetEnabled(true);
                Dispatcher.PushFrame(loop);
                Assert.That(calls, Is.EqualTo(2));
            }
            finally { timeout.Stop(); }
        }
    }

    [Test]
    public void ClosingWindowInvalidatesQueuedRefresh()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var calls = 0;
        var scheduler = new OnlineDisplayRefreshScheduler(dispatcher, () => calls++);
        scheduler.SetEnabled(true);
        scheduler.Dispose();
        dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.That(calls, Is.Zero);
    }
}
