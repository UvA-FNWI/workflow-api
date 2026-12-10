using UvA.Workflow.Notifications;

namespace UvA.Workflow.WorkflowModel;

public enum ActionType
{
    SubmitForm,
    Execute,
    UndoState,
    CreateInstance,
    DeleteInstance
}

public enum ActionIntent
{
    Primary,
    Secondary,
    Destructive,
    SecondaryDestructive
}

public record WorkflowAction(
    string InstanceId,
    ActionType Type,
    BilingualString Title,
    string? Form = null,
    string? Name = null,
    string? UserId = null,
    MailMessage? Mail = null,
    string? Property = null)
{
    public string Id => $"{InstanceId}_{Type}_{Name ?? Property ?? Form ?? UserId}";
}