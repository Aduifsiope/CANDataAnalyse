using System.ComponentModel;
using System.Runtime.CompilerServices;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.App.Workspace;

public sealed class SignalTreeSignalItem : INotifyPropertyChanged
{
    private bool _isSelected;
    private bool _isSearchMatch;
    private bool _isVisible = true;
    private double _searchOpacity = 1;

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
        internal set => SetField(ref _searchOpacity, value);
    }

    public SelectedSignal ToSelectedSignal() =>
        new(
            Message.Id,
            Message.Format,
            Message.Name,
            Definition.Name,
            Definition.Unit,
            Color,
            true);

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
