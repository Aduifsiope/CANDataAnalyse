using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.Workspace;
using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.App.CsvTemplates;

internal static class CsvTemplateCandidateText
{
    public static string FormatStructure(CsvTemplateCandidateResult candidate)
    {
        if (candidate.PassedStructurePreflight)
        {
            return T("CsvDiscovery.StructurePassed", "通过");
        }

        return candidate.FailureKind switch
        {
            CsvTemplateCandidateFailureKind.EncodingMismatch =>
                T("CsvDiscovery.Structure.EncodingMismatch", "编码不匹配"),
            CsvTemplateCandidateFailureKind.InvalidTemplate =>
                T("CsvDiscovery.Structure.InvalidTemplate", "模板无效"),
            CsvTemplateCandidateFailureKind.TemplateDirectoryUnavailable =>
                T("CsvDiscovery.Structure.DirectoryUnavailable", "目录不可用"),
            CsvTemplateCandidateFailureKind.CsvFileUnreadable =>
                T("CsvDiscovery.Structure.FileUnreadable", "文件无法解码"),
            CsvTemplateCandidateFailureKind.TimestampUnitMismatch =>
                T("CsvDiscovery.Structure.TimestampUnitMismatch", "时间单位不匹配"),
            _ => T("CsvDiscovery.StructureFailed", "未通过")
        };
    }

    public static string FormatFailure(CsvTemplateCandidateResult candidate)
    {
        var reason = candidate.FailureKind switch
        {
            CsvTemplateCandidateFailureKind.None =>
                T("CsvDiscovery.Failure.None", "匹配通过"),
            CsvTemplateCandidateFailureKind.InvalidTemplate =>
                T("CsvDiscovery.Failure.InvalidTemplate", "模板文件无效或无法读取。"),
            CsvTemplateCandidateFailureKind.EncodingMismatch =>
                T("CsvDiscovery.Failure.EncodingMismatch", "文件编码与模板声明不一致。"),
            CsvTemplateCandidateFailureKind.StructureMismatch
                when candidate.DetectedColumnCount > 0 &&
                     candidate.RequiredColumnCount > 0 =>
                F(
                    "CsvDiscovery.Failure.ColumnCountFormat",
                    "CSV 数据行有 {0} 列，模板需要第 {1} 列。",
                    candidate.DetectedColumnCount,
                    candidate.RequiredColumnCount),
            CsvTemplateCandidateFailureKind.StructureMismatch =>
                T(
                    "CsvDiscovery.Failure.StructureMismatch",
                    "CSV 结构与模板不一致，或没有可验证的数据行。"),
            CsvTemplateCandidateFailureKind.MatchBelowThreshold =>
                F(
                    "CsvDiscovery.Failure.MatchRateFormat",
                    "样本匹配率 {0:P1}，低于 95%。",
                    candidate.Match?.SuccessRate ?? 0d),
            CsvTemplateCandidateFailureKind.TemplateDirectoryUnavailable =>
                T(
                    "CsvDiscovery.Failure.DirectoryUnavailable",
                    "模板目录不可用或无法读取。"),
            CsvTemplateCandidateFailureKind.CsvFileUnreadable =>
                T(
                    "CsvDiscovery.Failure.FileUnreadable",
                    "CSV 文件编码无法识别或文件内容无法解码。"),
            CsvTemplateCandidateFailureKind.TimestampUnitMismatch =>
                T(
                    "CsvDiscovery.Failure.TimestampUnitMismatch",
                    "CSV 时间戳列表头单位与模板选择的时间单位不一致。"),
            _ => T("CsvDiscovery.Failure.Unknown", "模板匹配失败。")
        };

        return reason;
    }

    public static string FormatFieldName(string fieldName) =>
        fieldName switch
        {
            "时间戳" => T("CsvDiscovery.Field.Timestamp", "时间戳"),
            "CAN ID" => "CAN ID",
            "DLC" => "DLC",
            "Data" => "Data",
            "帧格式" => T("CsvDiscovery.Field.FrameFormat", "帧格式"),
            "帧类型" => T("CsvDiscovery.Field.FrameKind", "帧类型"),
            "文件编码" => T("CsvDiscovery.Field.Encoding", "文件编码"),
            "CSV 行" => T("CsvDiscovery.Field.CsvRow", "CSV 行"),
            "CSV 数据行" => T("CsvDiscovery.Field.CsvDataRow", "CSV 数据行"),
            "模板" => T("CsvDiscovery.Field.Template", "模板"),
            _ when LocalizationRuntime.IsInitialized &&
                   LocalizationRuntime.Current.CurrentLanguage ==
                   AppLanguage.English =>
                T("CsvDiscovery.Field.Unknown", "Field"),
            _ => fieldName
        };

    public static string FormatIssueDescription(CsvTemplateMatchIssue issue)
    {
        if (!LocalizationRuntime.IsInitialized ||
            LocalizationRuntime.Current.CurrentLanguage != AppLanguage.English)
        {
            return issue.Message;
        }

        return string.IsNullOrWhiteSpace(issue.RawValue)
            ? T(
                "CsvDiscovery.Issue.ValidationFailed",
                "Validation failed for this field.")
            : T(
                "CsvDiscovery.Issue.UnknownValue",
                "The raw value is not recognized for this field.");
    }

    private static string T(string key, string fallback) =>
        LocalizationRuntime.GetStringOrFallback(key, fallback);

    private static string F(
        string key,
        string fallback,
        params object?[] arguments) =>
        LocalizationRuntime.FormatOrFallback(key, fallback, arguments);
}
