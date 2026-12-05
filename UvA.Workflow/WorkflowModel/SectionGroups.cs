namespace UvA.Workflow.WorkflowModel;

/// <summary>
/// Section ids for dossier, overview, and PDF grouping (<c>group:</c> in Step/Screen YAML).
/// </summary>
public static class SectionGroups
{
    public const string DefaultId = "general";

    public static string ResolveId(string? group) =>
        string.IsNullOrWhiteSpace(group) ? DefaultId : group;
}