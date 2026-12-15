using Microsoft.AspNetCore.Mvc;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using System.Text.Json;
using UvA.Workflow.Api.Infrastructure;
using UvA.Workflow.Api.Users.Dtos;
using UvA.Workflow.Api.WorkflowInstances;
using UvA.Workflow.Api.WorkflowInstances.Dtos;
using UvA.Workflow.Api.Submissions.Dtos;
using UvA.Workflow.Infrastructure;
using UvA.Workflow.Journaling;
using UvA.Workflow.Submissions;
using UvA.Workflow.Tests.Builders;
using UvA.Workflow.Tests.Controllers.Helpers;
using UvA.Workflow.Users;
using UvA.Workflow.WorkflowInstances;

namespace UvA.Workflow.Tests.Controllers;

public class InstancePropertiesControllerTests : ControllerTestsBase
{
    private readonly AnswerService _answerService;
    private readonly AnswerConversionService _answerConversionService;
    private readonly List<PropertyChangeEntry> _loggedChanges = [];

    public InstancePropertiesControllerTests()
    {
        _answerConversionService = new AnswerConversionService(_userServiceMock.Object, _userRepoMock.Object,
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

        _workflowInstanceRepoMock
            .Setup(r => r.UpdateFields(It.IsAny<string>(), It.IsAny<UpdateDefinition<WorkflowInstance>>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _instanceJournalServiceMock
            .Setup(s => s.LogPropertyChange(It.IsAny<string>(), It.IsAny<PropertyChangeEntry>(),
                It.IsAny<CancellationToken>()))
            .Callback<string, PropertyChangeEntry, CancellationToken>((_, entry, _) => _loggedChanges.Add(entry))
            .ReturnsAsync(false);
    }

    private (WorkflowInstancesController Controller, WorkflowInstance Instance) Build(
        string role, string? impersonatedRole = null, WorkflowInstance? instance = null)
    {
        instance ??= new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Start")
            .WithProperties(("Title", b => b.Value("My Thesis")))
            .Build();

        MockInstance(instance);
        MockEmptyEventLog(instance);
        MockEmptyRelatedInstanceLookups();
        MockCurrentUser(role);

        var impersonationContext = new Mock<IImpersonationContextService>();
        impersonationContext.Setup(s => s.GetImpersonatedRole(instance, It.IsAny<CancellationToken>()))
            .ReturnsAsync(impersonatedRole);
        var rightsService = new RightsService(
            _modelService, _userServiceMock.Object, _workflowInstanceRepoMock.Object,
            UvA.Workflow.Tests.Helpers.UnitTestsHelpers.CreateStateResolver(_modelService,
                _workflowInstanceRepoMock.Object), impersonationContext.Object);
        var controller = new WorkflowInstancesController(
            _userServiceMock.Object,
            _workflowInstanceService,
            rightsService,
            null!,
            _workflowInstanceRepoMock.Object,
            _instanceService,
            _answerConversionService,
            _answerService,
            _modelService,
            null!,
            _eduIdUserServiceMock.Object,
            _undoService,
            null!,
            null!,
            Mock.Of<IFunctionAssignmentStepCompletion>());

        return (controller, instance);
    }

    private static SaveInstancePropertyRequest Value(object? value)
        => new(JsonSerializer.SerializeToElement(value));

    [Fact]
    public async Task SearchPropertyUsers_ReturnsOrderedSourcesWithDirectoryOptionsAndUniqueUsers()
    {
        var (controller, instance) = Build("SystemAdmin");
        var supervisor = Assert.IsType<UserPropertyDefinition>(_modelService.GetProperty(instance, "Supervisor"));
        supervisor.UserSources =
        [
            new DataNoseUserSource
            {
                SearchOptions = new DataNoseSearchOptions { Include = [UserSearchGroup.Students] }
            },
            new PropertyUserSource { Property = "PracticalSupervisor" }
        ];
        var colleague = new InstanceUser
        {
            Id = ObjectId.GenerateNewId().ToString(),
            UserName = "colleague",
            DisplayName = "Student's Colleague",
            Email = "colleague@example.org"
        };
        var duplicate = new InstanceUser
        {
            Id = ObjectId.GenerateNewId().ToString(),
            UserName = "Student",
            DisplayName = "Student",
            Email = "student@example.org"
        };
        instance.SetProperty(new BsonArray([duplicate.ToBsonDocument(), colleague.ToBsonDocument()]),
            "PracticalSupervisor");
        var search = new UserSourceResolver(_userServiceMock.Object, _instanceService, _modelService);
        var scope = new UserSearchScope(IncludeEmployees: false, IncludeStudents: true);
        _userServiceMock.Setup(service => service.FindUsers("student", true, scope, _ct))
            .ReturnsAsync([new UserSearchResult("student", "Student", "student@example.org", "datanose")]);

        var result = await controller.SearchPropertyUsers(instance.Id, "Supervisor", " student ", search, _ct);
        var groups = Assert.IsType<UserSearchGroupDto[]>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(["DataNose", "PracticalSupervisor"], groups.Select(group => group.Label));
        Assert.Equal("student", Assert.Single(groups[0].Users).UserName);
        Assert.Equal("colleague", Assert.Single(groups[1].Users).UserName);

        string?[] shortQueries = [null, "", "   ", " s "];
        foreach (var query in shortQueries)
        {
            result = await controller.SearchPropertyUsers(instance.Id, "Supervisor", query, search, _ct);
            groups = Assert.IsType<UserSearchGroupDto[]>(Assert.IsType<OkObjectResult>(result.Result).Value);
            Assert.Empty(groups);
        }

        _userServiceMock.Verify(service => service.FindUsers(It.IsAny<string>(), It.IsAny<bool>(),
            It.IsAny<UserSearchScope?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SearchPropertyUsers_UsesDirectoryWhenSourcesAreOmittedAndHonoursAnExplicitEmptyList()
    {
        var (controller, instance) = Build("SystemAdmin");
        var supervisor = Assert.IsType<UserPropertyDefinition>(_modelService.GetProperty(instance, "Supervisor"));
        var search = new UserSourceResolver(_userServiceMock.Object, _instanceService, _modelService);
        _userServiceMock.Setup(service => service.FindUsers("student", true, null, _ct))
            .ReturnsAsync([new UserSearchResult("student", "Student", "student@example.org", "datanose")]);

        var result = await controller.SearchPropertyUsers(instance.Id, "Supervisor", "s", search, _ct);
        var groups = Assert.IsType<UserSearchGroupDto[]>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Empty(groups);

        result = await controller.SearchPropertyUsers(instance.Id, "Supervisor", "student", search, _ct);
        groups = Assert.IsType<UserSearchGroupDto[]>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal("student", Assert.Single(Assert.Single(groups).Users).UserName);

        supervisor.UserSources = [];
        result = await controller.SearchPropertyUsers(instance.Id, "Supervisor", "student", search, _ct);
        groups = Assert.IsType<UserSearchGroupDto[]>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Empty(groups);
        _userServiceMock.Verify(service => service.FindUsers(It.IsAny<string>(), It.IsAny<bool>(),
            It.IsAny<UserSearchScope?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SavePropertyInput_ConvertsAndJournalsValueThroughOneOperation()
    {
        var (_, instance) = Build("SystemAdmin");

        await _answerService.SaveProperty(instance, ["Title"], Value("Corrected title").Value, true, _ct);

        Assert.Equal("Corrected title", instance.GetProperty("Title")?.AsString);
        var change = Assert.Single(_loggedChanges);
        Assert.Equal("Title", change.Path);
        Assert.Equal("My Thesis", change.OldValue?.AsString);
    }

    [Fact]
    public async Task SaveProperties_ValidatesEveryNewArrayUserAgainstTheConfiguredSources()
    {
        var (controller, instance) = Build("SystemAdmin");
        var property =
            Assert.IsType<UserPropertyDefinition>(_modelService.GetProperty(instance, "PracticalSupervisor"));
        property.AllowsExternalUsers = false;
        property.UserSources =
        [
            new DataNoseUserSource
            {
                SearchOptions = new DataNoseSearchOptions { Include = [UserSearchGroup.Employees] }
            },
            new PropertyUserSource { Property = "Supervisor" }
        ];
        var existing = CreateUser("existing");
        var sourceMember = CreateUser("0123456");
        var employee = CreateUser("employee");
        foreach (var user in new[] { existing, sourceMember, employee })
            _userServiceMock.Setup(s => s.GetUser(user.UserName, _ct)).ReturnsAsync(user);

        instance.SetProperty(InstanceUser.FromUser(sourceMember).ToBsonDocument(), "Supervisor");
        var oldValue = new BsonArray([InstanceUser.FromUser(existing).ToBsonDocument()]);
        instance.SetProperty(oldValue, "PracticalSupervisor");
        var scope = new UserSearchScope(IncludeEmployees: true, IncludeStudents: false);
        _userServiceMock.Setup(s => s.FindSearchUser(employee.UserName, false, scope, _ct))
            .ReturnsAsync(new UserSearchResult(employee.UserName, employee.DisplayName, employee.Email, "datanose"));
        var allowedUsers = new[] { existing.UserName, sourceMember.UserName, employee.UserName };
        var update = new Dictionary<string, JsonElement>
        {
            ["Title"] = JsonSerializer.SerializeToElement("New title"),
            ["PracticalSupervisor"] = JsonSerializer.SerializeToElement(
                allowedUsers.Append("0765432").Select(userName => new { userName }))
        };

        var error = await Assert.ThrowsAsync<InvalidWorkflowStateException>(() =>
            controller.SaveProperties(instance.Id, update, _ct));
        Assert.Equal("UserOutsideConfiguredSources", error.Code);
        Assert.Equal("My Thesis", instance.GetProperty("Title")?.AsString);
        Assert.Equal(oldValue, instance.GetProperty("PracticalSupervisor"));
        Assert.Empty(_loggedChanges);

        update["PracticalSupervisor"] = JsonSerializer.SerializeToElement(
            allowedUsers.Select(userName => new { userName }));
        Assert.IsType<NoContentResult>(await controller.SaveProperties(instance.Id, update, _ct));
        Assert.Equal(allowedUsers, instance.GetProperty("PracticalSupervisor")!.AsBsonArray
            .Select(user => user.AsBsonDocument["UserName"].AsString));

        _userServiceMock.Verify(s => s.FindSearchUser(existing.UserName, false, scope, _ct), Times.Never);
        _userServiceMock.Verify(s => s.FindSearchUser(sourceMember.UserName, false, scope, _ct), Times.Never);

        static User CreateUser(string userName) => new()
        {
            Id = ObjectId.GenerateNewId().ToString(),
            UserName = userName,
            DisplayName = userName,
            Email = $"{userName}@example.org"
        };
    }

    [Theory]
    [InlineData("Alias.Contact")]
    [InlineData("ComputedContact")]
    public async Task SavePropertyInput_RejectsComputedPathBeforeUserCreation(string path)
    {
        var model = DerivedPropertyTests.Parse("""
                                               name: Project
                                               properties:
                                                 - name: Source
                                                   type: Party
                                                 - name: Alias
                                                   type: Party
                                                   expression: Source
                                                 - name: Contact
                                                   type: User
                                                 - name: ComputedContact
                                                   type: User
                                                   expression: Contact
                                               """, new()
        {
            ["Party/Entity.yaml"] = "name: Party\nisEmbedded: true\nproperties:\n  - name: Contact\n    type: User"
        });
        _modelService.WorkflowDefinitions["Project"].Properties
            .AddRange(model.WorkflowDefinitions["Project"].Properties);
        var (_, instance) = Build("SystemAdmin");
        var input = Value(new { UserName = "new-user", DisplayName = "New user", Email = "new@example.org" }).Value;

        var exception = await Assert.ThrowsAsync<UvA.Workflow.Infrastructure.InvalidWorkflowStateException>(() =>
            _answerService.SaveProperty(instance, path.Split('.'), input, true, _ct));

        Assert.Equal("ComputedPropertyReadOnly", exception.Code);
        Assert.False(instance.Properties.ContainsKey(path.Split('.')[0]));
        Assert.Empty(_loggedChanges);
        _userServiceMock.Verify(service => service.AddOrUpdateUser(It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<UvA.Workflow.Organizations.Organization?>(),
            It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SavePropertyInput_RejectsUnknownPath()
    {
        var (_, instance) = Build("SystemAdmin");

        await Assert.ThrowsAsync<UvA.Workflow.Infrastructure.EntityNotFoundException>(() =>
            _answerService.SaveProperty(instance, ["Missing"], Value("value").Value, true, _ct));

        Assert.False(instance.Properties.ContainsKey("Missing"));
        Assert.Empty(_loggedChanges);
    }

    [Fact]
    public async Task SaveProperty_RejectsChildOfComputedObjectWithoutSavingOrJournaling()
    {
        var model = DerivedPropertyTests.Parse(
            "name: Project\nproperties:\n  - name: Source\n    type: Party\n  - name: Alias\n    type: Party\n    expression: Source");
        _modelService.WorkflowDefinitions["Project"].Properties
            .AddRange(model.WorkflowDefinitions["Project"].Properties);
        var (controller, instance) = Build("SystemAdmin");

        var result = await controller.GetProperties(instance.Id, _ct);
        var dto = Assert.IsType<InstancePropertiesDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Contains("Alias.Country", dto.Values.Keys);
        Assert.DoesNotContain("Alias.Country", dto.EditablePaths);

        var exception = await Assert.ThrowsAsync<UvA.Workflow.Infrastructure.InvalidWorkflowStateException>(() =>
            controller.SaveProperty(instance.Id, "Alias.Country", Value(new[] { "NL" }), _ct));

        Assert.Equal("ComputedPropertyReadOnly", exception.Code);
        Assert.False(instance.Properties.ContainsKey("Alias"));
        Assert.Empty(_loggedChanges);
        _workflowInstanceRepoMock.Verify(repository => repository.UpdateFields(It.IsAny<string>(),
            It.IsAny<UpdateDefinition<WorkflowInstance>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetProperties_ReturnsEveryPropertyWithItsValue()
    {
        var (controller, instance) = Build("SystemAdmin");

        var result = await controller.GetProperties(instance.Id, _ct);

        var dto = Assert.IsType<InstancePropertiesDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        // Title is not part of a form on this step.
        Assert.Contains(dto.Properties, p => p.Name == "Title");
        Assert.Equal("My Thesis", dto.Values["Title"]?.GetString());
        // An unset property is still listed, so an admin can fill it in.
        Assert.Contains(dto.Properties, p => p.Name == "EC");
        Assert.Null(dto.Values["EC"]);
    }

    [Fact]
    public async Task GetProperties_IncludesStepPropertiesAndTheirNestedChildren()
    {
        var (controller, instance) = Build("SystemAdmin");

        var result = await controller.GetProperties(instance.Id, _ct);
        var dto = Assert.IsType<InstancePropertiesDto>(Assert.IsType<OkObjectResult>(result.Result).Value);

        // Step-level embedded properties are included.
        var assessment = Assert.IsType<ObjectQuestionDto>(
            Assert.Single(dto.Properties, p => p.Name == "AssessmentReviewer"));
        Assert.NotNull(assessment.SubProperties);
        Assert.Contains(assessment.SubProperties, p => p.Name == "Consent");
        // Nested values use dotted paths.
        Assert.True(dto.Values.ContainsKey("AssessmentReviewer.Consent"));
        Assert.Contains("AssessmentReviewer.Consent", dto.EditablePaths);
    }

    [Fact]
    public async Task GetProperties_IsReadOnlyForLocalAdmin()
    {
        var (controller, instance) = Build("LocalAdmin");

        var result = await controller.GetProperties(instance.Id, _ct);
        var dto = Assert.IsType<InstancePropertiesDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal("My Thesis", dto.Values["Title"]?.GetString());
        Assert.Empty(dto.EditablePaths);
        Assert.Equal(403, Assert.IsType<ObjectResult>(
            await controller.SaveProperty(instance.Id, "Title", Value("Changed"), _ct)).StatusCode);
    }

    [Fact]
    public async Task GetProperties_IncludesScopedEditRights()
    {
        var (controller, instance) = Build("Coordinator");

        var result = await controller.GetProperties(instance.Id, _ct);
        var dto = Assert.IsType<InstancePropertiesDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Contains("Title", dto.EditablePaths);
        Assert.DoesNotContain("AssessmentReviewer.Consent", dto.EditablePaths);
    }

    [Fact]
    public async Task GetProperties_ForbiddenForNonAdmin()
    {
        var (controller, instance) = Build("Student");

        var result = await controller.GetProperties(instance.Id, _ct);

        Assert.Equal(403, Assert.IsType<ObjectResult>(result.Result).StatusCode);
    }

    [Fact]
    public async Task GetPropertyChoices_ReturnsReferenceTargets_WithoutASubmission()
    {
        var course = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Course", currentStep: "Start")
            .WithProperties(("Name", b => b.Value("Introduction to AI")))
            .Build();
        _workflowInstanceRepoMock
            .Setup(r => r.GetByWorkflowDefinition(
                "Course",
                It.IsAny<FilterDefinition<WorkflowInstance>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([course]);
        var (controller, instance) = Build("Coordinator");
        var result = await controller.GetPropertyChoices(instance.Id, "Course", _ct);
        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var choices = Assert.IsAssignableFrom<IEnumerable<ChoiceDto>>(ok.Value);
        var choice = Assert.Single(choices);
        Assert.Equal(course.Id, choice.Name);
    }

    [Fact]
    public async Task GetPropertyChoices_ForbiddenForNonAdmin()
    {
        var (controller, instance) = Build("Student");
        var result = await controller.GetPropertyChoices(instance.Id, "Course", _ct);
        Assert.Equal(403, Assert.IsType<ObjectResult>(result.Result).StatusCode);
    }

    [Fact]
    public async Task GetPropertyChoices_EmptyForNonReferenceProperty()
    {
        var (controller, instance) = Build("SystemAdmin");
        var result = await controller.GetPropertyChoices(instance.Id, "Title", _ct);
        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Empty(Assert.IsAssignableFrom<IEnumerable<ChoiceDto>>(ok.Value));
    }

    [Fact]
    public async Task GetPropertyChoices_NotFoundForUnknownProperty()
    {
        var (controller, instance) = Build("SystemAdmin");
        var result = await controller.GetPropertyChoices(instance.Id, "NoSuchProperty", _ct);
        Assert.Equal(404, Assert.IsType<ObjectResult>(result.Result).StatusCode);
    }

    [Fact]
    public async Task GetPropertyChoices_NotFoundForUnknownInstance()
    {
        var (controller, _) = Build("SystemAdmin");
        var result = await controller.GetPropertyChoices("missing", "Course", _ct);
        Assert.Equal(404, Assert.IsType<ObjectResult>(result.Result).StatusCode);
    }

    [Fact]
    public async Task SaveProperty_ForbiddenForNonAdmin()
    {
        var (controller, instance) = Build("Student");

        var result = await controller.SaveProperty(instance.Id, "Title", Value("Hacked"), _ct);

        Assert.Equal(403, Assert.IsType<ObjectResult>(result).StatusCode);
        Assert.Equal("My Thesis", instance.GetProperty("Title")?.AsString);
    }

    [Fact]
    public async Task SaveProperty_AllowsPropertyEditor()
    {
        var (controller, instance) = Build("Coordinator");

        var result = await controller.SaveProperty(instance.Id, "Title", Value("Corrected title"), _ct);

        Assert.IsType<NoContentResult>(result);
        Assert.Equal("Corrected title", instance.GetProperty("Title")?.AsString);
    }

    [Fact]
    public async Task PropertyRoutes_UseRealAdminRoleWhileImpersonating()
    {
        var (controller, instance) = Build("SystemAdmin", "Student");

        var result = await controller.GetProperties(instance.Id, _ct);
        var dto = Assert.IsType<InstancePropertiesDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Contains("Title", dto.EditablePaths);
        Assert.IsType<NoContentResult>(
            await controller.SaveProperty(instance.Id, "Title", Value("Corrected title"), _ct));
    }

    [Fact]
    public async Task SaveProperty_WritesValueAndJournalsEvenThoughNothingWasEverSubmitted()
    {
        var (controller, instance) = Build("SystemAdmin");

        var result = await controller.SaveProperty(instance.Id, "Title", Value("Corrected title"), _ct);

        Assert.IsType<NoContentResult>(result);
        Assert.Equal("Corrected title", instance.GetProperty("Title")?.AsString);

        // Admin edits are journalled before any form submission.
        var change = Assert.Single(_loggedChanges);
        Assert.Equal("Title", change.Path);
        Assert.Equal("My Thesis", change.OldValue?.AsString);
    }

    [Fact]
    public async Task SaveProperty_WritesNestedValueAndJournalsTheFullPath()
    {
        var (controller, instance) = Build("SystemAdmin");

        var result = await controller.SaveProperty(instance.Id, "AssessmentReviewer.Consent", Value("Yes"), _ct);

        Assert.IsType<NoContentResult>(result);
        Assert.Equal("Yes", instance.GetProperty("AssessmentReviewer", "Consent")?.AsString);

        // Journal paths include the parent.
        var change = Assert.Single(_loggedChanges);
        Assert.Equal("AssessmentReviewer.Consent", change.Path);
    }

    [Fact]
    public async Task SaveProperty_RejectsPathsDeeperThanOneLevel()
    {
        var (controller, instance) = Build("SystemAdmin");

        var result = await controller.SaveProperty(instance.Id, "A.B.C", Value("x"), _ct);

        Assert.Equal(400, Assert.IsType<ObjectResult>(result).StatusCode);
        Assert.Empty(_loggedChanges);
    }

    [Theory]
    [InlineData("NoSuchProperty")]
    [InlineData("AssessmentReviewer.Nope")]
    // A scalar parent must return 404 rather than throw.
    [InlineData("Title.Nope")]
    public async Task SaveProperty_NotFoundForUnresolvablePath(string path)
    {
        var (controller, instance) = Build("SystemAdmin");

        var result = await controller.SaveProperty(instance.Id, path, Value("x"), _ct);

        Assert.Equal(404, Assert.IsType<ObjectResult>(result).StatusCode);
    }

    [Fact]
    public async Task SaveProperty_UnchangedValueIsNotJournalled()
    {
        var (controller, instance) = Build("SystemAdmin");

        await controller.SaveProperty(instance.Id, "Title", Value("My Thesis"), _ct);

        Assert.Empty(_loggedChanges);
    }

    [Fact]
    public async Task AssignRelatedUser_UsesTheRelatedUserProperty()
    {
        var user = new User
        {
            Id = ObjectId.GenerateNewId().ToString(),
            UserName = "reader",
            DisplayName = "Reader",
            Email = "reader@example.com"
        };
        _userServiceMock.Setup(service => service.GetUser(user.UserName, _ct)).ReturnsAsync(user);
        var (controller, instance) = Build("Student");
        var input = new AssignRelatedUserRequest(JsonSerializer.SerializeToElement(new
        {
            user.UserName,
            user.DisplayName,
            user.Email
        }));

        var result = await controller.AssignRelatedUser(instance.Id, "SecondAssessor", input, _ct);

        Assert.IsType<NoContentResult>(result);
        Assert.Equal(user.Id, instance.GetProperty("SecondAssessor")?.AsBsonDocument["_id"].ToString());
        Assert.Equal("SecondAssessor", Assert.Single(_loggedChanges).Path);
    }

    [Fact]
    public async Task AssignRelatedUser_RejectsDuplicateArrayUser()
    {
        var userId = ObjectId.GenerateNewId();
        var user = new User
        {
            Id = userId.ToString(),
            UserName = "supervisor",
            DisplayName = "Supervisor",
            Email = "supervisor@example.com"
        };
        _userServiceMock.Setup(service => service.GetUser(user.UserName, _ct)).ReturnsAsync(user);
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Start")
            .WithProperties(("PracticalSupervisor", _ => new BsonArray
            {
                new BsonDocument("_id", userId)
            }))
            .Build();
        var (controller, _) = Build("Student", instance: instance);
        var input = new AssignRelatedUserRequest(JsonSerializer.SerializeToElement(new
        {
            user.UserName,
            user.DisplayName,
            user.Email
        }));

        var result = await controller.AssignRelatedUser(instance.Id, "PracticalSupervisor", input, _ct);

        Assert.Equal(400, Assert.IsType<ObjectResult>(result).StatusCode);
        Assert.Equal(userId, Assert.Single(instance.GetProperty("PracticalSupervisor")!.AsBsonArray)
            .AsBsonDocument["_id"].AsObjectId);
        Assert.Empty(_loggedChanges);
    }

    [Fact]
    public async Task RemoveRelatedUser_RemovesOnlyTheRequestedUser()
    {
        var keepId = ObjectId.GenerateNewId();
        var removeId = ObjectId.GenerateNewId();
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Start")
            .WithProperties(("PracticalSupervisor", _ => new BsonArray
            {
                new BsonDocument("_id", keepId),
                new BsonDocument("_id", removeId)
            }))
            .Build();
        var (controller, _) = Build("Student", instance: instance);

        var result = await controller.RemoveRelatedUser(
            instance.Id, "PracticalSupervisor", removeId.ToString(), _ct);

        Assert.IsType<NoContentResult>(result);
        Assert.Equal(keepId, Assert.Single(instance.GetProperty("PracticalSupervisor")!.AsBsonArray)
            .AsBsonDocument["_id"].AsObjectId);
        Assert.Equal("PracticalSupervisor", Assert.Single(_loggedChanges).Path);
    }

    [Fact]
    public async Task RemoveRelatedUser_DuplicateSameId_RemovesAllEntriesAndLeavesEmptyArray()
    {
        var duplicateId = ObjectId.GenerateNewId();
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Start")
            .WithProperties(("PracticalSupervisor", _ => new BsonArray
            {
                new BsonDocument("_id", duplicateId),
                new BsonDocument("_id", duplicateId)
            }))
            .Build();
        var (controller, _) = Build("Student", instance: instance);

        var result = await controller.RemoveRelatedUser(
            instance.Id, "PracticalSupervisor", duplicateId.ToString(), _ct);

        Assert.IsType<NoContentResult>(result);
        Assert.Empty(instance.GetProperty("PracticalSupervisor")!.AsBsonArray);
    }

    [Fact]
    public async Task AssignRelatedUser_AfterDuplicateRemoval_CanAssignAgain()
    {
        var duplicateId = ObjectId.GenerateNewId();
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Start")
            .WithProperties(("PracticalSupervisor", _ => new BsonArray
            {
                new BsonDocument("_id", duplicateId),
                new BsonDocument("_id", duplicateId)
            }))
            .Build();
        var (controller, _) = Build("Student", instance: instance);

        await controller.RemoveRelatedUser(
            instance.Id, "PracticalSupervisor", duplicateId.ToString(), _ct);

        var replacement = new User
        {
            Id = ObjectId.GenerateNewId().ToString(),
            UserName = "replacement",
            DisplayName = "Replacement",
            Email = "replacement@example.com"
        };
        _userServiceMock.Setup(service => service.GetUser(replacement.UserName, _ct)).ReturnsAsync(replacement);
        var input = new AssignRelatedUserRequest(JsonSerializer.SerializeToElement(new
        {
            replacement.UserName,
            replacement.DisplayName,
            replacement.Email
        }));

        var result = await controller.AssignRelatedUser(instance.Id, "PracticalSupervisor", input, _ct);

        Assert.IsType<NoContentResult>(result);
        Assert.Equal(replacement.Id,
            Assert.Single(instance.GetProperty("PracticalSupervisor")!.AsBsonArray).AsBsonDocument["_id"].ToString());
    }

    [Fact]
    public async Task RemoveRelatedUser_ArrayRole_LastUser_LeavesEmptyArray()
    {
        var userId = ObjectId.GenerateNewId();
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Start")
            .WithProperties(("PracticalSupervisor", _ => new BsonArray
            {
                new BsonDocument("_id", userId)
            }))
            .Build();
        var (controller, _) = Build("Student", instance: instance);

        var result = await controller.RemoveRelatedUser(
            instance.Id, "PracticalSupervisor", userId.ToString(), _ct);

        Assert.IsType<NoContentResult>(result);
        Assert.Empty(instance.GetProperty("PracticalSupervisor")!.AsBsonArray);
    }

    [Fact]
    public async Task AssignRelatedUser_AfterRemovingLastArrayUser_Succeeds()
    {
        var userId = ObjectId.GenerateNewId();
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Start")
            .WithProperties(("PracticalSupervisor", _ => new BsonArray
            {
                new BsonDocument("_id", userId)
            }))
            .Build();
        var (controller, _) = Build("Student", instance: instance);

        await controller.RemoveRelatedUser(
            instance.Id, "PracticalSupervisor", userId.ToString(), _ct);

        var replacement = new User
        {
            Id = ObjectId.GenerateNewId().ToString(),
            UserName = "replacement",
            DisplayName = "Replacement",
            Email = "replacement@example.com"
        };
        _userServiceMock.Setup(service => service.GetUser(replacement.UserName, _ct)).ReturnsAsync(replacement);
        var input = new AssignRelatedUserRequest(JsonSerializer.SerializeToElement(new
        {
            replacement.UserName,
            replacement.DisplayName,
            replacement.Email
        }));

        var result = await controller.AssignRelatedUser(instance.Id, "PracticalSupervisor", input, _ct);

        Assert.IsType<NoContentResult>(result);
        Assert.Equal(replacement.Id,
            Assert.Single(instance.GetProperty("PracticalSupervisor")!.AsBsonArray).AsBsonDocument["_id"].ToString());
    }
}