using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Users;

/// <summary>
/// Catalogue invariants YAML cannot express yet (ADR 0043 §5). Institution is YAML
/// required-when. OrgUnit is optional for ISO/PO/Viewer (empty = ISO.UvA office).
/// This policy keeps unique grant, last SystemAdmin, IM-function OrgUnit required,
/// and Institution copied from a faculty OrgUnit.
/// </summary>
/// <remarks>
/// Faculty IM does not grant functions. Assignment is SystemAdmin-only until
/// CurrentUser is in ObjectContext (then decide whether IM, or another role,
/// may grant ISO/PO/Viewer in their unit).
/// </remarks>
public interface IFunctionAssignmentPolicy
{
    Task ValidateAsync(WorkflowInstance instance, bool requireCompleteScope, CancellationToken ct = default);

    /// <summary>
    /// Ensures derived scope (e.g. Institution from OrgUnit) is on the instance before standing-step actions.
    /// </summary>
    Task PrepareStandingStepAsync(WorkflowInstance instance, CancellationToken ct = default);

    /// <summary>
    /// Copies Institution from a faculty OrgUnit's parent, then rebuilds department holder lists.
    /// </summary>
    Task AfterSaveAsync(WorkflowInstance instance, FunctionAssignmentRecord? previous,
        CancellationToken ct = default);
}