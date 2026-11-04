using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CanDataAnalyse.App.Charting;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.ProtocolTesting;
using Microsoft.Win32;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed class ProtocolEvidenceReviewWindow : Window, IAsyncDisposable
{
    private const int PageSize = 100;
    private ProtocolEvidenceReviewRequest request;
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 8) };
    private readonly TextBlock range = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 8), Foreground = TextPresentation.MutedBrush };
    private readonly TextBlock explanation = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 8) };
    private readonly TextBlock requirement = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 6) };
    private readonly TextBlock instance = new() { Foreground = TextPresentation.MutedBrush, Margin = new(0, 0, 0, 6) };
    private readonly WrapPanel commands = new();
    private readonly Button cancel, signals;
    private readonly DataGrid rawGrid = Grid();
    private readonly DataGrid locations = Grid();
    private readonly TextBox sourceText = new() { IsReadOnly = true, FontFamily = new("Consolas"), TextWrapping = TextWrapping.NoWrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock sourceStatus = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 6) };
    private readonly TextBlock pageText = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0, 0, 0) };
    private readonly Button previous, next;
    private readonly TabControl tabs = new();
    private readonly TabItem sourceTab;
    private readonly List<Task> operations = [];
    private readonly Dictionary<TestSignalReference, MenuItem> signalItems = [];
    private readonly LocalizationSubscription localization;
    private CancellationTokenSource? loadCancellation, sourceCancellation;
    private int page;
    private bool closed;
    private readonly ProtocolEvidenceSource? focus;
    internal ChartWorkspaceControl Chart { get; } = new();
    internal ProtocolEvidenceReview? Review { get; private set; }
    internal bool IsLoading { get; private set; }
    internal DataGrid RawGrid => rawGrid;
    internal string StatusText => status.Text;

    internal ProtocolEvidenceReviewWindow(ProtocolEvidenceReviewRequest request, ProtocolEvidenceSource? focus = null)
    {
        this.request = request; this.focus = focus;
        Width = 1320; Height = 880; MinWidth = 980; MinHeight = 650; Background = Brushes.White;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(TitleProperty, "Test.Review.Title"); ProtocolTestUi.AttachFallback(this);
        Resources.MergedDictionaries.Add(new() { Source = new Uri("/CanDataAnalyse.App;component/Resources/IconButtons.xaml", UriKind.Relative) });
        var root = new DockPanel { Margin = new(12) }; Content = root;
        Add("Test.Review.Reload", ButtonIcon.Refresh, async () => await LoadReviewAsync());
        cancel = ProtocolTestUi.Button("Common.Cancel", ButtonIcon.Cancel); cancel.IsEnabled = false;
        cancel.Click += (_, _) => { loadCancellation?.Cancel(); sourceCancellation?.Cancel(); }; commands.Children.Add(cancel);
        Add("Test.Review.LocateInputs", ButtonIcon.Folder, async () =>
        {
            var dialog = new OpenFolderDialog();
            if (dialog.ShowDialog(this) == true) { this.request = this.request with { InputDirectory = dialog.FolderName }; await LoadReviewAsync(); }
        });
        Add("Test.Review.LocateDbc", ButtonIcon.Document, async () =>
        {
            var dialog = new OpenFileDialog { Filter = ProtocolTestUi.Text("Test.DbcFilter") };
            if (dialog.ShowDialog(this) == true) { this.request = this.request with { DbcPath = dialog.FileName }; await LoadReviewAsync(); }
        });
        if (request.Summary.CsvTemplateSnapshotHash is not null)
            Add("Test.SelectTemplate", ButtonIcon.Table, async () =>
            {
                var dialog = new OpenFileDialog { Filter = ProtocolTestUi.Text("Test.TemplateFilter") };
                if (dialog.ShowDialog(this) == true)
                {
                    var template = await Task.Run(() => new CsvTemplateSerializer().Load(dialog.FileName));
                    this.request = this.request with { CsvTemplate = template with { FrameTextMappings = template.EffectiveFrameTextMappings } };
                    await LoadReviewAsync();
                }
            });
        Add("Test.Review.Range", ButtonIcon.Settings, EditRangeAsync);
        signals = ProtocolTestUi.Button("Test.Review.Signals", ButtonIcon.Filter); signals.IsEnabled = false;
        signals.Click += (_, _) => { if (signals.ContextMenu is { } menu) { menu.PlacementTarget = signals; menu.IsOpen = true; } }; commands.Children.Add(signals);
        DockPanel.SetDock(commands, Dock.Top); root.Children.Add(commands);
        var title = new TextBlock { Text = request.Definition.Rules.First(rule => rule.Id == (request.Assertion?.RuleId ?? request.Audit!.RuleId)).Name,
            FontSize = TextPresentation.TitleSize, FontWeight = FontWeights.SemiBold, Margin = new(0, 12, 0, 6), TextWrapping = TextWrapping.Wrap };
        DockPanel.SetDock(title, Dock.Top); root.Children.Add(title);
        foreach (var label in new[] { instance, requirement, explanation, status, range }) { DockPanel.SetDock(label, Dock.Top); root.Children.Add(label); }
        var chartTab = new TabItem { Content = Chart }; chartTab.SetResourceReference(HeaderedContentControl.HeaderProperty, "Test.Review.Curves"); tabs.Items.Add(chartTab);
        var rawTab = new TabItem(); rawTab.SetResourceReference(HeaderedContentControl.HeaderProperty, "Test.Review.Frames");
        var rawBody = new DockPanel(); var pages = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 6, 0, 0) };
        previous = ProtocolTestUi.Button("Test.Previous", ButtonIcon.ChevronLeft); next = ProtocolTestUi.Button("Test.Next", ButtonIcon.ChevronRight);
        previous.Click += (_, _) => { page--; ShowPage(); }; next.Click += (_, _) => { page++; ShowPage(); };
        pages.Children.Add(previous); pages.Children.Add(next); pages.Children.Add(pageText);
        DockPanel.SetDock(pages, Dock.Bottom); rawBody.Children.Add(pages); rawBody.Children.Add(rawGrid); rawTab.Content = rawBody; tabs.Items.Add(rawTab);
        sourceTab = new(); sourceTab.SetResourceReference(HeaderedContentControl.HeaderProperty, "Test.Review.Locations");
        var sourceBody = new DockPanel(); locations.MaxHeight = 170; DockPanel.SetDock(locations, Dock.Top); sourceBody.Children.Add(locations);
        DockPanel.SetDock(sourceStatus, Dock.Top); sourceBody.Children.Add(sourceStatus); sourceBody.Children.Add(sourceText);
        sourceTab.Content = sourceBody; tabs.Items.Add(sourceTab); root.Children.Add(tabs);
        locations.SelectionChanged += async (_, _) => { if (locations.SelectedItem is LocationRow row) await LoadSourceAsync(row.Source); };
        rawGrid.MouseDoubleClick += (_, _) =>
        {
            if (rawGrid.SelectedItem is FrameRow row)
            {
                var rows = locations.Items.OfType<LocationRow>().ToList();
                var selected = rows.FirstOrDefault(item => item.Source == row.Frame.Source);
                if (selected is null) { selected = new(row.Frame.Source); rows.Add(selected); }
                locations.ItemsSource = rows; tabs.SelectedItem = sourceTab; locations.SelectedItem = selected;
            }
        };
        RefreshLanguage(); localization = new(RefreshLanguage);
        Closed += (_, _) => { closed = true; loadCancellation?.Cancel(); sourceCancellation?.Cancel(); localization.Dispose(); };
    }

    internal Task LoadReviewAsync()
    {
        if (closed) return Task.CompletedTask;
        loadCancellation?.Cancel(); sourceCancellation?.Cancel();
        var cancellation = new CancellationTokenSource(); loadCancellation = cancellation;
        var operation = LoadCoreAsync(cancellation);
        Track(operation); return operation;
    }

    private async Task LoadCoreAsync(CancellationTokenSource cancellation)
    {
        IsLoading = true; cancel.IsEnabled = true; Review = null; signals.IsEnabled = false;
        rawGrid.ItemsSource = locations.ItemsSource = null; sourceText.Clear(); sourceStatus.Text = range.Text = string.Empty;
        page = 0; ShowPage();
        Chart.SetSources([], relativeTime: true); status.Foreground = Brushes.Black; status.Text = ProtocolTestUi.Text("Test.Review.Loading");
        try
        {
            var result = await ProtocolEvidenceReviewer.LoadAsync(request, cancellation.Token);
            if (closed || !ReferenceEquals(loadCancellation, cancellation)) return;
            Review = result; page = 0; BuildSignals(); ShowPage(); RefreshSummary();
            locations.ItemsSource = result.Locations.Select(source => new LocationRow(source)).ToArray();
            if (focus is not null)
            {
                tabs.SelectedItem = sourceTab;
                locations.SelectedItem = locations.Items.OfType<LocationRow>().FirstOrDefault(row =>
                    row.Source.Recording?.SessionSequence == (focus.Online?.SessionSequence ?? focus.Recording?.SessionSequence) &&
                    (focus.Online is not null || focus.Recording is not null)) ?? locations.Items.OfType<LocationRow>().FirstOrDefault();
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        { if (!closed && ReferenceEquals(loadCancellation, cancellation)) status.Text = ProtocolTestUi.Text("Test.Review.Canceled"); }
        catch (Exception error)
        { if (!closed && ReferenceEquals(loadCancellation, cancellation)) { status.Foreground = Brushes.Firebrick; status.Text = ErrorText(error); } }
        finally
        {
            if (ReferenceEquals(loadCancellation, cancellation))
            { loadCancellation = null; IsLoading = false; if (!closed) cancel.IsEnabled = sourceCancellation is not null; }
            cancellation.Dispose();
        }
    }

    private void BuildSignals()
    {
        signalItems.Clear(); var menu = new ContextMenu(); signals.ContextMenu = menu;
        foreach (var signal in Review!.Signals)
        {
            var item = new MenuItem { Header = $"0x{signal.Reference.MessageId:X} / {signal.Reference.SignalName}", IsCheckable = true,
                IsChecked = signalItems.Count < 2, IsEnabled = signal.Chart is not null, StaysOpenOnClick = true };
            if (signal.HasDecodeFailure) item.ToolTip = ProtocolTestUi.Text("Report.InvalidSamples");
            item.Checked += (_, _) => ApplySignals(); item.Unchecked += (_, _) => ApplySignals();
            signalItems.Add(signal.Reference, item); menu.Items.Add(item);
        }
        signals.IsEnabled = true; ApplySignals();
    }

    private void ApplySignals()
    {
        if (Review is not { } review) return;
        Chart.SetSources(review.Signals.Where(signal => signal.Chart is not null && signalItems.TryGetValue(signal.Reference, out var item) && item.IsChecked)
            .Select(signal => signal.Chart!), relativeTime: true);
        Chart.SetMeasurementInterval((double)review.CoreStart, (double)review.CoreEnd);
    }

    private void ShowPage()
    {
        var frames = Review?.Frames ?? []; page = Math.Clamp(page, 0, Math.Max(0, (frames.Count - 1) / PageSize));
        rawGrid.ItemsSource = frames.Skip(page * PageSize).Take(PageSize).Select(frame => new FrameRow(frame)).ToArray();
        previous.IsEnabled = page > 0; next.IsEnabled = (page + 1) * PageSize < frames.Count;
        pageText.Text = ProtocolTestUi.Format("Test.PageRange", frames.Count == 0 ? 0 : page * PageSize + 1, Math.Min(frames.Count, (page + 1) * PageSize), frames.Count);
    }

    private void RefreshSummary()
    {
        if (Review is not { } review) return;
        range.Text = ProtocolTestUi.Format("Test.Review.RangeSummary", N(review.CoreStart), N(review.CoreEnd), N(review.RequestedStart), N(review.RequestedEnd),
            N(review.AvailableStart), N(review.AvailableEnd));
        var warnings = review.Warnings.Select(code => ProtocolTestUi.Text("Test.Review.Warning." + code)).ToList();
        if (review.LeadingTruncated) warnings.Add(ProtocolTestUi.Text("Test.Review.LeadingTruncated"));
        if (review.TrailingTruncated) warnings.Add(ProtocolTestUi.Text("Test.Review.TrailingTruncated"));
        status.Text = ProtocolTestUi.Text("Test.Review.Verified") + (warnings.Count == 0 ? "" : "\n" + string.Join("; ", warnings));
        status.Foreground = warnings.Count > 0 ? Brushes.DarkGoldenrod : Brushes.DarkGreen;
    }

    private async Task LoadSourceAsync(ProtocolEvidenceSource source)
    {
        sourceCancellation?.Cancel(); var cancellation = new CancellationTokenSource(); sourceCancellation = cancellation; cancel.IsEnabled = true;
        var task = ReadSourceAsync(source, cancellation); Track(task); await task;
    }

    private async Task ReadSourceAsync(ProtocolEvidenceSource source, CancellationTokenSource cancellation)
    {
        sourceText.Clear(); sourceStatus.Foreground = TextPresentation.BodyBrush; sourceStatus.Text = ProtocolTestUi.Text("Test.SourceLoading");
        try
        {
            var identity = request.Summary.InputFiles.Single(file => Path.GetFileName(file.FilePath).Equals(Path.GetFileName(source.FilePath), StringComparison.OrdinalIgnoreCase));
            var excerpt = await ProtocolSourceExcerpt.LoadAsync(source, identity.ContentHash, cancellation.Token, identity.ByteLength);
            if (!closed && ReferenceEquals(sourceCancellation, cancellation))
            {
                sourceText.Text = excerpt.Text; sourceStatus.Text = ProtocolResultExplanation.SourceLabel(source) + " / " + ProtocolTestUi.Text("Test.SourceVerified");
                if (excerpt.Truncated) sourceStatus.Text += "\n" + ProtocolTestUi.Text("Test.SourceTruncated");
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error) { if (!closed && ReferenceEquals(sourceCancellation, cancellation)) { sourceStatus.Foreground = Brushes.Firebrick; sourceStatus.Text = ErrorText(error); } }
        finally
        { if (ReferenceEquals(sourceCancellation, cancellation)) { sourceCancellation = null; if (!closed) cancel.IsEnabled = IsLoading; } cancellation.Dispose(); }
    }

    private Task EditRangeAsync()
    {
        var dialog = new Window { Owner = this, Width = 450, Height = 235, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        dialog.SetResourceReference(TitleProperty, "Test.Review.Range");
        var body = new StackPanel { Margin = new(16) };
        var before = ProtocolTestUi.Box(((request.BeforeMilliseconds ?? request.Summary.Online?.EvidenceBeforeMilliseconds ?? (decimal)request.Definition.EvidenceBeforeMilliseconds) / 1000).ToString(CultureInfo.CurrentCulture), true);
        var after = ProtocolTestUi.Box(((request.AfterMilliseconds ?? request.Summary.Online?.EvidenceAfterMilliseconds ?? (decimal)request.Definition.EvidenceAfterMilliseconds) / 1000).ToString(CultureInfo.CurrentCulture), true);
        body.Children.Add(ProtocolTestUi.Row("Test.Online.EvidenceBefore", before)); body.Children.Add(ProtocolTestUi.Row("Test.Online.EvidenceAfter", after));
        var error = new TextBlock { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap }; body.Children.Add(error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 8, 0, 0) };
        var back = ProtocolTestUi.Button("Common.Cancel", ButtonIcon.Cancel); back.IsCancel = true;
        var apply = ProtocolTestUi.Button("Chart.Apply", ButtonIcon.Apply); apply.IsDefault = true;
        apply.Click += (_, _) =>
        {
            try
            {
                if (!decimal.TryParse(before.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var a) || a < 0 ||
                    !decimal.TryParse(after.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var b) || b < 0) throw new FormatException();
                request = request with { BeforeMilliseconds = checked(a * 1000), AfterMilliseconds = checked(b * 1000) }; dialog.DialogResult = true;
            }
            catch (Exception exception) when (exception is FormatException or OverflowException) { error.Text = ProtocolTestUi.Text("Test.Error.ONLINE_DURATION_INVALID"); }
        };
        buttons.Children.Add(back); buttons.Children.Add(apply); body.Children.Add(buttons); dialog.Content = body;
        return dialog.ShowDialog() == true ? LoadReviewAsync() : Task.CompletedTask;
    }

    private void Add(string key, string icon, Func<Task> action)
    {
        var button = ProtocolTestUi.Button(key, icon); button.Margin = new(0, 0, 6, 6);
        button.Click += async (_, _) => { try { await action(); } catch (Exception error) { status.Foreground = Brushes.Firebrick; status.Text = ErrorText(error); } };
        commands.Children.Add(button);
    }

    private void RefreshLanguage()
    {
        Columns(rawGrid, [("Test.Review.FrameTime", "Seconds", 140), ("Test.Review.Sequence", "Sequence", 95), ("Test.Online.Channel", "Channel", 90),
            ("Test.Review.Direction", "Direction", 75), ("Test.Review.CanId", "CanId", 110), ("Test.Review.Data", "Data", 260), ("Test.Review.Source", "Location", 250)]);
        Columns(locations, [("Test.Review.Sequence", "Sequence", 95), ("Test.Review.Volume", "Volume", 75), ("Test.Review.Source", "Location", 330),
            ("Test.Review.Metadata", "Metadata", 360)]);
        var text = new ProtocolResultExplanation(request.Definition, request.Summary.Parameters);
        var details = request.Assertion is { } assertion ? text.For(assertion) : text.For(request.Audit!);
        requirement.Text = details.Requirement;
        instance.Text = ProtocolTestUi.Format(request.Assertion is null ? "Test.Evidence.Candidate" : "Test.Evidence.Instance",
            request.Assertion?.InstanceNumber ?? request.Audit!.CandidateNumber, N(request.Assertion?.TriggerSeconds ?? request.Audit!.TriggerSeconds));
        explanation.Text = details.Conclusion; explanation.Foreground = request.Assertion?.Verdict == ProtocolAssertionVerdict.Violation ? Brushes.Firebrick : TextPresentation.BodyBrush;
        Chart.RefreshLocalizedText(); if (Review is not null) { RefreshSummary(); ShowPage(); }
    }

    private static void Columns(DataGrid grid, (string Key, string Path, double Width)[] definitions)
    {
        grid.Columns.Clear();
        foreach (var item in definitions) grid.Columns.Add(new DataGridTextColumn { Header = ProtocolTestUi.Text(item.Key), Binding = new System.Windows.Data.Binding(item.Path), Width = item.Width });
    }
    private void Track(Task task) { operations.RemoveAll(task => task.IsCompleted); operations.Add(task); }
    public async ValueTask DisposeAsync() { if (!closed) Close(); await Task.WhenAll(operations.ToArray()); }
    private static string ErrorText(Exception error)
    {
        if (error is FileNotFoundException or DirectoryNotFoundException) return ProtocolTestUi.Text("Test.Review.MissingFiles") + "\n" + error.Message;
        var key = "Test.Review.Error." + error.Message; var text = ProtocolTestUi.Text(key);
        return (text == key ? ProtocolTestUi.Text("Test.Review.Failed") : text) + " (" + error.Message + ")";
    }
    private static string N(decimal? value) => value?.ToString("0.############################", CultureInfo.CurrentCulture) ?? "--";
    private static DataGrid Grid() => new() { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false,
        EnableRowVirtualization = true, EnableColumnVirtualization = true, RowHeight = 30, HeadersVisibility = DataGridHeadersVisibility.Column,
        SelectionMode = DataGridSelectionMode.Single, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
        HorizontalGridLinesBrush = new SolidColorBrush(Color.FromRgb(227, 232, 237)),
        AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(246, 248, 250)), Background = Brushes.White };
    private sealed record FrameRow(ProtocolEvidenceFrame Frame)
    {
        public string Seconds => N(Frame.Seconds);
        public long Sequence => Frame.Source.Recording?.SessionSequence ?? Frame.Source.RecordNumber;
        public string Channel => Frame.Source.Recording is { } recorded ? $"CAN{recorded.ChannelIndex + 1}" : Frame.Frame.Channel?.ToString() ?? "--";
        public string Direction => Frame.Frame.Direction switch { Core.Domain.CanFrameDirection.Receive => "Rx", Core.Domain.CanFrameDirection.Transmit => "Tx", _ => "--" };
        public string CanId => $"0x{Frame.Frame.Id:X}";
        public string Data => string.Join(' ', Frame.Frame.Data.Select(value => value.ToString("X2")));
        public string Location => ProtocolResultExplanation.SourceLabel(Frame.Source);
    }
    private sealed record LocationRow(ProtocolEvidenceSource Source)
    {
        public long Sequence => Source.Recording?.SessionSequence ?? Source.RecordNumber;
        public int? Volume => Source.Recording?.PartIndex;
        public string Location => ProtocolResultExplanation.SourceLabel(Source);
        public string Metadata => Source.Recording is { } metadata ? $"{Path.GetFileName(metadata.MetadataPath)} : {metadata.MetadataLine}" : "--";
    }
}
