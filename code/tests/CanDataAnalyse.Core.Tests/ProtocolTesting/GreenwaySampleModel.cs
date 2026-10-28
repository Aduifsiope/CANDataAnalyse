using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.Core.Tests.ProtocolTesting;

internal sealed record GreenwayFrame(decimal Time, uint Id, byte[] Data, string Key, int Channel = 1, string Direction = "Rx")
{
    public string Hex => string.Join(" ", Data.Select(value => value.ToString("X2", CultureInfo.InvariantCulture)));
    public string Asc => $"{Time.ToString("0.0000000", CultureInfo.InvariantCulture)} {Channel} {Id:X} {Direction} d {Data.Length} {Hex}".TrimEnd();
}

internal sealed record GreenwayExpected(ProtocolAssertionVerdict Verdict, string Reason, decimal Trigger, string TriggerKey,
    decimal Observation, string? TargetKey = null, decimal? Numeric = null, long? Raw = null, decimal? Age = null,
    decimal? Confirmation = null, decimal? Deadline = null, string[]? PreconditionKeys = null, decimal[]? PreconditionValues = null);
internal sealed record GreenwayAudit(ProtocolTriggerAuditKind Kind, string Reason, decimal Trigger, decimal End, string TriggerKey);
internal sealed record GreenwayScenario(string Code, string Title, string Feature, TestCaseDefinition Definition,
    IReadOnlyList<GreenwayFrame> Frames, IReadOnlyList<GreenwayExpected> Expected, IReadOnlyList<GreenwayAudit> Audits);

