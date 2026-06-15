using System.ComponentModel;
using System.Runtime.CompilerServices;
using CanDataAnalyse.Core.Charting;

namespace CanDataAnalyse.App.Charting;

public sealed class ChartSignalValueItem : INotifyPropertyChanged
{
    private bool _isVisible;
    private string _valueText = "--";
    private string _timeText = string.Empty;
    private string _enumText = string.Empty;

    public ChartSignalValueItem(ChartLegendItem legend)
    {
        Key = legend.Key;
        DisplayName = legend.DisplayName;
        SignalName = legend.SignalName;
        Unit = legend.Unit;
        Color = legend.Color;
        StatisticsText = legend.StatisticsText;
        _isVisible = legend.IsVisible;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ChartSeriesKey Key { get; }

    public string DisplayName { get; }

    public string SignalName { get; }

    public string Unit { get; }

    public string Color { get; }

    public string StatisticsText { get; }

    public bool IsVisible
    {
        get => _isVisible;
        private set => SetField(ref _isVisible, value);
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

    public void ApplyLegend(ChartLegendItem legend)
    {
        IsVisible = legend.IsVisible;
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

    public void ClearValue()
    {
        ValueText = "--";
        TimeText = string.Empty;
        EnumText = string.Empty;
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
