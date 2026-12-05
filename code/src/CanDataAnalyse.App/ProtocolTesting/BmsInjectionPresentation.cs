using System.Windows.Media;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.Devices.Injection;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed record InjectionDisplayState(string Text, Brush Brush, string Icon);

internal static class BmsInjectionPresentation
{
    private static readonly Brush WarningBrush = CreateWarningBrush();
    internal static InjectionDisplayState State(string key) => new(Text(key), key switch
    {
        "Passed" or "Confirmed" => Brushes.ForestGreen,
        "Failed" or "Faulted" or "PreparationFailed" or "Violation" => Brushes.Firebrick,
        "Indeterminate" => WarningBrush,
        "Running" or "Pending" or "Waiting" => Brushes.RoyalBlue,
        _ => TextPresentation.MutedBrush
    }, key switch
    {
        "Passed" or "Confirmed" => ButtonIcon.Apply,
        "Failed" or "Faulted" or "PreparationFailed" or "Violation" => ButtonIcon.ClearSearch,
        "Indeterminate" => ButtonIcon.Info,
        "Running" or "Pending" or "Waiting" => ButtonIcon.Play,
        "Stopped" => ButtonIcon.Stop,
        "Disabled" => ButtonIcon.Pause,
        _ => ButtonIcon.History
    });

    internal static InjectionDisplayState Item(BmsInjectionItemExecution item) => State(item.End switch
    {
        BmsInjectionSuiteEnd.Canceled => "Stopped",
        BmsInjectionSuiteEnd.PreparationFailed => "PreparationFailed",
        BmsInjectionSuiteEnd.ObservationFailed when item.Code == "INJECTION_RESPONSE_COVERAGE_INCOMPLETE" => "Indeterminate",
        not BmsInjectionSuiteEnd.Completed => "Faulted",
        _ => item.BusinessState switch
        {
            BmsInjectionResponseState.Passed => "Passed",
            BmsInjectionResponseState.Violation => "Violation",
            _ => "Indeterminate"
        }
    });

    internal static string Reason(string? code) => ProtocolTestUi.Text(ReasonKey(code));
    internal static string ReasonKey(string? code) => "Injection.View.Reason." + (code switch
    {
        "INJECTION_ITEM_COMPLETED" or "INJECTION_RESPONSE_MATCHED" => "Completed",
        "INJECTION_HOLD_COMPLETED" => "HoldCompleted",
        "INJECTION_HOLD_STATE_CHANGED" => "HoldStateChanged",
        "INJECTION_RESPONSE_DEADLINE_EXCEEDED" => "Deadline",
        "INJECTION_RESPONSE_TOO_EARLY" => "TooEarly",
        "INJECTION_RESPONSE_WINDOW_EXPIRED" => "WindowExpired",
        "INJECTION_RESPONSE_COVERAGE_INCOMPLETE" or "INJECTION_RESPONSE_INCOMPLETE" => "Coverage",
        "INJECTION_DEVICE_TIME_STALLED" => "ClockStalled",
        "INJECTION_SOURCE_UNAVAILABLE" or "INJECTION_SOURCE_CHANGED" or "INJECTION_STREAM_ENDED" => "Source",
        "INJECTION_SOURCE_INCOMPLETE" or "INJECTION_RESPONSE_BUFFER_OVERFLOW" => "Integrity",
        "INJECTION_TIMELINE_CHANGED" or "INJECTION_TIME_REGRESSION" or "INJECTION_HOST_TIME_REGRESSION" or
            "INJECTION_TIME_SOURCE_UNAVAILABLE" or "INJECTION_SEQUENCE_INVALID" or "INJECTION_TIME_PRECISION_UNSUPPORTED" or
            "INJECTION_TIME_RANGE_UNSUPPORTED" => "Time",
        "INJECTION_PREPARATION_NOT_SATISFIED" => "Preparation",
        "INJECTION_SUITE_STOPPED" or "INJECTION_STEP_CANCELED" => "Stopped",
        "INJECTION_TRANSMISSION_STOPPED" or "INJECTION_OWNERSHIP_LOST" => "TransmissionStopped",
        "INJECTION_STEP_TIMEDOUT" => "ReplyTimeout",
        "INJECTION_STEP_REJECTED" => "Rejected",
        "INJECTION_STEP_RESERVEDRESULT" or "INJECTION_CONFIRMATION_INVALID" => "Protocol",
        "INJECTION_STEP_SENDFAILED" => "Send",
        "INJECTION_RESULT_PERSISTENCE_FAILED" or "INJECTION_RESULT_UNFINALIZED" => "Persistence",
        "INJECTION_RECORDING_FAILED" => "Recording",
        "INJECTION_RESPONSE_NOT_ARMED" => "NotArmed",
        "INJECTION_RESPONSE_AWAITING_CONFIRMATION" => "AwaitingConfirmation",
        "INJECTION_RESPONSE_PENDING" => "Pending",
        _ => "Other"
    });

    internal static string Explanation(BmsInjectionItemExecution item)
    {
        var business = item.BusinessState;
        var reason = item.End == BmsInjectionSuiteEnd.Completed ? Reason(item.DecisiveResponse?.Code) : Reason(item.Code);
        if (item.End == BmsInjectionSuiteEnd.Completed) return reason;
        return business is BmsInjectionResponseState.Passed or BmsInjectionResponseState.Violation
            ? ProtocolTestUi.Format("Injection.View.FixedBusiness", State(business == BmsInjectionResponseState.Passed ? "Passed" : "Violation").Text, reason)
            : reason + " " + Text("BusinessNotProven");
    }
    internal static string Text(string key) => ProtocolTestUi.Text("Injection.View." + key);
    private static Brush CreateWarningBrush()
    {
        var brush = new SolidColorBrush(Color.FromRgb(0xA1, 0x5C, 0)); brush.Freeze(); return brush;
    }
}
