using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Api.WorkflowDefinitions.Dtos;

public record WorkflowDefinitionDto(
    string Name,
    BilingualString? Title,
    BilingualString TitlePlural,
    BilingualString? Description,
    int? Index,
    bool IsAlwaysVisible,
    string? InheritsFrom,
    bool IsEmbedded,
    string[] Screens,
    bool CanCreateInstance,
    bool IsPropertyOnly,
    bool MessagesEnabled,
    MessagesSettingsDto? Messages = null
)
{
    public static WorkflowDefinitionDto Create(WorkflowDefinition workflowDefinition,
        bool canCreateInstance = false)
    {
        return new WorkflowDefinitionDto(
            workflowDefinition.Name,
            workflowDefinition.Title,
            workflowDefinition.TitlePlural,
            workflowDefinition.Description,
            workflowDefinition.Index,
            workflowDefinition.IsAlwaysVisible,
            workflowDefinition.InheritsFrom,
            workflowDefinition.IsEmbedded,
            workflowDefinition.Screens.Select(s => s.Name).ToArray(),
            canCreateInstance,
            workflowDefinition.Steps.Count == 0,
            workflowDefinition.MessagesEnabled,
            workflowDefinition.Messages is { Enabled: true } settings
                ? MessagesSettingsDto.From(settings)
                : null
        );
    }
}