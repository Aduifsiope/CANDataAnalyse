using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.Core.ProtocolTesting;

public sealed record TestCaseIssue(string Code, Guid? RuleId, string FieldPath)
{
    public TestParameterUnitMismatch? UnitMismatch { get; init; }
}

public sealed record TestParameterUnitMismatch(string ParameterName, string ActualUnit, string ExpectedUnit, string? AlternativeUnit = null);

public static class TestCaseValidator
{
    public static IReadOnlyList<TestCaseIssue> Validate(TestCaseDefinition definition, CanDatabase database, string actualDbcSha256)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(database);
        var validation = new Validation(definition, database);
        validation.Check(actualDbcSha256);
        return validation.Issues.AsReadOnly();
    }

    public static IReadOnlyList<TestCaseIssue> ValidateCommonFields(TestCaseDefinition definition, CanDatabase database, string actualDbcSha256)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(database);
        var validation = new Validation(definition, database);
        validation.CheckCommon(actualDbcSha256);
        return validation.Issues.AsReadOnly();
    }

    public static IReadOnlyList<TestCaseIssue> ValidateCondition(TestSignalCondition condition,
        IReadOnlyList<TestParameterDefinition> parameters, CanDatabase database, Guid ownerId, string fieldPath)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(database);
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldPath);
        var container = new TestCaseDefinition { Parameters = parameters,
            Rules = [new() { Trigger = condition, Target = condition }] };
        if (TestCaseStructure.GetError(container) is not null)
            return Array.AsReadOnly(new[] { new TestCaseIssue("STRUCTURE_INVALID", ownerId, fieldPath) });
        var validation = new Validation(container, database);
        validation.CheckParameters();
        validation.CheckCondition(condition, fieldPath, ownerId);
        CheckNumber(condition.Value, ".Value");
        if (condition.Comparison is TestComparison.Inside or TestComparison.Outside)
            CheckNumber(condition.UpperValue, ".UpperValue");
        var message = condition.Signal is { } reference ? database.Messages
            .FirstOrDefault(m => m.Id == reference.MessageId && m.Format == reference.Format) : null;
        var signal = message?.Signals.FirstOrDefault(s => s.Name == condition.Signal!.SignalName);
        if (condition.Comparison is TestComparison.Equal or TestComparison.NotEqual && signal?.ValueDescriptions.Count == 0)
            CheckNumber(condition.Tolerance, ".Tolerance");
        var validity = condition.DataValidity.Mode == TestDataValidityMode.Manual
            ? condition.DataValidity.ManualMilliseconds : message?.CycleTime?.Milliseconds ?? 100;
        if (validity is { } milliseconds && !TestConditionComparison.TryDecimal(milliseconds, out _))
            validation.Issues.Add(new("DATA_VALIDITY_PRECISION_UNSUPPORTED", ownerId, fieldPath + ".DataValidity"));
        return validation.Issues.AsReadOnly();

        void CheckNumber(TestOperand? operand, string suffix)
        {
            var resolved = operand?.Parameter is { } name
                ? parameters.FirstOrDefault(p => p.Name == name)?.DefaultValue : operand;
            if (resolved?.Number is { } number && !TestConditionComparison.TryDecimal(number, out _))
                validation.Issues.Add(new("NUMERIC_PRECISION_UNSUPPORTED", ownerId, fieldPath + suffix));
        }
    }

    internal static IReadOnlyList<TestCaseIssue> ValidateParameterDefaults(TestCaseDefinition definition, CanDatabase database)
    {
        var validation = new Validation(definition, database);
        validation.CheckParameters();
        return validation.Issues.AsReadOnly();
    }

    private sealed class Validation(TestCaseDefinition definition, CanDatabase database)
    {
        public List<TestCaseIssue> Issues { get; } = [];
        private readonly Dictionary<string, TestParameterDefinition> parameters = new(StringComparer.Ordinal);

        private void Add(string code, string path, Guid? rule = null) => Issues.Add(new(code, rule, path));

        private void AddUnitMismatch(TestParameterDefinition parameter, string expectedUnit, string path, Guid? rule = null) =>
            Issues.Add(new("PARAMETER_UNIT_MISMATCH", rule, path) { UnitMismatch = new(parameter.Name, parameter.Unit, expectedUnit) });

        public void Check(string actualHash)
        {
            if (!CheckCommon(actualHash)) return;
            if (definition.FormatVersion != TestCaseDefinition.CurrentFormatVersion)
                Add("FORMAT_VERSION_UNSUPPORTED", "FormatVersion");
            var ids = new HashSet<Guid>();
            foreach (var rule in definition.Rules)
            {
                if (!ids.Add(rule.Id)) Add("RULE_ID_DUPLICATE", "Id", rule.Id);
                if (rule.Enabled) CheckRule(rule);
            }
            if (!definition.Rules.Any(r => r.Enabled)) Add("NO_ENABLED_RULES", "Rules");
        }

        public bool CheckCommon(string actualHash)
        {
            if (TestCaseStructure.GetError(definition) is { } structureError)
            {
                Add("STRUCTURE_INVALID", structureError);
                return false;
            }
            if (definition.FormatVersion is not (TestCaseDefinition.CurrentFormatVersion or TestCaseDefinition.InjectionFormatVersion))
                Add("FORMAT_VERSION_UNSUPPORTED", "FormatVersion");
            if (string.IsNullOrWhiteSpace(definition.Name)) Add("NAME_REQUIRED", "Name");
            if (string.IsNullOrWhiteSpace(definition.UserVersion)) Add("VERSION_REQUIRED", "UserVersion");
            if (!DurationValid(definition.EvidenceBeforeMilliseconds)) Add("EVIDENCE_WINDOW_INVALID", "EvidenceBeforeMilliseconds");
            if (!DurationValid(definition.EvidenceAfterMilliseconds)) Add("EVIDENCE_WINDOW_INVALID", "EvidenceAfterMilliseconds");
            if (definition.Dbc is not { } binding || string.IsNullOrWhiteSpace(binding.FileName) || !IsHash(binding.Sha256))
                Add("DBC_BINDING_INVALID", "Dbc");
            else if (binding.RelativePath is { } relative && Path.IsPathRooted(relative)) Add("DBC_BINDING_INVALID", "Dbc.RelativePath");
            else if (!IsHash(actualHash) || !string.Equals(binding.Sha256, actualHash, StringComparison.OrdinalIgnoreCase))
                Add("DBC_BINDING_CHANGED", "Dbc.Sha256");
            if (database.Messages.Count == 0) Add("DBC_EMPTY", "Dbc");

            CheckParameters();
            return true;
        }

        public void CheckParameters()
        {
            for (var index = 0; index < definition.Parameters.Count; index++)
            {
                var parameter = definition.Parameters[index];
                var path = $"Parameters[{index}]";
                if (string.IsNullOrWhiteSpace(parameter.Name)) Add("PARAMETER_NAME_REQUIRED", path + ".Name");
                else if (!parameters.TryAdd(parameter.Name, parameter)) Add("PARAMETER_DUPLICATE", path + ".Name");
                CheckParameter(parameter, path);
            }
        }

        private void CheckParameter(TestParameterDefinition parameter, string path)
        {
            if (!Enum.IsDefined(parameter.Type))
            {
                Add("SEMANTIC_CODE_INVALID", path + ".Type");
                return;
            }
            if (parameter.DefaultValue.Parameter is not null)
            {
                Add("PARAMETER_REFERENCE_NOT_ALLOWED", path + ".DefaultValue");
                return;
            }
            var signal = parameter.Type == TestParameterType.DbcEnum ? Bind(parameter.EnumSignal, path + ".EnumSignal", null) : null;
            var number = Operand(parameter.DefaultValue, parameter.Type, signal, parameter.EnumSignal,
                parameter.Unit, path + ".DefaultValue", null, allowReference: false);
            if (parameter.Type == TestParameterType.Duration && parameter.Unit != "ms")
                AddUnitMismatch(parameter, "ms", path + ".Unit");
            if (parameter.Type == TestParameterType.DbcEnum)
            {
                if (parameter.Minimum is not null || parameter.Maximum is not null || !string.IsNullOrEmpty(parameter.Unit))
                    Add("ENUM_PARAMETER_FIELDS_INVALID", path);
                return;
            }
            if (parameter.Minimum is { } min && !double.IsFinite(min) ||
                parameter.Maximum is { } max && !double.IsFinite(max) ||
                parameter.Minimum is { } lower && parameter.Maximum is { } upper && lower > upper)
                Add("PARAMETER_RANGE_INVALID", path);
            if (number is { } value && (parameter.Minimum is { } lo && value < lo || parameter.Maximum is { } hi && value > hi))
                Add("PARAMETER_OUT_OF_RANGE", path + ".DefaultValue");
        }

        private void CheckRule(TestRuleDefinition rule)
        {
            if (string.IsNullOrWhiteSpace(rule.Name)) Add("RULE_NAME_REQUIRED", "Name", rule.Id);
            if (!Enum.IsDefined(rule.TriggerMode)) Add("SEMANTIC_CODE_INVALID", "TriggerMode", rule.Id);
            if (!Enum.IsDefined(rule.InitialCondition)) Add("SEMANTIC_CODE_INVALID", "InitialCondition", rule.Id);
            if (!Enum.IsDefined(rule.AssertionMode)) Add("SEMANTIC_CODE_INVALID", "AssertionMode", rule.Id);
            CheckCondition(rule.Trigger, "Trigger", rule.Id);
            for (var i = 0; i < rule.Preconditions.Count; i++) CheckCondition(rule.Preconditions[i], $"Preconditions[{i}]", rule.Id);
            CheckCondition(rule.Target, "Target", rule.Id);
            Operand(rule.HoldMilliseconds, TestParameterType.Duration, null, null, "ms", "HoldMilliseconds", rule.Id);
            if (rule.AssertionMode == TestAssertionMode.ContinuousHold)
            {
                if (rule.ContinuousMilliseconds is null)
                    Add("CONTINUOUS_DURATION_REQUIRED", "ContinuousMilliseconds", rule.Id);
                else if (Operand(rule.ContinuousMilliseconds, TestParameterType.Duration, null, null, "ms", "ContinuousMilliseconds", rule.Id) is <= 0)
                    Add("CONTINUOUS_DURATION_MUST_BE_POSITIVE", "ContinuousMilliseconds", rule.Id);
                if (rule.ResponseMilliseconds is not null || rule.ResponseSatisfaction is not null || rule.RetriggerPolicy is not null)
                    Add("RESPONSE_CONFIGURATION_NOT_APPLICABLE", "Response", rule.Id);
            }
            else if (rule.ContinuousMilliseconds is not null)
                Add("CONTINUOUS_CONFIGURATION_NOT_APPLICABLE", "ContinuousMilliseconds", rule.Id);
            if (rule.AssertionMode == TestAssertionMode.ContinuousConstraint)
            {
                if (rule.ResponseMilliseconds is not null || rule.ResponseSatisfaction is not null || rule.RetriggerPolicy is not null)
                    Add("RESPONSE_CONFIGURATION_NOT_APPLICABLE", "Response", rule.Id);
            }
            if (rule.AssertionMode == TestAssertionMode.TimedResponse)
            {
                if (rule.ResponseMilliseconds is null || rule.ResponseSatisfaction is null || rule.RetriggerPolicy is null)
                    Add("RESPONSE_CONFIGURATION_REQUIRED", "Response", rule.Id);
                else
                {
                    Operand(rule.ResponseMilliseconds, TestParameterType.Duration, null, null, "ms", "ResponseMilliseconds", rule.Id);
                    if (!Enum.IsDefined(rule.ResponseSatisfaction.Value) || !Enum.IsDefined(rule.RetriggerPolicy.Value))
                        Add("SEMANTIC_CODE_INVALID", "Response", rule.Id);
                }
            }
        }

        public void CheckCondition(TestSignalCondition condition, string path, Guid id)
        {
            var signal = Bind(condition.Signal, path + ".Signal", id);
            var isEnum = signal?.ValueDescriptions.Count > 0;
            if (!Enum.IsDefined(condition.Comparison)) Add("SEMANTIC_CODE_INVALID", path + ".Comparison", id);
            if (isEnum && condition.Comparison is not (TestComparison.Equal or TestComparison.NotEqual))
                Add("ENUM_COMPARISON_UNSUPPORTED", path + ".Comparison", id);
            var value = Operand(condition.Value, isEnum ? TestParameterType.DbcEnum : TestParameterType.Number,
                signal, condition.Signal, signal?.Unit ?? string.Empty, path + ".Value", id);
            if (condition.Comparison is TestComparison.Inside or TestComparison.Outside)
            {
                var upper = Operand(condition.UpperValue, TestParameterType.Number, signal, condition.Signal,
                    signal?.Unit ?? string.Empty, path + ".UpperValue", id);
                if (value is { } lo && upper is { } hi && lo > hi) Add("INTERVAL_INVALID", path, id);
            }
            if (!isEnum && condition.Comparison is TestComparison.Equal or TestComparison.NotEqual)
            {
                var tolerance = Operand(condition.Tolerance, TestParameterType.Number, signal, condition.Signal,
                    signal?.Unit ?? string.Empty, path + ".Tolerance", id);
                if (tolerance is < 0) Add("TOLERANCE_INVALID", path + ".Tolerance", id);
            }
            var validity = condition.DataValidity;
            if (!Enum.IsDefined(validity.Mode) || validity.Mode == TestDataValidityMode.Manual &&
                (validity.ManualMilliseconds is not { } manual || !DurationValid(manual)))
                Add("DATA_VALIDITY_INVALID", path + ".DataValidity", id);
            if (validity.Mode == TestDataValidityMode.Automatic && condition.Signal is { } reference)
            {
                var message = database.Messages.FirstOrDefault(m => m.Id == reference.MessageId && m.Format == reference.Format);
                if (message?.CycleTime?.Milliseconds > TimeSpan.MaxValue.TotalMilliseconds)
                    Add("DATA_VALIDITY_INVALID", path + ".DataValidity", id);
            }
        }

        private CanSignalDefinition? Bind(TestSignalReference? reference, string path, Guid? rule)
        {
            if (reference is null)
            {
                Add("SIGNAL_REQUIRED", path, rule);
                return null;
            }
            if (!Enum.IsDefined(reference.Format) || reference.RequiredProtocol is { } protocol && !Enum.IsDefined(protocol))
                Add("SEMANTIC_CODE_INVALID", path, rule);
            var messages = database.Messages.Where(m => m.Id == reference.MessageId && m.Format == reference.Format).ToArray();
            var signal = messages.Length == 1 ? messages[0].Signals.Where(s => s.Name == reference.SignalName).ToArray() : [];
            if (signal.Length != 1 || reference.MessageId > 0x1FFFFFFF ||
                reference.Format == CanFrameFormat.Standard && reference.MessageId > 0x7FF ||
                messages[0].Name == "VECTOR__INDEPENDENT_SIG_MSG")
            {
                Add("SIGNAL_NOT_FOUND", path, rule);
                return null;
            }
            if (messages[0].Name != reference.MessageName || messages[0].ProtocolRule.RequiredProtocol != reference.RequiredProtocol || signal[0].Unit != reference.Unit)
                Add("SIGNAL_BINDING_CHANGED", path, rule);
            if (signal[0].Length is < 1 or > 64 || !double.IsFinite(signal[0].Factor) || !double.IsFinite(signal[0].Offset))
                Add("SIGNAL_DEFINITION_INVALID", path, rule);
            return signal[0];
        }

        private double? Operand(TestOperand? operand, TestParameterType type, CanSignalDefinition? signal,
            TestSignalReference? reference, string unit, string path, Guid? rule, bool allowReference = true)
        {
            if (operand is null || (operand.Number.HasValue ? 1 : 0) + (operand.Enumeration is not null ? 1 : 0) +
                (operand.Parameter is not null ? 1 : 0) != 1)
            {
                Add("VALUE_INVALID", path, rule);
                return null;
            }
            if (operand.Parameter is { } name)
            {
                if (!allowReference) { Add("PARAMETER_REFERENCE_NOT_ALLOWED", path, rule); return null; }
                if (!parameters.TryGetValue(name, out var parameter)) { Add("PARAMETER_NOT_FOUND", path, rule); return null; }
                if (parameter.Type != type) { Add("PARAMETER_TYPE_MISMATCH", path, rule); return null; }
                if (type == TestParameterType.DbcEnum && parameter.EnumSignal != reference)
                    Add("PARAMETER_ENUM_BINDING_MISMATCH", path, rule);
                if (type != TestParameterType.DbcEnum && parameter.Unit != unit)
                    AddUnitMismatch(parameter, unit, path, rule);
                return Operand(parameter.DefaultValue, type, signal, reference, unit, path, rule, allowReference: false);
            }
            if (type == TestParameterType.DbcEnum)
            {
                if (operand.Enumeration is not { } enumeration || signal is null ||
                    !signal.ValueDescriptions.Any(v => v.RawValue == enumeration.RawValue && v.Text == enumeration.Name))
                    Add("ENUM_MAPPING_CHANGED", path, rule);
                return null;
            }
            if (operand.Number is not { } number || !double.IsFinite(number) || type == TestParameterType.Duration && !DurationValid(number))
            {
                Add("VALUE_INVALID", path, rule);
                return null;
            }
            return number;
        }

        private static bool IsHash(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
        private static bool DurationValid(double value) => double.IsFinite(value) && value >= 0 && value <= TimeSpan.MaxValue.TotalMilliseconds;
    }
}

