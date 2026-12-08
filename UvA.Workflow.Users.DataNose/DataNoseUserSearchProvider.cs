using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Users.DataNose;

public class DataNoseUserSearchProvider(IDataNoseApiClient dataNoseApiClient) : IUserSearchProvider
{
    public string Name => DataNoseUserSource.ServiceName;

    public Task<IEnumerable<UserSearchResult>> FindUsersForSource(string query, ServiceUserSource source,
        CancellationToken ct) => FindUsers(query, GetScope(source), ct);

    public Task<UserSearchResult?> FindUserForSource(string userName, ServiceUserSource source, CancellationToken ct)
        => FindUser(userName, GetScope(source), ct);

    public bool AllowsSharedEmail(ServiceUserSource source) =>
        GetScope(source) is { IncludeEmployees: true, IncludeStudents: true };

    private static UserSearchScope? GetScope(ServiceUserSource source)
        => (source as DataNoseUserSource)?.SearchOptions?.ToScope();

    public Task<IEnumerable<UserSearchResult>> FindUsers(string query, UserSearchScope? scope = null,
        CancellationToken ct = default)
        => dataNoseApiClient.SearchPeople(query, scope, ct);

    public async Task<UserSearchResult?> FindUser(string userName, UserSearchScope? scope = null,
        CancellationToken ct = default)
    {
        var user = (await FindUsers(userName, scope, ct)).FirstOrDefault(MatchesUserName);
        if (user != null || scope?.IncludeStudents != true ||
            userName is not { Length: 7 } || userName[0] != '0' || !userName.All(char.IsAsciiDigit))
            return user;

        // DataNose indexes the raw SIS ID, while Workflow usernames are zero-padded.
        var studentId = userName.TrimStart('0');
        if (studentId.Length == 0)
            return null;

        return (await FindUsers(studentId, new UserSearchScope(false, true), ct)).FirstOrDefault(MatchesUserName);

        bool MatchesUserName(UserSearchResult candidate) =>
            string.Equals(candidate.UserName, userName, StringComparison.OrdinalIgnoreCase);
    }
}
