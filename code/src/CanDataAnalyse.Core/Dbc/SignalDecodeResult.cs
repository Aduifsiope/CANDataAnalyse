namespace CanDataAnalyse.Core.Dbc;

public sealed record SignalDecodeResult(
    bool IsSupported,
    double? PhysicalValue,
    string? UnsupportedReason,
    long? RawValue = null);
