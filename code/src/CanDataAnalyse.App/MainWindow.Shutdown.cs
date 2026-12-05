using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Media;
using CanDataAnalyse.Devices.Errors;

namespace CanDataAnalyse.App;

public partial class MainWindow
{
    private bool _exitApproved;
    private bool _exitPrepared, _resourceShutdownStarted;

    private async void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_exitApproved) return;
        if (_onlineWorkspace is null && _injectionWorkspace is null && !AnalysisWorkspace.HasPendingGeneration) return;
        e.Cancel = true;
        if (_closePending) return;
        _closePending = true;
        WorkbenchNavigation.IsEnabled = WorkspacePages.IsEnabled = false;
        UpdateWorkspaceActivation();
        try
        {
            await Dispatcher.Yield(DispatcherPriority.Normal);
            ShowExitStatus("正在准备退出，等待停止或保存确认。", false);
            if (!_exitPrepared && _injectionWorkspace is { IsClosed: false } tests && !await tests.PrepareForCloseAsync(message => ShowExitStatus(message, false)))
            {
                if (tests.CloseFailure is { } failure) ShowExitStatus($"退出未完成：{failure}。编辑内容仍保留，设备尚未关闭。", true);
                return;
            }
            _exitPrepared = true;
            ShowExitStatus("正在等待后台任务和设备安全收尾，请勿拔出设备或强制结束进程。", false);
            await AnalysisWorkspace.PrepareForCloseAsync();
            _resourceShutdownStarted = true;
            var result = Application.Current is App app && ReferenceEquals(app.OnlineCanIfInitialized, _onlineWorkspace)
                ? await app.ShutdownOnlineAsync()
                : _onlineWorkspace is null ? CanOperationResult.Success() : await _onlineWorkspace.ShutdownAsync();
            if (!result.Succeeded)
            {
                ShowExitStatus($"退出未完成：{result.Error?.DiagnosticMessage}（{result.Error?.Code}）。请处理上述问题后重试退出；当前不再接受新操作，已停止的任务不会自动恢复。", true);
                return;
            }
            if (_injectionWorkspace is { } page) await page.DisposeAsync();
            _exitApproved = true;
            Close();
        }
        catch (Exception exception)
        {
            ShowExitStatus($"资源收尾失败：{exception.Message}。请重试退出。", true);
        }
        finally
        {
            _closePending = false;
            if (!_exitApproved)
            {
                WorkbenchNavigation.IsEnabled = WorkspacePages.IsEnabled = !_resourceShutdownStarted;
                if (!_resourceShutdownStarted)
                {
                    _exitPrepared = false;
                    AnalysisWorkspace.RestoreAfterCanceledExit();
                }
                if (RetryExitButton.Visibility != Visibility.Visible) ExitStatusBanner.Visibility = Visibility.Collapsed;
                UpdateWorkspaceActivation();
            }
        }
    }

    private void ShowExitStatus(string message, bool retry)
    {
        ExitStatusText.Text = message;
        ExitStatusText.Foreground = retry ? Brushes.Firebrick : Brushes.DarkSlateGray;
        ExitStatusBanner.Background = new SolidColorBrush(retry ? Color.FromRgb(255, 241, 241) : Color.FromRgb(239, 246, 255));
        ExitStatusBanner.Visibility = Visibility.Visible;
        RetryExitButton.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RetryExit_Click(object sender, RoutedEventArgs e) => Close();
}
