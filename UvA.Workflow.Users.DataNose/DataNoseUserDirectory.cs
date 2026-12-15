using UvA.Workflow.Organizations;

namespace UvA.Workflow.Users.DataNose;

public class DataNoseUserDirectory(IDataNoseApiClient dataNoseApiClient) : IUserDirectory
{
    public string ProviderKey => DataNoseDirectoryKeys.ProviderKey;

    public Task<IEnumerable<string>> GetRoles(User user, CancellationToken ct = default)
        => dataNoseApiClient.GetActionsByUser(user.UserName, ct);

    public IEnumerable<string> FilterRoles(IEnumerable<string> roles, IEnumerable<string> configuredRoleNames)
        => configuredRoleNames.Intersect(roles, StringComparer.OrdinalIgnoreCase);

    public Task<Organization?> GetOrganization(string uid, CancellationToken ct = default)
        => dataNoseApiClient.GetOrganizationForUser(uid, ct);
}