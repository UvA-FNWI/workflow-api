using System.Text.Json;
using Microsoft.AspNetCore.Http;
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
using UvA.Workflow.Jobs;
using UvA.Workflow.Journaling;
using UvA.Workflow.Notifications;
using UvA.Workflow.Organizations;
using UvA.Workflow.Persistence;
using UvA.Workflow.Submissions;
using UvA.Workflow.Tests.Helpers;
using UvA.Workflow.Users;
using UvA.Workflow.WorkflowInstances;

namespace UvA.Workflow.Tests;

public class WorkflowTests
{
    readonly Mock<IWorkflowInstanceRepository> _instanceRepoMock;
    readonly Mock<IInstanceEventRepository> _eventRepoMock;
    readonly Mock<IUserService> _userServiceMock;
    readonly Mock<IMailService> _mailServiceMock;
    readonly Mock<IMailLogRepository> _mailLogRepositoryMock;
    readonly Mock<IArtifactService> _artifactServiceMock;
    readonly Mock<IInstanceJournalService> _instanceJournalServiceMock;
    readonly Mock<IInstanceEventService> _instanceEventService;
    readonly Mock<IJobRepository> _jobRepositoryMock;
    readonly Mock<IUserRepository> _userRepoMock;
    readonly Mock<IOrganizationService> _organizationServiceMock;
    readonly Mock<IConfiguration> _configurationMock;
    protected readonly Mock<IExternalUserService> _externalUserServiceMock;


    readonly ModelService _modelService;
    readonly RightsService _rightsService;
    readonly InstanceService _instanceService;
    readonly WorkflowInstanceService _workflowInstanceService;
    readonly InstanceEventService _eventService;
    readonly EffectService _effectService;
    readonly JobService _jobService;
    readonly SubmissionService _submissionService;
    readonly ModelParser _parser;
    readonly AnswerService _answerService;
    readonly AnswerConversionService _answerConversionService;
    readonly AssessmentService _assessmentService;
    readonly CancellationToken _ct = new CancellationTokenSource().Token;


