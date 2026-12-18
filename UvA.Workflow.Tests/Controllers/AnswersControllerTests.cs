using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UvA.Workflow.Api.Infrastructure;
using UvA.Workflow.Api.Submissions;
using UvA.Workflow.Api.Submissions.Dtos;
using UvA.Workflow.Api.Users.Dtos;
using UvA.Workflow.Api.WorkflowInstances.Dtos;
using UvA.Workflow.Infrastructure;
using UvA.Workflow.Journaling;
using UvA.Workflow.Organizations;
using UvA.Workflow.Persistence;
using UvA.Workflow.Submissions;
using UvA.Workflow.Tests.Controllers.Helpers;
using UvA.Workflow.Tests.Helpers;
using UvA.Workflow.Tools;
using UvA.Workflow.Users;
using UvA.Workflow.Versioning;
using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.Tests.Controllers;

public class AnswersControllerTests : ControllerTestsBase
{
    private readonly Mock<IOrganizationService> _organizationServiceMock = new();
    private readonly SubmissionDtoFactory _submissionDtoFactory;
    private readonly ArtifactTokenService _artifactTokenService;
    private readonly WorkflowInstanceDtoFactory _workflowInstanceDtoFactory;
    private readonly AnswerService _answerService;
    private readonly AnswerConversionService _answerConversionService;

