using System.Globalization;
using CanDataAnalyse.Devices.Injection;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed record BmsInjectionEncodingPreview(string Test, string Stage, int Step, string Parameter,
    string Operation, string Value, string RawValue, string FrameId, string Payload)
{
    internal static IReadOnlyList<BmsInjectionEncodingPreview> FromPlan(BmsInjectionSuitePlan plan)
    {
        var rows = new List<BmsInjectionEncodingPreview>();
        foreach (var test in plan.Tests)
        {
            Append(test.Definition.Name, "Injection.Run.Preparation", test.Preparation);
            Append(test.Definition.Name, "Injection.Run.Injection", test.Steps);
        }
        return rows.AsReadOnly();

        void Append(string test, string stage, IReadOnlyList<PreparedBmsInjectionStep> steps)
        {
            for (var i = 0; i < steps.Count; i++)
            {
                var request = steps[i].RequestTemplate;
                var parameter = request.Parameter;
                var raw = parameter.Kind == BmsInjectionValueKind.SignedInteger ? unchecked((int)request.RawValue).ToString(CultureInfo.CurrentCulture)
                    : request.RawValue.ToString(CultureInfo.CurrentCulture);
                var value = request.Operation == BmsInjectionOperation.Cancel ? "--" : parameter.Resolution is { } resolution
                    ? BmsInjectionDesignUi.ValueText(parameter.Id,
                        (parameter.Kind == BmsInjectionValueKind.SignedInteger ? unchecked((int)request.RawValue) : (decimal)request.RawValue) * resolution)
                        + " " + BmsInjectionDesignUi.ValueUnit(parameter.Id)
                    : BmsInjectionDesignUi.ExternalValueText(request.Frame.Data.Skip(2).Take(4).ToArray());
                rows.Add(new(test, ProtocolTestUi.Text(stage), i + 1, BmsInjectionDesignUi.Parameter(parameter),
                    ProtocolTestUi.Text("Injection.Operation." + request.Operation), value, raw + $" (0x{request.RawValue:X8})",
                    $"0x{request.Frame.Id:X8}", string.Join(" ", request.Frame.Data.Take(7).Select(b => b.ToString("X2"))) + " XX"));
            }
        }
    }
}