    public WorkflowTests()
    {
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.Console()
            .WriteTo.Debug()
            .CreateLogger();
        var factory = LoggerFactory.Create(builder => { builder.AddSerilog(Log.Logger, dispose: true); });

        // Mocks
        _instanceRepoMock = new Mock<IWorkflowInstanceRepository>();
        _eventRepoMock = new Mock<IInstanceEventRepository>();
        _userServiceMock = new Mock<IUserService>();
        _mailServiceMock = new Mock<IMailService>();
        _mailLogRepositoryMock = new Mock<IMailLogRepository>();
        _artifactServiceMock = new Mock<IArtifactService>();
        _instanceJournalServiceMock = new Mock<IInstanceJournalService>();
        _instanceEventService = new Mock<IInstanceEventService>();
        _configurationMock = new Mock<IConfiguration>();
        _userRepoMock = new Mock<IUserRepository>();
        _organizationServiceMock = new Mock<IOrganizationService>();
        _jobRepositoryMock = new Mock<IJobRepository>();
        _externalUserServiceMock = new Mock<IExternalUserService>();

        // Services
        var modelProvider = new FileSystemProvider(UnitTestsHelpers.FixturesPath);
        _parser = new ModelParser(modelProvider);
        _modelService = new ModelService(_parser);
        _rightsService = new RightsService(_modelService, _userServiceMock.Object, _instanceRepoMock.Object,
            UvA.Workflow.Tests.Helpers.UnitTestsHelpers.CreateStateResolver(_modelService, _instanceRepoMock.Object));
        var mailLayoutResolver = new Mock<IMailLayoutResolver>();
        mailLayoutResolver.Setup(r => r.Resolve(It.IsAny<string?>())).Returns(new Mock<IMailLayout>().Object);
        var mailBuilder = UnitTestsHelpers.CreateMailBuilder(mailLayoutResolver.Object, _configurationMock.Object);
        _workflowInstanceService = new WorkflowInstanceService(_modelService, _instanceRepoMock.Object,
            _instanceJournalServiceMock.Object, _eventRepoMock.Object, _userServiceMock.Object,
            Mock.Of<IUserRepository>());
        _assessmentService = new AssessmentService(_modelService, _workflowInstanceService, _instanceRepoMock.Object);
        _instanceService =
            new InstanceService(_instanceRepoMock.Object, _modelService, _userServiceMock.Object, _rightsService,
                mailBuilder,
                new WorkflowContextEnricher(_instanceRepoMock.Object, _modelService, _assessmentService),
                UvA.Workflow.Tests.Helpers.UnitTestsHelpers.CreateStateResolver(_modelService,
                    _instanceRepoMock.Object),
                UnitTestsHelpers.CreateMessageThreadCountEnricher());
        _eventService =
            new InstanceEventService(_eventRepoMock.Object, _instanceJournalServiceMock.Object, _instanceService);
        _userServiceMock.Setup(m => m.GetCurrentUser(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new User());
        _userServiceMock.Setup(m => m.GetRealUser(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new User());
        _mailServiceMock.Setup(m => m.Send(It.IsAny<MailMessage>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MailDispatchResult([], [], [], null));
        _effectService = new EffectService(_instanceService,
            _eventService,
            _modelService,
            _mailServiceMock.Object,
            _externalUserServiceMock.Object,
            _artifactServiceMock.Object,
            _mailLogRepositoryMock.Object,
            _configurationMock.Object,
            _eventRepoMock.Object,
            factory.CreateLogger<EffectService>());
        _jobService = new JobService(_effectService, _modelService, _jobRepositoryMock.Object,
            _instanceRepoMock.Object, userRepository: _userRepoMock.Object, factory.CreateLogger<JobService>(),
            _instanceService, Options.Create(new WorkerOptions { WorkerGroup = "test" }));
        _submissionService =
            new SubmissionService(_modelService, _instanceService,
                _instanceJournalServiceMock.Object, _jobService, _effectService,
                UnitTestsHelpers.CreateMessageThreadCountEnricher(),
                UnitTestsHelpers.CreateDocumentVersionRegisterService(_modelService));
        _answerConversionService = new AnswerConversionService(
            _userServiceMock.Object,
            _userRepoMock.Object);
        _answerService = new AnswerService(_modelService, _instanceService, _rightsService,
            _artifactServiceMock.Object, _answerConversionService, _workflowInstanceService,
            _instanceEventService.Object, _instanceJournalServiceMock.Object, _userServiceMock.Object,
            _externalUserServiceMock.Object);
    }

    [Fact]
    public void ExampleBuildingAWorkflowInstance_Success()
    {
        // Arrange
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Upload")
            .WithEvents(
                b => b.WithId("Start").AsCompleted(),
                b => b.WithId("Upload")
            )
            .WithProperties(
                // Simple values
                ("Title", b => b.Value("title")),
                ("EC", b => b.Value(12)),
                ("Supervisor", b => b.Person()),
                ("Report", b => b.FileRef("test.pdf")),

                // Arrays
                ("Reviewers", b => b.Array(3, pb => pb.Person())),
                ("Tester", b => b.Array(pb => pb.Person("Hans"), pb => pb.Person("Max"), pb => pb.Person("Piet"))),
                ("Employees", b => b.Array(3, pb => pb.Person())),
                ("Students", b => b.Array(3, (pb, i) => pb.Person($"student-{i}"))),
                ("Files", b => b.Array(5, (pb, i) => pb.FileRef($"file-{i}.pdf")))
            )
            .Build();
        Assert.NotNull(instance);
    }

    [Fact]
    public async Task SubmitForm_FillAnswer_Success()
    {
        // Arrange
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Upload")
            .WithEvents(b => b.WithId("Start").AsCompleted()
            )
            .Build();

        _instanceRepoMock.Setup(r => r.GetById(instance.Id, It.IsAny<CancellationToken>())).ReturnsAsync(instance);
        JsonElement value = JsonDocument.Parse("\"title\"").RootElement;

        // Act
        var questionContext = await _answerService.GetQuestionContext(instance.Id, "Upload", "Title", _ct);
        await _answerService.SaveAnswer(questionContext, value, _ct);

        // Assert
        Assert.Contains(instance.Properties, p => p.Key == "Title" && p.Value.ToString() == "title");
        _instanceRepoMock.Verify(
            r => r.UpdateFields(instance.Id, It.IsAny<UpdateDefinition<WorkflowInstance>>(),
                It.IsAny<CancellationToken>()), Times.Once);
    }

    static IFormFile CreateFile(string fileName, int? size = null)
    {
        var fileMock = new Mock<IFormFile>();
        fileMock.Setup(f => f.FileName).Returns(fileName);
        fileMock.Setup(f => f.OpenReadStream()).Returns(() => new MemoryStream(new byte[size ?? 0]));
        fileMock.Setup(f => f.Length).Returns(size ?? 0);
        return fileMock.Object;
    }

    [Fact]
    public async Task SubmitForm_UploadArtifact_Success()
    {
        // Arrange
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Upload")
            .WithEvents(b => b.WithId("Start").AsCompleted()
            )
            .Build();

        const string fileName = "test.pdf";

        var fileId = ObjectId.GenerateNewId();
        var artifactId = S3ArtifactService.ToArtifactId(instance.Id, null, fileId);

        _instanceRepoMock.Setup(r => r.GetById(instance.Id, It.IsAny<CancellationToken>())).ReturnsAsync(instance);
        _artifactServiceMock.Setup(a => a.SaveArtifact(It.IsAny<string>(), fileName, It.IsAny<Stream>(),
                It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ArtifactInfo(artifactId, fileName));

        // Act
        var questionContext = await _answerService.GetQuestionContext(instance.Id, "Upload", "Report", _ct);
        await _answerService.SaveArtifact(questionContext, CreateFile(fileName), _ct);

        // Assert
        Assert.Contains(instance.Properties, p => p.Key == "Report");
        var report = BsonSerializer.Deserialize<ArtifactInfo>(instance.Properties["Report"].ToBsonDocument());
        Assert.Equal(fileName, report.Name);
        _artifactServiceMock.Verify(
            a => a.SaveArtifact(It.IsAny<string>(), fileName, It.IsAny<Stream>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
        _instanceRepoMock.Verify(
            r => r.UpdateFields(instance.Id, It.IsAny<UpdateDefinition<WorkflowInstance>>(),
                It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UploadArtifact_RejectsFileTypeThatIsNotAllowed()
    {
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Upload")
            .WithEvents(b => b.WithId("Start").AsCompleted())
            .Build();
        _instanceRepoMock.Setup(r => r.GetById(instance.Id, It.IsAny<CancellationToken>())).ReturnsAsync(instance);
        var questionContext = await _answerService.GetQuestionContext(instance.Id, "Upload", "Report", _ct);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            _answerService.SaveArtifact(questionContext, CreateFile("report.docx"), _ct));

        _artifactServiceMock.Verify(
            service => service.SaveArtifact(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(),
                It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task UploadArtifact_AppliesPrefix()
    {
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Upload")
            .WithEvents(b => b.WithId("Start").AsCompleted())
            .Build();
        _instanceRepoMock.Setup(r => r.GetById(instance.Id, It.IsAny<CancellationToken>())).ReturnsAsync(instance);
        var questionContext = await _answerService.GetQuestionContext(instance.Id, "Upload", "Report", _ct);
        Assert.IsType<FilePropertyDefinition>(questionContext.PropertyDefinition).Prefix = "prefix_";

        await _answerService.SaveArtifact(questionContext, CreateFile("report.pdf"), _ct);

        _artifactServiceMock.Verify(
            service => service.SaveArtifact(It.IsAny<string>(), "prefix_report.pdf", It.IsAny<Stream>(),
                It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task UploadArtifact_AcceptsConfiguredFileTypeCaseInsensitively()
    {
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Upload")
            .WithEvents(b => b.WithId("Start").AsCompleted())
            .Build();
        _instanceRepoMock.Setup(r => r.GetById(instance.Id, It.IsAny<CancellationToken>())).ReturnsAsync(instance);
        var questionContext = await _answerService.GetQuestionContext(instance.Id, "Upload", "Report", _ct);
        Assert.Equal(["pdf", "zip"],
            Assert.IsType<FilePropertyDefinition>(questionContext.PropertyDefinition).AllowedTypes);
        _artifactServiceMock
            .Setup(service => service.SaveArtifact(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(),
                It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ArtifactInfo("artifact-id", "archive.ZIP"));
        using var contents = new MemoryStream();

        await _answerService.SaveArtifact(questionContext, CreateFile("archive.ZIP"), _ct);

        _artifactServiceMock.Verify(
            service => service.SaveArtifact(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(),
                It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task UploadArtifact_RejectsFileThatExceedsConfiguredSize()
    {
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Upload")
            .WithEvents(b => b.WithId("Start").AsCompleted())
            .Build();
        _instanceRepoMock.Setup(r => r.GetById(instance.Id, It.IsAny<CancellationToken>())).ReturnsAsync(instance);
        var questionContext = await _answerService.GetQuestionContext(instance.Id, "Upload", "Report", _ct);
        Assert.IsType<FilePropertyDefinition>(questionContext.PropertyDefinition).MaximumSize = 1000;

        await Assert.ThrowsAsync<ArgumentException>(() =>
            _answerService.SaveArtifact(questionContext, CreateFile("report.pdf", 1001), _ct));

        _artifactServiceMock.Verify(
            service => service.SaveArtifact(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(),
                It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task FileArray_UploadsRemovesAndEnforcesCombinedSize()
    {
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Upload")
            .WithEvents(b => b.WithId("Start").AsCompleted())
            .Build();
        _instanceRepoMock.Setup(r => r.GetById(instance.Id, It.IsAny<CancellationToken>())).ReturnsAsync(instance);
        var context = await _answerService.GetQuestionContext(instance.Id, "Upload", "Report", _ct);
        context.PropertyDefinition.Type = "[File]";
        var fileProperty = Assert.IsType<FilePropertyDefinition>(context.PropertyDefinition);
        fileProperty.AllowedTypes = ["*"];
        fileProperty.MaximumSize = 10;
        var index = 0;
        _artifactServiceMock.Setup(service =>
                service.SaveArtifact(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(),
                    It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string name, Stream stream, string contentType, CancellationToken ct) =>
                new ArtifactInfo($"file-{++index}", name, Length: stream.Length));

        await _answerService.SaveArtifact(context, CreateFile("first.txt", 4), _ct);
        await _answerService.SaveArtifact(context, CreateFile("second.csv", 5), _ct);
        Assert.Equal(2, instance.Properties["Report"].AsBsonArray.Count);
        Assert.Equal(["first.txt", "second.csv"],
            Answer.GetValue(context.PropertyDefinition, instance.Properties["Report"])!.Value
                .EnumerateArray().Select(name => name.GetString()));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _answerService.SaveArtifact(context, CreateFile("too-large.zip", 2), _ct));

        await _answerService.DeleteArtifact(context, "file-1", _ct);
        Assert.Single(instance.Properties["Report"].AsBsonArray);
        await _answerService.DeleteArtifact(context, "file-2", _ct);
        Assert.True(instance.Properties["Report"].IsBsonNull);
    }

    [Fact]
    public async Task SaveArtifactInfo_AttachesFileWithoutUploading()
    {
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Upload")
            .WithEvents(b => b.WithId("Start").AsCompleted())
            .Build();
        _instanceRepoMock.Setup(r => r.GetById(instance.Id, It.IsAny<CancellationToken>())).ReturnsAsync(instance);
        var context = await _answerService.GetQuestionContext(instance.Id, "Upload", "Report", _ct);

        await _answerService.SaveArtifact(context, new ArtifactInfo("file-1", "dummy-file.pdf"), _ct);

        var report = BsonSerializer.Deserialize<ArtifactInfo>(instance.Properties["Report"].ToBsonDocument());
        Assert.Equal("dummy-file.pdf", report.Name);
        _artifactServiceMock.Verify(
            service => service.SaveArtifact(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(),
                It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task SaveArtifactInfo_AppendsToFileArray()
    {
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Upload")
            .WithEvents(b => b.WithId("Start").AsCompleted())
            .Build();
        _instanceRepoMock.Setup(r => r.GetById(instance.Id, It.IsAny<CancellationToken>())).ReturnsAsync(instance);
        var context = await _answerService.GetQuestionContext(instance.Id, "Upload", "Report", _ct);
        context.PropertyDefinition.Type = "[File]";

        await _answerService.SaveArtifact(context, new ArtifactInfo("file-1", "first.pdf"), _ct);
        await _answerService.SaveArtifact(context, new ArtifactInfo("file-2", "second.pdf"), _ct);

        Assert.Equal(2, instance.Properties["Report"].AsBsonArray.Count);
    }

    [Fact]
    public void FileArray_WildcardConfigurationParses()
    {
        var parser = new ModelParser(new DictionaryProvider(new Dictionary<string, string>
        {
            ["Project/Entity.yaml"] =
                "name: Project\ntitlePlural: Projects\nproperties:\n  - name: Attachments\n    type: '[File]'\n    allowedTypes: ['*']\n    maximumSize: 1000"
        }));

        var property = parser.WorkflowDefinitions["Project"].Properties.Single(p => p.Name == "Attachments");
        Assert.True(property.IsArray);
        Assert.Equal(["*"], Assert.IsType<FilePropertyDefinition>(property).AllowedTypes);
    }

    [Fact]
    public void GroupedWorkflowDefinitions_AreLoadedFromTheirSourceFolder()
    {
        var projectPp = _modelService.WorkflowDefinitions["Project-PP"];
        var assessmentPp = _modelService.WorkflowDefinitions["Assessment-PP"];
        var assessmentForm = assessmentPp.Forms.Single(f => f.Name == "Assessment");

        Assert.Equal("PP/Project-PP", projectPp.SourceFolder);
        Assert.Equal("PP/Assessment-PP", assessmentPp.SourceFolder);
        Assert.Equal(6, assessmentForm.Pages.Count);
        Assert.Equal("FinalDetailsConfirmation", assessmentForm.Pages[^1].Name);
        Assert.Equal("Assessment-PP",
            Assert.IsType<ObjectPropertyDefinition>(
                projectPp.Properties.Single(p => p.Name == "AssessmentSecondAssessor")).WorkflowDefinition?.Name);
    }

    [Fact]
    public async Task UpdateCurrentStep_StaleStepName_RecalculatesToOpenStep()
    {
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "RenamedStep")
            .WithEvents(
                b => b.WithId("Start").AsCompleted(),
                b => b.WithId("ApproveSubject").AsCompleted())
            .Build();

        var activeSteps = _modelService.GetActiveSteps(instance);
        await _instanceService.UpdateCurrentStep(instance, _ct);

        Assert.Equal(["Upload"], activeSteps);
        Assert.Equal("Upload", instance.CurrentStep);
        _instanceRepoMock.Verify(
            r => r.UpdateField(instance.Id, i => i.CurrentStep, "Upload", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task UpdateCurrentStep_StaleFinalStepName_RecalculatesToCompleted()
    {
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Finish")
            .WithEvents(
                b => b.WithId("Start").AsCompleted(),
                b => b.WithId("ApproveSubject").AsCompleted(),
                b => b.WithId("Upload").AsCompleted(),
                b => b.WithId("CoordinatorApproved").AsCompleted(),
                b => b.WithId("AssessmentReviewer").AsCompleted(),
                b => b.WithId("AssessmentSupervisor").AsCompleted(),
                b => b.WithId("Publish").AsCompleted())
            .WithProperties(
                ("CanBePublished", b => b.Value(true)))
            .Build();

        var activeSteps = _modelService.GetActiveSteps(instance);
        await _instanceService.UpdateCurrentStep(instance, _ct);

        Assert.Empty(activeSteps);
        Assert.Null(instance.CurrentStep);
        _instanceRepoMock.Verify(
            r => r.UpdateField<string?>(instance.Id, i => i.CurrentStep, null, It.IsAny<CancellationToken>()),
            Times.Once);
    }
}