    public AnswersControllerTests() : base()
    {
        _artifactTokenService = new ArtifactTokenService(UnitTestsHelpers.TestS3Config);
        _submissionDtoFactory =
            new SubmissionDtoFactory(_artifactTokenService, _modelService, _instanceService, _rightsService);
        _workflowInstanceDtoFactory =
            new WorkflowInstanceDtoFactory(
                _instanceService,
                _modelService,
                _submissionDtoFactory,
                _rightsService,
                new StepVersionService(_modelService),
                new StepProgressResolver(_modelService),
                _workflowInstanceService,
                _loggerFactory.CreateLogger<WorkflowInstanceDtoFactory>(),
                _undoService);

        _answerConversionService = new AnswerConversionService(
            _userServiceMock.Object,
            _userRepoMock.Object,
            new UserSourceResolver(_userServiceMock.Object, _instanceService, _modelService));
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
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Answers_SaveAnswer_ReturnsUpdatedInstanceDisplayData(bool hidden)
    {
        var (controller, instance) = BuildControllerWithRoles(["Student", "Coordinator"], "Start");
        instance.Events["Start"].Date = DateTime.UtcNow.AddMinutes(-1);
        if (hidden)
            _modelService.GetForm(instance, "Start").PropertyDefinitions.Single(p => p.Name == "Subject")
                .Visibility = UvA.Workflow.WorkflowModel.PropertyVisibility.Hidden;

        var result = await controller.SaveAnswer(instance.Id, "Start", "Subject",
            new SaveAnswerRequest(JsonSerializer.SerializeToElement("Updated subject")), _ct);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var response = Assert.IsType<SaveAnswerResponse>(okResult.Value);
        Assert.NotNull(response.UpdatedInstance);
        Assert.Equal(instance.Id, response.UpdatedInstance.Id);
        var submission = Assert.Single(response.UpdatedInstance.Submissions, s => s.Id == "Start");
        var answer = Assert.Single(submission.Answers, a => a.QuestionName == "Subject");
        Assert.Equal(!hidden, answer.IsVisible);
        Assert.Equal(hidden ? null : "Updated subject", answer.Value?.GetString());
        var savedAnswer = Assert.Single(response.Submission.Answers, a => a.QuestionName == "Subject");
        Assert.Equal(!hidden, savedAnswer.IsVisible);
        Assert.Equal(hidden ? null : "Updated subject", savedAnswer.Value?.GetString());
    }

    [Fact]
    public async Task Answers_SaveAnswer_LocalizesValidationInRawAnswerUpdates()
    {
        var (controller, instance) = BuildControllerWithRoles(["Student"], "Start");
        _modelService.WorkflowDefinitions[instance.WorkflowDefinition].Languages = ["nl"];
        var subject = _modelService.GetProperty(instance, "Subject")!;
        subject.Validation = new Condition
        {
            Value = new Value { Property = "Subject", MinLength = 8 },
            Message = new("Too short", "Te kort")
        };

        var result = await controller.SaveAnswer(instance.Id, "Start", "Subject",
            new SaveAnswerRequest(JsonSerializer.SerializeToElement("Test")), _ct);

        var response = Assert.IsType<SaveAnswerResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        var answer = Assert.Single(response.Answers, answer => answer.QuestionName == "Subject");
        Assert.Equal("Test", answer.Value?.GetString());
        Assert.NotNull(answer.ValidationError);
        Assert.Equal("Te kort", answer.ValidationError.En);
        Assert.Equal("Te kort", answer.ValidationError.Nl);
    }

    [Fact]
    public async Task Answers_SaveAnswer_WithoutInstanceViewRights_DoesNotReturnInstanceData()
    {
        var (controller, instance) = BuildControllerWithRoles(["Student"], "Start");
        var definition = _modelService.WorkflowDefinitions[instance.WorkflowDefinition];
        foreach (var role in definition.Roles)
            role.Actions.RemoveAll(a => a.Type == RoleAction.View);
        Assert.False(await _rightsService.Can(instance, RoleAction.View));

        var result = await controller.SaveAnswer(instance.Id, "Start", "Subject",
            new SaveAnswerRequest(JsonSerializer.SerializeToElement("Updated subject")), _ct);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var response = Assert.IsType<SaveAnswerResponse>(okResult.Value);
        Assert.Null(response.UpdatedInstance);
        Assert.Equal("Updated subject", instance.Properties["Subject"].AsString);
    }

    [Fact]
    public async Task Answers_UserSearch_ReadsTheConfiguredPropertyAndFiltersExternalUsers()
    {
        var (controller, instance) = BuildControllerWithRoles(["Student"], "Start");
        var reviewer = Assert.IsType<UserPropertyDefinition>(_modelService.GetProperty(instance, "Reviewer"));
        reviewer.UserSources = [new PropertyUserSource { Property = "Supervisor" }];
        var supervisor = new InstanceUser
        {
            Id = ObjectId.GenerateNewId().ToString(),
            UserName = "supervisor",
            DisplayName = "Supervisor",
            Email = "supervisor@example.org",
            IsExternal = true
        };
        instance.SetProperty(supervisor.ToBsonDocument(), "Supervisor");
        var search = new UserSourceResolver(_userServiceMock.Object, _instanceService, _modelService);

        var result = await controller.SearchQuestionUsers(instance.Id, "Start", "Reviewer", "su", search, _ct);
        var group = Assert.Single(
            Assert.IsType<UserSearchGroupDto[]>(Assert.IsType<OkObjectResult>(result.Result).Value));
        Assert.Equal("Supervisor", group.Label);
        Assert.Empty(group.Users);

        reviewer.AllowsExternalUsers = true;
        result = await controller.SearchQuestionUsers(instance.Id, "Start", "Reviewer", "su", search, _ct);
        group = Assert.Single(Assert.IsType<UserSearchGroupDto[]>(Assert.IsType<OkObjectResult>(result.Result).Value));
        var selected = Assert.Single(group.Users);
        Assert.Equal(supervisor.UserName, selected.UserName);
        Assert.True(selected.IsExternal);
    }

    [Fact]
    public async Task Answers_UserSearch_ReturnsServiceUnavailableWhenDirectoryIsDown()
    {
        var (controller, instance) = BuildControllerWithRoles(["Student"], "Start");
        var reviewer = Assert.IsType<UserPropertyDefinition>(_modelService.GetProperty(instance, "Reviewer"));
        reviewer.UserSources = [new DataNoseUserSource()];
        var search = new UserSourceResolver(_userServiceMock.Object, _instanceService, _modelService);
        _userServiceMock.Setup(service => service.FindUsers("emp", It.IsAny<bool>(), It.IsAny<UserSearchScope?>(), _ct))
            .ThrowsAsync(new DirectoryUnavailableException());

        var result = await controller.SearchQuestionUsers(instance.Id, "Start", "Reviewer", "emp", search, _ct);

        var objectResult = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, objectResult.StatusCode);
    }

