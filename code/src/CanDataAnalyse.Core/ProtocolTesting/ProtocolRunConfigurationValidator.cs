using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.ProtocolTesting;

public static class ProtocolRunConfigurationValidator
{
    public static IReadOnlyList<TestCaseIssue> Validate(TestCaseDefinition definition, CanDatabase database, string dbcHash,
        IReadOnlyDictionary<string, TestOperand>? overrides = null, bool collectTriggerAudits = true)
    {
        ArgumentNullException.ThrowIfNull(definition); ArgumentNullException.ThrowIfNull(database);
        if (TestCaseStructure.GetError(definition) is not null) return TestCaseValidator.Validate(definition, database, dbcHash);
        try
        {
            var frozen = ProtocolRunParameters.Freeze(definition, overrides);
            return ValidateFrozen(definition, frozen.Definition, frozen.Parameters, database, dbcHash, collectTriggerAudits);
        }
        catch (ProtocolTestConfigurationException exception) { return exception.Issues; }
    }

    internal static IReadOnlyList<TestCaseIssue> ValidateFrozen(TestCaseDefinition original, TestCaseDefinition effective,
        IReadOnlyList<ProtocolRunParameter> parameters, CanDatabase database, string dbcHash, bool collectTriggerAudits)
    {
        var issues = TestCaseValidator.Validate(effective, database, dbcHash).ToList();
        for (var index = 0; index < parameters.Count; index++)
        {
            if (parameters[index].Source != ProtocolRunParameterSource.Override) continue;
            var path = $"Parameters[{index}].DefaultValue";
            for (var i = 0; i < issues.Count; i++)
                if (issues[i].FieldPath == path) issues[i] = issues[i] with { FieldPath = $"ParameterOverrides[{parameters[index].Name}]" };
        }
        if (parameters.Any(p => p.Source == ProtocolRunParameterSource.Override))
            issues.AddRange(TestCaseValidator.ValidateParameterDefaults(original, database));
        foreach (var rule in effective.Rules.Where(r => r.Enabled))
        {
            var hold = Resolve(rule.HoldMilliseconds)?.Number;
            if (rule.AssertionMode == TestAssertionMode.ContinuousHold)
                Duration(rule.ContinuousMilliseconds, rule.Id, "ContinuousMilliseconds");
            if (rule.AssertionMode == TestAssertionMode.TimedResponse)
            {
                if (rule.RetriggerPolicy != TestRetriggerPolicy.Independent && hold > 0)
                    issues.Add(new("RETRIGGER_HOLD_NOT_IMPLEMENTED", rule.Id, "HoldMilliseconds"));
                if (rule.RetriggerPolicy == TestRetriggerPolicy.IgnoreOverlap && !collectTriggerAudits)
                    issues.Add(new("RETRIGGER_AUDIT_CONSUMER_REQUIRED", rule.Id, "RetriggerPolicy"));
                Duration(rule.ResponseMilliseconds, rule.Id, "ResponseMilliseconds");
            }
            Duration(rule.HoldMilliseconds, rule.Id, "HoldMilliseconds");
            if (hold > 0 && !collectTriggerAudits) issues.Add(new("TRIGGER_AUDIT_CONSUMER_REQUIRED", rule.Id, "HoldMilliseconds"));
            Condition(rule.Trigger, rule.Id, "Trigger"); Condition(rule.Target, rule.Id, "Target");
            for (var i = 0; i < rule.Preconditions.Count; i++) Condition(rule.Preconditions[i], rule.Id, $"Preconditions[{i}]");
        }
        if (effective.Rules.Count(r => r.Enabled) > 512) issues.Add(new("RULE_RESOURCE_LIMIT", null, "Rules"));
        if (effective.Rules.Where(r => r.Enabled).Sum(r => 2L + r.Preconditions.Count) > 4096) issues.Add(new("CONDITION_RESOURCE_LIMIT", null, "Rules"));
        if (effective.Rules.Where(r => r.Enabled).SelectMany(r => new[] { r.Trigger, r.Target }.Concat(r.Preconditions))
            .Select(c => c.Signal).Distinct().Take(1025).Count() > 1024) issues.Add(new("SIGNAL_RESOURCE_LIMIT", null, "Rules"));
        return Array.AsReadOnly(issues.Distinct().ToArray());

        TestOperand? Resolve(TestOperand? operand) => operand?.Parameter is { } name
            ? effective.Parameters.FirstOrDefault(p => p.Name == name)?.DefaultValue : operand;
        void Duration(TestOperand? operand, Guid rule, string path)
        {
            if (Resolve(operand)?.Number is { } value && !ProtocolReplayEngine.TryDuration(value, out _))
                issues.Add(new("DURATION_PRECISION_UNSUPPORTED", rule, path));
        }
        void Condition(TestSignalCondition condition, Guid rule, string path)
        {
            var signal = condition.Signal is { } reference ? database.Messages.FirstOrDefault(m => m.Id == reference.MessageId && m.Format == reference.Format)?
                .Signals.FirstOrDefault(s => s.Name == reference.SignalName) : null;
            Number(condition.Value, path + ".Value");
            if (condition.Comparison is TestComparison.Inside or TestComparison.Outside)
                Number(condition.UpperValue, path + ".UpperValue");
            if (condition.Comparison is TestComparison.Equal or TestComparison.NotEqual && signal?.ValueDescriptions.Count == 0)
                Number(condition.Tolerance, path + ".Tolerance");
            void Number(TestOperand? operand, string field)
            {
                if (Resolve(operand)?.Number is { } value && !ProtocolReplayEngine.TryDecimal(value, out _))
                    issues.Add(new("NUMERIC_PRECISION_UNSUPPORTED", rule, field));
            }
        }
    }
}
