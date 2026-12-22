using MongoDB.Bson.Serialization.Attributes;
using UvA.Workflow.Events;

namespace UvA.Workflow.Jobs;

public enum JobStatus
{
    Pending,
    Completed,
    Failed,
    Running,
    Cancelled,
    Skipped
}

public enum JobSource
{
    Action,
    Submit,
    Save
}

[BsonIgnoreExtraElements]
public class Job
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = null!;

    [BsonRepresentation(BsonType.ObjectId)]
    public string InstanceId { get; set; } = null!;

    public JobSource SourceType { get; set; }

    public string SourceName { get; set; } = null!;

    public DateTime StartOn { get; set; }

    [BsonRepresentation(BsonType.ObjectId)]
    public string? CreatedBy { get; set; }

    public DateTime? ExecutedOn { get; set; }

    [BsonRepresentation(BsonType.String)] public JobStatus Status { get; set; }

    public List<JobStep> Steps { get; set; } = new();

    public JobInput? Input { get; set; }

    public bool IsSynchronous { get; set; }

    public string? Message { get; set; }

    public string WorkerGroup { get; set; } = null!;

    public DateTime? ClaimedUntil { get; set; }

    [BsonIgnoreIfNull] public DateTime? DeferredUntil { get; set; }

    [BsonIgnoreIfNull]
    [BsonRepresentation(BsonType.ObjectId)]
    public string? OperationId { get; set; }
}

[BsonIgnoreExtraElements]
public class JobStep
{
    public string Identifier { get; set; } = null!;

    public string? Message { get; set; }

    [BsonRepresentation(BsonType.String)] public JobStatus Status { get; set; } = JobStatus.Pending;

    public Dictionary<string, object>? Outputs { get; set; }
}