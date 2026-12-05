using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.Devices.Injection;

public enum BmsInjectionPreparationState { Missing, Expired, Invalid, Mismatched, Passed }

public sealed record BmsInjectionPreparationSnapshot(int ConditionIndex, TestSignalCondition Condition,
    BmsInjectionPreparationState State, ResolvedTestDataValidity DataValidity,
    decimal? ObservationSeconds, BmsInjectionResponseSample? Sample);
