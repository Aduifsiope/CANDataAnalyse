using System.ComponentModel;
using System.Runtime.CompilerServices;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.App.CsvTemplates;

public sealed class CsvPreviewRowViewModel : INotifyPropertyChanged
{
    private readonly Core.Domain.CanFrameFormat _frameFormat;
    private readonly Core.Domain.CanFrameKind _frameKind;
    private string _frameFormatText = string.Empty;
    private string _frameKindText = string.Empty;

    public CsvPreviewRowViewModel(CsvPreviewRow row)
    {
        SourceLineNumber = row.SourceLineNumber;
        RelativeTime = FormatTime(row.Frame.TimestampSeconds);
        CanId = $"0x{row.Frame.Id:X}";
        _frameFormat = row.Frame.Format;
        _frameKind = row.Frame.Kind;
        Dlc = row.Frame.Dlc;
        Data = string.Join(" ", row.Frame.Data.Select(value => value.ToString("X2")));
        Channel = row.Channel ?? string.Empty;
        Direction = row.Direction ?? string.Empty;
        RefreshLocalizedText();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public int SourceLineNumber { get; }

    public string RelativeTime { get; }

    public string CanId { get; }

    public string FrameFormat => _frameFormatText;

    public string FrameKind => _frameKindText;

    public int Dlc { get; }

    public string Data { get; }

    public string Channel { get; }

    public string Direction { get; }

    public void RefreshLocalizedText()
    {
        _frameFormatText = _frameFormat == Core.Domain.CanFrameFormat.Standard
            ? T("CsvPreview.StandardFrame", "标准帧")
            : T("CsvPreview.ExtendedFrame", "扩展帧");
        _frameKindText = _frameKind switch
        {
            Core.Domain.CanFrameKind.Data => T("CsvPreview.DataFrame", "数据帧"),
            Core.Domain.CanFrameKind.Remote => T("CsvPreview.RemoteFrame", "远程帧"),
            Core.Domain.CanFrameKind.Error => T("CsvPreview.ErrorFrame", "错误帧"),
            _ => _frameKind.ToString()
        };
        OnPropertyChanged(nameof(FrameFormat));
        OnPropertyChanged(nameof(FrameKind));
    }

    private static string FormatTime(double seconds)
    {
        var time = TimeSpan.FromSeconds(seconds);
        return time.Days > 0
            ? $"{time.Days}d {time:hh\\:mm\\:ss\\.fff}"
            : time.ToString(@"hh\:mm\:ss\.fff");
    }

    private static string T(string key, string fallback) =>
        LocalizationRuntime.GetStringOrFallback(key, fallback);

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
