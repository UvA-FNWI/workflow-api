namespace UvA.Workflow.WorkflowModel;

public abstract class UserSourceDefinition
{
    public string Type { get; set; } = null!;
}

public abstract class ServiceUserSourceDefinition : UserSourceDefinition
{
    public const string TypeName = "Service";

    /// <summary>The service to search for users.</summary>
    public string Name { get; set; } = null!;
}

public sealed record UserSourceYamlType(string ServiceName, Type DefinitionType);

/// <summary>Offers users stored in a workflow property.</summary>
public sealed class PropertyUserSourceDefinition : UserSourceDefinition
{
    public const string TypeName = "Property";

    /// <summary>Path to a User or [User] property.</summary>
    public string Property { get; set; } = null!;
}