using System.Text.Json.Serialization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.FileProviders;
using Serilog;
using UvA.Workflow;
using UvA.Workflow.Api.Authentication;
using UvA.Workflow.Api.Authentication.CanvasLti;
using UvA.Workflow.Api.Authentication.SurfConext;
using UvA.Workflow.Api.Infrastructure;
using UvA.Workflow.Api.Migrations;
using UvA.Workflow.ImportExport;
using UvA.Workflow.Api.Users;
using UvA.Workflow.Notifications.Graph;
using UvA.Workflow.Persistence;
using UvA.Workflow.Persistence.Mongo;
using UvA.Workflow.Users.DataNose;
using UvA.Workflow.Users.EduId;
using UvA.Workflow.Users.EntraId;
using UvA.Workflow.Jobs;
using UvA.Workflow.Pdf;
using UvA.Workflow.Users;

string corsPolicyName = "_CorsPolicy";

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, services, configuration) =>
{
    configuration
        .ReadFrom.Configuration(context.Configuration)
        .Enrich.FromLogContext()
        .Enrich.WithProperty("ApplicationName", "Workflow-Api")
        .WriteTo.Debug(
            outputTemplate:
            "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] [{user.id}] {Message:lj}{NewLine}{Exception}")
        .WriteTo.Console(
            outputTemplate:
            "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] [{user.id}] {Message:lj}{NewLine}{Exception}");
    //.WriteTo.ApplicationInsights(services.GetRequiredService<TelemetryConfiguration>(), TelemetryConverter.Traces);
});


var config = builder.Configuration;
config.AddJsonFile("appsettings.local.json", true, true);
builder.Services.AddWorkflowCore(builder.Configuration);
builder.Services.AddScoped<PdfService>();
builder.Services.AddWorkflowApiCore();
builder.Services
    .AddControllers(opts => opts.Filters.Add<WorkflowVersionFilter>())
    .AddJsonOptions(opts =>
    {
        opts.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        opts.JsonSerializerOptions.TypeInfoResolver = new QuestionJsonTypeInfoResolver();
    });
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddProblemDetails();
builder.Services.Configure<WorkerOptions>(builder.Configuration.GetSection("Worker"));
builder.Services.Configure<WorkflowSourceOptions>(builder.Configuration.GetSection("WorkflowSource"));
builder.Services.Configure<ConfiguredMigrationOptions>(
    builder.Configuration.GetSection(ConfiguredMigrationOptions.SectionName));
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

builder.Services.AddWorkflowAuthenticationSelector(builder.Environment, builder.Configuration);
builder.Services.AddWorkflowMongoPersistence(builder.Configuration);
builder.Services.AddWorkflowGraphMail(builder.Configuration);
builder.Services.AddWorkflowEduIdUsers(builder.Configuration);

var userProvider = Environment.GetEnvironmentVariable("USERPROVIDER") ?? config["UserProvider"];
if (EntraDirectoryKeys.IsSelected(userProvider))
{
    builder.Services.AddWorkflowEntraIdUsers(builder.Configuration);
}
else
    builder.Services.AddWorkflowDataNoseUsers(builder.Configuration);

builder.Services.AddWorkflowSurfConextAuthentication(builder.Configuration);
builder.Services.AddWorkflowCanvasLtiAuthentication(builder.Configuration);
builder.Services.AddWorkflowImportExport();


builder.Services.AddCors(options =>
{
    options.AddPolicy(corsPolicyName,
        cb =>
        {
            cb.SetIsOriginAllowedToAllowWildcardSubdomains()
                .WithOrigins(config["AllowedOrigins"]!.Split(','))
                .AllowAnyMethod()
                .AllowCredentials()
                .AllowAnyHeader()
                .WithExposedHeaders("Content-Disposition");
        });
});

// Add services to the container.
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

var app = builder.Build();

// Configure the HTTP request pipeline.
app.UseExceptionHandler();

app.UseCors(corsPolicyName);
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(Path.Combine(AppContext.BaseDirectory, "Schemas")),
    RequestPath = "/Schemas"
});
app.UseWorkflowAuthenticationSelector();
app.UseForwardedHeaders();
app.UseWorkflowCanvasLti(app.Configuration);

await app.Services.GetRequiredService<WorkflowConfigLoader>().LoadBaselineAsync();

using var scope = app.Services.CreateScope();
await scope.ServiceProvider.GetRequiredService<MongoDbIndexInitializer>().EnsureIndexes();
await scope.ServiceProvider.GetRequiredService<InitializationService>().CreateSeedData();
await scope.ServiceProvider.GetRequiredService<IFunctionAssignmentBootstrapService>().ApplyAsync();

app.UseSwagger();
app.UseSwaggerUI(c =>
{
    if (app.Environment.IsDevOrTest())
    {
        c.OAuthClientId(app.Environment.IsDevelopment() ? "datanose.local" : "milestones-tst.fnwi.uva.nl");
        c.OAuthUsePkce();
    }

    c.SwaggerEndpoint("v1/swagger.json", "Workflow API v1");
    c.DisplayRequestDuration();
});

app.MapControllers();
app.Run();