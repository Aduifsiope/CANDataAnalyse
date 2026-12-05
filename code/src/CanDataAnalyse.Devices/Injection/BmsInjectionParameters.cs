using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.Devices.Injection;

public enum BmsInjectionParameterGroup { CellVoltage, Temperature, ExternalRaw, PackState, Current, Control }
public enum BmsInjectionValueKind { UnsignedInteger, SignedInteger, RawBytes }
public enum BmsMosTemperatureGroup { Pmos, MainCharge, MainDischarge, ChargeBlocking, DischargeBlocking }
public readonly record struct BmsMosTemperatureChannel(BmsMosTemperatureGroup Group, int Number);

public sealed class BmsInjectionParameter
{
    internal BmsInjectionParameter(ushort id, string key, BmsInjectionParameterGroup group,
        BmsInjectionValueKind kind, string unit, decimal? resolution, BmsMosTemperatureChannel? mosTemperature = null)
    {
        Id = id; Key = key; Group = group; Kind = kind; Unit = unit; Resolution = resolution;
        MosTemperature = mosTemperature;
    }

    public ushort Id { get; }
    public string Key { get; }
    public BmsInjectionParameterGroup Group { get; }
    public BmsInjectionValueKind Kind { get; }
    public string Unit { get; }
    public decimal? Resolution { get; }
    public BmsMosTemperatureChannel? MosTemperature { get; }
    public decimal? Minimum => Resolution is { } step
        ? (Kind == BmsInjectionValueKind.SignedInteger ? int.MinValue : 0m) * step : null;
    public decimal? Maximum => Resolution is { } step
        ? (Kind == BmsInjectionValueKind.SignedInteger ? int.MaxValue : uint.MaxValue) * step : null;

    public bool AcceptsNamedValueUnit(string unit) =>
        Resolution.HasValue && (unit == Unit || Group == BmsInjectionParameterGroup.CellVoltage && unit == "mV");

    internal uint Encode(decimal physicalValue)
    {
        if (Resolution is not { } step)
            throw new ArgumentException("External parameters require four explicit raw bytes.", nameof(physicalValue));
        if (physicalValue < Minimum || physicalValue > Maximum)
            throw new ArgumentOutOfRangeException(nameof(physicalValue), "The value exceeds the protocol integer range.");

        var raw = decimal.Truncate(physicalValue / step);
        // Reconstruct as well: decimal division can round an almost-integral high-precision value.
        if (raw * step != physicalValue)
            throw new ArgumentException("The value is not exactly representable at the protocol resolution.", nameof(physicalValue));
        return Kind == BmsInjectionValueKind.SignedInteger ? unchecked((uint)(int)raw) : (uint)raw;
    }
}

public static class BmsInjectionParameters
{
    public const string ProtocolVersion = TestInjectionSuite.CurrentProtocolVersion;
    public const string Version14 = "CAN-INJ-001/V1.4";
    public const string Version13 = "CAN-INJ-001/V1.3";
    public const string LegacyProtocolVersion = "CAN-INJ-001/V1.2";
    internal static BmsInjectionParameter ClearAllCommand { get; } = new(0xFFFF, "ClearAll", BmsInjectionParameterGroup.Control,
        BmsInjectionValueKind.UnsignedInteger, string.Empty, null);
    private static BmsInjectionParameter AllCellVoltagesCommand { get; } = new(0xFFFE, "AllCellVoltages", BmsInjectionParameterGroup.CellVoltage,
        BmsInjectionValueKind.UnsignedInteger, "V", 0.001m);
    private static readonly IReadOnlyDictionary<ushort, BmsInjectionParameter> ById;
    public static IReadOnlyList<BmsInjectionParameter> All { get; }

