using UvA.Workflow.Organizations;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Users.DataNose;

public class DataNoseUserDirectory(IDataNoseApiClient dataNoseApiClient) : IUserDirectory, IUserSearchProvider
{
    public string ProviderKey => DataNoseDirectoryKeys.ProviderKey;
    public string Name => DataNoseUserSourceDefinition.ServiceName;

    public Task<IEnumerable<string>> GetRoles(User user, CancellationToken ct = default)
        => dataNoseApiClient.GetRolesByUser(user.UserName, ct);

    public Task<Organization?> GetOrganization(string uid, CancellationToken ct = default)
        => dataNoseApiClient.GetOrganizationForUser(uid, ct);

    public Task<IEnumerable<UserSearchResult>> FindUsers(string query, CancellationToken ct = default)
        => dataNoseApiClient.SearchPeople(query, ct);

    public Task<IEnumerable<UserSearchResult>> FindUsers(string query, ServiceUserSourceDefinition source,
        CancellationToken ct)
        => dataNoseApiClient.SearchPeople(query, (source as DataNoseUserSourceDefinition)?.SearchOptions, ct);

    public async Task<UserSearchResult?> FindUser(string userName, ServiceUserSourceDefinition source,
        CancellationToken ct)
    {
        var options = (source as DataNoseUserSourceDefinition)?.SearchOptions;
        var user = (await dataNoseApiClient.SearchPeople(userName, options, ct)).FirstOrDefault(MatchesUserName);
        if (user != null || options?.Includes(DataNoseUserGroup.Students) != true ||
            userName is not { Length: 7 } || userName[0] != '0' || !userName.All(char.IsAsciiDigit))
            return user;

        // DataNose indexes the raw SIS ID, while Workflow usernames are zero-padded.
        var studentId = userName.TrimStart('0');
        if (studentId.Length == 0)
            return null;

        var studentsOnly = new DataNoseSearchOptions { Include = [DataNoseUserGroup.Students] };
        return (await dataNoseApiClient.SearchPeople(studentId, studentsOnly, ct)).FirstOrDefault(MatchesUserName);

        bool MatchesUserName(UserSearchResult candidate) =>
            string.Equals(candidate.UserName, userName, StringComparison.OrdinalIgnoreCase);
    }
}