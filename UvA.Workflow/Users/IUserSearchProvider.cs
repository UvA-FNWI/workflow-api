using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Users;

public interface IUserSearchProvider
{
    string? Name => null;

    Task<IEnumerable<UserSearchResult>> FindUsers(string query, CancellationToken ct = default);

    Task<IEnumerable<UserSearchResult>> FindUsers(string query, ServiceUserSourceDefinition source,
        CancellationToken ct) => FindUsers(query, ct);

    async Task<UserSearchResult?> FindUser(string userName, ServiceUserSourceDefinition source, CancellationToken ct) =>
        (await FindUsers(userName, source, ct)).FirstOrDefault(user =>
            string.Equals(user.UserName, userName, StringComparison.OrdinalIgnoreCase));
}