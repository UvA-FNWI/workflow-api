using UvA.Workflow.Api.Infrastructure;
using UvA.Workflow.Api.Submissions.Dtos;
using UvA.Workflow.Api.Users.Dtos;
using UvA.Workflow.Api.WorkflowDefinitions.Dtos;
using UvA.Workflow.Events;
using UvA.Workflow.Notifications;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Api.WorkflowInstances.Dtos;

public record WorkflowInstanceBasicDto(
    string Id,
    string? CurrentStep
);

public record UndoRequest(string OperationId, string Reason);

public record WorkflowInstanceDto(
    string Id,
    string? Title,
    WorkflowDefinitionDto WorkflowDefinition,
    string? CurrentStep,
    string? ParentId,
    ActionDto[] Actions,
    ActionDto[] PinnedActions,
    FieldDto[] Fields,
    StepDto[] Steps,
    SubmissionDto[] Submissions,
    RoleAction[] Permissions,
    bool CanUseAdminTools,
    bool CanImpersonate,
    string[] ViewerRoles,
    InfoCardDto[] InfoCards,
    PreviewableFormDto[] PreviewableForms,
    ProgressInformationDto? StoppedProgress = null
);

public record FieldDto(string? Key, BilingualString Title, object? Value, bool IsHighlighted, int? Order);

public record StepVersionDto
{
    public int VersionNumber { get; init; }
    public DateTime? CompletionTimestamp { get; init; }
    public List<SubmissionDto> Submissions { get; init; } = [];
}

public record StepVersionsDto(StepVersionDto? Current, List<StepVersionDto> History);

public record StepHeaderStatusDto(
    StepHeaderPillType Type,
    BilingualString? Label
);

public record ProgressInformationDto(
    BilingualString Text,
    StatusColor? Color,
    string? Event = null);

public record UndoCandidateDto(
    OperationType Type,
    BilingualString StepTitle,
    BilingualString SourceTitle,
    DateTime OccurredAt,
    string OperationId
);

public record DeadlineDto(
    DateTimeOffset? Date,
    DeadlineType Type,
    bool IsPassed,
    BilingualString? Message);

public enum StepImportStatus
{
    Available,
    Unavailable,
    Restricted
}

public record SharedParticipantDto(string DisplayName);

public record ImportedStepSourceDto(string InstanceId, string StepId, SharedParticipantDto[] Participants);

public record StepDto(
    string Id,
    BilingualString Title,
    Icon? Icon,
    string? Event,
    DateTime? DateCompleted,
    DeadlineDto? Deadline,
    StepDto[]? Children,
    StepHeaderStatusDto? HeaderStatus,
    StepResultsType ResultsType,
    bool ExpectsSubmission,
    bool HasSubmission,
    StepHierarchyMode HierarchyMode = StepHierarchyMode.Sequential,
    StepChildrenLayout ChildrenLayout = StepChildrenLayout.Combined,
    bool SingleProgressMarker = false,
    StepVersionsDto? Versions = null,
    UndoCandidateDto? UndoCandidate = null,
    List<SubmissionDto>? Submissions = null,
    bool IsAvailable = false,
    bool IsActive = false,
    ImportedStepSourceDto? ImportedFrom = null,
    StepImportStatus? ImportStatus = null,
    PageElementDto[]? Description = null);

