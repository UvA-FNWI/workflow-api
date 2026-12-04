namespace UvA.Workflow.Users.DataNose;

public static class ServiceRegistations
{
    public static IServiceCollection AddDataNoseUserSource(this IServiceCollection services)
        => services.AddSingleton(DataNoseUserSourceDefinition.YamlType);

    /// <summary>
    /// Registers the DataNose API client and its configuration options into the service collection.
    /// </summary>
    /// <param name="services">The service collection to which the DataNose API client will be added.</param>
    /// <param name="configuration">The application configuration used to bind the options for the DataNose API client.</param>
    /// <returns>The modified service collection with the DataNose API client registered.</returns>
    public static IServiceCollection AddWorkflowDataNoseUsers(this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddScoped<IDataNoseApiClient, DataNoseApiClient>();
        services.AddScoped<DataNoseUserDirectory>();
        services.AddScoped<IUserDirectory>(sp => sp.GetRequiredService<DataNoseUserDirectory>());
        services.AddScoped<IUserSearchProvider>(sp => sp.GetRequiredService<DataNoseUserDirectory>());
        services.AddDataNoseUserSource();
        services.AddScoped(sp => new UserImpersonationPolicy(DataNoseDirectoryKeys.SuperAdminRoleName,
            sp.GetRequiredService<DataNoseUserDirectory>(),
            new DataNoseUserSourceDefinition
            {
                Type = DataNoseUserSourceDefinition.TypeName,
                Name = DataNoseUserSourceDefinition.ServiceName,
                SearchOptions = new DataNoseSearchOptions
                    { Include = [DataNoseUserGroup.Employees, DataNoseUserGroup.Students] }
            }));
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