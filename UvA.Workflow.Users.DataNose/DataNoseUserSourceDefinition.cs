using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Users.DataNose;

/// <summary>Searches the existing directory.</summary>
public sealed class DataNoseUserSourceDefinition : ServiceUserSourceDefinition
{
    public const string ServiceName = "DataNose";
    public static UserSourceYamlType YamlType { get; } = new(ServiceName, typeof(DataNoseUserSourceDefinition));

    /// <summary>Limits the directory search to the specified user groups.</summary>
    public DataNoseSearchOptions? SearchOptions { get; set; }
}

public sealed class DataNoseSearchOptions
{
    /// <summary>User groups to include in the directory search.</summary>
    public DataNoseUserGroup[] Include { get; set; } = [];

    internal bool Includes(DataNoseUserGroup group) => Include.Contains(group);
}

public enum DataNoseUserGroup
{
    Employees,
    Students
}