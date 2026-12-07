using UvA.Workflow.Organizations;

namespace UvA.Workflow.Users.DataNose;

public interface IDataNoseApiClient
{
    Task<IEnumerable<string>> GetActionsByUser(string userId, CancellationToken ct = default);

    Task<IEnumerable<UserSearchResult>> SearchPeople(string query, UserSearchScope? scope = null,
        CancellationToken ct = default);

    Task<Organization?> GetOrganizationForUser(string uid, CancellationToken ct = default);
}