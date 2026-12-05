using System.Globalization;
using System.IO;
using System.Text.Json;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed record InjectionReportRow(object?[] Cells, bool Problem = false);
internal sealed record InjectionReportTable(string Name, string[] Columns, IReadOnlyList<InjectionReportRow> Rows);
internal sealed record BmsInjectionReportData(string Name, Guid RunId, string Verdict, bool Problem,
    IReadOnlyList<InjectionReportTable> Tables)
{
    internal const string EvidenceNotice = "本报告为保存结果及关键帧的工程摘要，未展开完整历史曲线。原始录制独立保留，报告不能代替全部原始证据。";
    internal static string Value(object? value) => value switch
    {
        null => "--", bool flag => flag ? "是" : "否", decimal number => number.ToString("G29", CultureInfo.InvariantCulture),
        double number => number.ToString("R", CultureInfo.InvariantCulture), _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "--"
    };

    internal static BmsInjectionReportData Create(TestCaseDefinition original, TestCaseDefinition definition,
        CanDatabase database, JsonElement identity, ReopenedBmsInjectionRun run, CancellationToken token)
    {
        var completion = run.Completion ?? throw new InvalidDataException("REPORT_FINAL_RESULT_REQUIRED");
        var text = new ProtocolReportText(AppLanguage.SimplifiedChinese);
        string State(string key) => text.T("Injection.View." + key);
        string Reason(string? code) => text.T(BmsInjectionPresentation.ReasonKey(code));
        string ItemState(BmsInjectionItemExecution item) => State(item.End switch
        {
            BmsInjectionSuiteEnd.Canceled => "Stopped", BmsInjectionSuiteEnd.PreparationFailed => "PreparationFailed",
            BmsInjectionSuiteEnd.ObservationFailed when item.Code == "INJECTION_RESPONSE_COVERAGE_INCOMPLETE" => "Indeterminate",
            not BmsInjectionSuiteEnd.Completed => "Faulted",
            _ => item.BusinessState switch { BmsInjectionResponseState.Passed => "Passed", BmsInjectionResponseState.Violation => "Violation", _ => "Indeterminate" }
        });
        var verdict = State(completion.End switch
        {
            BmsInjectionSuiteEnd.Canceled => "Stopped", BmsInjectionSuiteEnd.PreparationFailed => "PreparationFailed",
            not BmsInjectionSuiteEnd.Completed => "Faulted",
            _ => run.Items.Count > 0 && run.Items.All(item => item.Execution.BusinessState == BmsInjectionResponseState.Passed) ? "Passed" :
                run.Items.Any(item => item.Execution.BusinessState == BmsInjectionResponseState.Violation) ? "Failed" : "Indeterminate"
        });
        var problem = completion.End != BmsInjectionSuiteEnd.Completed || run.Items.Any(item => item.Execution.BusinessState != BmsInjectionResponseState.Passed);
        var endCode = completion.ErrorCode ?? (completion.End == BmsInjectionSuiteEnd.Completed ? null :
            run.Items.FirstOrDefault(item => item.Execution.End != BmsInjectionSuiteEnd.Completed)?.Execution.Code);
        var tables = new List<InjectionReportTable>();
        var overview = new List<InjectionReportRow>();
        void Field(string key, object? value, bool issue = false) => overview.Add(new([key, value], issue));
        Field("总体判定", verdict, problem); Field("用例集", definition.Name); Field("用户版本", definition.UserVersion);
        Field("运行 ID", completion.RunId); Field("执行结束状态", completion.End.ToString());
        Field("执行结束原因", endCode is null ? completion.End == BmsInjectionSuiteEnd.Completed ? "正常完成" : "未记录总原因，请查看用例结果" : Reason(endCode));
        Field("结束原因代码", endCode);
        Field("证据完整", completion.EvidenceComplete, !completion.EvidenceComplete); Field("已执行用例数", run.Items.Count);
        foreach (var key in new[] { "StartedAt", "SessionId", "AdapterType", "DeviceInstanceId", "ChannelIndex", "Configuration", "TimestampCapability", "VersionInfo" })
            Field(key switch { "StartedAt" => "开始时刻", "SessionId" => "设备会话 ID", "AdapterType" => "适配器", "DeviceInstanceId" => "设备实例",
                "ChannelIndex" => "通道索引（0 起）", "Configuration" => "通道配置", "TimestampCapability" => "设备时间能力", _ => "设备版本" },
                identity.TryGetProperty(key, out var value) ? value.ToString() : null);
        Field("时间说明", "设备相对秒仅在同一时间域/纪元内比较；SDK 提交保留独立主机采集时刻，不伪造共同时间轴。");
        Field("报告范围", EvidenceNotice);
        Field("周期延迟容差（%）", run.Presentation?.DataAvailabilityRecorded == true ? definition.InjectionSuite!.DataAvailability.AllowedPeriodDeviationPercent : "未记录");
        Field("连续超限阈值", run.Presentation?.DataAvailabilityRecorded == true ? definition.InjectionSuite!.DataAvailability.ConsecutiveExceededIntervals : "未记录");
        tables.Add(new("运行摘要", ["字段", "内容"], overview));
        var cases = new List<InjectionReportRow>(); var actions = new List<InjectionReportRow>();
        var checks = new List<InjectionReportRow>(); var responses = new List<InjectionReportRow>(); var frames = new List<InjectionReportRow>();
        var selected = identity.GetProperty("TestIds").EnumerateArray().Select(value => value.GetGuid()).ToHashSet();
        var executed = run.Items.ToDictionary(item => item.Execution.TestId);
        var ordinal = 0;
        foreach (var test in definition.InjectionSuite!.Tests)
        {
            token.ThrowIfCancellationRequested(); ordinal++;
            executed.TryGetValue(test.Id, out var stored); var item = stored?.Execution;
            var originallyEnabled = original.InjectionSuite!.Tests.Single(value => value.Id == test.Id).Enabled;
            var issue = item is not null && (item.End != BmsInjectionSuiteEnd.Completed || item.BusinessState != BmsInjectionResponseState.Passed);
            cases.Add(new([ordinal, test.Name, test.Id, stored?.ItemRunId, !originallyEnabled ? "已禁用" : !selected.Contains(test.Id) ? "未选中" : item is null ? "未执行" : ItemState(item),
                item?.End.ToString() ?? "未执行", item is null ? null : Reason(item.End == BmsInjectionSuiteEnd.Completed ? item.DecisiveResponse?.Code : item.Code),
                item?.Code, item?.DecisiveResponse?.ContextError], issue));
            // Unexecuted drafts have no validated action/condition evidence to expand.
            if (item is null) continue;
            var stepNumber = 0;
            foreach (var (step, preparation) in test.Preparation.Select(step => (step, true)).Concat(test.Steps.Select(step => (step, false))))
            {
                token.ThrowIfCancellationRequested(); stepNumber++;
                var actual = item?.Steps.SingleOrDefault(value => value.StepId == step.Id)?.Execution;
                var request = actual?.Request; var reply = actual?.Reply;
                var parameter = step.ParameterId == 0xFFFF ? null : BmsInjectionParameters.Get(step.ParameterId);
                var cellVoltage = BmsInjectionDesignUi.IsCellVoltage(step.ParameterId);
                var unit = cellVoltage ? "mV" : parameter?.Unit;
                var named = step.Value?.Parameter is { } reference ? definition.InjectionSuite.Parameters.Single(value => value.Name == reference) : null;
                var physicalValue = step.Value?.PhysicalValue ?? named?.DefaultValue;
                object? expected = step.Operation == TestInjectionOperation.Cancel ? null : physicalValue is { } physical
                    ? cellVoltage && named?.Unit != "mV" ? physical * 1000 : physical : step.Value?.RawBytes is { } bytes ? Hex(bytes) : null;
                var name = parameter is null ? "全部清除注入" : step.ParameterId == BmsInjectionRequest.SetAllCellVoltagesCommandId
                    ? "全部单体电压" : parameter.MosTemperature is { } mos
                        ? $"{text.T("Injection.Parameter.MosTemperature." + mos.Group)} {mos.Number}"
                        : text.T("Injection.Parameter." + parameter.Group) + " / " + parameter.Key;
                actions.Add(new([ordinal, test.Name, preparation ? "测试前准备" : "正式注入", stepNumber, step.Id, $"0x{step.ParameterId:X4}", name,
                    step.Operation == TestInjectionOperation.Cancel ? "取消" : "设置", expected, unit, Operand(step.DelayAfterPreviousMilliseconds),
                    actual is null ? "未执行" : actual.Outcome switch { BmsInjectionOutcome.Confirmed => "确认成功", BmsInjectionOutcome.Canceled => "已停止",
                        BmsInjectionOutcome.TimedOut => "回复超时", BmsInjectionOutcome.Rejected => "注入被拒绝", BmsInjectionOutcome.SendFailed => "SDK 发送失败",
                        BmsInjectionOutcome.IntegrityLost => "完整性故障", BmsInjectionOutcome.Busy => "忙碌", BmsInjectionOutcome.ChannelUnavailable => "通道不可用", _ => "通讯异常" },
                    actual?.InjectionConfirmed, actual?.SendResult is { } sent ? sent.Succeeded ? "成功" : "失败" : "未知",
                    actual?.SendResult?.Error?.Code.ToString(), actual?.SubmissionTime?.LocalTimestamp.ToString("O"), actual?.SubmissionTime?.MonotonicTicks.ToString(CultureInfo.InvariantCulture),
                    reply?.Evidence.DeviceRelativeTimeSeconds, reply?.ResultCode, request?.Sequence, Hex(request?.Frame.Data), Hex(reply?.Evidence.Frame.Data), actual?.Error?.DiagnosticMessage],
                    actual is not null && !actual.Succeeded));
                AddFrame(ordinal, "注入回复", step.Id, reply?.Evidence);
            }
            foreach (var (condition, index) in test.PreparationConditions.Select((condition, index) => (condition, index)))
            {
                var check = item?.PreparationChecks.SingleOrDefault(value => value.ConditionIndex == index);
                checks.Add(new([ordinal, index + 1, ProtocolReportText.Signal(condition.Signal), Condition(condition),
                    check is null ? "未检查" : text.T("Injection.Preparation." + check.State), Actual(condition, check?.Sample), check?.Sample?.Seconds, check?.ObservationSeconds,
                    check?.ObservationSeconds is { } now && check.Sample is { } sample ? (now - sample.Seconds) * 1000 : null,
                    check?.DataValidity.Milliseconds, check is null ? null : text.T("Test.ValiditySource." + check.DataValidity.Source), Operand(test.PreparationTimeoutMilliseconds)],
                    check is not null && check.State != BmsInjectionPreparationState.Passed));
                AddFrame(ordinal, "准备条件", null, check?.Sample?.Frame);
            }
            foreach (var (expectation, index) in test.Responses.Select((check, index) => (check, index)))
            {
                var response = item?.Responses.SingleOrDefault(check => check.ResponseId == expectation.Id);
                responses.Add(new([ordinal, test.Name, ProtocolReportText.Signal(expectation.Target.Signal),
                    (expectation.RequireContinuousHold ? "持续保持：" : "") + Condition(expectation.Target),
                    Actual(expectation.Target, response?.Target), expectation.Target.Signal?.Unit, response is null ? "未检查" :
                        State(response.State switch { BmsInjectionResponseState.Passed => "Passed", BmsInjectionResponseState.Violation => "Violation",
                            BmsInjectionResponseState.Indeterminate => response.ContextError == "INJECTION_SUITE_STOPPED" ? "Stopped" : "Indeterminate",
                            BmsInjectionResponseState.Observing => "NotRun", _ => "Pending" }), response?.Code,
                    response?.ContextError, expectation.TriggerStepId, response?.ConfirmationSeconds, response?.DeadlineSeconds, response?.ObservationSeconds,
                    response?.Target?.Seconds, response?.ObservationSeconds is { } now && response.Target is { } sample ? (now - sample.Seconds) * 1000 : null,
                    response?.Target?.DataValidity.Milliseconds, response?.Target is { } target ? text.T("Test.ValiditySource." + target.DataValidity.Source) : null, response?.ObservedBeforeConfirmation,
                    expectation.UseTimingTolerance, Operand(expectation.ResponseMilliseconds),
                    item is not null && expectation.UseTimingTolerance ? response?.TimingToleranceMilliseconds ?? (decimal)(expectation.TimingToleranceMilliseconds ??
                        (database.Messages.FirstOrDefault(message => message.Id == expectation.Target.Signal?.MessageId &&
                            message.Format == expectation.Target.Signal.Format)?.CycleTime?.Milliseconds ?? 100) * 2) : null,
                    response?.WindowStartSeconds, response?.ExpectedResponseSeconds, response?.ResponseMilliseconds,
                    response?.DataAvailability?.ExpectedPeriodMilliseconds, response?.DataAvailability?.ConsecutiveExceededIntervals,
                    response?.DataAvailability?.LastIntervalMilliseconds, response?.DataAvailability?.IsInsufficient,
                    index + 1, expectation.Id, Reason(response?.ContextError ?? response?.Code ?? "INJECTION_RESPONSE_NOT_ARMED")],
                    response is not null && (response.State != BmsInjectionResponseState.Passed || response.ContextError is not null)));
                AddFrame(ordinal, "业务采样", expectation.TriggerStepId, response?.Target?.Frame, expectation.Id);
                AddFrame(ordinal, "首次无效业务采样", expectation.TriggerStepId, response?.FirstInvalidTarget?.Frame, expectation.Id);
                AddFrame(ordinal, "确认起点", expectation.TriggerStepId, response?.ConfirmationEvidence, expectation.Id);
                AddFrame(ordinal, "业务上下文故障", expectation.TriggerStepId, response?.ContextEvidence, expectation.Id);
            }
        }
        tables.Add(new("用例结果", ["序号", "用例名称", "用例 ID", "项运行 ID", "判定", "执行结束", "原因说明", "原因代码", "业务上下文异常"], cases));
        tables.Add(new("逐步注入", ["用例序号", "用例名称", "阶段", "动作序号", "动作 ID", "参数 ID", "参数", "操作", "设置值", "单位", "前项确认后间隔（ms）", "操作结果", "BMS 已确认", "SDK 返回", "SDK 错误代码", "主机提交时刻", "主机提交原始 tick", "设备确认时间（s）", "回复码", "请求序号", "请求字节", "回复字节", "通讯错误"], actions));
        tables.Add(new("准备检查", ["用例序号", "条件序号", "DBC 信号", "期望条件", "检查状态", "实际值", "采样时间（s）", "观测时间（s）", "数据龄期（ms）", "有效期（ms）", "有效期来源", "最长等待（ms）"], checks));
        tables.Add(new("业务响应", ["用例序号", "用例名称", "DBC 信号", "期望条件", "实际值", "单位", "业务状态", "原因代码", "上下文异常", "起算动作 ID", "确认时间（s）", "截止时间（s）", "观测时间（s）", "采样时间（s）", "数据龄期（ms）", "有效期（ms）", "有效期来源", "确认前观测", "启用误差时间", "期望响应时长（ms）", "误差时间（ms）", "允许窗口起点（s）", "期望响应时间（s）", "实际响应时长（ms）", "期望报文周期（ms）", "连续超限次数", "最近报文间隔（ms）", "报文周期告警", "检查序号", "检查 ID", "原因说明"], responses));
        tables.Add(new("关键原帧", ["用例序号", "角色", "动作 ID", "会话 ID", "通道索引（0 起）", "方向", "CAN ID", "数据", "会话帧序号", "主机采集时刻", "主机原始 tick", "设备相对秒", "时间域", "纪元", "设备原始计数", "零点原始计数", "回绕次数", "秒每 tick", "检查 ID"], frames));
        var parameters = new List<InjectionReportRow>();
        foreach (var parameter in definition.InjectionSuite.Parameters)
        {
            var before = original.InjectionSuite!.Parameters.Single(value => value.Name == parameter.Name);
            parameters.Add(new(["注入值", parameter.Name, before.DefaultValue, parameter.DefaultValue, parameter.Unit,
                before.DefaultValue == parameter.DefaultValue ? "与原默认值相同" : "运行覆盖", parameter.Description]));
        }
        foreach (var parameter in definition.Parameters)
        {
            var before = original.Parameters.Single(value => value.Name == parameter.Name);
            parameters.Add(new(["判断/时间", parameter.Name, Literal(before.DefaultValue), Literal(parameter.DefaultValue), parameter.Unit,
                before.DefaultValue == parameter.DefaultValue ? "与原默认值相同" : "运行覆盖", parameter.Description]));
        }
        tables.Add(new("运行参数", ["类别", "名称", "原始默认值", "执行值", "单位", "来源", "说明"], parameters));
        var sources = new List<InjectionReportRow>();
        foreach (var key in new[] { "OriginalSnapshotHash", "ExecutionSnapshotHash", "DbcHash", "SourceCase", "Recording" })
            sources.Add(new([key, identity.TryGetProperty(key, out var value) ? value.ToString() : null, null, null]));
        foreach (var file in completion.EvidenceFiles) sources.Add(new([file.FilePath, file.ContentHash, file.ByteLength, "已核验记录前缀；不包含后续追加"]));
        tables.Add(new("输入追溯", ["文件或字段", "内容或 SHA-256", "核验字节长度", "范围说明"], sources));
        return new(definition.Name, completion.RunId, verdict, problem, tables);

        string Operand(TestOperand? value) => Literal(value?.Parameter is { } name ? definition.Parameters.Single(parameter => parameter.Name == name).DefaultValue : value);
        string Condition(TestSignalCondition condition) => text.T("Test.Compare." + condition.Comparison) + " " +
            (condition.Comparison is TestComparison.Inside or TestComparison.Outside ? $"[{Operand(condition.Value)}, {Operand(condition.UpperValue)}]" : Operand(condition.Value)) + "；容差 " + Operand(condition.Tolerance);
        string Actual(TestSignalCondition condition, BmsInjectionResponseSample? sample)
        {
            if (sample is null) return "--";
            if ((condition.Value.Parameter is { } name ? definition.Parameters.Single(parameter => parameter.Name == name).DefaultValue : condition.Value).Enumeration is null)
                return Value(sample?.NumericValue);
            if (sample?.RawValue is not { } raw) return "--";
            var signal = condition.Signal!;
            var label = database.Messages.FirstOrDefault(message => message.Id == signal.MessageId && message.Format == signal.Format)?.Signals
                .FirstOrDefault(value => value.Name == signal.SignalName)?.ValueDescriptions.FirstOrDefault(value => value.RawValue == raw)?.Text;
            return $"{label ?? "未命名"} ({raw.ToString(CultureInfo.InvariantCulture)})";
        }
        void AddFrame(int index, string role, Guid? step, OnlineCanFrame? frame, Guid? responseId = null)
        {
            if (frame is null) return;
            frames.Add(new([index, role, step, frame.SessionId, frame.ChannelIndex, frame.Direction.ToString(), $"0x{frame.Frame.Id:X}", Hex(frame.Frame.Data),
                frame.SessionSequence.ToString(CultureInfo.InvariantCulture), frame.HostTimestamp.ToString("O"), frame.HostMonotonicTicks.ToString(CultureInfo.InvariantCulture),
                frame.DeviceRelativeTimeSeconds, frame.DeviceTimeDomainId, frame.DeviceTimeEpoch.ToString(CultureInfo.InvariantCulture), frame.DeviceTimestampRaw?.ToString(CultureInfo.InvariantCulture),
                frame.DeviceTimeZeroRaw?.ToString(CultureInfo.InvariantCulture), frame.DeviceTimeWrapCount.ToString(CultureInfo.InvariantCulture),
                frame.DeviceTimestampResolutionSeconds, responseId]));
        }
    }
    private static string Literal(TestOperand? value) => value?.Enumeration is { } enumeration ? $"{enumeration.Name} ({enumeration.RawValue})" : Value(value?.Number);
    private static string Hex(IReadOnlyList<byte>? bytes) => bytes is null ? "--" : string.Join(" ", bytes.Select(value => value.ToString("X2")));
}
