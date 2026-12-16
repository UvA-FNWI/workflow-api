namespace UvA.Workflow.Api.WorkflowInstances.Dtos;

public record RelatedScreenDto(
    string WorkflowDefinition,
    string ScreenName,
    BilingualString Title,
    string? MatchProperty = null
);