using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using Moq;
using UvA.Workflow.Events;
using UvA.Workflow.Journaling;
using UvA.Workflow.Tests.Helpers;
using UvA.Workflow.Users;
using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Tests.Users;

public class FunctionAssignmentBootstrapServiceTests
{
    [Fact]
    public async Task Apply_InsertsSystemAdmin_WhenNoRowExists()
    {
        var (service, repository, _) = CreateService("alice");

        await service.ApplyAsync();

        repository.Verify(r => r.Create(It.Is<WorkflowInstance>(i =>
                i.WorkflowDefinition == FunctionAssignmentNames.WorkflowDefinition &&
                i.Properties[FunctionAssignmentNames.Function] == FunctionAssignmentNames.SystemAdmin &&
                i.Properties[FunctionAssignmentNames.Status] == FunctionAssignmentNames.Active),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Apply_Skips_WhenRevokedSystemAdminRowExists()
    {
        var existing = new FunctionAssignmentRecord("fa-1", "alice", "id", null,
            FunctionAssignmentNames.SystemAdmin, null, null, FunctionAssignmentNames.Revoked);
        var (service, repository, _) = CreateService("alice", existing);

        await service.ApplyAsync();

        repository.Verify(r => r.Create(It.IsAny<WorkflowInstance>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Apply_Skips_WhenAnySystemAdminExists_EvenForADifferentUid()
    {
        var existing = new FunctionAssignmentRecord("fa-1", "bob", "id", null,
            FunctionAssignmentNames.SystemAdmin, null, null, FunctionAssignmentNames.Active);
        var (service, repository, _) = CreateService("alice", existing);

        await service.ApplyAsync();

        repository.Verify(r => r.Create(It.IsAny<WorkflowInstance>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Apply_Inserts_WhenOnlyNonAdminAssignmentsExist()
    {
        var existing = new FunctionAssignmentRecord("fa-iso", "carol", "id", null,
            "ISO", "uva", "fnwi", FunctionAssignmentNames.Active);
        var (service, repository, _) = CreateService("alice", existing);

        await service.ApplyAsync();

        repository.Verify(r => r.Create(It.IsAny<WorkflowInstance>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    private static (FunctionAssignmentBootstrapService Service, Mock<IWorkflowInstanceRepository> Repository,
        Mock<IFunctionAssignmentStore> Store)
        CreateService(string bootstrapUid, params FunctionAssignmentRecord[] existing)
    {
        var modelService = new ModelService(UnitTestsHelpers.CreateModelParser());
        modelService.WorkflowDefinitions[FunctionAssignmentNames.WorkflowDefinition] = new WorkflowDefinition
        {
            Name = FunctionAssignmentNames.WorkflowDefinition,
            TitlePlural = "Function assignments",
            Properties = []
        };

        var store = new Mock<IFunctionAssignmentStore>();
        store.Setup(s => s.GetAll(It.IsAny<CancellationToken>())).ReturnsAsync(existing);

        var user = new User
        {
            Id = ObjectId.GenerateNewId().ToString(),
            UserName = bootstrapUid,
            DisplayName = bootstrapUid,
            Email = FunctionAssignmentBootstrapService.PlaceholderEmail(bootstrapUid)
        };
        var userService = new Mock<IUserService>();
        userService.Setup(s => s.GetCurrentUser(It.IsAny<CancellationToken>())).ReturnsAsync((User?)null);
        userService.Setup(s => s.AddOrUpdateUser(
                bootstrapUid, bootstrapUid, FunctionAssignmentBootstrapService.PlaceholderEmail(bootstrapUid),
                UserProviderKeys.Internal, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var repository = new Mock<IWorkflowInstanceRepository>();
        repository.Setup(r => r.Create(It.IsAny<WorkflowInstance>(), It.IsAny<CancellationToken>()))
            .Callback<WorkflowInstance, CancellationToken>((instance, _) =>
                instance.Id = ObjectId.GenerateNewId().ToString())
            .Returns(Task.CompletedTask);

        var workflowInstanceService = new WorkflowInstanceService(
            modelService,
            repository.Object,
            Mock.Of<IInstanceJournalService>(),
            Mock.Of<IInstanceEventRepository>(),
            userService.Object,
            Mock.Of<IUserRepository>());

        var stepCompletion = new Mock<IFunctionAssignmentStepCompletion>();

        var service = new FunctionAssignmentBootstrapService(
            Options.Create(new FunctionAssignmentOptions { BootstrapSystemAdminUids = bootstrapUid }),
            store.Object,
            userService.Object,
            workflowInstanceService,
            stepCompletion.Object,
            modelService,
            NullLogger<FunctionAssignmentBootstrapService>.Instance);

        return (service, repository, store);
    }

    [Fact]
    public async Task Apply_WritesEngineGrant_WhenFunctionAssignmentYamlIsAbsent()
    {
        var grants = new MemorySystemAdminGrantStore();
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["UserProvider"] = "entra-id" }).Build();
        var (service, repository, _) = CreateService("alice", grants, config, includeCatalogue: false);

        await service.ApplyAsync();

        repository.Verify(r => r.Create(It.IsAny<WorkflowInstance>(), It.IsAny<CancellationToken>()),
            Times.Never);
        Assert.True(await grants.Contains("alice"));
    }

    [Fact]
    public async Task Apply_SkipsEngineGrant_WhenDirectoryProvidesRoles()
    {
        var grants = new MemorySystemAdminGrantStore();
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["UserProvider"] = "datanose" }).Build();
        var (service, _, _) = CreateService("alice", grants, config, includeCatalogue: false);

        await service.ApplyAsync();

        Assert.False(await grants.HasAny());
    }

    private static (FunctionAssignmentBootstrapService Service, Mock<IWorkflowInstanceRepository> Repository,
        Mock<IFunctionAssignmentStore> Store)
        CreateService(string bootstrapUid, ISystemAdminGrantStore grants, IConfiguration config,
            bool includeCatalogue)
    {
        var modelService = new ModelService(UnitTestsHelpers.CreateModelParser());
        if (includeCatalogue)
        {
            modelService.WorkflowDefinitions[FunctionAssignmentNames.WorkflowDefinition] = new WorkflowDefinition
            {
                Name = FunctionAssignmentNames.WorkflowDefinition,
                TitlePlural = "Function assignments",
                Properties = []
            };
        }

        var store = new Mock<IFunctionAssignmentStore>();
        store.Setup(s => s.GetAll(It.IsAny<CancellationToken>())).ReturnsAsync([]);

        var user = new User
        {
            Id = ObjectId.GenerateNewId().ToString(),
            UserName = bootstrapUid,
            DisplayName = bootstrapUid,
            Email = FunctionAssignmentBootstrapService.PlaceholderEmail(bootstrapUid)
        };
        var userService = new Mock<IUserService>();
        userService.Setup(s => s.GetCurrentUser(It.IsAny<CancellationToken>())).ReturnsAsync((User?)null);
        userService.Setup(s => s.AddOrUpdateUser(
                bootstrapUid, bootstrapUid, FunctionAssignmentBootstrapService.PlaceholderEmail(bootstrapUid),
                UserProviderKeys.Internal, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var repository = new Mock<IWorkflowInstanceRepository>();
        var workflowInstanceService = new WorkflowInstanceService(
            modelService,
            repository.Object,
            Mock.Of<IInstanceJournalService>(),
            Mock.Of<IInstanceEventRepository>(),
            userService.Object,
            Mock.Of<IUserRepository>());

        var stepCompletion = new Mock<IFunctionAssignmentStepCompletion>();

        var service = new FunctionAssignmentBootstrapService(
            Options.Create(new FunctionAssignmentOptions { BootstrapSystemAdminUids = bootstrapUid }),
            store.Object,
            userService.Object,
            workflowInstanceService,
            stepCompletion.Object,
            modelService,
            NullLogger<FunctionAssignmentBootstrapService>.Instance,
            grants,
            config);

        return (service, repository, store);
    }
}