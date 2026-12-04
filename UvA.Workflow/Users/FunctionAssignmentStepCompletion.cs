using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Users;

/// <summary>
/// Closes the Assignment step when grant fields are already complete and Status is Active
/// (bootstrap, imports, or API create with initial properties) so standing Active actions apply.
/// </summary>
public interface IFunctionAssignmentStepCompletion
{
    Task TryCompleteAssignmentStepAsync(WorkflowInstance instance, User? actor, CancellationToken ct);
}

public class FunctionAssignmentStepCompletion(
    ModelService modelService,
    EffectService effectService,
    InstanceService instanceService,
    IFunctionAssignmentPolicy functionAssignmentPolicy)
    : IFunctionAssignmentStepCompletion
{
    public const string AssignmentEvent = "Assignment";

    public async Task TryCompleteAssignmentStepAsync(WorkflowInstance instance, User? actor, CancellationToken ct)
    {
        if (!FunctionAssignmentNames.IsFunctionAssignment(instance.WorkflowDefinition))
            return;

        if (FunctionAssignmentLock.AssignmentEnded(instance, modelService))
        {
            await instanceService.UpdateCurrentStep(instance, ct);
            return;
        }

        await functionAssignmentPolicy.PrepareStandingStepAsync(instance, ct);

        var record = FunctionAssignmentParser.Parse(instance);
        if (!record.IsActive || !record.HasCompleteScope)
            return;

        if (actor == null)
            return;

        await effectService.AddEvent(instance, AssignmentEvent, actor, ct);
        await instanceService.UpdateCurrentStep(instance, ct);
    }
}