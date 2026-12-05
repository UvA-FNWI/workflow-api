using MongoDB.Bson;
using Moq;
using UvA.Workflow.Tests.Helpers;
using UvA.Workflow.Users;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Tests.Users;

public class FunctionAssignmentUserDirectoryTests
{
    [Fact]
    public async Task GetRoles_ReturnsActiveGlobalFunctions_Only()
    {
        var store = new Mock<IFunctionAssignmentStore>();
        store.Setup(s => s.GetForPerson("alice", It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                Record("SystemAdmin", FunctionAssignmentNames.Active),
                Record("CISO", FunctionAssignmentNames.Active),
                Record("ISO", FunctionAssignmentNames.Active),
                Record("PO", FunctionAssignmentNames.Revoked),
                Record("CERT", FunctionAssignmentNames.Revoked)
            ]);

        var directory = new FunctionAssignmentUserDirectory(store.Object);
        var roles = (await directory.GetRoles(Person("alice"), CancellationToken.None)).ToArray();

        Assert.Equal(["CISO", "SystemAdmin"], roles.Order(StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GetRoles_IgnoresIsoAsGlobalView()
    {
        var store = new Mock<IFunctionAssignmentStore>();
        store.Setup(s => s.GetForPerson("iso", It.IsAny<CancellationToken>()))
            .ReturnsAsync([Record("ISO", FunctionAssignmentNames.Active)]);

        var directory = new FunctionAssignmentUserDirectory(store.Object);
        var roles = await directory.GetRoles(Person("iso"), CancellationToken.None);

        Assert.Empty(roles);
    }

    [Fact]
    public async Task GetRoles_IgnoresDraftWithoutStatus()
    {
        var store = new Mock<IFunctionAssignmentStore>();
        store.Setup(s => s.GetForPerson("alice", It.IsAny<CancellationToken>()))
            .ReturnsAsync([Record("CISO", "")]);

        var directory = new FunctionAssignmentUserDirectory(store.Object);
        var roles = await directory.GetRoles(Person("alice"), CancellationToken.None);

        Assert.Empty(roles);
    }

    [Fact]
    public async Task GetRoles_UsesEngineGrant_WhenCatalogueIsAbsent()
    {
        var store = new Mock<IFunctionAssignmentStore>();
        var grants = new MemorySystemAdminGrantStore();
        await grants.Add("alice", null);
        var model = new ModelService(UnitTestsHelpers.CreateModelParser());

        var directory = new FunctionAssignmentUserDirectory(store.Object, model, grants);
        var roles = (await directory.GetRoles(Person("alice"), CancellationToken.None)).ToArray();

        Assert.Equal([FunctionAssignmentNames.SystemAdmin], roles);
        store.Verify(s => s.GetForPerson(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetRoles_Empty_WhenCatalogueIsAbsentAndNoGrant()
    {
        var store = new Mock<IFunctionAssignmentStore>();
        var model = new ModelService(UnitTestsHelpers.CreateModelParser());

        var directory = new FunctionAssignmentUserDirectory(store.Object, model, new MemorySystemAdminGrantStore());
        var roles = await directory.GetRoles(Person("alice"), CancellationToken.None);

        Assert.Empty(roles);
    }

    private static User Person(string userName) => new()
    {
        Id = ObjectId.GenerateNewId().ToString(),
        UserName = userName,
        DisplayName = userName,
        Email = $"{userName}@uva.nl"
    };

    private static FunctionAssignmentRecord Record(string function, string status) =>
        new("fa", "alice", "id", null, function, null, null, status);
}