using System.ComponentModel;
using System.Runtime.CompilerServices;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.App.Localization;

namespace CanDataAnalyse.App.Workspace;

public sealed class SignalTreeSignalItem : INotifyPropertyChanged
{
    private bool _isSelected;
    private bool _isSearchMatch;
    private bool _isVisible = true;
    private double _searchOpacity = 1;
    private bool _isMissingInLatestLog;
    private string _coverageText = string.Empty;
    private double _coverageOpacity = 1;

    public SignalTreeSignalItem(
        CanMessageDefinition message,
        CanSignalDefinition signal,
        string color)
    {
        Message = message;
        Definition = signal;
        Color = color;
        Key = new ChartSeriesKey(message.Id, message.Format, signal.Name);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public CanMessageDefinition Message { get; }

    public CanSignalDefinition Definition { get; }

    public ChartSeriesKey Key { get; }

    public string Name => Definition.Name;

    public string Unit => Definition.Unit;

    public string Color { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    public bool IsVisible
    {
        get => _isVisible;
        internal set => SetField(ref _isVisible, value);
    }

    public bool IsSearchMatch
    {
        get => _isSearchMatch;
        internal set => SetField(ref _isSearchMatch, value);
    }

    public double SearchOpacity
    {
        get => _searchOpacity;
        internal set
        {
            if (SetField(ref _searchOpacity, value))
            {
                OnPropertyChanged(nameof(DisplayOpacity));
            }
        }
    }

    public bool IsMissingInLatestLog
    {
        get => _isMissingInLatestLog;
        private set => SetField(ref _isMissingInLatestLog, value);
    }

    public string CoverageText
    {
        get => _coverageText;
        private set => SetField(ref _coverageText, value);
    }

    public double CoverageOpacity
    {
        get => _coverageOpacity;
        private set
        {
            if (SetField(ref _coverageOpacity, value))
            {
                OnPropertyChanged(nameof(DisplayOpacity));
            }
        }
    }

    public double DisplayOpacity => Math.Min(SearchOpacity, CoverageOpacity);

    public SelectedSignal ToSelectedSignal() =>
        new(
            Message.Id,
            Message.Format,
            Message.Name,
            Definition.Name,
            Definition.Unit,
            Color,
            true);

    internal void SetMissingInLatestLog(bool isMissing)
    {
        IsMissingInLatestLog = isMissing;
        CoverageText = isMissing ? MissingText() : string.Empty;
        CoverageOpacity = isMissing ? 0.45 : 1;
    }

    internal void RefreshLocalizedText()
    {
        CoverageText = IsMissingInLatestLog ? MissingText() : string.Empty;
    }

    private static string MissingText() =>
        LocalizationRuntime.GetStringOrFallback(
            "Coverage.Missing",
            "日志中未出现");

    private bool SetField<T>(
        ref T field,
        T value,
        [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged(string? propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
