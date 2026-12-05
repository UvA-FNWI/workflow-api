using UvA.Workflow.Users;

namespace UvA.Workflow.Tests.Helpers;

public class MemorySystemAdminGrantStore : ISystemAdminGrantStore
{
    private readonly List<SystemAdminGrant> _grants = [];

    public Task<IReadOnlyList<SystemAdminGrant>> GetAll(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<SystemAdminGrant>>(_grants.ToArray());

    public Task<bool> HasAny(CancellationToken ct = default) =>
        Task.FromResult(_grants.Count > 0);

    public Task<bool> Contains(string userName, CancellationToken ct = default) =>
        Task.FromResult(_grants.Any(g =>
            string.Equals(g.UserName, userName.Trim(), StringComparison.OrdinalIgnoreCase)));

    public Task Add(string userName, string? createdBy, CancellationToken ct = default)
    {
        var key = userName.Trim().ToLowerInvariant();
        if (_grants.Any(g => g.UserName == key))
            return Task.CompletedTask;
        _grants.Add(new SystemAdminGrant(key, DateTime.UtcNow, createdBy));
        return Task.CompletedTask;
    }

    public Task Remove(string userName, CancellationToken ct = default)
    {
        var key = userName.Trim().ToLowerInvariant();
        _grants.RemoveAll(g => g.UserName == key);
        return Task.CompletedTask;
    }
}