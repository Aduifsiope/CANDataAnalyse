using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.App.Windowing;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.App;

public partial class MainWindow : Window
{
    private readonly Size _configuredMinimumWindowSize;
    private bool _isConstrainingToWorkArea, _wasMinimized, _closePending;
    private InjectionTestWorkspaceControl? _injectionWorkspace;
    private bool _protocolRecoveryChecked;

    public MainWindow() : this((Application.Current as App)?.OnlineCanIfInitialized) { }

    internal MainWindow(OnlineCanWorkspaceService? onlineWorkspace)
    {
        _onlineWorkspace = onlineWorkspace;
        InitializeComponent();
        if (!LocalizationRuntime.IsInitialized)
            Resources.MergedDictionaries.Add(new() { Source = new Uri("/CanDataAnalyse.App;component/Resources/Localization/Strings.zh-CN.xaml", UriKind.Relative) });
        _configuredMinimumWindowSize = new(MinWidth, MinHeight);
        AnalysisWorkspace.OnlineDevicesRequested += ShowOnlineCanConsole;
        InitializeDeviceWorkspaceHost();
        ContentRendered += MainWindow_ContentRendered;
        StateChanged += MainWindow_StateChanged;
        Closing += MainWindow_Closing;
        Closed += (_, _) => AnalysisWorkspace.Dispose();
    }

    // Keep named-command lookup available to existing shell callers across the page namescope.
    public new object FindName(string name) => (base.FindName(name) ??
        (_selectedWorkspace == WorkbenchPage.Injection ? _injectionWorkspace?.FindName(name) :
            _selectedWorkspace == WorkbenchPage.Devices ? _onlineDeviceWorkspace?.FindName(name) : null) ??
        AnalysisWorkspace?.FindName(name) ?? _onlineDeviceWorkspace?.FindName(name) ?? _injectionWorkspace?.FindName(name))!;

    private void CurveWorkspace_Click(object sender, RoutedEventArgs e) => SelectCurveWorkspace();
    private void OnlineCan_Click(object sender, RoutedEventArgs e) => SelectOnlineDeviceWorkspace();

    private void Workbench_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_closePending || _resourceShutdownStarted) { e.Handled = true; return; }
        if (e.Key == Key.D && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        { SelectOnlineDeviceWorkspace(); e.Handled = true; return; }
        if (_selectedWorkspace == WorkbenchPage.Analysis) AnalysisWorkspace.HandleShortcut(e);
    }

    private void Workbench_DragEnter(object sender, DragEventArgs e)
    {
        if (_closePending || _resourceShutdownStarted) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
        if (_selectedWorkspace == WorkbenchPage.Analysis) AnalysisWorkspace.HandleDragEnter(e);
        else Workbench_DragOver(sender, e);
    }
    private void Workbench_DragOver(object sender, DragEventArgs e)
    {
        if (_closePending || _resourceShutdownStarted) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
        if (_selectedWorkspace == WorkbenchPage.Analysis) AnalysisWorkspace.HandleDragOver(e);
        else if (_selectedWorkspace == WorkbenchPage.Injection) _injectionWorkspace?.HandleDragOver(e);
        else { e.Effects = DragDropEffects.None; e.Handled = true; }
    }
    private void Workbench_DragLeave(object sender, DragEventArgs e) { if (_selectedWorkspace == WorkbenchPage.Analysis) AnalysisWorkspace.HandleDragLeave(e); }
    private void Workbench_Drop(object sender, DragEventArgs e)
    {
        if (_closePending || _resourceShutdownStarted) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
        if (_selectedWorkspace == WorkbenchPage.Analysis) AnalysisWorkspace.HandleDrop(e);
        else if (_selectedWorkspace == WorkbenchPage.Injection) _injectionWorkspace?.HandleDrop(e);
        else { e.Effects = DragDropEffects.None; e.Handled = true; }
    }

    private void ProtocolTest_Click(object sender, RoutedEventArgs e)
    {
        if (_workbenchClosed || _closePending || _resourceShutdownStarted) return;
        if (_injectionWorkspace is null)
        {
            _injectionWorkspace = new(new(onlineWorkspace: _onlineWorkspace)) { Name = "InjectionWorkspace", Visibility = Visibility.Collapsed };
            _injectionWorkspace.ConfigureNavigation(this, database => ShowOnlineDeviceWorkspace(database, "注入用例"));
            WorkspacePages.Children.Add(_injectionWorkspace);
            RegisterName(_injectionWorkspace.Name, _injectionWorkspace);
        }
        SelectWorkspace(WorkbenchPage.Injection);
    }

    private void ShowOnlineCanConsole(CanDatabase? database) => ShowOnlineDeviceWorkspace(database, "曲线分析");

    internal OnlineHistorySettingsWindow CreateMainSettings() => AnalysisWorkspace.CreateMainSettings();
    internal void ApplyChartHistoryDuration(int minutes) => AnalysisWorkspace.ApplyChartHistoryDuration(minutes);

    private async void MainWindow_ContentRendered(object? sender, EventArgs e)
    {
        ConstrainToCurrentWorkArea();
        if (_protocolRecoveryChecked) return;
        _protocolRecoveryChecked = true;
        try
        {
            var drafts = await ProtocolTestDocument.CreateDefaultRevisionStore().GetRecoveryAsync();
            if (!IsLoaded || !drafts.Drafts.Any(draft => InjectionTestWorkspaceControl.IsInjectionDocument(draft.Definition))) return;
            if (MessageBox.Show(this, ProtocolTestUi.Text("Test.StartupRecovery"), ProtocolTestUi.Text("Test.Title"),
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            ProtocolTest_Click(this, new RoutedEventArgs()); await _injectionWorkspace!.ShowRecoveryAsync();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        { AnalysisWorkspace.ReportRecoveryError(exception.Message); }
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        { _wasMinimized = true; UpdateWorkspaceActivation(); return; }
        if (_wasMinimized) { _wasMinimized = false; UpdateWorkspaceActivation(); }
        if (WindowState == WindowState.Maximized) { MaxWidth = MaxHeight = double.PositiveInfinity; }
        else if (WindowState == WindowState.Normal) Dispatcher.BeginInvoke(ConstrainToCurrentWorkArea);
    }

    private void ConstrainToCurrentWorkArea()
    {
        if (_isConstrainingToWorkArea || WindowState != WindowState.Normal) return;
        var source = PresentationSource.FromVisual(this);
        var work = WindowMonitorWorkArea.GetForWindow(new WindowInteropHelper(this).Handle,
            source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity, SystemParameters.WorkArea);
        if (work.Width <= 0 || work.Height <= 0) return;
        _isConstrainingToWorkArea = true;
        try
        {
            MinWidth = Math.Min(_configuredMinimumWindowSize.Width, work.Width);
            MinHeight = Math.Min(_configuredMinimumWindowSize.Height, work.Height);
            MaxWidth = work.Width; MaxHeight = work.Height;
            var bounds = WindowWorkAreaBounds.Clamp(new Rect(Left, Top,
                ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height), work);
            Width = bounds.Width; Height = bounds.Height; Left = bounds.Left; Top = bounds.Top;
        }
        finally { _isConstrainingToWorkArea = false; }
    }
}
