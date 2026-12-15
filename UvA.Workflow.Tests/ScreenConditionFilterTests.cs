using MongoDB.Bson;
using Moq;
using UvA.Workflow.Api.Screens;
using UvA.Workflow.Assessments;
using UvA.Workflow.Journaling;
using UvA.Workflow.Notifications;
using UvA.Workflow.Tests.Helpers;
using UvA.Workflow.Users;
using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Tests;

public class ScreenConditionFilterTests
{
    private readonly ModelService _modelService;
    private readonly Mock<IWorkflowInstanceRepository> _repository = new();
    private readonly ScreenDataService _screenDataService;

    public ScreenConditionFilterTests()
    {
        _modelService = new ModelService(new ModelParser(new FileSystemProvider(ResolveSecurityConfigPath())));

        var userService = new Mock<IUserService>();
        userService.Setup(m => m.GetCurrentUser(It.IsAny<CancellationToken>()))
            .ReturnsAsync(UnitTestsHelpers.AdminUser);
        userService.Setup(m => m.GetRealUser(It.IsAny<CancellationToken>()))
            .ReturnsAsync(UnitTestsHelpers.AdminUser);
        userService.Setup(m => m.GetRolesOfCurrentUser(It.IsAny<CancellationToken>()))
            .ReturnsAsync(["SystemAdmin"]);

        var stateResolver = UnitTestsHelpers.CreateStateResolver(_modelService, _repository.Object);
        var rightsService = new RightsService(_modelService, userService.Object, _repository.Object, stateResolver);
        var workflowInstanceService = new WorkflowInstanceService(
            _modelService,
            _repository.Object,
            Mock.Of<IInstanceJournalService>(),
            Mock.Of<UvA.Workflow.Events.IInstanceEventRepository>(),
            userService.Object,
            Mock.Of<IUserRepository>());
        var instanceService = new InstanceService(
            _repository.Object,
            _modelService,
            userService.Object,
            rightsService,
            UnitTestsHelpers.CreateMailBuilder(Mock.Of<IMailLayoutResolver>()),
            new WorkflowContextEnricher(_repository.Object, _modelService,
                new AssessmentService(_modelService, workflowInstanceService, _repository.Object)),
            stateResolver,
            UnitTestsHelpers.CreateMessageThreadCountEnricher());

        _screenDataService = new ScreenDataService(
            _modelService,
            instanceService,
            _repository.Object,
            new InstanceAuthorizationFilterService(
                rightsService, _modelService, userService.Object, _repository.Object),
            rightsService);

        _repository.Setup(r => r.GetAllById(
                It.IsAny<string[]>(),
                It.IsAny<Dictionary<string, string>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
    }

    [Fact]
    public async Task VendorsScreen_ListsOnlyVendorServiceRows()
    {
        var vendorId = ObjectId.GenerateNewId().ToString();
        var cloudId = ObjectId.GenerateNewId().ToString();
        MockApplicationRows(Row(vendorId, "VendorService"), Row(cloudId, "Cloud"));

        var screen = await _screenDataService.GetScreenData("Vendors", "Application", CancellationToken.None);

        var row = Assert.Single(screen.Rows);
        Assert.Equal(vendorId, row.Id);
    }

    [Fact]
    public async Task ApplicationsScreen_ExcludesVendorServiceRows()
    {
        var vendorId = ObjectId.GenerateNewId().ToString();
        var cloudId = ObjectId.GenerateNewId().ToString();
        MockApplicationRows(Row(vendorId, "VendorService"), Row(cloudId, "Cloud"));

        var screen = await _screenDataService.GetScreenData("Applications", "Application", CancellationToken.None);

        var row = Assert.Single(screen.Rows);
        Assert.Equal(cloudId, row.Id);
    }

    static string ResolveSecurityConfigPath()
    {
        var fixturePath = Path.Combine(UnitTestsHelpers.FixturesPath, "ScreenConditionFilters");
        if (Directory.Exists(fixturePath))
            return fixturePath;

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            foreach (var relative in new[]
                     {
                         "security-config",
                         Path.Combine("security-workflow-app", "security-config"),
                     })
            {
                var candidate = Path.GetFullPath(Path.Combine(dir.FullName, relative));
                if (Directory.Exists(candidate))
                    return candidate;
            }
        }

        throw new DirectoryNotFoundException("security-config not found for ScreenConditionFilterTests.");
    }

    void MockApplicationRows(params Dictionary<string, BsonValue>[] rows)
        => _repository.Setup(r => r.GetAllByType(
                "Application",
                It.IsAny<Dictionary<string, string>>(),
                It.IsAny<BsonDocument?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(rows.ToList());

    static Dictionary<string, BsonValue> Row(string id, string type)
        => new()
        {
            ["_id"] = new BsonObjectId(ObjectId.Parse(id)),
            ["Type"] = type,
            ["CurrentStep"] = "Spine",
        };
}