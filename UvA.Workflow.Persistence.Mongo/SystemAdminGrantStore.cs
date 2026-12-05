using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using UvA.Workflow.Users;

namespace UvA.Workflow.Persistence.Mongo;

public class SystemAdminGrantStore(IMongoDatabase database) : ISystemAdminGrantStore
{
    private readonly IMongoCollection<SystemAdminGrantEntry> _collection =
        database.GetCollection<SystemAdminGrantEntry>("systemAdminGrants");

    public async Task<IReadOnlyList<SystemAdminGrant>> GetAll(CancellationToken ct = default)
    {
        var entries = await _collection.Find(FilterDefinition<SystemAdminGrantEntry>.Empty)
            .ToListAsync(ct);
        return entries.Select(ToGrant).ToArray();
    }

    public async Task<bool> HasAny(CancellationToken ct = default) =>
        await _collection.CountDocumentsAsync(FilterDefinition<SystemAdminGrantEntry>.Empty, cancellationToken: ct) > 0;

    public async Task<bool> Contains(string userName, CancellationToken ct = default)
    {
        var key = Normalize(userName);
        if (key.Length == 0)
            return false;
        return await _collection.Find(e => e.UserName == key).AnyAsync(ct);
    }

    public async Task Add(string userName, string? createdBy, CancellationToken ct = default)
    {
        var key = Normalize(userName);
        if (key.Length == 0)
            throw new ArgumentException("UserName is required", nameof(userName));

        try
        {
            await _collection.InsertOneAsync(
                new SystemAdminGrantEntry
                {
                    UserName = key,
                    CreatedAt = DateTime.UtcNow,
                    CreatedBy = createdBy
                },
                cancellationToken: ct);
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            // Already granted.
        }
    }

    public async Task Remove(string userName, CancellationToken ct = default)
    {
        var key = Normalize(userName);
        if (key.Length == 0)
            return;
        await _collection.DeleteOneAsync(e => e.UserName == key, ct);
    }

    private static string Normalize(string? userName) => userName?.Trim().ToLowerInvariant() ?? "";

    private static SystemAdminGrant ToGrant(SystemAdminGrantEntry entry) =>
        new(entry.UserName, entry.CreatedAt, entry.CreatedBy);
}

internal class SystemAdminGrantEntry
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = null!;

    public string UserName { get; set; } = null!;

    [BsonDateTimeOptions(Kind = DateTimeKind.Utc)]
    public DateTime CreatedAt { get; set; }

    public string? CreatedBy { get; set; }
}