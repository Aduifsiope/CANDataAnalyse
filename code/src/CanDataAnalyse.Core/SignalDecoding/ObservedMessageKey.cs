using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.SignalDecoding;

public readonly record struct ObservedMessageKey(
    uint MessageId,
    CanFrameFormat MessageFormat);

