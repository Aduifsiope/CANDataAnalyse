using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.App.Localization;

namespace CanDataAnalyse.App.Charting;

public sealed class ChartSignalValueItem : INotifyPropertyChanged
{
    private bool _isVisible;
    private bool _isSelected;
    private string _valueText = "--";
    private string _timeText = string.Empty;
    private string _enumText = string.Empty;
    private string _cursorAValueText = "--";
    private string _cursorBValueText = "--";
    private string _deltaYText = "--";
    private string _yAxisRangeText = "Y: 自动";
    private string _yAxisRangeModeText = "自动";
    private double _lineWidth = 1.5d;
    private string _lineWidthText = "1.5";
    private double _lineWidthPreviewHeight = 1.5d;
    private bool _isYAxisAlignmentReference;
    private bool _isYAxisAlignmentParticipant;
    private string _yAxisAlignmentValueText = string.Empty;
    private string _yAxisAlignmentStepText = string.Empty;
    private string _yAxisAlignmentStatusText = string.Empty;
    private bool _isManualYAxisRange;
    private bool _showYAxisButton = true;
    private bool _isMeasurementVisible;
    private bool _isMeasurementEnabled;
    private string _statisticsText;

    public ChartSignalValueItem(ChartLegendItem legend)
    {
        Key = legend.Key;
        DisplayName = legend.DisplayName;
        SignalName = legend.SignalName;
        Unit = legend.Unit;
        Color = legend.Color;
        _statisticsText = legend.StatisticsText;
        _isVisible = legend.IsVisible;
        ApplyYAxisTickAlignment(legend.YAxisTickAlignment);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ChartSeriesKey Key { get; }

    public string DisplayName { get; }

    public string SignalName { get; }

    public string Unit { get; }

    public string UnitDisplayText => string.IsNullOrWhiteSpace(Unit) ? "--" : Unit;

    public string Color { get; }

    public string StatisticsText
    {
        get => OnlineStatistics?.Invoke() ?? _statisticsText;
        private set => SetField(ref _statisticsText, value);
    }

    internal Func<string>? OnlineStatistics { get; set; }

    public bool IsVisible
    {
        get => _isVisible;
        private set => SetField(ref _isVisible, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        private set => SetField(ref _isSelected, value);
    }

    public string ValueText
    {
        get => _valueText;
        private set => SetField(ref _valueText, value);
    }

    public string TimeText
    {
        get => _timeText;
        private set => SetField(ref _timeText, value);
    }

    public string EnumText
    {
        get => _enumText;
        private set => SetField(ref _enumText, value);
    }

    public string CursorAValueText
    {
        get => _cursorAValueText;
        private set => SetField(ref _cursorAValueText, value);
    }

    public string CursorBValueText
    {
        get => _cursorBValueText;
        private set => SetField(ref _cursorBValueText, value);
    }

    public string DeltaYText
    {
        get => _deltaYText;
        private set => SetField(ref _deltaYText, value);
    }

    public string YAxisRangeText
    {
        get => _yAxisRangeText;
        private set => SetField(ref _yAxisRangeText, value);
    }

    public string YAxisRangeModeText
    {
        get => _yAxisRangeModeText;
        private set => SetField(ref _yAxisRangeModeText, value);
    }

    public double LineWidth
    {
        get => _lineWidth;
        private set => SetField(ref _lineWidth, value);
    }

    public string LineWidthText
    {
        get => _lineWidthText;
        private set => SetField(ref _lineWidthText, value);
    }

    public double LineWidthPreviewHeight
    {
        get => _lineWidthPreviewHeight;
        private set => SetField(ref _lineWidthPreviewHeight, value);
    }

    public bool IsYAxisAlignmentReference
    {
        get => _isYAxisAlignmentReference;
        private set => SetField(ref _isYAxisAlignmentReference, value);
    }

    public bool IsYAxisAlignmentParticipant
    {
        get => _isYAxisAlignmentParticipant;
        set => SetField(ref _isYAxisAlignmentParticipant, value);
    }

    public string YAxisAlignmentValueText
    {
        get => _yAxisAlignmentValueText;
        set => SetField(ref _yAxisAlignmentValueText, value);
    }

    public string YAxisAlignmentStepText
    {
        get => _yAxisAlignmentStepText;
        set => SetField(ref _yAxisAlignmentStepText, value);
    }

    public string YAxisAlignmentStatusText
    {
        get => _yAxisAlignmentStatusText;
        private set => SetField(ref _yAxisAlignmentStatusText, value);
    }

    public bool IsManualYAxisRange
    {
        get => _isManualYAxisRange;
        private set => SetField(ref _isManualYAxisRange, value);
    }

    public bool ShowYAxisButton
    {
        get => _showYAxisButton;
        private set => SetField(ref _showYAxisButton, value);
    }

    public bool IsMeasurementVisible
    {
        get => _isMeasurementVisible;
        private set => SetField(ref _isMeasurementVisible, value);
    }

    public void ApplyLegend(ChartLegendItem legend)
    {
        IsVisible = legend.IsVisible;
        StatisticsText = legend.StatisticsText;
        ApplyYAxisTickAlignment(legend.YAxisTickAlignment);
        UpdateMeasurementVisibility();
        if (!IsVisible)
        {
            ClearValue();
        }
    }

    public void UpdateValue(ChartCursorSample sample)
    {
        ValueText = sample.ValueText;
        TimeText = sample.TimeText;
        EnumText = sample.EnumText is null
            ? string.Empty
            : $" = {sample.EnumText}";
    }

    public void UpdateOnlineValue(double timeSeconds, double value, string? timeText = null)
    {
        ValueText = value.ToString("G6", CultureInfo.CurrentCulture);
        TimeText = timeText ?? timeSeconds.ToString("0.###", CultureInfo.CurrentCulture) + " s";
        EnumText = string.Empty;
    }

    public void UpdateDualCursorValue(ChartDualCursorSeriesMeasurement measurement)
    {
        CursorAValueText = measurement.CursorA?.ValueText ?? "--";
        CursorBValueText = measurement.CursorB?.ValueText ?? "--";
        DeltaYText = measurement.DeltaValue.HasValue
            ? FormatValue(measurement.DeltaValue.Value)
            : "--";
    }

    public void ApplyYAxisRange(
        ChartYAxisRange range,
        bool isSelected)
    {
        IsSelected = isSelected;
        IsManualYAxisRange = range.Mode == ChartYAxisRangeMode.Manual;
        YAxisRangeModeText = IsManualYAxisRange
            ? T("Chart.YAxis.Manual", "手动")
            : T("Chart.YAxis.Auto", "自动");
        YAxisRangeText = range.Mode == ChartYAxisRangeMode.Auto
            ? F(
                "Chart.YAxis.AutoFormat",
                "Y: 自动 {0}..{1}",
                FormatValue(range.Minimum),
                FormatValue(range.Maximum))
            : F(
                "Chart.YAxis.ManualFormat",
                "Y: 手动 {0}..{1}",
                FormatValue(range.Minimum),
                FormatValue(range.Maximum));
    }

    public void SetYAxisButtonVisibility(bool isVisible)
    {
        ShowYAxisButton = isVisible;
    }

    private static string T(string key, string fallback) =>
        LocalizationRuntime.GetStringOrFallback(key, fallback);

    private static string F(string key, string fallback, params object?[] arguments) =>
        LocalizationRuntime.FormatOrFallback(key, fallback, arguments);

    public void ApplyLineWidth(double lineWidth)
    {
        LineWidth = lineWidth;
        LineWidthText = FormatValue(lineWidth);
        LineWidthPreviewHeight = Math.Clamp(lineWidth, 1d, 6d);
    }

    public void ApplyYAxisTickAlignment(ChartYAxisTickAlignment? alignment)
    {
        IsYAxisAlignmentReference = alignment?.IsReference == true;
        IsYAxisAlignmentParticipant = alignment?.IsParticipant == true;
        YAxisAlignmentValueText = alignment is null ? string.Empty : FormatValue(alignment.Value);
        YAxisAlignmentStepText = alignment is null ? string.Empty : FormatValue(alignment.Step);
        YAxisAlignmentStatusText = alignment is null
            ? T("Chart.YAxisAlignment.None", "未对齐")
            : F(
                alignment.IsReference
                    ? "Chart.YAxisAlignment.ReferenceFormat"
                    : "Chart.YAxisAlignment.ValueFormat",
                alignment.IsReference
                    ? "参考 {0} {1}"
                    : "对齐 {0} {1}",
                FormatValue(alignment.Value),
                Unit);
    }

    public void SetMeasurementVisibility(bool isVisible)
    {
        _isMeasurementEnabled = isVisible;
        UpdateMeasurementVisibility();
    }

    public void ClearValue()
    {
        ValueText = "--";
        TimeText = string.Empty;
        EnumText = string.Empty;
        ClearDualCursorValue();
    }

    public void ClearDualCursorValue()
    {
        CursorAValueText = "--";
        CursorBValueText = "--";
        DeltaYText = "--";
    }

    private static string FormatValue(double value) =>
        Math.Abs(value - Math.Round(value)) < 0.0005
            ? Math.Round(value).ToString("0")
            : value.ToString("0.###");

    private void UpdateMeasurementVisibility()
    {
        IsMeasurementVisible = _isMeasurementEnabled && IsVisible;
    }

    private void SetField<T>(
        ref T field,
        T value,
        [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
