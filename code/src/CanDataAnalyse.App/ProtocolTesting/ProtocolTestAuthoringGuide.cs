using System.IO;
using CanDataAnalyse.App.Localization;

namespace CanDataAnalyse.App.ProtocolTesting;

internal static class ProtocolTestAuthoringGuide
{
    internal static string Load(AppLanguage language)
    {
        var name = "ProtocolTesting.case-authoring-guide." + language.ToCultureName() + ".md";
        using var stream = typeof(ProtocolTestAuthoringGuide).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException("Bundled protocol test authoring guide is missing: " + name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
