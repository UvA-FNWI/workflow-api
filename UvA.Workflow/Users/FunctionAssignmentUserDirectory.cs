using UvA.Workflow.Organizations;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Users;

/// <summary>
/// Global workflow roles: active <c>FunctionAssignment</c> rows when that entity is in the
/// config (ADR 0043), otherwise the engine SystemAdmin grant store. Department-mapped
/// functions stay on Department user lists and are not returned here.
/// </summary>
public class FunctionAssignmentUserDirectory(
    IFunctionAssignmentStore store,
    ModelService? modelService = null,
    ISystemAdminGrantStore? grants = null) : IUserDirectory
{
    public string ProviderKey => UserProviderKeys.Internal;

    public async Task<IEnumerable<string>> GetRoles(User user, CancellationToken ct = default)
    {
        var cataloguePresent = modelService?.WorkflowDefinitions
            .ContainsKey(FunctionAssignmentNames.WorkflowDefinition) ?? true;
        if (cataloguePresent)
        {
            var assignments = await store.GetForPerson(user.UserName, ct);
            return assignments
                .Where(a => a.IsActive)
                .Select(a => a.Function)
                .Where(name => !string.IsNullOrWhiteSpace(name) &&
                               FunctionAssignmentNames.GlobalRoleFunctions.Contains(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(name => name!)
                .ToArray();
        }

        if (grants != null && await grants.Contains(user.UserName, ct))
            return [FunctionAssignmentNames.SystemAdmin];

        return [];
    }

    public Task<Organization?> GetOrganization(string uid, CancellationToken ct = default)
        => Task.FromResult<Organization?>(null);
}