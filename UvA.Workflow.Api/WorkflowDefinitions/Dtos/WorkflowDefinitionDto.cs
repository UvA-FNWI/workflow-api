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
    MessagesSettingsDto? Messages = null
)
{
    public static WorkflowDefinitionDto Create(WorkflowDefinition workflowDefinition,
        bool canCreateInstance = false)
    {
        var languages = workflowDefinition.EffectiveLanguages;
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
            workflowDefinition.Screens.Select(ScreenSummaryDto.Create).ToArray(),
            canCreateInstance,
            workflowDefinition.Steps.Count == 0,
            languages,
            workflowDefinition.MessagesEnabled,
            workflowDefinition.Messages is { Enabled: true } settings
                ? MessagesSettingsDto.From(settings)
                : null
        );
    }
}