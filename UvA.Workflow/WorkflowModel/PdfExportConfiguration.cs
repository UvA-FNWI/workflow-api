namespace UvA.Workflow.WorkflowModel;

/// <summary>
/// Entity-level configuration for instance PDF export.
/// </summary>
public class PdfExportConfiguration
{
    /// <summary>
    /// When true, users with the ExportInstancePdf role action may export this workflow type.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Form names omitted from instance PDF export for this workflow type.
    /// </summary>
    public List<string> ExcludeForms { get; set; } = [];

    /// <summary>
    /// Property names omitted from PDF export across included forms.
    /// </summary>
    public List<string> ExcludeProperties { get; set; } = [];

    public PdfExportConfiguration Clone() => new()
    {
        Enabled = Enabled,
        ExcludeForms = [.. ExcludeForms],
        ExcludeProperties = [.. ExcludeProperties],
    };
}