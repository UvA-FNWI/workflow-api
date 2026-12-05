using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Pdf;

/// <summary>
/// Applies per-entity PDF export exclusions from workflow YAML (<see cref="PdfExportConfiguration"/>).
/// </summary>
public static class PdfFormFilter
{
    public static bool IncludeForm(WorkflowDefinition definition, string formName)
    {
        var excluded = definition.PdfExport?.ExcludeForms;
        return excluded == null || excluded.Count == 0 ||
               !excluded.Contains(formName, StringComparer.OrdinalIgnoreCase);
    }

    public static bool IncludeProperty(WorkflowDefinition definition, string propertyName)
    {
        var excluded = definition.PdfExport?.ExcludeProperties;
        return excluded == null || excluded.Count == 0 ||
               !excluded.Contains(propertyName, StringComparer.OrdinalIgnoreCase);
    }
}