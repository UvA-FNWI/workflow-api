using UvA.Workflow.Users.DataNose;

namespace UvA.Workflow.Api.Users;

public static class UserProviderRegistration
{
    public static IServiceCollection AddWorkflowUserSources(this IServiceCollection services,
        IConfiguration? configuration = null)
        => services.AddWorkflowDataNoseUsers(configuration);
}