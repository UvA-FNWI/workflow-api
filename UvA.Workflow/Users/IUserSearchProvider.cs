using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Users;

public interface IUserSearchProvider
{
    string? Name => null;

    Task<IEnumerable<UserSearchResult>> FindUsers(string query, UserSearchScope? scope = null,
        CancellationToken ct = default);

    async Task<UserSearchResult?> FindUser(string userName, UserSearchScope? scope = null,
        CancellationToken ct = default)
        => (await FindUsers(userName, scope, ct)).FirstOrDefault(user =>
            string.Equals(user.UserName, userName, StringComparison.OrdinalIgnoreCase));

    Task<IEnumerable<UserSearchResult>> FindUsersForSource(string query, ServiceUserSource source, CancellationToken ct)
        => FindUsers(query, ct: ct);

    async Task<UserSearchResult?> FindUserForSource(string userName, ServiceUserSource source, CancellationToken ct)
        => (await FindUsersForSource(userName, source, ct)).FirstOrDefault(user =>
            string.Equals(user.UserName, userName, StringComparison.OrdinalIgnoreCase));

    bool AllowsSharedEmail(ServiceUserSource source) => false;
}