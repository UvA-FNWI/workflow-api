using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using UvA.Workflow.Events;
using UvA.Workflow.Infrastructure;
using UvA.Workflow.Journaling;
using UvA.Workflow.Tests.Helpers;
using UvA.Workflow.Users;
using UvA.Workflow.WorkflowInstances;

namespace UvA.Workflow.Tests.WorkflowInstances;

public class WorkflowInstanceServiceTests
{
    private readonly Mock<IWorkflowInstanceRepository> _repository = new();
    private readonly Mock<IUserRepository> _userRepository = new();
    private readonly Mock<IInstanceJournalService> _journal = new();
    private readonly WorkflowInstanceService _service;
    private readonly ModelService _modelService;
    private readonly CancellationToken _ct = CancellationToken.None;

    public WorkflowInstanceServiceTests()
    {
        var userService = new Mock<IUserService>();
        var user = new User
        {
            Id = ObjectId.GenerateNewId().ToString(),
            UserName = "testuser",
            DisplayName = "Test User",
            Email = "test@example.com"
        };
        userService.Setup(service => service.GetCurrentUser(_ct)).ReturnsAsync(user);
        userService.Setup(service => service.GetRealUser(_ct)).ReturnsAsync(user);

        _repository.Setup(repository => repository.UpdateFields(
                It.IsAny<string>(), It.IsAny<UpdateDefinition<WorkflowInstance>>(), _ct))
            .Returns(Task.CompletedTask);

        _journal.Setup(journal => journal.LogPropertyChange(
                It.IsAny<string>(), It.IsAny<PropertyChangeEntry>(), _ct))
            .ReturnsAsync(false);
        _modelService = new ModelService(UnitTestsHelpers.CreateModelParser());
        _service = new WorkflowInstanceService(_modelService, _repository.Object, _journal.Object,
            Mock.Of<IInstanceEventRepository>(),
            userService.Object, _userRepository.Object);
    }

    [Fact]
    public async Task CreateRelated_SetsReferenceToParentWorkflow()
    {
        var model = DerivedPropertyTests.Parse("""
                                               name: ParentHost
                                               properties:
                                                 - name: Children
                                                   type: '[ChildWf]'
                                               """, new Dictionary<string, string>
        {
            ["ChildWf/Entity.yaml"] = """
                                      name: ChildWf
                                      properties:
                                        - name: Subject
                                          type: ParentHost!
                                      """
        });
        var actor = new User { UserName = "tester" };
        var userService = new Mock<IUserService>();
        userService.Setup(s => s.GetCurrentUser(_ct)).ReturnsAsync(actor);
        userService.Setup(s => s.GetRealUser(_ct)).ReturnsAsync(actor);
        var service = new WorkflowInstanceService(model, _repository.Object, _journal.Object,
            Mock.Of<IInstanceEventRepository>(), userService.Object, _userRepository.Object);
        var parent = new WorkflowInstance
        {
            Id = ObjectId.GenerateNewId().ToString(),
            WorkflowDefinition = "ParentHost",
            Properties = [],
            Events = []
        };
        WorkflowInstance? created = null;
        _repository.Setup(r => r.Create(It.IsAny<WorkflowInstance>(), _ct))
            .Callback<WorkflowInstance, CancellationToken>((instance, _) =>
            {
                instance.Id ??= ObjectId.GenerateNewId().ToString();
                created = instance;
            })
            .Returns(Task.CompletedTask);
        var createAction = new InstanceService.AllowedAction(
            new WorkflowModel.Action { Type = RoleAction.CreateRelatedInstance, Property = "Children" },
            WorkflowDefinition: model.WorkflowDefinitions["ChildWf"]);

        await service.CreateRelated(parent, createAction, actor, _ct);

        Assert.NotNull(created);
        Assert.Equal(parent.Id, created!.Properties["Subject"].AsString);
        Assert.Equal(parent.Id, created.ParentId);
    }

