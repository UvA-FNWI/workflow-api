using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using Serilog;
using UvA.Workflow.Assessments;
using UvA.Workflow.Events;
using UvA.Workflow.Import;
using UvA.Workflow.Infrastructure.S3;
using UvA.Workflow.Jobs;
using UvA.Workflow.Journaling;
using UvA.Workflow.Notifications;
using UvA.Workflow.Persistence;
using UvA.Workflow.Submissions;
using UvA.Workflow.Tests.Helpers;
using UvA.Workflow.Tests.Impersonation;
using UvA.Workflow.Users;
using UvA.Workflow.WorkflowInstances;

namespace UvA.Workflow.Tests.Controllers.Helpers;

public abstract class ControllerTestsBase
{
    protected readonly Mock<IWorkflowInstanceRepository> _workflowInstanceRepoMock;
    protected readonly Mock<IInstanceEventRepository> _eventRepoMock;
    protected readonly Mock<IUserService> _userServiceMock;
    protected readonly Mock<IMailService> _mailServiceMock;
    protected readonly Mock<IEduIdUserService> _eduIdUserServiceMock;
    protected readonly Mock<ILoginMethodClassifier> _loginMethodClassifierMock;
    protected readonly Mock<IExternalUserService> _externalUserServiceMock;
    protected readonly Mock<IMailLogRepository> _mailLogRepositoryMock;
    protected readonly Mock<IArtifactService> _artifactServiceMock;
    protected readonly Mock<IInstanceJournalService> _instanceJournalServiceMock;
    protected readonly Mock<IInstanceEventService> _instanceEventService;
    protected readonly Mock<IJobRepository> _jobRepositoryMock;
    protected readonly Mock<IUserRepository> _userRepoMock;
    protected readonly Mock<IConfiguration> _configurationMock;

    protected readonly ILoggerFactory _loggerFactory;

    protected readonly ModelParser _modelParser;
    protected readonly ModelService _modelService;
    protected readonly RightsService _rightsService;
    protected readonly InstanceService _instanceService;
    protected readonly WorkflowInstanceService _workflowInstanceService;
    protected readonly InstanceEventService _eventService;
    protected readonly EffectService _effectService;
    protected readonly JobService _jobService;
    protected readonly UndoService _undoService;
    protected readonly AssessmentService _assessmentService;
    protected readonly AnswerService _answerService;
    protected readonly AnswerConversionService _answerConversionService;
    protected readonly ImportService _importService;


    protected readonly CancellationToken _ct = new CancellationTokenSource().Token;

