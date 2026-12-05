using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.App.ProtocolTesting;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

public sealed class BmsInjectionResultLibraryTests
{
    private DirectoryInfo sandbox = null!;
    private string Root => Path.Combine(sandbox.FullName, "Results");

    [SetUp]
    public void CreateSandbox() => sandbox = Directory.CreateTempSubdirectory("CDA-results-");

    [Test]
    public void ListsNewestFirstAndCountsAllResultFiles()
    {
        var earlier = CreateRun(Root, "Earlier", DateTimeOffset.UnixEpoch);
        var newer = CreateRun(Root, "Newer", DateTimeOffset.UnixEpoch.AddMinutes(1));
        var nested = Directory.CreateDirectory(Path.Combine(newer, "evidence"));
        File.WriteAllBytes(Path.Combine(nested.FullName, "capture.asc"), new byte[2048]);
        File.WriteAllText(Path.Combine(newer, "injection-completion.json"), "{}");
        Directory.CreateDirectory(Path.Combine(Root, "Reports"));
        Directory.CreateDirectory(Path.Combine(Root, "injection-" + Guid.NewGuid().ToString("N")));

        var entries = new BmsInjectionResultLibrary(Root).List();

        Assert.That(entries.Select(entry => entry.DirectoryPath), Is.EqualTo(new[] { newer, earlier }));
        Assert.That(entries[0].SuiteName, Is.EqualTo("Newer"));
        Assert.That(entries[0].RunTime, Is.EqualTo(DateTimeOffset.UnixEpoch.AddMinutes(1)));
        Assert.That(entries[0].SizeBytes, Is.EqualTo(Directory.EnumerateFiles(newer, "*", SearchOption.AllDirectories)
            .Sum(path => new FileInfo(path).Length)));
    }

    [Test]
    public void MissingRootIsEmptyAndNotCreated()
    {
        Assert.That(new BmsInjectionResultLibrary(Root).List(), Is.Empty);
        Assert.That(Directory.Exists(Root), Is.False);
    }

    [TestCase(BmsInjectionResultLibrary.WriterLockFile)]
    [TestCase(BmsInjectionResultLibrary.PendingCompletionFile)]
    public void RefusesRunBeingWrittenEvenAfterItWasListed(string marker)
    {
        var path = CreateRun(Root, "Active", DateTimeOffset.UnixEpoch);
        var library = new BmsInjectionResultLibrary(Root);
        Assert.That(library.List().Single().CanDelete, Is.True);
        File.WriteAllText(Path.Combine(path, marker), "");

        var busy = library.List().Single();
        Assert.That(busy.CanDelete, Is.False);
        Assert.That(busy.CanOpen, Is.False);
        Assert.Throws<IOException>(() => library.Delete(path));
        Assert.That(Directory.Exists(path), Is.True);
    }

    [Test]
    public void DeletesOnlyAnImmediateManagedResult()
    {
        var selected = CreateRun(Root, "Selected", DateTimeOffset.UnixEpoch);
        var unaffected = CreateRun(Root, "Unaffected", DateTimeOffset.UnixEpoch);
        var outside = CreateRun(sandbox.FullName, "Outside", DateTimeOffset.UnixEpoch);
        var unrelated = Directory.CreateDirectory(Path.Combine(Root, "Reports")).FullName;
        var nested = CreateRun(unrelated, "Nested", DateTimeOffset.UnixEpoch);
        var library = new BmsInjectionResultLibrary(Root);

        foreach (var path in new[] { Root, outside, unrelated, nested })
            Assert.Throws<IOException>(() => library.Delete(path));
        library.Delete(selected);

        Assert.That(Directory.Exists(selected), Is.False);
        foreach (var path in new[] { unaffected, outside, unrelated, nested })
            Assert.That(Directory.Exists(path), Is.True);
        Assert.That(library.List().Single().DirectoryPath, Is.EqualTo(unaffected));
    }

