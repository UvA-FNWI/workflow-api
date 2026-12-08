using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Users.DataNose;

public static class ServiceRegistrations
{
    public static IServiceCollection AddWorkflowDataNoseUsers(this IServiceCollection services,
        IConfiguration? configuration)
    {
        services.AddSingleton(new UserSourceType(DataNoseUserSource.ServiceName, typeof(DataNoseUserSource)));
        if (configuration == null)
            return services;

        services.AddScoped<IDataNoseApiClient, DataNoseApiClient>();
        services.AddScoped<IUserDirectory, DataNoseUserDirectory>();
        services.AddScoped<IUserSearchProvider, DataNoseUserSearchProvider>();
        services.AddSingleton<ILoginMethodClassifier, DataNoseLoginMethodClassifier>();

        var section = configuration.GetSection(DataNoseApiClientOptions.Section);

        var options = section.Get<DataNoseApiClientOptions>() ?? new DataNoseApiClientOptions();
        if (string.IsNullOrWhiteSpace(options.BaseAddress))
            throw new InvalidOperationException("BaseAddress is required");
        if (string.IsNullOrWhiteSpace(options.ApiKey))
            throw new InvalidOperationException("ApiKey is required");

        services.AddHttpClient(DataNoseApiClient.Name, (sp, http) =>
        {
            http.BaseAddress = new Uri(options.BaseAddress);
            http.DefaultRequestHeaders.Remove("Api-Key");
            http.DefaultRequestHeaders.Add("Api-Key", options.ApiKey);
        });
        return services;
    }
}