    static BmsInjectionParameters()
    {
        var parameters = new List<BmsInjectionParameter>();
        for (var i = 1; i <= 30; i++)
            parameters.Add(new((ushort)(0x0100 + i), $"CellVoltage{i}", BmsInjectionParameterGroup.CellVoltage,
                BmsInjectionValueKind.UnsignedInteger, "V", 0.001m));
        for (var i = 1; i <= 10; i++)
            parameters.Add(new((ushort)(0x0200 + i), $"Temperature{i}", BmsInjectionParameterGroup.Temperature,
                BmsInjectionValueKind.SignedInteger, "degC", 0.1m));
        foreach (var (firstId, group, key) in new (ushort, BmsMosTemperatureGroup, string)[]
        {
            (0x020B, BmsMosTemperatureGroup.Pmos, "PmosTemperature"),
            (0x0210, BmsMosTemperatureGroup.MainCharge, "MainChargeMosTemperature"),
            (0x0215, BmsMosTemperatureGroup.MainDischarge, "MainDischargeMosTemperature"),
            (0x021A, BmsMosTemperatureGroup.ChargeBlocking, "ChargeBlockingMosTemperature"),
            (0x021F, BmsMosTemperatureGroup.DischargeBlocking, "DischargeBlockingMosTemperature")
        })
            for (var channel = 1; channel <= 5; channel++)
                parameters.Add(new((ushort)(firstId + channel - 1), $"{key}{channel}", BmsInjectionParameterGroup.Temperature,
                    BmsInjectionValueKind.SignedInteger, "degC", 0.1m, new BmsMosTemperatureChannel(group, channel)));
        for (var i = 1; i <= 10; i++)
            parameters.Add(new((ushort)(0x0300 + i), $"ExternalRaw{i}", BmsInjectionParameterGroup.ExternalRaw,
                BmsInjectionValueKind.RawBytes, string.Empty, null));
        parameters.Add(new(0x0401, "SOC", BmsInjectionParameterGroup.PackState, BmsInjectionValueKind.UnsignedInteger, "%", 0.1m));
        parameters.Add(new(0x0402, "SOH", BmsInjectionParameterGroup.PackState, BmsInjectionValueKind.UnsignedInteger, "%", 0.1m));
        parameters.Add(new(0x0403, "CycleCount", BmsInjectionParameterGroup.PackState, BmsInjectionValueKind.UnsignedInteger, "count", 1m));
        foreach (var (id, key) in new (ushort, string)[]
        {
            (0x0404, "RemainingCapacity"), (0x0405, "FullChargeCapacity"), (0x0406, "DesignCapacity"),
            (0x0407, "AccumulatedChargeCapacity"), (0x0408, "AccumulatedDischargeCapacity")
        })
            parameters.Add(new(id, key, BmsInjectionParameterGroup.PackState, BmsInjectionValueKind.UnsignedInteger, "mAh", 1m));
        parameters.Add(new(0x0501, "PackCurrent", BmsInjectionParameterGroup.Current,
            BmsInjectionValueKind.SignedInteger, "mA", 1m));
        All = Array.AsReadOnly(parameters.ToArray());
        ById = new ReadOnlyDictionary<ushort, BmsInjectionParameter>(parameters.Append(AllCellVoltagesCommand).ToDictionary(p => p.Id));
    }

    public static BmsInjectionParameter Get(ushort id) => ById.TryGetValue(id, out var parameter)
        ? parameter : throw new ArgumentOutOfRangeException(nameof(id), "Unknown injection parameter.");

    public static bool TryGet(ushort id, [NotNullWhen(true)] out BmsInjectionParameter? parameter) => ById.TryGetValue(id, out parameter);

    public static string MinimumProtocolVersion(ushort parameterId) => parameterId switch
    {
        BmsInjectionRequest.ClearAllCommandId => Version13,
        BmsInjectionRequest.SetAllCellVoltagesCommandId => Version14,
        _ when TryGet(parameterId, out var parameter) && parameter.MosTemperature.HasValue => ProtocolVersion,
        _ => LegacyProtocolVersion
    };

    public static int VersionOrder(string? version) => version switch
    {
        LegacyProtocolVersion => 12,
        Version13 => 13,
        Version14 => 14,
        ProtocolVersion => 15,
        _ => 0
    };
}
