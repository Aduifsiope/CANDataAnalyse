using System.ComponentModel;
using System.Runtime.CompilerServices;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.App.Workspace;

public sealed class SignalTreeMessageItem : INotifyPropertyChanged
{
    private bool _isExpanded;
    private bool _isSearchMatch;
    private bool _isVisible = true;

    public SignalTreeMessageItem(
        CanMessageDefinition definition,
        IEnumerable<SignalTreeSignalItem> signals)
    {
        Definition = definition;
        Signals = Array.AsReadOnly(signals.ToArray());
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public CanMessageDefinition Definition { get; }

    public string Name => Definition.Name;

    public string Header =>
        $"0x{Definition.Id:X}  {Definition.Name}";

    public IReadOnlyList<SignalTreeSignalItem> Signals { get; }

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetField(ref _isExpanded, value);
    }

    public bool IsSearchMatch
    {
        get => _isSearchMatch;
        internal set => SetField(ref _isSearchMatch, value);
    }

    public bool IsVisible
    {
        get => _isVisible;
        internal set => SetField(ref _isVisible, value);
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
