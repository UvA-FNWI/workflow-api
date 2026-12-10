using UvA.Workflow.Api.Users;
using UvA.Workflow.SchemaGenerator;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWorkflowUserSources();
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();