internal static class TestCaseStructure
{
    public static string? GetError(TestCaseDefinition definition)
    {
        if (definition.Id == Guid.Empty || definition.Name is null || definition.Description is null || definition.UserVersion is null ||
            definition.Parameters is null || definition.Rules is null) return "Definition";
        if (definition.InjectionSuite is not null && definition.FormatVersion != TestCaseDefinition.InjectionFormatVersion)
            return "InjectionSuite.FormatVersion";
        foreach (var parameter in definition.Parameters)
            if (parameter is null || parameter.Name is null || parameter.Description is null || parameter.Unit is null || parameter.DefaultValue is null)
                return "Parameters";
        foreach (var rule in definition.Rules)
        {
            if (rule is null || rule.Id == Guid.Empty || rule.Name is null || rule.Description is null ||
                rule.HoldMilliseconds is null || rule.Preconditions is null || !ValidCondition(rule.Trigger) || !ValidCondition(rule.Target) ||
                rule.Preconditions.Any(c => !ValidCondition(c))) return "Rules";
        }
        return InjectionError(definition.InjectionSuite);
    }

    private static string? InjectionError(TestInjectionSuite? suite)
    {
        if (suite is null) return null;
        if (suite.ProtocolVersion is null || suite.Parameters is null || suite.Tests is null || suite.DataAvailability is null) return "InjectionSuite";
        if (suite.Parameters.Any(p => p is null || p.Name is null || p.Unit is null || p.Description is null))
            return "InjectionSuite.Parameters";
        var responseIds = new HashSet<Guid>();
        for (var i = 0; i < suite.Tests.Count; i++)
        {
            var item = suite.Tests[i];
            var path = $"InjectionSuite.Tests[{i}]";
            if (item is null || item.Id == Guid.Empty || item.Name is null || item.Preparation is null ||
                item.Steps is null || item.PreparationTimeoutMilliseconds is null || item.PreparationConditions is null || item.PreparationConditions.Any(c => !ValidCondition(c)))
                return path;
            if (item.Preparation.Concat(item.Steps).Any(s => s is null || s.Id == Guid.Empty || s.DelayAfterPreviousMilliseconds is null))
                return path + ".Steps";
            if (item.Responses is null || item.Responses.Any(response => response is null ||
                !ValidCondition(response.Target) || response.ResponseMilliseconds is null))
                return path + ".Responses";
            for (var j = 0; j < item.Responses.Count; j++)
            {
                var response = item.Responses[j];
                if (response.Id == Guid.Empty || !responseIds.Add(response.Id))
                    return $"{path}.Responses[{j}].Id";
                if (response.TriggerStepId != Guid.Empty && !item.Steps.Any(step => step.Id == response.TriggerStepId))
                    return $"{path}.Responses[{j}].TriggerStepId";
            }
        }
        return null;
    }

    private static bool ValidCondition(TestSignalCondition? condition) =>
        condition is not null && condition.Value is not null && condition.Tolerance is not null && condition.DataValidity is not null;
}
