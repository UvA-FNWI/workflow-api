using System.Linq.Expressions;
using Microsoft.Extensions.Caching.Memory;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Users;

public class MockUserService(IUserRepository userRepository, IMemoryCache cache)
    : UserServiceBase(userRepository, cache), IUserService
{
    private static readonly IEnumerable<User> DummyUsers =
    [
        new() { UserName = "1", DisplayName = "User 1", Email = "1@invalid.invalid" },
        new() { UserName = "2", DisplayName = "User 2", Email = "2@invalid.invalid" },
        new() { UserName = "3", DisplayName = "User 3", Email = "3@invalid.invalid" }
    ];

    private static readonly IEnumerable<string> Roles = ["Coordinator", "Api", "Admin"];

    public Task<IEnumerable<string>> GetRoles(User user, CancellationToken ct = default) => Task.FromResult(Roles);

    public Task<IEnumerable<UserSearchResult>> FindUsers(string query, bool includeExternalUsers,
        UserSearchScope? scope = null, CancellationToken ct = default)
        => Task.FromResult(DummyUsers
            .Where(u => u.DisplayName.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .Select(r => new UserSearchResult(r.UserName, r.DisplayName, r.Email, UserSearchSources.Repository))
            .Where(result => includeExternalUsers || !result.IsExternal));

    public Task<IEnumerable<UserSearchResult>> FindUsersForSource(string query, bool includeExternalUsers,
        ServiceUserSource source, CancellationToken ct) => FindUsers(query, includeExternalUsers, ct: ct);

    public async Task<UserSearchResult?> FindUserForSource(string userName, bool includeExternalUsers,
        ServiceUserSource source, CancellationToken ct)
        => (await FindUsers(userName, includeExternalUsers, ct: ct)).FirstOrDefault(user =>
            string.Equals(user.UserName, userName, StringComparison.OrdinalIgnoreCase));

    public async Task<User?> GetCurrentUser(CancellationToken ct = default)
    {
        var user = DummyUsers.First();
        return await AddOrUpdateUser(user.UserName, user.DisplayName, user.Email, UserProviderKeys.Internal, null,
            user.Picture, ct);
    }

    public Task<User?> GetRealUser(CancellationToken ct = default) => GetCurrentUser(ct);

    public Task<IEnumerable<string>> GetRolesOfCurrentUser(CancellationToken ct = default) => Task.FromResult(Roles);

    public Task<Organization?> GetOrganizationForUser(string uid, CancellationToken ct = default)
        => Task.FromResult<Organization?>(null);

    public Task SyncUserInInstances(User user, Expression<Func<InstanceUser, object>>[] fields, CancellationToken ct)
        => Task.CompletedTask;
}