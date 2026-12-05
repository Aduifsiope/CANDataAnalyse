using System.Globalization;
using CanDataAnalyse.Devices.Injection;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed record BmsInjectionParameterChoice(ushort Id, BmsInjectionParameter? Parameter)
{
    public static IReadOnlyList<BmsInjectionParameterChoice> All { get; } = Array.AsReadOnly(BmsInjectionParameters.All
        .Select(parameter => new BmsInjectionParameterChoice(parameter.Id, parameter))
        .Append(new(BmsInjectionRequest.SetAllCellVoltagesCommandId, BmsInjectionParameters.Get(BmsInjectionRequest.SetAllCellVoltagesCommandId)))
        .Append(new(BmsInjectionRequest.ClearAllCommandId, null)).ToArray());
    public bool IsClearAll => Id == BmsInjectionRequest.ClearAllCommandId;
    public bool IsCommand => IsClearAll || Id == BmsInjectionRequest.SetAllCellVoltagesCommandId;
    public BmsInjectionParameterGroup Category => IsCommand ? BmsInjectionParameterGroup.Control : Parameter!.Group;
    public string Identifier => $"0x{Id:X4}";
    public string Key => Parameter?.Key ?? "ClearAll";
    public string Label => BmsInjectionDesignUi.Parameter(Id);
    public string Name => Parameter?.MosTemperature is { } mos ? BmsInjectionDesignUi.MosTemperatureName(mos) : Category switch
    {
        BmsInjectionParameterGroup.CellVoltage => $"单体电压 {Id & 0xFF}",
        BmsInjectionParameterGroup.Temperature => $"温度 {Id & 0xFF}",
        BmsInjectionParameterGroup.ExternalRaw => $"外部原始信号 {Id & 0xFF}",
        BmsInjectionParameterGroup.Current => "总电流",
        BmsInjectionParameterGroup.Control => IsClearAll ? "全部清除注入" : "全部单体电压",
        _ => Key switch
        {
            "SOC" => "SOC", "SOH" => "SOH", "CycleCount" => "循环次数", "RemainingCapacity" => "剩余容量",
            "FullChargeCapacity" => "满充容量", "DesignCapacity" => "设计容量", "AccumulatedChargeCapacity" => "累计充电容量",
            "AccumulatedDischargeCapacity" => "累计放电容量", _ => Key
        }
    };
    public string Unit => IsClearAll ? "无需数值" : BmsInjectionDesignUi.IsCellVoltage(Id) ? "mV" : Parameter!.Unit switch
    { "degC" => "℃", "count" => "次", "" => "无", var unit => unit };
    public string Resolution => IsClearAll ? "不适用" : Parameter!.Kind == BmsInjectionValueKind.RawBytes ? "仅 0 / 1" :
        $"{(BmsInjectionDesignUi.IsCellVoltage(Id) ? Parameter!.Resolution * 1000m : Parameter!.Resolution)?.ToString("G29", CultureInfo.CurrentCulture)} {Unit}";
    public string Encoding => IsClearAll ? "值字段固定为 0" : Parameter!.Kind switch
    { BmsInjectionValueKind.SignedInteger => "int32 · 小端", BmsInjectionValueKind.RawBytes => "4 字节原始值", _ => "uint32 · 小端" };
    public string Operations => IsClearAll ? "仅全部清除" : IsCommand ? "仅设置" : "设置 / 取消";
    public string Scope => Category switch
    {
        BmsInjectionParameterGroup.CellVoltage => $"仅第 {Id & 0xFF} 节单体电压",
        BmsInjectionParameterGroup.Temperature => Parameter?.MosTemperature is null ? $"仅第 {Channel} 路温度" : $"仅{Name}",
        BmsInjectionParameterGroup.ExternalRaw => $"仅第 {Id & 0xFF} 路外部信号",
        BmsInjectionParameterGroup.Control => IsClearAll ? "BMS 内全部注入覆盖" : "全部已配置的有效单体电压通道",
        BmsInjectionParameterGroup.Current => "电池包电流", _ => $"仅{Name}"
    };
    public string Notes => Category switch
    {
        BmsInjectionParameterGroup.ExternalRaw => "当前软件只允许 0 或 1，按四字节小端发送；协议未分配具体业务信号名称。",
        BmsInjectionParameterGroup.Current => "充电为正，放电为负；1 mA 对应 0.001 A。",
        BmsInjectionParameterGroup.Control => IsClearAll
            ? "包含当前上位机未记录的注入覆盖；成功后各参数恢复正常数据来源。"
            : "不改变温度、外部信号、电池状态和电流；取消单节注入使用对应的单体编号。",
        _ => ""
    };
    public string Summary => $"{Operations} · {Unit} · {Scope}";
    public string Identity => $"{Name} ({Identifier})";
    internal int Channel => Parameter?.MosTemperature?.Number ?? (Id & 0xFF);
}

