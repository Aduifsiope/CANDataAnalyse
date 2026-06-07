using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.App.CsvTemplates;

public sealed class CsvPreviewRowViewModel
{
    public CsvPreviewRowViewModel(CsvPreviewRow row)
    {
        SourceLineNumber = row.SourceLineNumber;
        RelativeTime = FormatTime(row.Frame.TimestampSeconds);
        CanId = $"0x{row.Frame.Id:X}";
        FrameFormat = row.Frame.Format == Core.Domain.CanFrameFormat.Standard ? "标准帧" : "扩展帧";
        FrameKind = row.Frame.Kind switch
        {
            Core.Domain.CanFrameKind.Data => "数据帧",
            Core.Domain.CanFrameKind.Remote => "远程帧",
            Core.Domain.CanFrameKind.Error => "错误帧",
            _ => row.Frame.Kind.ToString()
        };
        Dlc = row.Frame.Dlc;
        Data = string.Join(" ", row.Frame.Data.Select(value => value.ToString("X2")));
        Channel = row.Channel ?? string.Empty;
        Direction = row.Direction ?? string.Empty;
    }

    public int SourceLineNumber { get; }

    public string RelativeTime { get; }

    public string CanId { get; }

    public string FrameFormat { get; }

    public string FrameKind { get; }

    public int Dlc { get; }

    public string Data { get; }

    public string Channel { get; }

    public string Direction { get; }

    private static string FormatTime(double seconds)
    {
        var time = TimeSpan.FromSeconds(seconds);
        return time.Days > 0
            ? $"{time.Days}d {time:hh\\:mm\\:ss\\.fff}"
            : time.ToString(@"hh\:mm\:ss\.fff");
    }
}