    [Fact]
    public async Task CreateRelated_CopiesUserProperty_WhenChildSharesParentWorkflowDefinition()
    {
        var person = InstanceUser.FromUser(new User
        {
            Id = ObjectId.GenerateNewId().ToString(),
            UserName = "person1",
            DisplayName = "Person One",
            Email = "person1@example.com"
        }).ToBsonDocument();
        var model = DerivedPropertyTests.Parse("""
                                               name: AssignmentHost
                                               properties:
                                                 - name: Person
                                                   type: User!
                                                 - name: More
                                                   type: '[AssignmentHost]'
                                               """);
        var actor = new User { UserName = "tester" };
        var userService = new Mock<IUserService>();
        userService.Setup(s => s.GetCurrentUser(_ct)).ReturnsAsync(actor);
        userService.Setup(s => s.GetRealUser(_ct)).ReturnsAsync(actor);
        var service = new WorkflowInstanceService(model, _repository.Object, _journal.Object,
            Mock.Of<IInstanceEventRepository>(), userService.Object, _userRepository.Object);
        var parent = new WorkflowInstance
        {
            Id = ObjectId.GenerateNewId().ToString(),
            WorkflowDefinition = "AssignmentHost",
            Properties = new Dictionary<string, BsonValue> { ["Person"] = person },
            Events = []
        };
        WorkflowInstance? created = null;
        _repository.Setup(r => r.Create(It.IsAny<WorkflowInstance>(), _ct))
            .Callback<WorkflowInstance, CancellationToken>((instance, _) =>
            {
                instance.Id ??= ObjectId.GenerateNewId().ToString();
                created = instance;
            })
            .Returns(Task.CompletedTask);
        var createAction = new InstanceService.AllowedAction(
            new WorkflowModel.Action { Type = RoleAction.CreateRelatedInstance, Property = "More" },
            WorkflowDefinition: model.WorkflowDefinitions["AssignmentHost"]);

        await service.CreateRelated(parent, createAction, actor, _ct);

        Assert.NotNull(created);
        Assert.Equal("person1", created!.Properties["Person"].AsBsonDocument["UserName"].AsString);
    }

    [Fact]
    public async Task Create_RejectsExplicitComputedProperty()
    {
        _modelService.WorkflowDefinitions["Project"].Properties.Single(property => property.Name == "Title")
            .Expression = "=Computed";
        var exception = await Assert.ThrowsAsync<InvalidWorkflowStateException>(() =>
            _service.Create("Project", null, _ct,
                initialProperties: new Dictionary<string, BsonValue> { ["Title"] = "Injected" }));
        Assert.Equal("ComputedPropertyReadOnly", exception.Code);
        _repository.Verify(repository => repository.Create(It.IsAny<WorkflowInstance>(), _ct), Times.Never);
    }

    [Fact]
    public async Task Create_AppliesDefaultToMissingProperty()
    {
        _modelService.WorkflowDefinitions["Project"].Properties
            .Single(property => property.Name == "Title").Default = "=Shared title";

        var created = await _service.Create("Project", new User(), _ct);

        Assert.Equal("Shared title", created.Properties["Title"].AsString);
    }

    [Fact]
    public async Task Create_DoesNotReplaceExplicitNullWithDefault()
    {
        _modelService.WorkflowDefinitions["Project"].Properties
            .Single(property => property.Name == "Title").Default = "=Shared title";

        var created = await _service.Create("Project", new User(), _ct,
            initialProperties: new Dictionary<string, BsonValue> { ["Title"] = BsonNull.Value });

        Assert.True(created.Properties["Title"].IsBsonNull);
    }

    [Fact]
    public async Task Create_AppliesDefaultBeforeComputingRequiredDependentProperty()
    {
        var model = DerivedPropertyTests.Parse("""
                                               name: Project
                                               properties:
                                                 - name: Display
                                                   type: String!
                                                   expression: Title
                                                 - name: Title
                                                   type: String
                                                   default: =Untitled
                                               """);
        var service = new WorkflowInstanceService(model, _repository.Object, _journal.Object,
            Mock.Of<IInstanceEventRepository>(), Mock.Of<IUserService>(), _userRepository.Object);

        var created = await service.Create("Project", null, _ct);

        Assert.Equal("Untitled", created.Properties["Title"].AsString);
        Assert.Equal("Untitled", model.CreateContext(created).Get("Display"));
        Assert.False(created.Properties.ContainsKey("Display"));
    }

