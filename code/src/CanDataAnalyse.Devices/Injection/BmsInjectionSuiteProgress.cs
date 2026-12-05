using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("CanDataAnalyse.App")]

namespace CanDataAnalyse.Devices.Injection;

public enum BmsInjectionRunStage
{
    Preparing, Preparation, CheckingPreparation, Injection, Interval, CheckingResponse, SavingItem, Finalizing, Finished,
    WaitingForStart
}

public sealed record BmsInjectionSuiteProgressSnapshot(BmsInjectionRunStage Stage, Guid? TestId, Guid? StepId,
    int CompletedTests, int TotalTests, IReadOnlyList<BmsInjectionStepExecution> Steps,
    BmsInjectionResponseSnapshot? Response, IReadOnlyList<BmsInjectionItemExecution> CompletedItems)
{
    public IReadOnlyList<BmsInjectionPreparationSnapshot> PreparationChecks { get; init; } = [];
    public IReadOnlyList<BmsInjectionResponseSnapshot> Responses { get; init; } = Response is { } response ? [response] : [];
    public IReadOnlyList<Guid> SelectedTestIds { get; init; } = [];
    public decimal? IntervalRemainingMilliseconds { get; init; }
}

// Polling only: no caller callbacks, retained history, device work or disk work under this lock.
public sealed class BmsInjectionSuiteProgressState
{
    private readonly object gate = new();
    private BmsInjectionSuiteProgressSnapshot? latest;
    public BmsInjectionSuiteProgressSnapshot? Latest => Volatile.Read(ref latest);

    internal void Begin(int totalTests)
    {
        lock (gate)
            Volatile.Write(ref latest, new(BmsInjectionRunStage.Preparing, null, null, 0, totalTests,
                Freeze<BmsInjectionStepExecution>([]), null, Freeze<BmsInjectionItemExecution>([])));
    }

    internal void SetStage(BmsInjectionRunStage stage)
    {
        lock (gate)
            if (latest is { } current)
                Volatile.Write(ref latest, current with { Stage = stage });
    }

    internal void Begin(IReadOnlyList<Guid> selected)
    {
        Begin(selected.Count);
        lock (gate) Volatile.Write(ref latest, latest! with { SelectedTestIds = Freeze(selected) });
    }

    internal void UpdateInterval(Guid testId, decimal remaining)
    {
        lock (gate)
            if (latest is { Stage: BmsInjectionRunStage.Interval } current && current.TestId == testId)
                Volatile.Write(ref latest, current with { IntervalRemainingMilliseconds = remaining });
    }

    internal void Report(BmsInjectionRunStage stage, Guid testId, Guid? stepId,
        IReadOnlyList<BmsInjectionStepExecution> steps, BmsInjectionResponseSnapshot? response,
        IReadOnlyList<BmsInjectionPreparationSnapshot>? preparationChecks = null) =>
        ReportResponses(stage, testId, stepId, steps, response is null ? [] : [response], preparationChecks);

    internal void ReportResponses(BmsInjectionRunStage stage, Guid testId, Guid? stepId,
        IReadOnlyList<BmsInjectionStepExecution> steps, IReadOnlyList<BmsInjectionResponseSnapshot> responses,
        IReadOnlyList<BmsInjectionPreparationSnapshot>? preparationChecks = null)
    {
        lock (gate)
        {
            if (latest is not { } current) return;
            // A stage boundary need not rebuild a table whose execution evidence has not changed.
            var frozen = current.TestId == testId && current.Steps.SequenceEqual(steps) ? current.Steps : Freeze(steps);
            responses = Freeze(responses.Where(response => response.TestId == testId));
            var merged = stage == BmsInjectionRunStage.SavingItem ? responses :
                MergeAll(current.TestId == testId ? current.Responses : [], responses);
            Volatile.Write(ref latest, current with { Stage = stage, TestId = testId, StepId = stepId,
                IntervalRemainingMilliseconds = stage == BmsInjectionRunStage.Interval ? current.IntervalRemainingMilliseconds : null,
                PreparationChecks = Freeze(preparationChecks ?? []),
                Steps = frozen, Response = merged.FirstOrDefault(), Responses = merged });
        }
    }

    internal void UpdatePreparation(Guid testId, IReadOnlyList<BmsInjectionPreparationSnapshot> checks)
    {
        lock (gate)
        {
            if (latest is not { } current || current.TestId != testId ||
                current.Stage != BmsInjectionRunStage.CheckingPreparation || current.PreparationChecks.SequenceEqual(checks)) return;
            Volatile.Write(ref latest, current with { PreparationChecks = Freeze(checks) });
        }
    }

    internal void UpdateResponse(Guid testId, BmsInjectionResponseSnapshot? response)
    {
        if (response is not null) UpdateResponses(testId, [response]);
    }

    internal void UpdateResponses(Guid testId, IReadOnlyList<BmsInjectionResponseSnapshot> responses)
    {
        if (responses.Count == 0) return;
        lock (gate)
        {
            if (latest is not { } current || current.TestId != testId ||
                current.Stage is BmsInjectionRunStage.SavingItem or BmsInjectionRunStage.Finalizing or BmsInjectionRunStage.Finished)
                return;
            var merged = MergeAll(current.Responses, responses.Where(response => response.TestId == testId));
            if (merged.SequenceEqual(current.Responses)) return;
            Volatile.Write(ref latest, current with { Response = merged.FirstOrDefault(), Responses = merged });
        }
    }

    internal void Saved(BmsInjectionItemExecution item)
    {
        lock (gate)
        {
            if (latest is not { } current) return;
            var frozen = item with { Steps = Freeze(item.Steps) };
            Volatile.Write(ref latest, current with { CompletedTests = current.CompletedTests + 1,
                CompletedItems = Freeze(current.CompletedItems.Append(frozen)) });
        }
    }

    private static IReadOnlyList<T> Freeze<T>(IEnumerable<T> values) => Array.AsReadOnly(values.ToArray());

    private static IReadOnlyList<BmsInjectionResponseSnapshot> MergeAll(IReadOnlyList<BmsInjectionResponseSnapshot> previous,
        IEnumerable<BmsInjectionResponseSnapshot> responses)
    {
        var merged = previous.ToList();
        foreach (var response in responses)
        {
            var index = merged.FindIndex(check => check.ResponseId == response.ResponseId);
            if (index < 0) merged.Add(response);
            else merged[index] = Merge(merged[index], response)!;
        }
        return Freeze(merged);
    }

    private static BmsInjectionResponseSnapshot? Merge(BmsInjectionResponseSnapshot? previous, BmsInjectionResponseSnapshot? response)
    {
        if (response is null) return previous;
        if (previous is null) return response;
        if (previous.TestId != response.TestId || previous.TriggerStepId != response.TriggerStepId) return previous;
        if (previous.State is not (BmsInjectionResponseState.Passed or BmsInjectionResponseState.Violation or BmsInjectionResponseState.Indeterminate))
            return response;
        if (previous.ContextError is not null || response.ContextError is null) return previous;
        return previous with { ContextError = response.ContextError, ContextEvidence = response.ContextEvidence };
    }
}