internal sealed record BmsInjectionPickerCategory(BmsInjectionParameterGroup Group, string Name, string Glyph, int Count)
{
    public bool IsAvailable => Count > 0;
}

internal sealed class BmsInjectionParameterPickerModel
{
    private readonly IReadOnlyList<BmsInjectionParameterChoice> source;
    private IReadOnlyList<BmsInjectionParameterChoice> matches = [];
    public IReadOnlyList<BmsInjectionPickerCategory> Categories { get; private set; } = [];
    public BmsInjectionPickerCategory? SelectedCategory { get; private set; }
    public IReadOnlyList<BmsInjectionParameterChoice> VisibleParameters => matches.Where(choice => choice.Category == SelectedCategory?.Group).ToArray();
    public BmsInjectionParameterChoice? Candidate { get; private set; }
    public int ParameterCount => source.Count(choice => !choice.IsCommand);
    public int CommandCount => source.Count(choice => choice.IsCommand);

    public BmsInjectionParameterPickerModel(bool ordinaryOnly, ushort? selected)
    {
        source = BmsInjectionParameterChoice.All.Where(choice => !ordinaryOnly || !choice.IsCommand).ToArray();
        Candidate = source.FirstOrDefault(choice => choice.Id == selected);
        Filter("");
    }

    public void Filter(string search)
    {
        var previous = SelectedCategory?.Group;
        var terms = search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        matches = source.Where(choice => terms.All(term => Matches(choice, term))).ToArray();
        Categories = new[]
        {
            new BmsInjectionPickerCategory(BmsInjectionParameterGroup.CellVoltage, "单体电压", "Activity", 0),
            new(BmsInjectionParameterGroup.Temperature, "温度", "MoveVertical", 0),
            new(BmsInjectionParameterGroup.ExternalRaw, "外部原始信号", "CircleDot", 0),
            new(BmsInjectionParameterGroup.PackState, "电池状态", "TableProperties", 0),
            new(BmsInjectionParameterGroup.Current, "总电流", "MoveHorizontal", 0),
            new(BmsInjectionParameterGroup.Control, "专用命令", "Settings2", 0)
        }.Where(category => source.Any(choice => choice.Category == category.Group))
            .Select(category => category with { Count = matches.Count(choice => choice.Category == category.Group) }).ToArray();
        SelectedCategory = Categories.FirstOrDefault(category => category.IsAvailable && matches.Any(choice => choice.Id == Candidate?.Id && choice.Category == category.Group))
            ?? Categories.FirstOrDefault(category => category.IsAvailable && category.Group == previous)
            ?? Categories.FirstOrDefault(category => category.IsAvailable);
        Candidate = VisibleParameters.FirstOrDefault(choice => choice.Id == Candidate?.Id) ?? VisibleParameters.FirstOrDefault();
    }

    public void SelectCategory(BmsInjectionPickerCategory? category)
    {
        if (category is not null && (!Categories.Contains(category) || !category.IsAvailable)) return;
        SelectedCategory = category;
        Candidate = VisibleParameters.FirstOrDefault(choice => choice.Id == Candidate?.Id) ?? VisibleParameters.FirstOrDefault();
    }
    public void SelectParameter(BmsInjectionParameterChoice? choice) => Candidate = choice is not null && VisibleParameters.Contains(choice) ? choice : null;

    private static bool Matches(BmsInjectionParameterChoice choice, string term)
    {
        if (ushort.TryParse(term, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            return choice.Id == number || choice.Category is BmsInjectionParameterGroup.CellVoltage or BmsInjectionParameterGroup.Temperature or BmsInjectionParameterGroup.ExternalRaw && choice.Channel == number;
        return $"{choice.Name} {choice.Key} {choice.Identifier} {choice.Label}".Contains(term, StringComparison.OrdinalIgnoreCase);
    }
}
