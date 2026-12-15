namespace UvA.Workflow.Users;

/// <summary>
/// A per-provider external directory (e.g. DataNose, EduId) that exposes the user attributes the
/// application sources externally: roles and organisation.
/// </summary>
public interface IUserDirectory
{
    string ProviderKey { get; }

    Task<IEnumerable<string>> GetRoles(User user, CancellationToken ct = default);

    IEnumerable<string> FilterRoles(IEnumerable<string> roles, IEnumerable<string> configuredRoleNames) => roles;

    /// <summary>
    /// Looks up a user's organisation by their uid. Returns null when the directory has no
    /// organisation for them.
    /// </summary>
    Task<Organization?> GetOrganization(string uid, CancellationToken ct = default);
}