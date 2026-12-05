namespace UvA.Workflow.Users;

public sealed record SystemAdminGrant(string UserName, DateTime CreatedAt, string? CreatedBy);

public interface ISystemAdminGrantStore
{
    Task<IReadOnlyList<SystemAdminGrant>> GetAll(CancellationToken ct = default);
    Task<bool> HasAny(CancellationToken ct = default);
    Task<bool> Contains(string userName, CancellationToken ct = default);
    Task Add(string userName, string? createdBy, CancellationToken ct = default);
    Task Remove(string userName, CancellationToken ct = default);
}