internal static partial class GreenwaySamples
{
    public const string DbcName = "Greenway_Matrix_Protocol.dbc";
    public const string DbcSha = "3eec96526237bc9f8ebcfdb460f18d8ed4320c55a252f20b1267ee4844a13259";
    public const int HeaderLines = 4;
    public static string RepositoryRoot
    {
        get
        {
            var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "assets", "protocol-tests", "greenway-m24", DbcName))) directory = directory.Parent;
            return directory?.FullName ?? throw new DirectoryNotFoundException("Greenway sample source not found.");
        }
    }
    public static string Root => Path.Combine(RepositoryRoot, "assets", "protocol-tests", "greenway-m24");
    public static string DbcPath => Path.Combine(Root, DbcName);
    public static JsonSerializerOptions JsonOptions { get; } = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    public static Guid Identity(string key) => new(SHA256.HashData(Encoding.UTF8.GetBytes("greenway-m24-v1/" + key)).AsSpan(0, 16));
    public static TestSignalReference Signal(uint id, string message, string name, string unit = "") => new(id, CanFrameFormat.Standard, null, message, name, unit);
    public static readonly TestSignalReference Charge = Signal(0x201, "BMS_BasicInformation2_BMS_A", "BMS_ChargeStatus");
    public static readonly TestSignalReference Mos = Signal(0x201, "BMS_BasicInformation2_BMS_A", "BMS_ChargeMosStatus");
    public static readonly TestSignalReference DischargeMos = Signal(0x201, "BMS_BasicInformation2_BMS_A", "BMS_DischargeMosStatus");
    public static readonly TestSignalReference Voltage = Signal(0x101, "BMS_BasicInformation1_BMS_A", "BMS_PackVoltage", "V");
    public static readonly TestSignalReference VoltageB = Signal(0x111, "BMS_BasicInformation1_BMS_B", "BMS_PackVoltage", "V");
    public static readonly TestSignalReference Current = Signal(0x101, "BMS_BasicInformation1_BMS_A", "BMS_Current", "A");
    public static readonly TestSignalReference Temperature = Signal(0x401, "BMS_BasicInformation3_BMS_A", "BMS_MaxCellTemperature", "degC");
    public static readonly TestSignalReference Soc = Signal(0x401, "BMS_BasicInformation3_BMS_A", "BMS_SOC");
    public static readonly TestSignalReference Lock = Signal(0x202, "ECM_GeneralInformation1", "ECM_ElectricLockStatus");
    public static readonly TestSignalReference Stage = Signal(0x601, "BMS_SN_INFORMATION_BMS_A", "BMS_SNFrameIndex");
    public static readonly TestSignalReference SnCode = Signal(0x601, "BMS_SN_INFORMATION_BMS_A", "BMS_SNCode");
    public static readonly TestSignalReference Permit = Signal(0x501, "BMS_ChargeRequest_BMS_A", "BMS_ControlChargerOutputState");
    public const string PermitText = "Charger is permitted to charge";

    public static TestSignalCondition Number(TestSignalReference signal, double value, TestComparison comparison = TestComparison.Equal) =>
        new() { Signal = signal, Value = TestOperand.Numeric(value), Comparison = comparison };
    public static TestSignalCondition Enum(TestSignalReference signal, long value, string text, TestComparison comparison = TestComparison.Equal) =>
        new() { Signal = signal, Value = TestOperand.Enum(value, text), Comparison = comparison };
    public static TestSignalCondition Manual(TestSignalCondition condition, double milliseconds) => condition with { DataValidity = new() { Mode = TestDataValidityMode.Manual, ManualMilliseconds = milliseconds } };
    public static TestRuleDefinition Rule() => new() { Name = "Charge entry checks voltage", Trigger = Enum(Charge, 1, "Charging"), Target = Number(Voltage, 60, TestComparison.GreaterOrEqual) };
    public static TestRuleDefinition Response(TestRuleDefinition rule, TestResponseSatisfaction satisfaction = TestResponseSatisfaction.ReceiveExpectedValue, double ms = 50,
        TestRetriggerPolicy retrigger = TestRetriggerPolicy.Independent) => rule with
    { AssertionMode = TestAssertionMode.TimedResponse, ResponseMilliseconds = TestOperand.Numeric(ms), ResponseSatisfaction = satisfaction, RetriggerPolicy = retrigger, Target = Enum(Mos, 1, "ON") };
    public static GreenwayScenario Scenario(string code, string title, string feature, TestRuleDefinition rule, GreenwayFrame[] frames,
        GreenwayExpected[] expected, GreenwayAudit[]? audits = null, TestParameterDefinition[]? parameters = null) => new(code, title, feature,
        new() { Id = Identity(code), Name = code + " " + title, Description = "SYNTHETIC offline boundary: " + feature, UserVersion = "1.0",
            Dbc = new(DbcName, DbcSha, "../../" + DbcName), EvidenceBeforeMilliseconds = 10, EvidenceAfterMilliseconds = 10,
            Parameters = parameters ?? [], Rules = [rule with { Id = Identity(code + "/rule"), Name = code + " " + title }] }, frames, expected, audits ?? []);

    // These byte layouts are written from the supplied DBC, independently of the production encoder/decoder.
    public static GreenwayFrame Status(decimal time, bool charge, string key, bool mos = false, bool discharge = false) =>
        new(time, 0x201, [0xD8, 0x0E, 0x74, 0x0E, 1, 2, charge ? (byte)1 : (byte)0, (byte)((mos ? 1 : 0) | (discharge ? 2 : 0))], key);
    public static GreenwayFrame Pack(decimal time, decimal voltage, string key, decimal current = 0, uint id = 0x101)
    {
        var v = checked((ushort)(voltage * 10)); var c = unchecked((ushort)checked((short)(current * 10)));
        return new(time, id, [(byte)v, (byte)(v >> 8), (byte)c, (byte)(c >> 8), 0xE8, 3, 20, 0], key);
    }
    public static GreenwayFrame Temp(decimal time, byte soc, string key, byte rawTemperature = 65) => new(time, 0x401, [soc, rawTemperature, 60, 70, 0x90, 1, 10, 0], key);
    public static GreenwayFrame Locked(decimal time, bool locked, string key) => new(time, 0x202, [locked ? (byte)1 : (byte)0, 1, 0xF4, 1, 0, 0, 0, 0], key);
    public static GreenwayFrame Index(decimal time, byte index, string key, byte code = 1) => new(time, 0x601, [index, code, 0, 0, 0, 0, 0, 0], key);
    public static GreenwayFrame Allowed(decimal time, bool allowed, string key) => new(time, 0x501, [0xA3, 2, 200, 0, 100, 0, allowed ? (byte)0 : (byte)1, 0], key);
    public static GreenwayFrame Tick(decimal time, string key = "end") => new(time, 0x301, new byte[8], key);
    public static GreenwayExpected Pass(string target = "target", decimal value = 60, decimal trigger = 1, string enter = "enter", decimal? observed = null) =>
        new(ProtocolAssertionVerdict.Pass, "IMMEDIATE_TARGET_MATCHED", trigger, enter, observed ?? trigger, target, value);
    public static string Asc(IReadOnlyList<GreenwayFrame> frames) =>
        "date Thu Oct 15 12:00:00.000 2026\nbase hex timestamps absolute\ninternal events logged\n// SYNTHETIC Greenway M24 - NO HARDWARE TRANSMISSION\n" + string.Join("\n", frames.Select(frame => frame.Asc)) + "\n";
    public static async Task<string> WriteInput(string directory, GreenwayScenario scenario)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, scenario.Code + ".asc"); await File.WriteAllTextAsync(path, Asc(scenario.Frames));
        await File.WriteAllBytesAsync(Path.Combine(directory, scenario.Code + ".cantest.json"), TestCaseSerializer.Serialize(scenario.Definition));
        return path;
    }
}