    [Fact]
    public async Task Create_AppliesDefaultFromReferencedProperty()
    {
        var contextDefinition = _modelService.WorkflowDefinitions["Context"];
        contextDefinition.Properties.Add(new DatePropertyDefinition
        {
            Name = "EndDate",
            Type = "Date",
            ParentType = contextDefinition
        });
        _modelService.WorkflowDefinitions["Project"].Properties
            .Single(property => property.Name == "EndDate").Default = "Course.EndDate";
        var courseId = ObjectId.GenerateNewId().ToString();
        var endDate = new DateTime(2027, 1, 31);
        _repository.Setup(repository => repository.GetById(courseId, _ct)).ReturnsAsync(new WorkflowInstance
        {
            Id = courseId,
            WorkflowDefinition = "Course",
            Properties = new Dictionary<string, BsonValue> { ["EndDate"] = endDate },
            Events = []
        });

        var created = await _service.Create("Project", new User(), _ct,
            initialProperties: new Dictionary<string, BsonValue> { ["Course"] = courseId });

        Assert.Equal(endDate, created.Properties["EndDate"].ToLocalTime());
    }

    [Theory]
    [InlineData("TargetName")]
    [InlineData("DisplayName")]
    public async Task Create_AppliesDefaultFromReferenceBackedComputedProperty(string expression)
    {
        var model = DerivedPropertyTests.Parse($"""
                                                name: Project
                                                properties:
                                                  - name: Target
                                                    type: Target
                                                  - name: TargetName
                                                    type: String!
                                                    expression: Target.Name
                                                  - name: DisplayName
                                                    type: String!
                                                    expression: TargetName
                                                  - name: Label
                                                    type: String
                                                    default: {expression}
                                                """, new()
        {
            ["Target/Entity.yaml"] = "name: Target\nproperties:\n  - name: Name\n    type: String"
        });
        var targetId = ObjectId.GenerateNewId().ToString();
        _repository.Setup(repository => repository.GetById(targetId, _ct)).ReturnsAsync(new WorkflowInstance
        {
            Id = targetId, WorkflowDefinition = "Target", Properties = new() { ["Name"] = "Example" }, Events = []
        });
        var service = new WorkflowInstanceService(model, _repository.Object, _journal.Object,
            Mock.Of<IInstanceEventRepository>(), Mock.Of<IUserService>(), _userRepository.Object);

        var created = await service.Create("Project", null, _ct,
            initialProperties: new() { ["Target"] = targetId });

        Assert.Equal("Example", created.Properties["Label"].AsString);
        Assert.False(created.Properties.ContainsKey("TargetName"));
        Assert.False(created.Properties.ContainsKey("DisplayName"));
        _repository.Verify(repository => repository.Create(created, _ct), Times.Once);
    }

    [Fact]
    public async Task Create_ResolvesUserDefaultByEmail()
    {
        _modelService.WorkflowDefinitions["Project"].Properties
            .Single(property => property.Name == "Supervisor").Default = "=supervisor@example.org";
        var user = new User
        {
            Id = ObjectId.GenerateNewId().ToString(),
            UserName = "supervisor",
            DisplayName = "Supervisor",
            Email = "supervisor@example.org"
        };
        _userRepository.Setup(repository => repository.GetByEmail("supervisor@example.org", _ct))
            .ReturnsAsync(user);

        var created = await _service.Create("Project", new User(), _ct);

        var stored = BsonSerializer.Deserialize<InstanceUser>(created.Properties["Supervisor"].AsBsonDocument);
        Assert.Equal(user.Id, stored.Id);
    }

    [Fact]
    public async Task Create_DoesNotPersistWhenUserDefaultCannotBeResolved()
    {
        _modelService.WorkflowDefinitions["Project"].Properties
            .Single(property => property.Name == "Supervisor").Default = "=missing@example.org";

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.Create("Project", new User(), _ct));

