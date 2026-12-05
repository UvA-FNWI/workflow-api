namespace UvA.Workflow.Api.WorkflowInstances.Dtos;

public record DocumentVersionReleaseDto(
    int MajorVersion,
    string VersionLabel,
    string? ReleaseNote,
    DateTime? ReleasedAt,
    string? ReleasedBy);