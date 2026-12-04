using Microsoft.Extensions.Hosting;
using UvA.Workflow.Migrations;
using UvA.Workflow.SchemaGenerator.Generation;
using UvA.Workflow.WorkflowModel;
using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.SchemaGenerator;

public class Worker(IHostApplicationLifetime lifetime, IEnumerable<UserSourceYamlType> userSources) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Environment.ExitCode = 1;
        var reader = new DocumentationReader();
        await reader.Load(stoppingToken);
        Type[] sharedTypes = [typeof(PropertyDefinition), typeof(Condition)];
        var generator = new Generator(reader, sharedTypes) { UserSourceYamlTypes = userSources };

        Type[] types =
        [
            .. sharedTypes,
            typeof(WorkflowDefinition),
            typeof(Form),
            typeof(Screen),
            typeof(Role),
            typeof(Step),
            typeof(ValueSet),
            typeof(ConfiguredMigration)
        ];

        var schemasChanged = false;
        foreach (var type in types)
        {
            var schema = generator.Generate(type).ToJson();
            schemasChanged |= await WriteSchema(Path.Combine("Schemas", $"{type.Name}.json"), schema, stoppingToken);
        }

        Environment.ExitCode = schemasChanged ? 1 : 0;
        lifetime.StopApplication();
    }

    public static async Task<bool> WriteSchema(string path, string schema, CancellationToken cancellationToken)
    {
        if (File.Exists(path) && await File.ReadAllTextAsync(path, cancellationToken) == schema)
            return false;

        await File.WriteAllTextAsync(path, schema, cancellationToken);
        return true;
    }
}