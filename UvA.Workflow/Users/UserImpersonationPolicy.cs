using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Users;

public sealed record UserImpersonationPolicy(
    string SuperAdminRoleName,
    IUserSearchProvider Provider,
    ServiceUserSourceDefinition SearchSource)
{
    public bool IsSuperAdmin(IEnumerable<string> roles) =>
        roles.Contains(SuperAdminRoleName, StringComparer.OrdinalIgnoreCase);
}