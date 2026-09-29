using System.Windows.Threading;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using CanDataAnalyse.App.Online;

namespace CanDataAnalyse.App.Tests.Online;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class OnlineDisplayRefreshSchedulerTests
{
    [Test]
    public void NativeMessageTrafficDoesNotStarveRepeatedRefreshes()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var calls = 0;
        var messages = 0;
        var loop = new DispatcherFrame();
        var clock = new Stopwatch();
        var lastRefresh = 0.0;
        var maxGap = 0.0;
        using var source = new HwndSource(new HwndSourceParameters("OnlineRefreshNativeTraffic")
        {
            ParentWindow = new IntPtr(-3), Width = 1, Height = 1
        });
        using var scheduler = new OnlineDisplayRefreshScheduler(dispatcher, () =>
        {
            var now = clock.Elapsed.TotalMilliseconds;
            maxGap = Math.Max(maxGap, now - lastRefresh);
            lastRefresh = now;
            calls++;
        });
        source.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        {
            if (msg != 0x8001) return IntPtr.Zero;
            handled = true;
            messages++;
            scheduler.Request();
            if (clock.ElapsedMilliseconds >= 600) loop.Continue = false;
            else PostMessage(hwnd, msg, IntPtr.Zero, IntPtr.Zero);
            Thread.Sleep(1);
            return IntPtr.Zero;
        });
        clock.Start();
        scheduler.SetEnabled(true);
        Assert.That(PostMessage(source.Handle, 0x8001, IntPtr.Zero, IntPtr.Zero), Is.True);
        Assert.That(PostMessage(source.Handle, 0x8001, IntPtr.Zero, IntPtr.Zero), Is.True);
        Dispatcher.PushFrame(loop);
        maxGap = Math.Max(maxGap, clock.Elapsed.TotalMilliseconds - lastRefresh);
        TestContext.Progress.WriteLine($"Native messages={messages}, refreshes={calls}, maximum gap={maxGap:F1}ms");
        Assert.Multiple(() =>
        {
            Assert.That(messages, Is.GreaterThan(20));
            Assert.That(calls, Is.GreaterThanOrEqualTo(8));
            Assert.That(maxGap, Is.LessThan(250));
        });
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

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
