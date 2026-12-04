namespace UvA.Workflow.Users;

public interface IFunctionAssignmentBootstrapService
{
    Task ApplyAsync(CancellationToken ct = default);
}