using UvA.Workflow.Organizations;

namespace UvA.Workflow.Users.DataNose;

public class DataNoseUserDirectory(IDataNoseApiClient dataNoseApiClient) : IUserDirectory
{
    public string ProviderKey => DataNoseDirectoryKeys.ProviderKey;

    public Task<IEnumerable<string>> GetRoles(User user, CancellationToken ct = default)
        => dataNoseApiClient.GetRolesByUser(user.UserName, ct);

    public IEnumerable<string> FilterRoles(IEnumerable<string> roles, IEnumerable<string> configuredRoleNames)
    {
        var configuredRoles = configuredRoleNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return roles.Where(role =>
            !role.StartsWith(DataNoseDirectoryKeys.ActionRolePrefix, StringComparison.OrdinalIgnoreCase) ||
            configuredRoles.Contains(role));
    }

    public Task<Organization?> GetOrganization(string uid, CancellationToken ct = default)
        => dataNoseApiClient.GetOrganizationForUser(uid, ct);
}