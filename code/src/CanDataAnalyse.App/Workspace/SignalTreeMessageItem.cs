using System.ComponentModel;
using System.Runtime.CompilerServices;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.App.Localization;

namespace CanDataAnalyse.App.Workspace;

public sealed class SignalTreeMessageItem : INotifyPropertyChanged
{
    private bool _isExpanded;
    private bool _isSearchMatch;
    private bool _isVisible = true;
    private bool _isMissingInLatestLog;
    private string _coverageText = string.Empty;
    private double _coverageOpacity = 1;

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
        private set => SetField(ref _coverageOpacity, value);
    }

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