        _repository.Verify(repository => repository.Create(It.IsAny<WorkflowInstance>(), _ct), Times.Never);
    }

    [Fact]
    public async Task GetAsOfVersion_RevertsNestedValueThatWasUnset()
    {
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project-PP", currentStep: "AssessmentSupervisor")
            .WithProperties(("AssessmentSupervisor", _ => new BsonDocument("ProblemStatement", "8")))
            .Build();
        var change = PropertyChangeEntry.Create("AssessmentSupervisor.ProblemStatement", null, new User
        {
            Id = ObjectId.GenerateNewId().ToString(),
            UserName = "testuser"
        });
        change.Version = 2;

        _repository.Setup(repository => repository.GetById(instance.Id, _ct)).ReturnsAsync(instance);
        _journal.Setup(journal => journal.GetInstanceJournal(instance.Id, false, _ct))
            .ReturnsAsync(new InstanceJournalEntry { InstanceId = instance.Id, PropertyChanges = [change] });

        var result = await _service.GetAsOfVersion(instance.Id, 1, _ct);

        Assert.Null(result.GetProperty("AssessmentSupervisor", "ProblemStatement"));
    }

    [Fact]
    public async Task AppendPropertyValue_AppendsAndJournals()
    {
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Upload")
            .WithProperties(("PracticalSupervisor", _ => new BsonArray
            {
                new BsonDocument("_id", ObjectId.GenerateNewId())
            }))
            .Build();
        var newUser = new BsonDocument("_id", ObjectId.GenerateNewId());

        await _service.AppendPropertyValue(instance, ["PracticalSupervisor"], newUser, _ct);

        Assert.Equal(2, instance.Properties["PracticalSupervisor"].AsBsonArray.Count);
        _repository.Verify(repository => repository.UpdateFields(
            instance.Id, It.IsAny<UpdateDefinition<WorkflowInstance>>(), _ct), Times.Once);
        _journal.Verify(journal => journal.LogPropertyChange(
            instance.Id, It.Is<PropertyChangeEntry>(entry =>
                entry.Path == "PracticalSupervisor" && entry.OldValue!.AsBsonArray.Count == 1 &&
                entry.ModifiedBy == "testuser"), _ct), Times.Once);
    }

    [Fact]
    public async Task AppendPropertyValue_CreatesMissingArray()
    {
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Upload")
            .Build();
        var newUser = new BsonDocument("_id", ObjectId.GenerateNewId());

        await _service.AppendPropertyValue(instance, ["PracticalSupervisor"], newUser, _ct);

        Assert.Equal(newUser, Assert.Single(instance.Properties["PracticalSupervisor"].AsBsonArray));
    }

    [Fact]
    public async Task AppendPropertyValue_Journal_RecordsRealAdmin_WhenImpersonating()
    {
        var userService = new Mock<IUserService>();
        userService.Setup(s => s.GetCurrentUser(_ct)).ReturnsAsync(UnitTestsHelpers.ImpersonatedTarget);
        userService.Setup(s => s.GetRealUser(_ct)).ReturnsAsync(UnitTestsHelpers.AdminUser);

        var service = new WorkflowInstanceService(_modelService, _repository.Object, _journal.Object,
            Mock.Of<IInstanceEventRepository>(), userService.Object, Mock.Of<IUserRepository>());

        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Upload")
            .Build();

        PropertyChangeEntry? capturedEntry = null;
        _journal.Setup(j => j.LogPropertyChange(
                It.IsAny<string>(), It.IsAny<PropertyChangeEntry>(), It.IsAny<CancellationToken>()))
            .Callback<string, PropertyChangeEntry, CancellationToken>((_, entry, _) => capturedEntry = entry)
            .ReturnsAsync(false);

        await service.AppendPropertyValue(instance, ["PracticalSupervisor"],
            new BsonDocument("_id", ObjectId.GenerateNewId()), _ct);

        Assert.NotNull(capturedEntry);
        Assert.Equal(UnitTestsHelpers.AdminUser.UserName, capturedEntry.ModifiedBy);
        Assert.NotEqual(UnitTestsHelpers.ImpersonatedTarget.UserName, capturedEntry.ModifiedBy);
    }
}