public record ActionDto(
    ActionType Type,
    BilingualString Title,
    string? Form = null,
    string? Name = null,
    string? UserId = null,
    MailMessage? Mail = null,
    string? Property = null,
    string[] Steps = null!,
    ActionIntent Intent = ActionIntent.Primary,
    FormLayout? FormLayout = null,
    bool AutoOpenForm = false
)
{
    public string Id => $"{Type}_{Name ?? Property ?? Form ?? UserId}";

    public static ActionDto Create(InstanceService.AllowedAction action)
    {
        var steps = action.DisplaySteps ?? [];

        ActionDto dto = action.Action.Type switch
        {
            RoleAction.CreateRelatedInstance => new(
                ActionType.CreateInstance,
                action.Action.Label ?? Add(action.WorkflowDefinition?.DisplayTitle ?? "form"),
                Form: action.Action.Property
            ),
            RoleAction.Execute => new(
                ActionType.Execute,
                action.DisplayLabel ?? action.Action.Label ?? action.Action.Name ?? "Action",
                Name: action.Action.Name,
                Mail: action.Mail
            ),
            RoleAction.Submit => new(
                ActionType.SubmitForm,
                action.Action.Label ?? Add(action.Form?.Name ?? "form"),
                Form: action.Form?.Name,
                FormLayout: action.Form?.Layout,
                AutoOpenForm: !action.Action.NoAutoOpenForm && action.Form?.Layout != WorkflowModel.FormLayout.Modal
            ),
            _ => throw new ArgumentOutOfRangeException()
        };
        return dto with
        {
            Steps = steps,
            Intent = action.Action.Intent
        };
    }

    private static BilingualString Add(BilingualString target)
    {
        var title = WorkflowLocalization.WithFallback(target);
        return new BilingualString($"Add {title.En.ToLower()}", $"{title.Nl} toevoegen");
    }
}

public record InstanceEventDto(
    string Id,
    DateTime? Date
)
{
    /// <summary>
    /// Creates an InstanceEventDto from an InstanceEvent domain entity
    /// </summary>
    public static InstanceEventDto Create(InstanceEvent instanceEvent)
    {
        return new InstanceEventDto(instanceEvent.Id, instanceEvent.Date);
    }
}

public record RelatedUserRolesDto(
    string Role,
    BilingualString Title,
    UserDto[] Users,
    bool AllowsExternalUsers,
    bool AllowsAssignment,
    bool AllowsMultipleUsers,
    bool CanEdit
);

public record RelatedUserGroupDto(
    string Name,
    BilingualString Title,
    RelatedUserRolesDto[] UserRoles
);

public record InfoCardItemDto(
    string Name,
    InfoCardItemType Type,
    BilingualString Text,
    BilingualString Url,
    BilingualString? LinkError = null
)
{
    public static InfoCardItemDto? TryCreate(InfoCardItem item, ObjectContext context)
    {
        if (item.UrlTemplate == null) return null;
        var (url, error) = item.UrlTemplate.TryExecute(context);
        return error == null && string.IsNullOrWhiteSpace(url.En) && string.IsNullOrWhiteSpace(url.Nl)
            ? null
            : new InfoCardItemDto(item.Name, item.Type, item.Text, url, error);
    }
}

public record InfoCardUserDto(string DisplayName, string? Picture);

public record InfoCardFieldDto(
    BilingualString Title,
    object Value,
    string? Href,
    string? Icon,
    string? LinkError = null
)
{
    public static InfoCardFieldDto? TryCreate(InfoCardField field, ObjectContext context)
    {
        var value = field.GetValue(context);
        if (value is object[] { Length: 1 } values)
            value = values[0];
        if (value == null || value is string text && string.IsNullOrWhiteSpace(text) || value is Array { Length: 0 })
            return null;

        var (href, error) = field.LinkTemplate?.TryExecute(context) ?? default;
        return new InfoCardFieldDto(field.DisplayTitle, value, href, field.Icon, error);
    }
}

public record InfoCardTextElementDto(BilingualString Text, CollapsibleLabels? Collapsible);

public record InfoCardDto(
    string Name,
    BilingualString? Title,
    InfoCardType Type,
    InfoCardUserDto? User = null,
    InfoCardFieldDto[]? Fields = null,
    BilingualString? EmptyText = null,
    RelatedUserGroupDto[]? Groups = null,
    InfoCardItemDto[]? Items = null,
    BilingualString? Content = null,
    InfoCardTextElementDto[]? Elements = null
);