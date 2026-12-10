namespace UvA.Workflow.Tests.Helpers;

public sealed class CampusUserSource : ServiceUserSource
{
    public const string ServiceName = "CampusDirectory";
    public static UserSourceType Registration { get; } = new(ServiceName, typeof(CampusUserSource));

    public string Campus { get; set; } = null!;
}