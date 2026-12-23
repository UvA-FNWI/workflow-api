using System.ComponentModel;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Users.DataNose;

[Description("Searches the existing directory.")]
public sealed class DataNoseUserSource : ServiceUserSource
{
    public const string ServiceName = "DataNose";

    [Description("Limits the directory search to the specified user groups.")]
    public DataNoseSearchOptions? SearchOptions { get; set; }
}

public sealed class DataNoseSearchOptions
{
    [Description("User groups to include in the directory search.")]
    public UserSearchGroup[] Include { get; set; } = [];

    internal UserSearchScope ToScope() => new(
        Include.Contains(UserSearchGroup.Employees), Include.Contains(UserSearchGroup.Students));
}

public enum UserSearchGroup
{
    Employees,
    Students
}