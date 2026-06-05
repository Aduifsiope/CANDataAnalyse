namespace CanDataAnalyse.Core.Domain;

public sealed record SelectedSignal(
    uint MessageId,
    CanFrameFormat MessageFormat,
    string MessageName,
    string SignalName,
    string Unit,
    string Color,
    bool IsVisible);
