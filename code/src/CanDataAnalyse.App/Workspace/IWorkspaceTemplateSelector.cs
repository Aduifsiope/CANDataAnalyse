using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.App.Workspace;

public interface IWorkspaceTemplateSelector
{
    bool TrySelectTemplate(out CsvTemplate? template, out string? templatePath);
}
