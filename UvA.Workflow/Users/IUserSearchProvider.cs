using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Users;

public interface IUserSearchProvider : IUserSearchSource
{
    string Name { get; }

    Task<IEnumerable<UserSearchResult>> FindUsers(string query, ServiceUserSourceDefinition source,
        CancellationToken ct);

    async Task<UserSearchResult?> FindUser(string userName, ServiceUserSourceDefinition source, CancellationToken ct) =>
        (await FindUsers(userName, source, ct)).FirstOrDefault(user =>
            string.Equals(user.UserName, userName, StringComparison.OrdinalIgnoreCase));
}