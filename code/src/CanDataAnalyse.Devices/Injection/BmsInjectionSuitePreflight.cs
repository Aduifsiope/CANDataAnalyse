using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Devices.Injection;

public sealed record PreparedBmsInjectionStep(TestInjectionStep Definition,
    BmsInjectionRequest RequestTemplate, TimeSpan DelayAfterPrevious);

public sealed record PreparedBmsInjectionTest(TestInjectionDefinition Definition,
    IReadOnlyList<PreparedBmsInjectionStep> Preparation,
    IReadOnlyList<PreparedBmsInjectionStep> Steps, TimeSpan ResponseLimit);

public sealed class BmsInjectionSuitePlan
{
    private readonly CanDatabase database;

    internal BmsInjectionSuitePlan(TestCaseDefinition original, TestCaseDefinition effective,
        CanDatabase database, string dbcHash, IReadOnlyList<PreparedBmsInjectionTest> tests)
    {
        OriginalDefinition = original; Definition = effective; this.database = database; DbcHash = dbcHash;
        Tests = tests;
        OriginalSnapshotHash = TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(original));
        ExecutionSnapshotHash = TestCaseSerializer.ContentHash(TestCaseSerializer.Serialize(effective));
    }

    public TestCaseDefinition OriginalDefinition { get; }
    public TestCaseDefinition Definition { get; }
    public CanDatabase CreateDatabaseSnapshot() => DetachDatabase(database);
    public string DbcHash { get; }
    public IReadOnlyList<PreparedBmsInjectionTest> Tests { get; }
    public string OriginalSnapshotHash { get; }
    public string ExecutionSnapshotHash { get; }

    internal static CanDatabase DetachDatabase(CanDatabase source) => new(source.Messages.Select(m =>
        new CanMessageDefinition(m.Id, m.Format, m.Name, m.Dlc, m.Transmitter, m.Signals.Select(s =>
            new CanSignalDefinition(s.Name, s.StartBit, s.Length, s.ByteOrder, s.IsSigned, s.Factor, s.Offset,
                s.Minimum, s.Maximum, s.Unit, s.Receivers, s.ValueDescriptions)), m.ProtocolRule, m.CycleTime)));
}

public sealed record BmsInjectionPreflightResult(BmsInjectionSuitePlan? Plan, IReadOnlyList<TestCaseIssue> Issues)
{
    public bool Succeeded => Plan is not null && Issues.Count == 0;
}

// Pure preflight: no device/session, transmission, recording or file I/O is available here.
public static class BmsInjectionSuitePreflight
{
    public static BmsInjectionPreflightResult Prepare(TestCaseDefinition definition, CanDatabase database,
        string actualDbcHash, IReadOnlyDictionary<string, decimal>? injectionOverrides = null,
        IReadOnlyDictionary<string, TestOperand>? parameterOverrides = null, IReadOnlyCollection<Guid>? selectedTestIds = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(database);
        TestCaseDefinition original;
        try { original = TestCaseSerializer.Deserialize(TestCaseSerializer.Serialize(definition)); }
        catch (InvalidDataException)
        { return new(null, Array.AsReadOnly(new[] { new TestCaseIssue("STRUCTURE_INVALID", null, "Definition") })); }
        var frozenDatabase = BmsInjectionSuitePlan.DetachDatabase(database);
        return new Validation(original, frozenDatabase, actualDbcHash).Prepare(injectionOverrides, parameterOverrides, selectedTestIds);
    }

    private sealed class Validation
    {
        private readonly TestCaseDefinition original;
        private readonly CanDatabase database;
        private readonly string dbcHash;
        private readonly List<TestCaseIssue> issues = [];
        private TestCaseDefinition effective;
        private readonly List<PreparedBmsInjectionTest> prepared = [];

        public Validation(TestCaseDefinition original, CanDatabase database, string dbcHash)
        {
            this.original = original;
            this.database = database;
            this.dbcHash = dbcHash;
            effective = original;
        }

        private void Add(string code, string path, Guid? owner = null) => issues.Add(new(code, owner, path));

