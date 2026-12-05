using System.Globalization;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed record ProtocolSignalPickerMessage(IReadOnlyList<ProtocolSignalChoice> Signals)
{
    public Core.Domain.CanMessageDefinition Message => Signals[0].Message;
    public string Identifier => $"0x{Message.Id:X}";
    public string Name => Message.Name;
    public string Node => Message.Transmitter;
    public string Count => $"{Signals.Count} 个信号";
    public string Kind => ProtocolSignalIdentityText.Kind(Message.Format, Message.ProtocolRule.RequiredProtocol);
    public string Identity => $"{Identifier} [{Kind}] / {Name}";
    public string Summary => $"{Identifier} · {Kind} · {Node} · {Message.Dlc} 字节 · " +
        (Message.CycleTime is { } cycle ? $"{cycle.Milliseconds:G} ms" : "未定义周期");
}

internal sealed class ProtocolSignalPickerModel
{
    private readonly IReadOnlyList<ProtocolSignalChoice> source;
    public IReadOnlyList<string> Nodes { get; }
    public IReadOnlyList<ProtocolSignalPickerMessage> Messages { get; private set; } = [];
    public IReadOnlyList<ProtocolSignalChoice> VisibleSignals => SelectedMessage?.Signals ?? [];
    public ProtocolSignalPickerMessage? SelectedMessage { get; private set; }
    public ProtocolSignalChoice? Candidate { get; private set; }
    public int TotalMessageCount { get; }
    public int TotalSignalCount => source.Count;

    public ProtocolSignalPickerModel(IReadOnlyList<ProtocolSignalChoice> signals, ProtocolSignalChoice? selected)
    {
        source = signals;
        Nodes = signals.Select(choice => choice.Message.Transmitter).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToArray();
        TotalMessageCount = signals.Select(choice => choice.Message).Distinct().Count();
        Candidate = selected;
        Filter("", "", "");
    }

    public void Filter(string search, string node, string kind)
    {
        var terms = search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var previous = SelectedMessage?.Message;
        Messages = source.Where(choice =>
            (string.IsNullOrEmpty(node) || choice.Message.Transmitter == node) &&
            (kind != "枚举" || choice.IsEnum) && (kind != "数值" || !choice.IsEnum) &&
            terms.All(term => SearchText(choice).Contains(term, StringComparison.OrdinalIgnoreCase)))
            .GroupBy(choice => choice.Message)
            .OrderBy(group => group.Key.Id).ThenBy(group => group.Key.Format).ThenBy(group => group.Key.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => new ProtocolSignalPickerMessage(group.ToArray())).ToArray();
        SelectedMessage = Messages.FirstOrDefault(message => message.Signals.Any(choice => choice.Reference == Candidate?.Reference))
            ?? Messages.FirstOrDefault(message => message.Message == previous) ?? Messages.FirstOrDefault();
        Candidate = VisibleSignals.FirstOrDefault(choice => choice.Reference == Candidate?.Reference) ?? VisibleSignals.FirstOrDefault();
    }

    public void SelectMessage(ProtocolSignalPickerMessage? message)
    {
        if (message is not null && !Messages.Contains(message)) return;
        SelectedMessage = message;
        Candidate = VisibleSignals.FirstOrDefault(choice => choice.Reference == Candidate?.Reference) ?? VisibleSignals.FirstOrDefault();
    }

    public void SelectSignal(ProtocolSignalChoice? signal) => Candidate = signal is not null && VisibleSignals.Contains(signal) ? signal : null;

    private static string SearchText(ProtocolSignalChoice choice) =>
        $"0x{choice.Message.Id:X} {choice.Message.Id.ToString(CultureInfo.InvariantCulture)} {choice.Message.Name} {choice.Message.Transmitter} {choice.Signal.Name}";
}