    protected ControllerTestsBase() : base()
    {
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.Console()
            .WriteTo.Debug()
            .CreateLogger();

        _loggerFactory = LoggerFactory.Create(builder => { builder.AddSerilog(Log.Logger, dispose: true); });

        // Mocks
        _workflowInstanceRepoMock = new Mock<IWorkflowInstanceRepository>();
        _eventRepoMock = new Mock<IInstanceEventRepository>();
        _userServiceMock = new Mock<IUserService>();
        _mailServiceMock = new Mock<IMailService>();
        _eduIdUserServiceMock = new Mock<IEduIdUserService>();
        _loginMethodClassifierMock = new Mock<ILoginMethodClassifier>();
        _externalUserServiceMock = new Mock<IExternalUserService>();
        _mailLogRepositoryMock = new Mock<IMailLogRepository>();
        _artifactServiceMock = new Mock<IArtifactService>();
        _instanceJournalServiceMock = new Mock<IInstanceJournalService>();
        _instanceEventService = new Mock<IInstanceEventService>();
        _jobRepositoryMock = new Mock<IJobRepository>();
        _userRepoMock = new Mock<IUserRepository>();
        _jobRepositoryMock.Setup(r => r.Add(It.IsAny<Job>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _jobRepositoryMock.Setup(r => r.CancelPendingForOperation(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _configurationMock = new Mock<IConfiguration>();
        _configurationMock.SetupGet(c => c["FileKey"]).Returns(ImpersonationTestHelpers.SigningKey);
        _mailServiceMock.Setup(m => m.Send(It.IsAny<MailMessage>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MailDispatchResult([], [], [], null));
        _mailLogRepositoryMock.Setup(r => r.Log(It.IsAny<MailLogEntry>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _modelParser = UnitTestsHelpers.CreateModelParser();

        // Services
        _modelService = new ModelService(_modelParser);
        _rightsService = new RightsService(_modelService, _userServiceMock.Object, _workflowInstanceRepoMock.Object,
            UvA.Workflow.Tests.Helpers.UnitTestsHelpers.CreateStateResolver(_modelService,
                _workflowInstanceRepoMock.Object));


        var mailLayoutResolver = new Mock<IMailLayoutResolver>();
        var mailLayout = new Mock<IMailLayout>();
        mailLayout.Setup(l => l.Render(It.IsAny<string>(), It.IsAny<IReadOnlyList<MailButton>>()))
            .Returns((string body, IReadOnlyList<MailButton> _) => body);
        mailLayoutResolver.Setup(r => r.Resolve(It.IsAny<string?>())).Returns(mailLayout.Object);
        var mailBuilder = UnitTestsHelpers.CreateMailBuilder(mailLayoutResolver.Object, _configurationMock.Object);

        _workflowInstanceService =
            new WorkflowInstanceService(_modelService, _workflowInstanceRepoMock.Object,
                _instanceJournalServiceMock.Object, _eventRepoMock.Object, _userServiceMock.Object,
                Mock.Of<IUserRepository>());

        _assessmentService =
            new AssessmentService(_modelService, _workflowInstanceService, _workflowInstanceRepoMock.Object);

        _instanceService =
            new InstanceService(_workflowInstanceRepoMock.Object, _modelService, _userServiceMock.Object,
                _rightsService,
                mailBuilder,
                new WorkflowContextEnricher(_workflowInstanceRepoMock.Object, _modelService, _assessmentService),
                UvA.Workflow.Tests.Helpers.UnitTestsHelpers.CreateStateResolver(_modelService,
                    _workflowInstanceRepoMock.Object),
                UnitTestsHelpers.CreateMessageThreadCountEnricher());

        _eventService =
            new InstanceEventService(_eventRepoMock.Object, _instanceJournalServiceMock.Object, _instanceService);

        _effectService =
            new EffectService(_instanceService,
                _eventService,
                _modelService,
                _mailServiceMock.Object,
                _externalUserServiceMock.Object,
                _artifactServiceMock.Object,
                _mailLogRepositoryMock.Object,
                _configurationMock.Object,
                _eventRepoMock.Object,
                _loggerFactory.CreateLogger<EffectService>(),
                [_loginMethodClassifierMock.Object]);

        _jobService =
            new JobService(_effectService, _modelService, _jobRepositoryMock.Object,
                _workflowInstanceRepoMock.Object, userRepository: _userRepoMock.Object,
                _loggerFactory.CreateLogger<JobService>(),
                _instanceService, Options.Create(new WorkerOptions { WorkerGroup = "test" }));

        _undoService = new UndoService(_eventRepoMock.Object, _jobRepositoryMock.Object,
            _workflowInstanceRepoMock.Object, _instanceService, _rightsService, _modelService);

        _answerConversionService = new AnswerConversionService(
            _userServiceMock.Object,
            _userRepoMock.Object);

        _answerService = new AnswerService(
            _modelService,
            _instanceService,
            _rightsService,
            _artifactServiceMock.Object,
            _answerConversionService,
            _workflowInstanceService,
            _instanceEventService.Object,
            _instanceJournalServiceMock.Object,
            _userServiceMock.Object,
            _externalUserServiceMock.Object);

        _importService = new ImportService(
            [new Mock<IFileParserService>().Object], // IEnumerable<IFileParserService>
            _workflowInstanceRepoMock.Object,
            _answerConversionService,
            _answerService,
            _modelService,
            _userRepoMock.Object,
            _userServiceMock.Object,
            _rightsService);
    }

    protected void MockCurrentUser(params string[] roles)
    {
        _userServiceMock.Setup(s => s.GetRolesOfCurrentUser(It.IsAny<CancellationToken>()))
            .ReturnsAsync(roles);
        _userServiceMock.Setup(s => s.GetCurrentUser(It.IsAny<CancellationToken>()))
            .ReturnsAsync(UnitTestsHelpers.AdminUser);
        _userServiceMock.Setup(s => s.GetRealUser(It.IsAny<CancellationToken>())) // ← add this
            .ReturnsAsync(UnitTestsHelpers.AdminUser);
    }

    protected void MockImpersonation(params string[] roles)
    {
        _userServiceMock.Setup(s => s.GetRolesOfCurrentUser(It.IsAny<CancellationToken>()))
            .ReturnsAsync(roles);
        _userServiceMock.Setup(s => s.GetCurrentUser(It.IsAny<CancellationToken>()))
            .ReturnsAsync(UnitTestsHelpers.ImpersonatedTarget);
        _userServiceMock.Setup(s => s.GetRealUser(It.IsAny<CancellationToken>()))
            .ReturnsAsync(UnitTestsHelpers.AdminUser);
    }

    protected void MockInstance(WorkflowInstance instance)
    {
        _workflowInstanceRepoMock.Setup(r => r.GetById(instance.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(instance);
    }

    protected void MockEmptyRelatedInstanceLookups()
    {
        _workflowInstanceRepoMock.Setup(r => r.GetAllById(It.IsAny<string[]>(),
                It.IsAny<Dictionary<string, string>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
    }

    protected void MockEmptyEventLog(WorkflowInstance instance) => MockEventLogs(instance, []);

    protected void MockEventLogs(WorkflowInstance instance, List<InstanceEventLogEntry> eventLog)
    {
        _eventRepoMock.Setup(r => r.GetEventLogEntriesForInstance(instance.Id,
                It.IsAny<List<string>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(eventLog);
    }

    protected static BsonDocument RenderFilter(FilterDefinition<WorkflowInstance> filter)
    {
        var serializer = BsonSerializer.SerializerRegistry.GetSerializer<WorkflowInstance>();
        return filter.Render(new RenderArgs<WorkflowInstance>(
            serializer,
            BsonSerializer.SerializerRegistry,
            new PathRenderArgs(string.Empty, false),
            renderDollarForm: false));
    }

    protected static IEnumerable<BsonDocument> Descendants(BsonValue value)
    {
        if (value is BsonDocument document)
        {
            yield return document;
            foreach (var descendant in document.Values.SelectMany(Descendants))
                yield return descendant;
        }
        else if (value is BsonArray array)
        {
            foreach (var descendant in array.SelectMany(Descendants))
                yield return descendant;
        }
    }
}