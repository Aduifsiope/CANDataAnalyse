using CanDataAnalyse.Core.LogParsing;

namespace CanDataAnalyse.Core.ProtocolTesting;

// The adapter validates the recording set; the runner freezes every evidence file for both passes.
public interface IProtocolRecordingInput : ILogEventParser
{
    IReadOnlyList<string> EvidenceFilePaths { get; }
}

public sealed record ProtocolInputFileEvidence(string FilePath, string ContentHash);

public sealed class ProtocolInputException(string code, ProtocolEvidenceSource? source = null,
    bool inputChanged = false, Exception? innerException = null) : IOException(code, innerException)
{
    public string Code { get; } = code;
    public ProtocolEvidenceSource? EvidenceSource { get; } = source;
    public bool InputChanged { get; } = inputChanged;
}
