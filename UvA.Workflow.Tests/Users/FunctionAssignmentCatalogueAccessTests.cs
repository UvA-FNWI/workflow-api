using Moq;
using UvA.Workflow.Users;
using UvA.Workflow.Tests.Helpers;

namespace UvA.Workflow.Tests.Users;

public class FunctionAssignmentCatalogueAccessTests
{
    private readonly ModelService _model = new(UnitTestsHelpers.CreateModelParser());
    private readonly Mock<IUserService> _users = new();
    private readonly Mock<IFunctionAssignmentStore> _store = new();

    public FunctionAssignmentCatalogueAccessTests()
    {
        _users.Setup(s => s.GetCurrentUser(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new User { Id = UnitTestsHelpers.AdminUser.Id, UserName = "alice" });
    }

    [Fact]
    public async Task GetRegisterViewAllRoleNames_IncludesIsoAndPo()
    {
        _store.Setup(s => s.GetForPerson("alice", It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new FunctionAssignmentRecord(
                    "fa-1",
                    "alice",
                    UnitTestsHelpers.AdminUser.Id,
                    null,
                    "ISO",
                    "inst",
                    null,
                    FunctionAssignmentNames.Active),
                new FunctionAssignmentRecord(
                    "fa-2",
                    "alice",
                    UnitTestsHelpers.AdminUser.Id,
                    null,
                    "PO",
                    "inst",
                    "fnwi",
                    FunctionAssignmentNames.Active)
            ]);

        var catalogue = new FunctionAssignmentCatalogueAccess(_store.Object, _users.Object, _model);

        var names = await catalogue.GetRegisterViewAllRoleNames();
        Assert.Contains("ISO", names);
        Assert.Contains("PO", names);
    }

    [Fact]
    public async Task HasRegisterNavigation_IsFalse_ForProjectFixture_WithoutIsoInViewGlobalAction()
    {
        _store.Setup(s => s.GetForPerson("alice", It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new FunctionAssignmentRecord(
                    "fa-3",
                    "alice",
                    UnitTestsHelpers.AdminUser.Id,
                    null,
                    "Viewer",
                    null,
                    "fnwi",
                    FunctionAssignmentNames.Active)
            ]);

        var catalogue = new FunctionAssignmentCatalogueAccess(_store.Object, _users.Object, _model);

        Assert.False(catalogue.SupportsCatalogueNavigation("Project"));
        Assert.False(await catalogue.HasRegisterNavigationForDefinition("Project"));
    }
}