    [Test]
    public void BatchDeletionRevalidatesEachSelectedRunAndContinuesAfterAFailure()
    {
        var active = CreateRun(Root, "Active", DateTimeOffset.UnixEpoch);
        var first = CreateRun(Root, "First", DateTimeOffset.UnixEpoch);
        var second = CreateRun(Root, "Second", DateTimeOffset.UnixEpoch);
        var unselected = CreateRun(Root, "Unselected", DateTimeOffset.UnixEpoch);
        var library = new BmsInjectionResultLibrary(Root);
        Assert.That(library.List().All(entry => entry.CanDelete), Is.True);
        File.WriteAllText(Path.Combine(active, BmsInjectionResultLibrary.WriterLockFile), "");

        var result = library.DeleteMany([first, active, Root, second, second]);

        Assert.That(result.Deleted, Is.EqualTo(new[] { first, second }));
        Assert.That(result.Failed.Select(failure => failure.DirectoryPath), Is.EqualTo(new[] { active, Root }));
        Assert.That(library.List().Select(entry => entry.DirectoryPath), Is.EquivalentTo(new[] { active, unselected }));
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void DialogDisplaysResultsAndOpensTheSelectedDirectory() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        CreateRun(Root, "Older", DateTimeOffset.UnixEpoch);
        var chosen = CreateRun(Root, "Chosen", DateTimeOffset.UnixEpoch.AddDays(1));
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new BmsInjectionResultLibraryWindow(new(Root), _ => Assert.Fail("Opening must not delete a result."));
        var table = Descendants(window).OfType<DataGrid>().Single();
        var open = Descendants(window).OfType<Button>().Single(button => button.IsDefault);
        window.Loaded += async (_, _) =>
        {
            try
            {
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (table.Items.Count == 0 && DateTime.UtcNow < deadline) await Task.Delay(10);
                Assert.That(table.Items.Count, Is.EqualTo(2));
                Assert.That(table.Columns.Any(column => Equals(column.Header, "磁盘占用")), Is.True);
                Assert.That(open.IsEnabled, Is.False);
                table.SelectedIndex = 0;
                Assert.That(open.IsEnabled, Is.True);
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                closed.SetResult();
            }
            catch (Exception error) { closed.SetException(error); window.Close(); }
        };
        var accepted = window.ShowDialog();
        await closed.Task;
        Assert.That(accepted, Is.True);
        Assert.That(window.SelectedPath, Is.EqualTo(chosen));
        Assert.That(Directory.Exists(chosen), Is.True);
    });

    [Test]
    [Apartment(ApartmentState.STA)]
    public void DialogDeletesOnlyCheckedRowsAfterOneConfirmation() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        var busy = CreateRun(Root, "Busy", DateTimeOffset.UnixEpoch);
        File.WriteAllText(Path.Combine(busy, BmsInjectionResultLibrary.WriterLockFile), "");
        var uncheckedPath = CreateRun(Root, "Unselected", DateTimeOffset.UnixEpoch.AddDays(1));
        var first = CreateRun(Root, "First", DateTimeOffset.UnixEpoch.AddDays(2));
        var second = CreateRun(Root, "Second", DateTimeOffset.UnixEpoch.AddDays(3));
        var deleted = new List<string>();
        var confirmations = new List<string>();
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new BmsInjectionResultLibraryWindow(new(Root), deleted.Add, message =>
        {
            confirmations.Add(message);
            return confirmations.Count == 2;
        });
        var table = Descendants(window).OfType<DataGrid>().Single();
        var delete = Descendants(window).OfType<Button>().Single(button => ButtonIcon.GetGlyph(button) == ButtonIcon.Delete);
        var column = (DataGridTemplateColumn)table.Columns[0];
        var selectAll = (CheckBox)column.Header;
        window.Loaded += async (_, _) =>
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                while (!selectAll.IsEnabled || table.Items.Count == 0) await Task.Delay(10, timeout.Token);
                Assert.That(table.Items.Count, Is.EqualTo(4));
                table.SelectedIndex = 2;
                Assert.That(delete.IsEnabled, Is.False);
                selectAll.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                Assert.That(selectAll.IsChecked, Is.True);
                table.ScrollIntoView(table.Items[2], column);
                await table.Dispatcher.InvokeAsync(() => table.UpdateLayout(), DispatcherPriority.ApplicationIdle);
                var checkbox = VisualDescendants(column.GetCellContent(table.Items[2])).OfType<CheckBox>().Single();
                Assert.That(checkbox.IsChecked, Is.True);
                checkbox.SetCurrentValue(CheckBox.IsCheckedProperty, false);
                checkbox.GetBindingExpression(CheckBox.IsCheckedProperty)!.UpdateSource();
                Assert.That(selectAll.IsChecked, Is.Null);
                delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.That(confirmations, Has.Count.EqualTo(1));
                Assert.That(deleted, Is.Empty);
                delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while (table.Items.Count != 2) await Task.Delay(10, timeout.Token);
                Assert.That(confirmations, Has.Count.EqualTo(2));
                Assert.That(confirmations.All(message => message.Contains("2 项") && !message.Contains("Busy") &&
                    !message.Contains("Unselected")), Is.True);
                Assert.That(deleted, Is.EquivalentTo(new[] { first, second }));
                Assert.That(Directory.Exists(busy) && Directory.Exists(uncheckedPath), Is.True);
                Assert.That(Directory.Exists(first) || Directory.Exists(second), Is.False);
                finished.SetResult();
            }
            catch (Exception error) { finished.SetException(error); }
            finally { window.Close(); }
        };
        window.ShowDialog();
        await finished.Task;
    });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject parent)
    {
        yield return parent;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            foreach (var child in VisualDescendants(VisualTreeHelper.GetChild(parent, i))) yield return child;
    }

    private static string CreateRun(string root, string suite, DateTimeOffset startedAt)
    {
        var path = Directory.CreateDirectory(Path.Combine(root, "injection-" + Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllText(Path.Combine(path, "injection-run.json"), JsonSerializer.Serialize(new { StartedAt = startedAt }));
        File.WriteAllText(Path.Combine(path, "case.snapshot.json"), JsonSerializer.Serialize(new { Name = suite }));
        return path;
    }

    [TearDown]
    public void DeleteSandbox() => sandbox.Delete(recursive: true);
}
