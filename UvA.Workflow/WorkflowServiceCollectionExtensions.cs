using Microsoft.Extensions.DependencyInjection;
using UvA.Workflow.Assessments;
using UvA.Workflow.Events;
using UvA.Workflow.Infrastructure.S3;
using UvA.Workflow.Jobs;
using UvA.Workflow.Messages;
using UvA.Workflow.Migrations;
using UvA.Workflow.Notifications;
using UvA.Workflow.Persistence;
using UvA.Workflow.Submissions;
using UvA.Workflow.Users;
using UvA.Workflow.Versioning;

namespace UvA.Workflow;

public static class WorkflowServiceCollectionExtensions
{
    public static IServiceCollection AddWorkflowCore(this IServiceCollection services, IConfiguration config)
    {
        services.AddMemoryCache();

        services.AddScoped<ICurrentUserAccessor, NullCurrentUserAccessor>();
        services.AddScoped<IUserService, UserService>();
        services.AddScoped<IUserSearchSource, RepositoryUserSearchSource>();
        services.AddScoped<UserSourceResolver>();
        services.AddScoped<IOrganizationService, OrganizationService>();

        services.AddScoped<WorkflowInstanceService>();
        services.AddScoped<DocumentVersionRegisterService>();
        services.AddScoped<InstanceService>();
        services.AddScoped<WorkflowContextEnricher>();
        services.AddScoped<WorkflowStateResolver>();
        services.AddScoped<IInstanceEventService, InstanceEventService>();
        services.AddScoped<IStepVersionService, StepVersionService>();
        services.AddScoped<IAssessmentService, AssessmentService>();

        services.Configure<S3Config>(config.GetSection(S3Config.S3));
        services.AddScoped<IArtifactService, S3ArtifactService>();

        services.AddScoped<IMailService, DummyMailService>();
        services.AddScoped<MailTemplateStore>();
        services.AddScoped<INamedMailLayout, DefaultMailLayout>();
        services.AddScoped<IMailLayoutResolver, MailLayoutResolver>();
        services.AddScoped<MailBuilder>();

        services.Configure<FunctionAssignmentOptions>(config.GetSection(FunctionAssignmentOptions.Section));
        services.AddScoped<IFunctionAssignmentStore, FunctionAssignmentStore>();
        services.AddScoped<IFunctionAssignmentPolicy, FunctionAssignmentPolicy>();
        services.AddScoped<IFunctionAssignmentBootstrapService, FunctionAssignmentBootstrapService>();
        services.AddScoped<IFunctionAssignmentStepCompletion, FunctionAssignmentStepCompletion>();
        services.AddScoped<FunctionAssignmentUserDirectory>();
        services.AddScoped<FunctionAssignmentStaffResolver>();
        services.AddScoped<FunctionAssignmentCatalogueAccess>();

        services.AddScoped<IAnswerService, AnswerService>();
        services.AddScoped<DummyAnswerGenerator>();
        services.AddScoped<SubmissionService>();
        services.AddScoped<FormPreviewService>();
        services.AddScoped<RightsService>();
        services.AddScoped<MessageService>();
        services.AddScoped<MessageThreadCountEnricher>();
        services.AddScoped<JobService>();
        services.AddScoped<EffectService>();
        services.AddScoped<ActionExecutionService>();
        services.AddScoped<UndoService>();
        services.AddScoped<AnswerConversionService>();
        services.AddScoped<InitializationService>();
        services.AddScoped<MigrationService>();

        services.AddHostedService<JobWorker>();

        return services;
    }
}