        public BmsInjectionPreflightResult Prepare(IReadOnlyDictionary<string, decimal>? injectionOverrides,
            IReadOnlyDictionary<string, TestOperand>? parameterOverrides, IReadOnlyCollection<Guid>? selectedIds)
        {
            issues.AddRange(TestCaseValidator.ValidateCommonFields(original, database, dbcHash));
            if (original.FormatVersion != TestCaseDefinition.InjectionFormatVersion) Add("INJECTION_FORMAT_REQUIRED", "FormatVersion");
            if (original.InjectionSuite is not { } suite)
            { Add("INJECTION_SUITE_REQUIRED", "InjectionSuite"); return Result(); }
            if (suite.ProtocolVersion != BmsInjectionParameters.ProtocolVersion) Add("INJECTION_PROTOCOL_UNSUPPORTED", "InjectionSuite.ProtocolVersion");
            if (original.Rules.Count > 0) Add("INJECTION_AND_OBSERVATION_MODES_MIXED", "Rules");

            CheckParameters(suite.Parameters);
            CheckIdentities(suite.Tests);
            var selected = selectedIds?.ToHashSet();
            if (selected is not null && (selected.Count == 0 || selected.Count != selectedIds!.Count ||
                selected.Any(id => !suite.Tests.Any(t => t.Id == id && t.Enabled))))
                Add("INJECTION_SELECTION_INVALID", "InjectionSuite.Tests");
            var enabled = suite.Tests.Where(t => t.Enabled && (selected is null || selected.Contains(t.Id))).ToArray();
            if (enabled.Length == 0) Add("NO_ENABLED_INJECTION_TESTS", "InjectionSuite.Tests");
            if (enabled.Length > 512 || enabled.Sum(t => (long)t.Preparation.Count + t.Steps.Count) > 4096 ||
                enabled.Sum(t => (long)t.PreparationConditions.Count + 1) > 4096)
                Add("INJECTION_RESOURCE_LIMIT", "InjectionSuite.Tests");
            if (enabled.SelectMany(t => t.PreparationConditions.Append(t.Response?.Target))
                .Where(c => c is not null).Select(c => c!.Signal).Distinct().Take(1025).Count() > 1024)
                Add("SIGNAL_RESOURCE_LIMIT", "InjectionSuite.Tests");
            if (issues.Count > 0) return Result();

            // Validate defaults as well: a one-run override must not hide an invalid saved definition.
            foreach (var item in enabled) Compile(item, suite.Tests.ToList().IndexOf(item));
            if (issues.Count > 0) return Result();
            ApplyOverrides(injectionOverrides, parameterOverrides);
            if (issues.Count > 0) return Result();
            effective = effective with { InjectionSuite = effective.InjectionSuite! with
            { Tests = Array.AsReadOnly(effective.InjectionSuite.Tests.Select(t => t with
                { Enabled = t.Enabled && (selected is null || selected.Contains(t.Id)) }).ToArray()) } };
            issues.AddRange(TestCaseValidator.ValidateCommonFields(effective, database, dbcHash));
            CheckParameters(effective.InjectionSuite.Parameters);
            prepared.Clear();
            for (var i = 0; i < effective.InjectionSuite.Tests.Count; i++)
                if (effective.InjectionSuite.Tests[i].Enabled) Compile(effective.InjectionSuite.Tests[i], i);
            return Result();
        }

        private void ApplyOverrides(IReadOnlyDictionary<string, decimal>? injection, IReadOnlyDictionary<string, TestOperand>? business)
        {
            injection = injection?.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            business = business?.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            foreach (var name in injection?.Keys ?? [])
                if (!original.InjectionSuite!.Parameters.Any(p => p.Name == name)) Add("INJECTION_PARAMETER_NOT_FOUND", $"InjectionOverrides[{name}]");
            foreach (var (name, value) in business ?? new Dictionary<string, TestOperand>())
                if (!original.Parameters.Any(p => p.Name == name) || value is null || value.Parameter is not null)
                    Add("PARAMETER_OVERRIDE_INVALID", $"ParameterOverrides[{name}]");
            if (issues.Count > 0) return;
            effective = original with
            {
                Parameters = Array.AsReadOnly(original.Parameters.Select(p => business?.TryGetValue(p.Name, out var value) == true
                    ? p with { DefaultValue = value } : p).ToArray()),
                InjectionSuite = original.InjectionSuite! with
                { Parameters = Array.AsReadOnly(original.InjectionSuite!.Parameters.Select(p => injection?.TryGetValue(p.Name, out var value) == true
                    ? p with { DefaultValue = value } : p).ToArray()) }
            };
        }

