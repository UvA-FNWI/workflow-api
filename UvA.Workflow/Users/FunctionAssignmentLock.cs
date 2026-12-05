using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Users;

public static class FunctionAssignmentLock
{
    /// <summary>
    /// After the Assignment step ends, the grant is version 1. Correct it by revoke + a new assignment,
    /// not by editing the submitted form. SystemAdmin's unscoped Edit would otherwise keep the form open.
    /// </summary>
    public static bool AssignmentEnded(WorkflowInstance instance, ModelService model, ObjectContext? context = null)
    {
        if (!FunctionAssignmentNames.IsFunctionAssignment(instance.WorkflowDefinition))
            return false;
        if (!model.WorkflowDefinitions.TryGetValue(instance.WorkflowDefinition, out var definition))
            return false;

        var assignment = definition.AllSteps.FirstOrDefault(step => step.Name == "Assignment");
        if (assignment == null)
            return false;

        context ??= model.CreateContext(instance);
        return assignment.HasEnded(context);
    }
}