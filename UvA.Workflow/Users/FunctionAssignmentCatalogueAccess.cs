using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Users;

/// <summary>
/// Register hub and list access from active function-assignment rows (ADR 0043).
/// ISO/PO see all catalogue rows (view); edit stays instance-scoped in RightsService.
/// Viewer rows are scoped via Department holder lists and inheritRole.
/// </summary>
public class FunctionAssignmentCatalogueAccess(
    IFunctionAssignmentStore store,
    IUserService userService,
    ModelService modelService)
{
    public static readonly HashSet<string> RegisterNavigationFunctions =
        new(StringComparer.OrdinalIgnoreCase) { "ISO", "PO", "Viewer" };

    public static readonly HashSet<string> RegisterViewAllFunctions =
        new(StringComparer.OrdinalIgnoreCase) { "ISO", "PO" };

    public async Task<IReadOnlyList<FunctionAssignmentRecord>> GetActiveForCurrentUser(CancellationToken ct = default)
    {
        var user = await userService.GetCurrentUser(ct);
        if (user == null || string.IsNullOrWhiteSpace(user.UserName))
            return [];

        return (await store.GetForPerson(user.UserName, ct))
            .Where(assignment => assignment.IsActive)
            .Where(assignment => !string.IsNullOrWhiteSpace(assignment.Function) &&
                                 RegisterNavigationFunctions.Contains(assignment.Function))
            .ToList();
    }

    public bool SupportsCatalogueNavigation(string workflowDefinition)
    {
        if (!modelService.WorkflowDefinitions.TryGetValue(workflowDefinition, out var definition))
            return false;

        return definition.GlobalActions.Any(action =>
            action.Type == RoleAction.View &&
            action.Roles.Any(role => RegisterNavigationFunctions.Contains(role)));
    }

    public async Task<bool> HasRegisterNavigationForDefinition(string workflowDefinition,
        CancellationToken ct = default)
    {
        if (!SupportsCatalogueNavigation(workflowDefinition))
            return false;

        var assignments = await GetActiveForCurrentUser(ct);
        return assignments.Count > 0;
    }

    public async Task<bool> HasRegisterViewAll(string workflowDefinition, CancellationToken ct = default)
    {
        if (!SupportsCatalogueNavigation(workflowDefinition))
            return false;

        var assignments = await GetActiveForCurrentUser(ct);
        return assignments.Any(assignment => RegisterViewAllFunctions.Contains(assignment.Function!));
    }

    public async Task<HashSet<string>> GetRegisterViewAllRoleNames(CancellationToken ct = default)
    {
        var assignments = await GetActiveForCurrentUser(ct);
        return assignments
            .Select(assignment => assignment.Function)
            .Where(function => function != null && RegisterViewAllFunctions.Contains(function))
            .Select(function => function!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
}