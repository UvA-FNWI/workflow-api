using UvA.Workflow.Users;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.WorkflowInstances;

public class DocumentVersionRegisterService(
    ModelService modelService,
    WorkflowInstanceService workflowInstanceService)
{
    public async Task TryAppendReleaseAsync(
        WorkflowInstance instance,
        Form form,
        string? releaseReason,
        User user,
        CancellationToken ct)
    {
        var workflowDef = modelService.WorkflowDefinitions[instance.WorkflowDefinition];
        if (!workflowDef.IsDocumentVersionsEnabled)
            return;

        var settings = workflowDef.DocumentVersions!;
        if (!string.Equals(form.Name, settings.ReleaseForm, StringComparison.Ordinal))
            return;

        if (string.IsNullOrWhiteSpace(settings.ReleaseRegisterProperty))
            return;

        var majorValue = instance.GetProperty(null, settings.ReleasedMajorProperty);
        var major = majorValue switch
        {
            { IsInt32: true } => majorValue.AsInt32,
            { IsInt64: true } => (int)majorValue.AsInt64,
            _ => 0
        };
        if (major <= 0)
            return;

        var entry = new BsonDocument
        {
            { "VersionMajor", major },
            { "VersionMinor", 0 },
            { "ReleaseReason", string.IsNullOrWhiteSpace(releaseReason) ? BsonNull.Value : releaseReason },
            { "ReleasedAt", DateTime.UtcNow },
            { "ReleasedBy", InstanceUser.FromUser(user).ToBsonDocument() }
        };

        await workflowInstanceService.AppendPropertyValue(
            instance,
            [settings.ReleaseRegisterProperty],
            entry,
            ct);
    }
}