    [Theory]
    [InlineData("0123456", false)]
    [InlineData("employee", true)]
    public async Task Answers_SaveAnswer_EnforcesEmployeeSource(string userName, bool eligible)
    {
        var (controller, instance) = BuildControllerWithRoles(["Student"], "Start");
        var reviewer = Assert.IsType<UserPropertyDefinition>(_modelService.GetProperty(instance, "Reviewer"));
        reviewer.UserSources =
        [
            new DataNoseUserSource
            {
                SearchOptions = new DataNoseSearchOptions { Include = [UserSearchGroup.Employees] }
            }
        ];
        var scope = new UserSearchScope(IncludeEmployees: true, IncludeStudents: false);
        var employee = new User
        {
            Id = ObjectId.GenerateNewId().ToString(),
            UserName = "employee",
            DisplayName = "Directory Name",
            Email = "directory@example.org"
        };
        _userServiceMock.Setup(s => s.FindSearchUser(userName, false, scope, _ct))
            .ReturnsAsync(eligible
                ? new UserSearchResult(employee.UserName, employee.DisplayName, employee.Email, "datanose")
                : null);
        _userServiceMock.Setup(s => s.AddOrUpdateUser(employee.UserName, employee.DisplayName, employee.Email,
                UserProviderKeys.Internal, null, null, _ct))
            .ReturnsAsync(employee);
        var request = new SaveAnswerRequest(JsonSerializer.SerializeToElement(new
        {
            userName,
            displayName = "Submitted Name",
            email = "submitted@example.org"
        }));

        if (eligible)
        {
            var result = await controller.SaveAnswer(instance.Id, "Start", "Reviewer", request, _ct);
            Assert.IsType<OkObjectResult>(result.Result);
            Assert.Equal(employee.UserName, instance.GetProperty("Reviewer", "UserName")?.AsString);
            Assert.Equal(employee.Email, instance.GetProperty("Reviewer", "Email")?.AsString);
        }
        else
        {
            var error = await Assert.ThrowsAsync<InvalidWorkflowStateException>(() =>
                controller.SaveAnswer(instance.Id, "Start", "Reviewer", request, _ct));
            Assert.Equal("UserOutsideConfiguredSources", error.Code);
            Assert.Null(instance.GetProperty("Reviewer"));
            _userServiceMock.Verify(s => s.AddOrUpdateUser(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                    It.IsAny<string>(), It.IsAny<Organization?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
                Times.Never);
            _workflowInstanceRepoMock.Verify(r => r.UpdateFields(It.IsAny<string>(),
                It.IsAny<UpdateDefinition<WorkflowInstance>>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        _userServiceMock.Verify(s => s.FindSearchUser(userName, false, scope, _ct), Times.Once);
    }

    [Theory]
    [InlineData(false, false, RoleAction.Submit)]
    [InlineData(true, true, RoleAction.Submit)]
    [InlineData(false, true, RoleAction.Edit)]
    public async Task Answers_SaveAnswer_RejectsPropertiesOutsideForm(bool repeatable, bool submitted,
        RoleAction permission)
    {
        const string formName = "Start";
        var (controller, instance) = BuildControllerWithRoles(["Student"], formName);
        instance.Events[formName].Date = submitted ? DateTime.UtcNow.AddMinutes(-1) : null;
        _modelService.GetForm(instance, formName).Repeatable = repeatable;
        _modelService.WorkflowDefinitions[instance.WorkflowDefinition].Roles.Single(role => role.Name == "Student")
            .Actions = [new() { Type = permission, Form = formName }];

        var error = await Assert.ThrowsAsync<EntityNotFoundException>(() => controller.SaveAnswer(instance.Id, formName,
            "CanBePublished", new SaveAnswerRequest(JsonSerializer.SerializeToElement(true)), _ct));

        Assert.Equal("QuestionNotFound", error.Code);
        _workflowInstanceRepoMock.Verify(repository => repository.UpdateFields(instance.Id,
            It.IsAny<UpdateDefinition<WorkflowInstance>>(), _ct), Times.Never);
    }

    [Fact]
    public async Task Answers_SaveAnswer_RejectsComputedPropertyWithoutChangingStorageOrHistory()
    {
        var (controller, instance) = BuildControllerWithRoles(["Student"], "Start");
        var property = new IntPropertyDefinition { Name = "Computed", Type = "Int", Expression = "1" };
        _modelService.WorkflowDefinitions["Project"].Properties.Add(property);

        var exception = await Assert.ThrowsAsync<InvalidWorkflowStateException>(() => controller.SaveAnswer(
            instance.Id, "Start", "Computed", new SaveAnswerRequest(JsonSerializer.SerializeToElement(2)), _ct));

        Assert.Equal("ComputedPropertyReadOnly", exception.Code);
        Assert.False(instance.Properties.ContainsKey("Computed"));
        _workflowInstanceRepoMock.Verify(repository => repository.UpdateFields(It.IsAny<string>(),
            It.IsAny<UpdateDefinition<WorkflowInstance>>(), It.IsAny<CancellationToken>()), Times.Never);
        _instanceJournalServiceMock.Verify(journal => journal.LogPropertyChange(It.IsAny<string>(),
            It.IsAny<PropertyChangeEntry>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SavePropertyValue_RejectsComputedPropertyBeforeMutation()
    {
        var instance = DerivedPropertyTests.Instance();
        var property = DerivedPropertyTests.Parse().WorkflowDefinitions["Project"].Properties.Get("Count");
        var exception = await Assert.ThrowsAsync<InvalidWorkflowStateException>(() =>
            _answerService.SavePropertyValue(instance, ["Count"], property, 3, true, _ct));
        Assert.Equal("ComputedPropertyReadOnly", exception.Code);
        Assert.False(instance.Properties.ContainsKey("Count"));
    }

    [Fact]
    public async Task Answers_SaveAnswer_RejectsComputedParentBeforeCreatingExternalUser()
    {
        var (controller, instance) = BuildControllerWithRoles(["Student"], "Start");
        var model = DerivedPropertyTests.Parse(
            "name: Project\nproperties:\n  - name: Source\n    type: Party\n  - name: Alias\n    type: Party\n    expression: Source",
            new()
            {
                ["Party/Entity.yaml"] =
                    "name: Party\nisEmbedded: true\nproperties:\n  - name: Contact\n    type: User\n    allowsExternalUsers: true"
            });
        _modelService.WorkflowDefinitions["Project"].Properties
            .AddRange(model.WorkflowDefinitions["Project"].Properties);
        _modelService.GetForm(instance, "Start").PropertyName = "Alias";
        _externalUserServiceMock.Setup(service => service.CreateOrUpdateExternalUser(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Organization?>(), It.IsAny<string?>(), _ct))
            .ReturnsAsync(new UserSearchResult("external@example.org", "External User", "external@example.org",
                UserSearchSources.Repository, "eduid"));

        var exception = await Assert.ThrowsAsync<InvalidWorkflowStateException>(() => controller.SaveAnswer(
            instance.Id, "Start", "Contact",
            new SaveAnswerRequest(null, ExternalUser: new ExternalUserDto("External User", "external@example.org")),
            _ct));

        Assert.Equal("ComputedPropertyReadOnly", exception.Code);
        Assert.False(instance.Properties.ContainsKey("Alias"));
        _externalUserServiceMock.Verify(service => service.CreateOrUpdateExternalUser(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Organization?>(), It.IsAny<string?>(), _ct), Times.Never);
    }

    [Fact]
    public async Task ConvertToValue_RejectsComputedFieldsInEmbeddedInput()
    {
        var definition = DerivedPropertyTests.Parse().WorkflowDefinitions["Project"];
        var property = new ObjectPropertyDefinition
        {
            Name = "Nested", Type = "Project", WorkflowDefinition = definition
        };
        var input = JsonSerializer.SerializeToElement(new { Count = 99 });
        var exception = await Assert.ThrowsAsync<InvalidWorkflowStateException>(() =>
            _answerConversionService.ConvertToValue(input, property, _ct));
        Assert.Equal("ComputedPropertyReadOnly", exception.Code);
    }

    [Fact]
    public async Task Answers_GetChoices_LoadsSharedDemoGroupDuringSetup()
    {
        var instance = new WorkflowInstanceBuilder().With(workflowDefinition: "LinkedStepsDemoIndividual",
            currentStep: "Setup").Build();
        var group = new WorkflowInstanceBuilder().With(workflowDefinition: "LinkedStepsDemoShared",
            currentStep: "Upload").WithProperties(("Title", b => b.Value("Test title for group"))).Build();
        MockInstance(instance);
        MockEmptyEventLog(instance);
        MockEmptyRelatedInstanceLookups();
        MockCurrentUser(["Coordinator"]);
        _workflowInstanceRepoMock.Setup(repo => repo.GetByWorkflowDefinition("LinkedStepsDemoShared",
                It.IsAny<FilterDefinition<WorkflowInstance>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([group]);
        var controller = new AnswersController(_answerService, _rightsService, _submissionDtoFactory,
            _instanceService, _modelService, _workflowInstanceRepoMock.Object, _workflowInstanceService,
            _workflowInstanceDtoFactory);

        var result = await controller.GetChoices(instance.Id, "Setup", "SharedThesis", _ct);
        var choices =
            Assert.IsAssignableFrom<IEnumerable<ChoiceDto>>(Assert.IsType<OkObjectResult>(result.Result).Value);
        var choice = Assert.Single(choices);
        Assert.Equal(group.Id, choice.Name);
        Assert.Equal("Test title for group", choice.Text.En);
    }

    [Fact]
    public async Task Answers_GetChoices_AllowWithViewRights()
    {
        var submissionId = "Start";
        // Arrange
        var (controller, instance) = BuildControllerWithRoles(["Coordinator"], submissionId, "SubjectFeedback");
        // Act
        var result = await controller.GetChoices(instance.Id, submissionId, "Course", _ct);
        //Assert
        var okObjectResult = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status200OK, okObjectResult.StatusCode);
    }

    [Theory]
    [InlineData("HasNoRights", "Start", "AssessmentReviewer")]
    public async Task Answers_GetChoices_ThrowsForbiddenException(string role, string submissionId, string questionName)
    {
        // Arrange
        var (controller, instance) = BuildControllerWithRoles([role], submissionId);
        // Act and Assert
        await Assert.ThrowsAsync<ForbiddenWorkflowActionException>(() =>
            controller.GetChoices(instance.Id, submissionId, questionName, _ct));
    }

    [Fact]
    public async Task Answers_SaveAnswer_CreatesExternalUser_AndSavesAnswer()
    {
        var (controller, instance) = BuildControllerWithRoles(["Student"], "Start");
        var organization = new Organization { Id = ObjectId.GenerateNewId().ToString(), Name = "External Org" };
        var createdExternalUser = new User
        {
            Id = "665f35fb3f1b3c6d4b3d0f12",
            UserName = "external@example.org",
            DisplayName = "External User",
            Email = "external@example.org",
            Organization = organization,
            ProviderKey = "backend-provider"
        };
        _externalUserServiceMock.Setup(s => s.CreateOrUpdateExternalUser(
                "External User",
                "external@example.org",
                organization,
                null,
                _ct))
            .ReturnsAsync(new UserSearchResult(
                "external@example.org",
                "External User",
                "external@example.org",
                UserSearchSources.Repository,
                "backend-provider",
                organization));
        _userServiceMock.Setup(s => s.GetUser("external@example.org", It.IsAny<CancellationToken>()))
            .ReturnsAsync(createdExternalUser);

        var result = await controller.SaveAnswer(
            instance.Id,
            "Start",
            "Supervisor",
            new SaveAnswerRequest(
                Value: null,
                ExternalUser: new ExternalUserDto("External User", "external@example.org", organization)),
            _ct);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var response = Assert.IsType<SaveAnswerResponse>(okResult.Value);
        Assert.True(response.Success);
        var pickerUser = Assert.IsType<UserSearchResultDto>(response.User);
        Assert.Equal("external@example.org", pickerUser.UserName);
        Assert.Equal("External User", pickerUser.DisplayName);
        Assert.Equal("external@example.org", pickerUser.Email);
        Assert.Equal(UserSearchSources.Repository, pickerUser.SourceKey);
        Assert.Same(organization, pickerUser.Organization);
        var wireUser = JsonSerializer.SerializeToElement(pickerUser, JsonSerializerOptions.Web);
        Assert.True(wireUser.GetProperty("isExternal").GetBoolean());
        Assert.False(wireUser.TryGetProperty("providerKey", out _));

        var answer = Assert.Single(response.Answers, a => a.QuestionName == "Supervisor");
        Assert.True(answer.Value.HasValue);
        Assert.Equal("external@example.org", answer.Value.Value.GetProperty("userName").GetString());
        Assert.Equal("External User", answer.Value.Value.GetProperty("displayName").GetString());
        Assert.Equal("external@example.org", answer.Value.Value.GetProperty("email").GetString());
        Assert.True(answer.Value.Value.GetProperty("isExternal").GetBoolean());

        var submissionAnswer = Assert.Single(response.Submission.Answers, a => a.QuestionName == "Supervisor");
        Assert.True(submissionAnswer.Value.HasValue);
        Assert.Equal("external@example.org", submissionAnswer.Value.Value.GetProperty("userName").GetString());
        Assert.Equal("External User", submissionAnswer.Value.Value.GetProperty("displayName").GetString());
        Assert.Equal("external@example.org", submissionAnswer.Value.Value.GetProperty("email").GetString());
        Assert.True(submissionAnswer.Value.Value.GetProperty("isExternal").GetBoolean());
    }

    [Fact]
    public async Task ValidateAndResolveValue_AppendsExternalUserToUserArray()
    {
        var property = new UserPropertyDefinition
        {
            Name = "PracticalSupervisor",
            Type = "[User]!",
            AllowsExternalUsers = true
        };
        var existingUser = new UserSearchResultDto(
            "internal-user",
            "Internal User",
            "internal@example.org",
            UserSearchSources.Repository,
            null,
            false);
        var currentValue = JsonSerializer.SerializeToElement(
            new[] { existingUser }, AnswerConversionService.Options);
        var createdExternalUser = new UserSearchResult(
            "external@example.org",
            "External User",
            "external@example.org",
            UserSearchSources.Repository,
            "backend-provider");
        _externalUserServiceMock.Setup(s => s.CreateOrUpdateExternalUser(
                "External User",
                "external@example.org",
                null,
                null,
                _ct))
            .ReturnsAsync(createdExternalUser);

        var (value, createdUser) = await _answerService.ValidateAndResolveValue(
            property,
            currentValue,
            new ExternalUserInput("External User", "external@example.org"),
            _ct);

        Assert.Equal(createdExternalUser, createdUser);
        Assert.True(value.HasValue);
        var users = value.Value.EnumerateArray().ToArray();
        Assert.Equal(2, users.Length);
        Assert.Equal("internal-user", users[0].GetProperty("userName").GetString());
        Assert.Equal("external@example.org", users[1].GetProperty("userName").GetString());
    }

    [Fact]
    public async Task Answers_ClearAnswers_ClearsEveryFormAnswerAndPreservesOtherProperties()
    {
        var (controller, instance) = BuildControllerWithRoles(["Student"], "Start");
        const string artifactId = "artifact-1";
        instance.Properties["Subject"] = "Original subject";
        instance.Properties["Description"] = new ArtifactInfo(artifactId, "description.pdf").ToBsonDocument();
        instance.Properties["CanBePublished"] = true;

        var result = await controller.ClearAnswers(instance.Id, "Start", _ct);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var submission = Assert.IsType<SubmissionDto>(okResult.Value);
        Assert.All(submission.Answers, answer => Assert.False(answer.Value.HasValue));
        Assert.All(submission.Answers.Where(answer => answer.Files != null),
            answer => Assert.Empty(answer.Files!));
        Assert.All(instance.Properties.Where(property => property.Key is "Title" or "Subject" or "Description"),
            property => Assert.True(property.Value.IsBsonNull));
        Assert.True(instance.Properties["CanBePublished"].AsBoolean);
        _artifactServiceMock.Verify(service => service.TryDeleteArtifact(artifactId, _ct), Times.Once);
        _workflowInstanceRepoMock.Verify(repository => repository.UpdateFields(instance.Id,
            It.IsAny<UpdateDefinition<WorkflowInstance>>(), _ct), Times.Exactly(3));
    }

    [Fact]
    public async Task Answers_ClearAnswers_AllowsSubmitPermissionAfterRepeatableFormSubmission()
    {
        const string formName = "Start";
        var (controller, instance) = BuildControllerWithRoles(["Student"], formName);
        instance.Events[formName].Date = DateTime.UtcNow.AddMinutes(-1);
        _modelService.GetForm(instance, formName).Repeatable = true;
        _modelService.WorkflowDefinitions[instance.WorkflowDefinition].Roles.Single(role => role.Name == "Student")
            .Actions = [new() { Type = RoleAction.Submit, Form = formName }];

        var result = await controller.ClearAnswers(instance.Id, formName, _ct);

        Assert.IsType<OkObjectResult>(result.Result);
        Assert.True(instance.Properties["Title"].IsBsonNull);
    }

    [Fact]
    public async Task Answers_ClearAnswers_ThrowsForbiddenWithoutEditRights()
    {
        var (controller, instance) = BuildControllerWithRoles(["HasNoRights"], "Start");

        await Assert.ThrowsAsync<ForbiddenWorkflowActionException>(() =>
            controller.ClearAnswers(instance.Id, "Start", _ct));
    }

    [Fact]
    public async Task Answers_ClearAnswers_PreservesFilesFromEarlierSubmittedVersions()
    {
        var (controller, instance) = BuildControllerWithRoles(["Student"], "Start");
        const string artifactId = "submitted-artifact";
        instance.Properties["Description"] = new ArtifactInfo(artifactId, "description.pdf").ToBsonDocument();
        _instanceEventService.Setup(service =>
                service.WasEventEverTriggered(instance.Id, "Start", _ct))
            .ReturnsAsync(true);
        _instanceJournalServiceMock.Setup(service => service.LogPropertyChange(instance.Id,
                It.Is<PropertyChangeEntry>(entry => entry.Path == "Description"), _ct))
            .ReturnsAsync(false);

        await controller.ClearAnswers(instance.Id, "Start", _ct);

        _instanceJournalServiceMock.Verify(service => service.LogPropertyChange(instance.Id,
            It.Is<PropertyChangeEntry>(entry => entry.Path == "Description"), _ct), Times.Once);
        _artifactServiceMock.Verify(service =>
            service.TryDeleteArtifact(artifactId, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Answers_SaveAnswer_WithExternalUser_ThrowsForbiddenWithoutEditRights()
    {
        var (controller, instance) = BuildControllerWithRoles(["HasNoRights"], "Start");

        await Assert.ThrowsAsync<ForbiddenWorkflowActionException>(() =>
            controller.SaveAnswer(
                instance.Id,
                "Start",
                "Supervisor",
                new SaveAnswerRequest(
                    Value: null,
                    ExternalUser: new ExternalUserDto("External User", "external@example.org")),
                _ct));
    }

    [Fact]
    public async Task Answers_SaveAnswer_WithExternalUser_RejectsNonUserQuestion()
    {
        var (controller, instance) = BuildControllerWithRoles(["Student"], "Start");

        var result = await controller.SaveAnswer(
            instance.Id,
            "Start",
            "Title",
            new SaveAnswerRequest(
                Value: null,
                ExternalUser: new ExternalUserDto("External User", "external@example.org")),
            _ct);

        var objectResult = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, objectResult.StatusCode);
        var error = Assert.IsType<Error>(objectResult.Value);
        Assert.Equal("InvalidQuestionType", error.ErrorCode);
        Assert.Equal("InvalidQuestionType", error.Message);
    }

    [Theory]
    [InlineData("Reviewer")]
    [InlineData("Examiner")]
    public async Task Answers_SaveAnswer_WithExternalUser_RejectsUserQuestion_WhenExternalUsersAreNotAllowed(
        string questionName)
    {
        var (controller, instance) = BuildControllerWithRoles(["Student"], "Start");

        var result = await controller.SaveAnswer(
            instance.Id,
            "Start",
            questionName,
            new SaveAnswerRequest(
                Value: null,
                ExternalUser: new ExternalUserDto("External User", "external@example.org")),
            _ct);

        var objectResult = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, objectResult.StatusCode);
        var error = Assert.IsType<Error>(objectResult.Value);
        Assert.Equal("ExternalUsersNotAllowed", error.ErrorCode);
        Assert.Equal("ExternalUsersNotAllowed", error.Message);
    }

    [Theory]
    [InlineData(ExternalUserCreationFailureReason.InvalidEmailAddress, StatusCodes.Status400BadRequest,
        "InvalidEmailAddress", "InvalidEmailAddress")]
    [InlineData(ExternalUserCreationFailureReason.InternalEmailAddress, StatusCodes.Status400BadRequest,
        "ManualUserInternalEmail", "ManualUserInternalEmail")]
    [InlineData(ExternalUserCreationFailureReason.UserAlreadyExists, StatusCodes.Status409Conflict,
        "ManualUserEmailAlreadyExists", "ManualUserEmailAlreadyExists")]
    public async Task Answers_SaveAnswer_WithExternalUser_MapsExternalUserErrors(
        ExternalUserCreationFailureReason reason,
        int statusCode,
        string expectedCode,
        string expectedMessage)
    {
        var (controller, instance) = BuildControllerWithRoles(["Student"], "Start");
        _externalUserServiceMock.Setup(s => s.CreateOrUpdateExternalUser(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<Organization?>(),
                It.IsAny<string?>(),
                _ct))
            .ThrowsAsync(new ExternalUserCreationException(reason, "Service error"));

        var result = await controller.SaveAnswer(
            instance.Id,
            "Start",
            "Supervisor",
            new SaveAnswerRequest(
                Value: null,
                ExternalUser: new ExternalUserDto("External User", "external@example.org")),
            _ct);

        var objectResult = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(statusCode, objectResult.StatusCode);
        var error = Assert.IsType<Error>(objectResult.Value);
        Assert.Equal(expectedCode, error.ErrorCode);
        Assert.Equal(expectedMessage, error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Answers_HiddenReference_DeniesChoiceReadsWithoutPropertyGrant(bool currentChoices)
    {
        var (controller, instance) = BuildControllerWithRoles(["Coordinator"], "Start", "SubjectFeedback");
        _modelService.WorkflowDefinitions["Project"].Properties.Single(p => p.Name == "Course").Visibility =
            PropertyVisibility.Hidden;

        await Assert.ThrowsAsync<ForbiddenWorkflowActionException>(async () =>
        {
            if (currentChoices)
                await controller.GetCurrentChoices(instance.Id, "Start", "Course", _ct);
            else
                await controller.GetChoices(instance.Id, "Start", "Course", _ct);
        });
    }

    private (AnswersController Controller, WorkflowInstance Instance) BuildControllerWithRoles(
        string[] roles, string submissionId, string stepName = "Start")
    {
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: stepName)
            .WithEvents(b => b.WithId(submissionId))
            .WithProperties(("Title", b => b.Value("My Thesis")))
            .Build();

        MockInstance(instance);
        MockEmptyEventLog(instance);
        MockEmptyRelatedInstanceLookups();
        MockCurrentUser(roles);

        var controller =
            new AnswersController(
                _answerService,
                _rightsService,
                _submissionDtoFactory,
                _instanceService,
                _modelService,
                _workflowInstanceRepoMock.Object,
                _workflowInstanceService,
                _workflowInstanceDtoFactory);

        return (controller, instance);
    }

    [Fact]
    public async Task Answers_SaveAnswer_RejectsSelectedExternalUser_WhenExternalUsersAreNotAllowed()
    {
        var (controller, instance) = BuildControllerWithRoles(["Student"], "Start");
        _userServiceMock.Setup(s => s.GetUser("external@example.org", _ct))
            .ReturnsAsync(new User
            {
                UserName = "external@example.org",
                DisplayName = "External User",
                Email = "external@example.org",
                ProviderKey = "eduid"
            });

        var result = await controller.SaveAnswer(
            instance.Id,
            "Start",
            "Reviewer",
            new SaveAnswerRequest(
                Value: JsonSerializer.SerializeToElement(new UserSearchResultDto(
                    "external@example.org",
                    "External User",
                    "external@example.org",
                    UserSearchSources.Repository,
                    null,
                    true))),
            _ct);

        var objectResult = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, objectResult.StatusCode);
        var error = Assert.IsType<Error>(objectResult.Value);
        Assert.Equal("ExternalUsersNotAllowed", error.ErrorCode);
    }

    [Fact]
    public async Task Answers_SaveAnswer_AllowsSelectedExternalUser_WhenExternalUsersAreAllowed()
    {
        var (controller, instance) = BuildControllerWithRoles(["Student"], "Start");
        _userServiceMock.Setup(s => s.GetUser("external@example.org", _ct))
            .ReturnsAsync(new User
            {
                UserName = "external@example.org",
                DisplayName = "External User",
                Email = "external@example.org",
                ProviderKey = "eduid"
            });

        var result = await controller.SaveAnswer(
            instance.Id,
            "Start",
            "Supervisor",
            new SaveAnswerRequest(
                Value: JsonSerializer.SerializeToElement(new UserSearchResultDto(
                    "external@example.org",
                    "External User",
                    "external@example.org",
                    UserSearchSources.Repository,
                    null,
                    true))),
            _ct);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var response = Assert.IsType<SaveAnswerResponse>(okResult.Value);
        Assert.True(response.Success);
    }

    [Fact]
    public async Task Answers_SaveAnswer_AllowsSelectedInternalUser_WhenExternalUsersAreNotAllowed()
    {
        var (controller, instance) = BuildControllerWithRoles(["Student"], "Start");
        _userServiceMock.Setup(s => s.GetUser("internal-123", _ct))
            .ReturnsAsync(new User
            {
                UserName = "internal-123",
                DisplayName = "Internal User",
                Email = "internal@example.org",
                ProviderKey = UserProviderKeys.Internal
            });

        var result = await controller.SaveAnswer(
            instance.Id,
            "Start",
            "Reviewer",
            new SaveAnswerRequest(
                Value: JsonSerializer.SerializeToElement(new UserSearchResultDto(
                    "internal-123",
                    "Internal User",
                    "internal@example.org",
                    UserSearchSources.Repository,
                    null,
                    false))),
            _ct);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var response = Assert.IsType<SaveAnswerResponse>(okResult.Value);
        Assert.True(response.Success);
    }

    [Fact]
    public async Task Answers_SaveAnswer_Journal_RecordsRealAdmin_WhenImpersonating()
    {
        var (controller, instance) = BuildControllerWithRoles(["Student"], "Start");
        MockImpersonation("Student");

        // Simulate the form having been submitted before so shouldLog=true reaches SavePropertyValue
        _instanceEventService
            .Setup(s => s.WasEventEverTriggered(
                instance.Id, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        PropertyChangeEntry? capturedEntry = null;
        _instanceJournalServiceMock
            .Setup(j => j.LogPropertyChange(
                It.IsAny<string>(), It.IsAny<PropertyChangeEntry>(), It.IsAny<CancellationToken>()))
            .Callback<string, PropertyChangeEntry, CancellationToken>((_, entry, _) => capturedEntry = entry)
            .ReturnsAsync(false);

        await controller.SaveAnswer(
            instance.Id, "Start", "Title",
            new SaveAnswerRequest(Value: JsonSerializer.SerializeToElement("New Title")),
            _ct);

        Assert.NotNull(capturedEntry);
        Assert.Equal(UnitTestsHelpers.AdminUser.UserName, capturedEntry.ModifiedBy);
        Assert.NotEqual(UnitTestsHelpers.ImpersonatedTarget.UserName, capturedEntry.ModifiedBy);
    }
}