        private void CheckParameters(IReadOnlyList<TestInjectionParameter> parameters)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < parameters.Count; i++)
            {
                var p = parameters[i];
                var path = $"InjectionSuite.Parameters[{i}]";
                if (string.IsNullOrWhiteSpace(p.Name)) Add("INJECTION_PARAMETER_NAME_REQUIRED", path + ".Name");
                if (!names.Add(p.Name) || original.Parameters.Any(b => b.Name == p.Name)) Add("PARAMETER_DUPLICATE", path + ".Name");
                if (p.Minimum is { } lower && p.Maximum is { } upper && lower > upper) Add("PARAMETER_RANGE_INVALID", path);
                if (p.Minimum is { } min && p.DefaultValue < min || p.Maximum is { } max && p.DefaultValue > max)
                    Add("INJECTION_PARAMETER_OUT_OF_RANGE", path + ".DefaultValue");
            }
        }

        private void CheckIdentities(IReadOnlyList<TestInjectionDefinition> tests)
        {
            var ids = new HashSet<Guid>();
            for (var i = 0; i < tests.Count; i++)
            {
                var item = tests[i];
                var path = $"InjectionSuite.Tests[{i}]";
                if (!ids.Add(item.Id)) Add("INJECTION_ID_DUPLICATE", path + ".Id", item.Id);
                foreach (var (steps, field) in new[] { (item.Preparation, "Preparation"), (item.Steps, "Steps") })
                    for (var j = 0; j < steps.Count; j++)
                        if (!ids.Add(steps[j].Id)) Add("INJECTION_ID_DUPLICATE", $"{path}.{field}[{j}].Id", item.Id);
            }
        }

        private void Compile(TestInjectionDefinition item, int index)
        {
            var path = $"InjectionSuite.Tests[{index}]";
            if (string.IsNullOrWhiteSpace(item.Name)) Add("INJECTION_NAME_REQUIRED", path + ".Name", item.Id);
            if (item.Steps.Count == 0) Add("INJECTION_STEPS_REQUIRED", path + ".Steps", item.Id);
            var prep = CompileSteps(item, item.Preparation, path + ".Preparation", true);
            var steps = CompileSteps(item, item.Steps, path + ".Steps", false);
            for (var i = 0; i < item.PreparationConditions.Count; i++)
                CheckCondition(item.PreparationConditions[i], $"{path}.PreparationConditions[{i}]", item.Id);
            var limit = TimeSpan.Zero;
            if (item.Response is not { } response) Add("INJECTION_RESPONSE_REQUIRED", path + ".Response", item.Id);
            else
            {
                if (!item.Steps.Any(s => s.Id == response.TriggerStepId))
                    Add("INJECTION_RESPONSE_STEP_NOT_FOUND", path + ".Response.TriggerStepId", item.Id);
                CheckCondition(response.Target, path + ".Response.Target", item.Id);
                limit = Duration(response.ResponseMilliseconds, path + ".Response.ResponseMilliseconds", item.Id);
            }
            prepared.Add(new(item, prep, steps, limit));
        }

        private IReadOnlyList<PreparedBmsInjectionStep> CompileSteps(TestInjectionDefinition item,
            IReadOnlyList<TestInjectionStep> steps, string path, bool preparation)
        {
            var result = new List<PreparedBmsInjectionStep>();
            for (var i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                var field = $"{path}[{i}]";
                var delay = Duration(step.DelayAfterPreviousMilliseconds, field + ".DelayAfterPreviousMilliseconds", item.Id);
                if ((preparation || i == 0) && delay != TimeSpan.Zero) Add("INJECTION_DELAY_NOT_APPLICABLE", field + ".DelayAfterPreviousMilliseconds", item.Id);
                BmsInjectionParameter parameter;
                try { parameter = BmsInjectionParameters.Get(step.ParameterId); }
                catch (ArgumentOutOfRangeException) { Add("INJECTION_PARAMETER_UNKNOWN", field + ".ParameterId", item.Id); continue; }
                if (!Enum.IsDefined(step.Operation)) { Add("INJECTION_OPERATION_INVALID", field + ".Operation", item.Id); continue; }
                if (step.Operation == TestInjectionOperation.Cancel)
                {
                    if (step.Value is not null) Add("INJECTION_CANCEL_VALUE_NOT_APPLICABLE", field + ".Value", item.Id);
                    result.Add(new(step, BmsInjectionRequest.Cancel(step.ParameterId, 0), delay));
                    continue;
                }
                var value = step.Value;
                if (value is null || (value.PhysicalValue.HasValue ? 1 : 0) + (value.RawBytes is not null ? 1 : 0) +
                    (value.Parameter is not null ? 1 : 0) != 1)
                { Add("INJECTION_VALUE_INVALID", field + ".Value", item.Id); continue; }
                var physical = value.PhysicalValue;
                if (value.Parameter is { } name)
                {
                    var named = effective.InjectionSuite!.Parameters.FirstOrDefault(p => p.Name == name);
                    if (named is null) { Add("INJECTION_PARAMETER_NOT_FOUND", field + ".Value.Parameter", item.Id); continue; }
                    if (named.Unit != parameter.Unit) { Add("PARAMETER_UNIT_MISMATCH", field + ".Value.Parameter", item.Id); continue; }
                    physical = named.DefaultValue;
                }
                try
                {
                    var request = value.RawBytes is { } raw ? BmsInjectionRequest.SetRaw(step.ParameterId, raw.ToArray(), 0)
                        : BmsInjectionRequest.Set(step.ParameterId, physical!.Value, 0);
                    result.Add(new(step, request, delay));
                }
                catch (ArgumentOutOfRangeException) { Add("INJECTION_VALUE_OUT_OF_RANGE", field + ".Value", item.Id); }
                catch (ArgumentException) { Add("INJECTION_VALUE_NOT_REPRESENTABLE", field + ".Value", item.Id); }
            }
            return result.AsReadOnly();
        }

        private TimeSpan Duration(TestOperand operand, string path, Guid owner)
        {
            var resolved = operand;
            if (operand.Parameter is { } name)
            {
                var parameter = effective.Parameters.FirstOrDefault(p => p.Name == name);
                if (parameter is null || parameter.Type != TestParameterType.Duration || parameter.Unit != "ms" ||
                    operand.Number is not null || operand.Enumeration is not null)
                { Add("INJECTION_DURATION_INVALID", path, owner); return TimeSpan.Zero; }
                resolved = parameter.DefaultValue;
            }
            if (resolved.Parameter is not null || resolved.Enumeration is not null || resolved.Number is not { } number || !double.IsFinite(number) || number < 0)
            { Add("INJECTION_DURATION_INVALID", path, owner); return TimeSpan.Zero; }
            try
            {
                var ticks = checked((decimal)number * TimeSpan.TicksPerMillisecond);
                if (ticks > long.MaxValue || decimal.Truncate(ticks) != ticks ||
                    (double)(ticks / TimeSpan.TicksPerMillisecond) != number) throw new OverflowException();
                return TimeSpan.FromTicks((long)ticks);
            }
            catch (OverflowException) { Add("INJECTION_DURATION_NOT_REPRESENTABLE", path, owner); return TimeSpan.Zero; }
        }

        private void CheckCondition(TestSignalCondition condition, string path, Guid owner) =>
            issues.AddRange(TestCaseValidator.ValidateCondition(condition, effective.Parameters, database, owner, path));

        private BmsInjectionPreflightResult Result()
        {
            var errors = Array.AsReadOnly(issues.Distinct().ToArray());
            return errors.Count > 0 ? new(null, errors) : new(new BmsInjectionSuitePlan(original, effective, database,
                dbcHash, prepared.AsReadOnly()), errors);
        }
    }
}
