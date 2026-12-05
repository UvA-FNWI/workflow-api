using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using Moq;
using UvA.Workflow.Infrastructure.S3;
using UvA.Workflow.Jobs;
using UvA.Workflow.Journaling;
using UvA.Workflow.Events;
using UvA.Workflow.Notifications;
using UvA.Workflow.Users;
using UvA.Workflow.Assessments;
using UvA.Workflow.Messages;
using UvA.Workflow.Persistence;
using UvA.Workflow.WorkflowInstances;

namespace UvA.Workflow.Tests.Helpers;

/// <summary>
/// Shared constants and factory methods for all unit tests.
/// </summary>
internal static class UnitTestsHelpers
{
    public static readonly string FixturesPath =
        Path.Combine(AppContext.BaseDirectory, "Fixtures");

    public static readonly string FixturesLayoutPath =
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "Layouts", "default.html");

    public static ModelParser CreateModelParser() => new(new FileSystemProvider(FixturesPath));


    public static MessageThreadCountEnricher CreateMessageThreadCountEnricher() =>
        new(Mock.Of<IMessageRepository>());

    public static DocumentVersionRegisterService CreateDocumentVersionRegisterService(
        ModelService modelService,
        IWorkflowInstanceRepository? repository = null)
    {
        repository ??= Mock.Of<IWorkflowInstanceRepository>();
        var workflowInstanceService = new WorkflowInstanceService(
            modelService,
            repository,
            Mock.Of<IInstanceJournalService>(),
            Mock.Of<IInstanceEventRepository>(),
            Mock.Of<IUserService>(),
            Mock.Of<IUserRepository>());
        return new DocumentVersionRegisterService(modelService, workflowInstanceService);
    }

    public static WorkflowStateResolver CreateStateResolver(ModelService model, IWorkflowInstanceRepository repository)
    {
        var workflows = new WorkflowInstanceService(model, repository, Mock.Of<IInstanceJournalService>(),
            Mock.Of<IInstanceEventRepository>(), Mock.Of<IUserService>(), Mock.Of<IUserRepository>());
        return new WorkflowStateResolver(repository, model,
            new WorkflowContextEnricher(repository, model, new AssessmentService(model, workflows, repository)));
    }

    public static readonly User AdminUser = new()
    {
        Id = ObjectId.GenerateNewId().ToString(),
        UserName = "admin"
    };

    public static readonly User ImpersonatedTarget = new()
    {
        Id = ObjectId.GenerateNewId().ToString(),
        UserName = "impersonated-target"
    };

    public static MailBuilder CreateMailBuilder(
        IMailLayoutResolver layoutResolver,
        IConfiguration? configuration = null,
        string workerGroup = "test",
        string environmentName = "Production")
    {
        configuration ??= new Mock<IConfiguration>().Object;
        var workerOptions = Options.Create(new WorkerOptions { WorkerGroup = workerGroup });
        var env = new Mock<IHostEnvironment>();
        env.Setup(e => e.EnvironmentName).Returns(environmentName);
        return new MailBuilder(layoutResolver, configuration, workerOptions, env.Object,
            NullLogger<MailBuilder>.Instance);
    }

    public sealed class TestOptionsMonitor<T>(T currentValue) : IOptionsMonitor<T>
    {
        public T CurrentValue { get; } = currentValue;

        public T Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    public static TestOptionsMonitor<S3Config> TestS3Config => new(
        new S3Config
        {
            ServiceUrl = "http://serviceurl",
            AuthenticationRegion = "EU",
            AccessKey = "zh7F5ZZxmchb3We49nGVMhESZhRtxhWuZhQCDSQak5M", // Dummy AccessKey
            SecretKey = "LaIhdtuPhgkbczwo9ZcDkFI5E6Cdn7QoN30nP3LUQgM", // Dummy SecretKey
            SigningKey = "criXzMbgewG6VC1ebBcmSN92bl496oc0xNOaM6cCS7e" // Dummy SigningKey
        });
}