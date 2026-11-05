using System.Collections.ObjectModel;

namespace CanDataAnalyse.Devices.Injection;

public enum BmsInjectionParameterGroup { CellVoltage, Temperature, ExternalRaw, PackState, Current }
public enum BmsInjectionValueKind { UnsignedInteger, SignedInteger, RawBytes }

public sealed class BmsInjectionParameter
{
    internal BmsInjectionParameter(ushort id, string key, BmsInjectionParameterGroup group,
        BmsInjectionValueKind kind, string unit, decimal? resolution)
    {
        Id = id; Key = key; Group = group; Kind = kind; Unit = unit; Resolution = resolution;
    }

    public ushort Id { get; }
    public string Key { get; }
    public BmsInjectionParameterGroup Group { get; }
    public BmsInjectionValueKind Kind { get; }
    public string Unit { get; }
    public decimal? Resolution { get; }
    public decimal? Minimum => Resolution is { } step
        ? (Kind == BmsInjectionValueKind.SignedInteger ? int.MinValue : 0m) * step : null;
    public decimal? Maximum => Resolution is { } step
        ? (Kind == BmsInjectionValueKind.SignedInteger ? int.MaxValue : uint.MaxValue) * step : null;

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
    public const string ProtocolVersion = "CAN-INJ-001/V1.2";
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
            BmsInjectionValueKind.SignedInteger, "A", 0.001m));
        All = Array.AsReadOnly(parameters.ToArray());
        ById = new ReadOnlyDictionary<ushort, BmsInjectionParameter>(parameters.ToDictionary(p => p.Id));
    }

    public static BmsInjectionParameter Get(ushort id) => ById.TryGetValue(id, out var parameter)
        ? parameter : throw new ArgumentOutOfRangeException(nameof(id), "Unknown V1.2 injection parameter.");
}
