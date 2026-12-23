namespace UvA.Workflow.WorkflowModel;

public abstract class UserSourceDefinition
{
    public static IReadOnlyDictionary<string, Type> KnownTypes { get; } = new Dictionary<string, Type>
    {
        ["Property"] = typeof(PropertyUserSource)
    };

    public string Type { get; set; } = null!;
}

public abstract class ServiceUserSource : UserSourceDefinition
{
    public const string TypeName = "Service";

    /// <summary>The service to search for users.</summary>
    public string Name { get; set; } = null!;
}

public sealed record UserSourceType(string ServiceName, Type DefinitionType);

/// <summary>Offers users stored in a workflow property.</summary>
public sealed class PropertyUserSource : UserSourceDefinition
{
    /// <summary>Path to a User or [User] property.</summary>
    public string Property { get; set; } = null!;
}