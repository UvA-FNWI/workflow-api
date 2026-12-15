using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Api.WorkflowDefinitions.Dtos;

public record WorkflowDefinitionDto(
    string Name,
    BilingualString? Title,
    BilingualString TitlePlural,
    BilingualString? Description,
    int? Index,
    Icon? Icon,
    bool IsAlwaysVisible,
    string? InheritsFrom,
    bool IsEmbedded,
    ScreenSummaryDto[] Screens,
    bool CanCreateInstance,
    bool IsPropertyOnly,
    IReadOnlyList<string> Languages,
    bool MessagesEnabled,
    MessagesSettingsDto? Messages = null,
    bool PdfExportEnabled = false,
    DocumentVersionsSettingsDto? DocumentVersions = null
)
{
    public static WorkflowDefinitionDto Create(WorkflowDefinition workflowDefinition,
        bool canCreateInstance = false,
        Func<Screen, bool>? screenFilter = null)
    {
        var languages = workflowDefinition.EffectiveLanguages;
        var screens = screenFilter == null
            ? workflowDefinition.Screens
            : workflowDefinition.Screens.Where(screenFilter);
        return new WorkflowDefinitionDto(
            workflowDefinition.Name,
            BilingualString.Resolve(workflowDefinition.Title, languages),
            BilingualString.Resolve(workflowDefinition.TitlePlural, languages),
            BilingualString.Resolve(workflowDefinition.Description, languages),
            workflowDefinition.Index,
            workflowDefinition.Icon,
            workflowDefinition.IsAlwaysVisible,
            workflowDefinition.InheritsFrom,
            workflowDefinition.IsEmbedded,
            screens.Select(ScreenSummaryDto.Create).ToArray(),
            canCreateInstance,
            workflowDefinition.Steps.Count == 0,
            languages,
            workflowDefinition.MessagesEnabled,
            workflowDefinition.Messages is { Enabled: true } settings
                ? MessagesSettingsDto.From(settings)
                : null,
            workflowDefinition.IsPdfExportEnabled,
            workflowDefinition.DocumentVersions is { } documentVersions
                ? DocumentVersionsSettingsDto.From(documentVersions)
                : null
        );
    }

    /// <summary>
    /// Hub / landing: top-level screens, plus related screens with <see cref="Screen.Overview"/>
    /// (not <see cref="Screen.MatchProperty"/> parent scopes like other assignments).
    /// </summary>
    public static WorkflowDefinitionDto CreateForAccessibleOverview(WorkflowDefinition workflowDefinition) =>
        Create(workflowDefinition, screenFilter: static screen =>
            string.IsNullOrEmpty(screen.Relation)
            || screen.Overview && string.IsNullOrEmpty(screen.MatchProperty));
}