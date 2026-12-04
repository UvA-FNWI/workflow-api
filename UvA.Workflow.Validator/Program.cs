using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using UvA.Workflow.SchemaGenerator;
using UvA.Workflow.Users.DataNose;
using UvA.Workflow.WorkflowModel;

var builder = Host.CreateEmptyApplicationBuilder(settings: null);
builder.Services.AddDataNoseUserSource();

if (args is ["--generate-schemas"])
{
    if (!Directory.Exists("Schemas"))
    {
        Console.Error.WriteLine("Run --generate-schemas from the workflow-api repository root.");
        return 1;
    }

    builder.Services.AddHostedService<Worker>();
    await builder.Build().RunAsync();
    return Environment.ExitCode;
}

var configDir = args.Length > 0 ? args[0] : ".";
var fullPath = Path.GetFullPath(configDir);
Console.WriteLine($"Validating workflow config at: {fullPath}");

if (!Directory.Exists(fullPath))
{
    Console.Error.WriteLine($"Config directory not found: {fullPath}");
    return 1;
}

try
{
    using var host = builder.Build();
    _ = new ModelParser(new FileSystemProvider(fullPath), host.Services.GetServices<UserSourceYamlType>());
    Console.WriteLine("Config is valid.");
    return 0;
}
catch (Exception e)
{
    Console.Error.WriteLine($"Config validation FAILED: {e.Message}");
    return 1;
}