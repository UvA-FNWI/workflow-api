using System.Text.Json;

namespace UvA.Workflow.Api.WorkflowInstances.Dtos;

public record CreateWorkflowInstanceDto(
    string WorkflowDefinition,
    string? ParentId = null,
    string? ScreenName = null,
    Dictionary<string, JsonElement>? InitialProperties = null
);