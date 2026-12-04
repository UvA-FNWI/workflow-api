using UvA.Workflow.Api.Actions.Dtos;
using UvA.Workflow.Api.Infrastructure;
using UvA.Workflow.Api.WorkflowInstances.Dtos;
using UvA.Workflow.Events;
using UvA.Workflow.Users;
using UvA.Workflow.WorkflowModel;
using DomainAction = UvA.Workflow.WorkflowModel.Action;

namespace UvA.Workflow.Api.Actions;

public class ActionsController(
    IWorkflowInstanceRepository workflowInstanceRepository,
    IUserService userService,
    RightsService rightsService,
    ActionExecutionService actionExecutionService,
    EffectService effectService,
    WorkflowInstanceDtoFactory workflowInstanceDtoFactory,
    InstanceService instanceService,
    WorkflowInstanceService workflowInstanceService,
    IFunctionAssignmentPolicy? functionAssignmentPolicy = null
) : ApiControllerBase
{
    [HttpPost]
    public async Task<ActionResult<ExecuteActionPayloadDto>> ExecuteAction([FromBody] ExecuteActionInputDto input,
        CancellationToken ct)
    {
        var currentUser = await userService.GetCurrentUser(ct);
        if (currentUser == null)
            return Unauthorized();

        var realUser = await userService.GetRealUser(ct);
        if (realUser == null)
            throw new Exception("Could not resolve real user");

        var instance = await workflowInstanceRepository.GetById(input.InstanceId, ct);
        if (instance == null)
            return WorkflowInstanceNotFound;

        var result = new EffectResult();

        switch (input.Type)
        {
            case ActionType.DeleteInstance:
                if (!await rightsService.Can(instance, RoleAction.Delete))
                    return Forbidden();

                FunctionAssignmentRecord? deletedAssignment = null;
                if (functionAssignmentPolicy != null &&
                    FunctionAssignmentNames.IsFunctionAssignment(instance.WorkflowDefinition))
                {
                    deletedAssignment = FunctionAssignmentParser.Parse(instance);
                    if (deletedAssignment.IsActive &&
                        string.Equals(deletedAssignment.Function, FunctionAssignmentNames.SystemAdmin,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        await PreviewAssignmentStatus(instance, FunctionAssignmentNames.Revoked, ct);
                    }

                    await effectService.AddEvent(instance, FunctionAssignmentNames.Deleted, realUser, ct);
                }

                await workflowInstanceRepository.Delete(instance.Id, ct);
                if (functionAssignmentPolicy != null && deletedAssignment != null)
                    await functionAssignmentPolicy.AfterSaveAsync(instance, deletedAssignment, ct);
                break;

            case ActionType.Execute:
                if (input.Name == null)
                    return BadRequest("ActionNameRequired", "Action name is required");

                var actions = await rightsService.GetAllowedActions(instance, RoleAction.Execute);
                var action = actions.FirstOrDefault(a => a.Name == input.Name);
                if (action == null)
                    return Forbidden();

                FunctionAssignmentRecord? previousAssignment = null;
                if (functionAssignmentPolicy != null &&
                    FunctionAssignmentNames.IsFunctionAssignment(instance.WorkflowDefinition) &&
                    IsAssignmentLifecycle(action.Name))
                {
                    previousAssignment = FunctionAssignmentParser.Parse(instance);
                    var previewStatus = string.Equals(action.Name, FunctionAssignmentNames.Revoked,
                        StringComparison.OrdinalIgnoreCase)
                        ? FunctionAssignmentNames.Revoked
                        : FunctionAssignmentNames.Active;
                    await PreviewAssignmentStatus(instance, previewStatus, ct);
                }

                result = await actionExecutionService.Execute(instance, action, realUser, input.JobInput, ct);
                if (functionAssignmentPolicy != null && previousAssignment != null)
                    await functionAssignmentPolicy.AfterSaveAsync(instance, previousAssignment, ct);
                break;

            case ActionType.CreateInstance:
                if (input.Name == null)
                    return BadRequest("PropertyRequired", "Property is required");

                var allowedCreates = await instanceService.GetAllowedActions(instance, ct);
                var createAction = allowedCreates.FirstOrDefault(a =>
                    a.Action.Type == RoleAction.CreateRelatedInstance &&
                    a.Action.Property == input.Name);
                if (createAction?.WorkflowDefinition == null)
                    return Forbidden();

                var createdInstance = await workflowInstanceService.CreateRelated(
                    instance, createAction, currentUser, ct);
                await instanceService.UpdateCurrentStep(instance, ct);
                await instanceService.UpdateCurrentStep(createdInstance, ct);

                return Ok(new ExecuteActionPayloadDto(
                    input.Type,
                    await workflowInstanceDtoFactory.Create(instance, ct),
                    result,
                    await workflowInstanceDtoFactory.Create(createdInstance, ct)
                ));
        }

        return Ok(new ExecuteActionPayloadDto(
            input.Type,
            input.Type == ActionType.DeleteInstance ? null : await workflowInstanceDtoFactory.Create(instance, ct),
            result
        ));
    }

    private static bool IsAssignmentLifecycle(string? actionName) =>
        string.Equals(actionName, FunctionAssignmentNames.Revoked, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(actionName, FunctionAssignmentNames.Reactivated, StringComparison.OrdinalIgnoreCase);

    private async Task PreviewAssignmentStatus(WorkflowInstance instance, string status, CancellationToken ct)
    {
        if (functionAssignmentPolicy == null)
            return;

        instance.Properties.TryGetValue(FunctionAssignmentNames.Status, out var previousStatus);
        instance.Properties[FunctionAssignmentNames.Status] = status;
        try
        {
            await functionAssignmentPolicy.ValidateAsync(instance, requireCompleteScope: true, ct);
        }
        finally
        {
            if (previousStatus == null)
                instance.Properties.Remove(FunctionAssignmentNames.Status);
            else
                instance.Properties[FunctionAssignmentNames.Status] = previousStatus;
        }
    }
}