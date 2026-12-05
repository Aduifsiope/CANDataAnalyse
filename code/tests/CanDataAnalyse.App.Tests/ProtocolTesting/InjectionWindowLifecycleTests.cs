using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.App.Tests.Online;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
[Explicit("Shows actual windows and answers native prompts; run separately.")]
[Category("WindowLifecycle")]
public sealed class InjectionWindowLifecycleTests
{
    [TestCase(WindowState.Normal, 7, false)]
    [TestCase(WindowState.Normal, 7, true)]
    [TestCase(WindowState.Maximized, 7, false)]
    [TestCase(WindowState.Maximized, 7, true)]
    [TestCase(WindowState.Normal, 2, false)]
    [TestCase(WindowState.Normal, 2, true)]
    [TestCase(WindowState.Maximized, 2, false)]
    [TestCase(WindowState.Maximized, 2, true)]
    [TestCase(WindowState.Normal, 0, false)]
    [TestCase(WindowState.Maximized, 0, false)]
    public void ClosingTheShellHonorsUnsavedInjectionEvenWhenItsPageIsHidden(WindowState mainState,
        int answer, bool hidden) =>
        WorkbenchDevicePageTests.Run(async (application, main, workspace, scenario) =>
        {
            InjectionTestWorkspaceControl? tests = null;
            var mainClosed = false;
            main.Closed += (_, _) => mainClosed = true;
            try
            {
                main.WindowState = mainState;
                ((Button)main.FindName("ProtocolTestButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                tests = (InjectionTestWorkspaceControl)main.FindName("InjectionWorkspace");
                ((TabControl)tests.FindName("WorkspaceTabs")).SelectedItem = tests.FindName("RulesTab");
                if (answer != 0)
                {
                    var navigation = ((Grid)tests.InjectionEditor!.Content).Children.OfType<DockPanel>().First();
                    ((WrapPanel)navigation.Children[0]).Children.OfType<Button>().First()
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.That(tests.Workspace.Document.IsDirty, Is.True);
                }
                if (hidden) ((Button)main.FindName("CurveWorkspaceButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.That(Window.GetWindow(tests), Is.SameAs(main));
                var dialog = answer == 0 ? Task.CompletedTask : AnswerPromptAsync(new WindowInteropHelper(main).Handle, answer);
                main.Close();
                await dialog.WaitAsync(TimeSpan.FromSeconds(10));
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                if (answer != 2)
                    while (!tests.IsClosed || !mainClosed) await Task.Delay(10, timeout.Token);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                TestContext.WriteLine($"answer={answer}; hidden={hidden}; closed={mainClosed}, visible={main.IsVisible}, state={main.WindowState}");
                var ownerClosed = answer != 2;
                Assert.Multiple(() =>
                {
                    Assert.That(mainClosed, Is.EqualTo(ownerClosed));
                    Assert.That(main.IsVisible, Is.EqualTo(!ownerClosed));
                    Assert.That(main.WindowState, Is.EqualTo(mainState));
                    Assert.That(tests.IsClosed, Is.EqualTo(answer != 2));
                    if (answer == 2)
                    {
                        Assert.That(tests.IsVisible, Is.EqualTo(!hidden));
                        Assert.That(tests.Visibility, Is.EqualTo(hidden ? Visibility.Collapsed : Visibility.Visible));
                        Assert.That(tests.Workspace.Document.IsDirty, Is.True);
                    }
                    Assert.That(scenario.SendCallCount, Is.Zero, "Closing an edited case must never inject or clear parameters.");
                    if (!ownerClosed) Assert.That(application.MainWindow, Is.SameAs(main));
                });
            }
            finally
            {
                if (tests is not null) await tests.DisposeForTestsAsync();
            }
        });

    internal static Task AnswerPromptAsync(IntPtr owner, int answer) => Task.Run(async () =>
    {
        var thread = GetWindowThreadProcessId(owner, out _);
        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < deadline)
        {
            var answered = false;
            var prompt = IntPtr.Zero;
            EnumThreadWindows(thread, (window, _) =>
            {
                if (GetWindow(window, 4) != owner) return true;
                var className = new StringBuilder(64); GetClassName(window, className, className.Capacity);
                if (className.ToString() != "#32770") return true;
                var button = GetDlgItem(window, answer);
                if (button == IntPtr.Zero) return true;
                prompt = window;
                answered = PostMessage(button, 0x00F5, IntPtr.Zero, IntPtr.Zero);
                return !answered;
            }, IntPtr.Zero);
            if (answered)
            {
                while (IsWindow(prompt) && DateTime.UtcNow < deadline) await Task.Delay(10);
                if (IsWindow(prompt)) throw new TimeoutException("The unsaved-changes prompt did not dismiss.");
                return;
            }
            await Task.Delay(10);
        }
        throw new TimeoutException("The expected owned unsaved-changes prompt did not appear.");
    });

    private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, EnumWindowsCallback callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
    [DllImport("user32.dll")] private static extern IntPtr GetDlgItem(IntPtr dialog, int id);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
}
