using MongoDB.Bson;
using Moq;
using UvA.Workflow.Infrastructure;
using UvA.Workflow.Users;
using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Tests.Users;

public class FunctionAssignmentPolicyTests
{
    [Fact]
    public async Task Validate_AllowsDraftWithoutStatus()
    {
        var policy = CreatePolicy(out _, out _);
        var instance = Assignment("ISO", status: "", orgUnit: "dept-1");

        await policy.ValidateAsync(instance, requireCompleteScope: false, CancellationToken.None);
    }

    [Fact]
    public async Task PrepareStandingStep_SetsActive_WhenScopeCompleteAndStatusMissing()
    {
        var policy = CreatePolicy(out var store, out _);
        store.Setup(s => s.SetAssignmentProperty(
                It.IsAny<WorkflowInstance>(),
                FunctionAssignmentNames.Status,
                FunctionAssignmentNames.Active,
                It.IsAny<CancellationToken>()))
            .Callback<WorkflowInstance, string, string, CancellationToken>((inst, _, value, _) =>
                inst.Properties[FunctionAssignmentNames.Status] = value)
            .Returns(Task.CompletedTask);

        var instance = Assignment(FunctionAssignmentNames.IM, status: "", orgUnit: "fnwi", institution: "uva");

        await policy.PrepareStandingStepAsync(instance, CancellationToken.None);

        store.Verify(s => s.SetAssignmentProperty(
            instance,
            FunctionAssignmentNames.Status,
            FunctionAssignmentNames.Active,
            It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(FunctionAssignmentNames.Active,
            instance.Properties[FunctionAssignmentNames.Status].AsString);
    }

    [Fact]
    public async Task PrepareStandingStep_SkipsActive_WhenDuplicateActiveGrantExists()
    {
        var policy = CreatePolicy(out var store, out _);
        store.Setup(s => s.GetForPerson("alice", It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new FunctionAssignmentRecord("fa-existing", "alice", "id", null, "ISO", "uva", "dept-1",
                    FunctionAssignmentNames.Active)
            ]);

        var instance = Assignment("ISO", status: "", orgUnit: "dept-1", institution: "uva", id: "fa-new");

        await policy.PrepareStandingStepAsync(instance, CancellationToken.None);

        store.Verify(s => s.SetAssignmentProperty(
            It.IsAny<WorkflowInstance>(),
            FunctionAssignmentNames.Status,
            FunctionAssignmentNames.Active,
            It.IsAny<CancellationToken>()), Times.Never);
        Assert.False(instance.Properties.ContainsKey(FunctionAssignmentNames.Status));
    }

    [Fact]
    public async Task Validate_AllowsIncrementalFill_WhenFunctionSetAndScopeIncomplete()
    {
        var policy = CreatePolicy(out _, out _);
        var instance = Assignment("ISO", FunctionAssignmentNames.Active, orgUnit: null);

        await policy.ValidateAsync(instance, requireCompleteScope: false, CancellationToken.None);
    }

    [Fact]
    public async Task Validate_AllowsIncrementalFill_WhenDuplicateGrantExists()
    {
        var policy = CreatePolicy(out var store, out _);
        store.Setup(s => s.GetForPerson("alice", It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new FunctionAssignmentRecord("fa-existing", "alice", "id", null, "ISO",
                    null, "dept-1", FunctionAssignmentNames.Active)
            ]);
        var instance = Assignment("ISO", FunctionAssignmentNames.Active, orgUnit: "dept-1", id: "fa-new");

        await policy.ValidateAsync(instance, requireCompleteScope: false, CancellationToken.None);
    }

    [Fact]
    public async Task Validate_ImCannotAssign()
    {
        var policy = CreatePolicy(out _, out _, imUser: true);
        var instance = Assignment("ISO", FunctionAssignmentNames.Active, orgUnit: "dept-1");

        await Assert.ThrowsAsync<ForbiddenWorkflowActionException>(() =>
            policy.ValidateAsync(instance, requireCompleteScope: true, CancellationToken.None));
    }

    [Fact]
    public async Task Validate_AllowsSystemAdminIsoWithInstitutionOnly()
    {
        var policy = CreatePolicy(out _, out _);
        var instance = Assignment("ISO", FunctionAssignmentNames.Active, institution: "uva-id");

        await policy.ValidateAsync(instance, requireCompleteScope: true, CancellationToken.None);
    }

    [Fact]
    public async Task Validate_BlocksImAssignmentWithoutOrgUnit()
    {
        var policy = CreatePolicy(out _, out _);
        var instance = Assignment(FunctionAssignmentNames.IM, FunctionAssignmentNames.Active, institution: "uva-id");

        var ex = await Assert.ThrowsAsync<InvalidWorkflowStateException>(() =>
            policy.ValidateAsync(instance, requireCompleteScope: true, CancellationToken.None));
        Assert.Equal("OrgUnitRequired", ex.Code);
    }

    [Fact]
    public async Task Validate_AllowsSystemAdminWithoutScope()
    {
        var policy = CreatePolicy(out _, out _);
        var instance = Assignment(FunctionAssignmentNames.SystemAdmin, FunctionAssignmentNames.Active);

        await policy.ValidateAsync(instance, requireCompleteScope: true, CancellationToken.None);
    }

    [Fact]
    public async Task Validate_BlocksRevokingLastSystemAdmin()
    {
        var policy = CreatePolicy(out var store, out _);
        var instance = Assignment(FunctionAssignmentNames.SystemAdmin, FunctionAssignmentNames.Revoked, id: "fa-1");
        store.Setup(s => s.GetAll(It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new FunctionAssignmentRecord("fa-1", "alice", "id", null, FunctionAssignmentNames.SystemAdmin,
                    null, null, FunctionAssignmentNames.Active)
            ]);

        var ex = await Assert.ThrowsAsync<InvalidWorkflowStateException>(() =>
            policy.ValidateAsync(instance, requireCompleteScope: true, CancellationToken.None));
        Assert.Equal("LastSystemAdmin", ex.Code);
    }

    [Fact]
    public async Task Validate_BlocksActiveDuplicateGrant()
    {
        var policy = CreatePolicy(out var store, out _);
        store.Setup(s => s.GetForPerson("alice", It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new FunctionAssignmentRecord("fa-existing", "alice", "id", null, "ISO",
                    null, "dept-1", FunctionAssignmentNames.Active)
            ]);
        var instance = Assignment("ISO", FunctionAssignmentNames.Active, orgUnit: "dept-1", id: "fa-new");

        var ex = await Assert.ThrowsAsync<InvalidWorkflowStateException>(() =>
            policy.ValidateAsync(instance, requireCompleteScope: true, CancellationToken.None));
        Assert.Equal("DuplicateAssignment", ex.Code);
    }

    [Fact]
    public async Task Validate_BlocksNewRowWhenRevokedGrantExists()
    {
        var policy = CreatePolicy(out var store, out _);
        store.Setup(s => s.GetForPerson("alice", It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new FunctionAssignmentRecord("fa-existing", "alice", "id", null, "ISO",
                    null, "dept-1", FunctionAssignmentNames.Revoked)
            ]);
        var instance = Assignment("ISO", FunctionAssignmentNames.Active, orgUnit: "dept-1", id: "fa-new");

        var ex = await Assert.ThrowsAsync<InvalidWorkflowStateException>(() =>
            policy.ValidateAsync(instance, requireCompleteScope: true, CancellationToken.None));
        Assert.Equal("DuplicateAssignmentReactivate", ex.Code);
    }

    [Fact]
    public async Task Validate_AllowsReactivateOfSameRow()
    {
        var policy = CreatePolicy(out var store, out _);
        store.Setup(s => s.GetForPerson("alice", It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new FunctionAssignmentRecord("fa-1", "alice", "id", null, "ISO",
                    null, "dept-1", FunctionAssignmentNames.Revoked)
            ]);
        var instance = Assignment("ISO", FunctionAssignmentNames.Active, orgUnit: "dept-1");

        await policy.ValidateAsync(instance, requireCompleteScope: true, CancellationToken.None);
    }

    [Fact]
    public async Task Validate_AllowsSameFunctionInDifferentOrgUnit()
    {
        var policy = CreatePolicy(out var store, out _);
        store.Setup(s => s.GetForPerson("alice", It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new FunctionAssignmentRecord("fa-existing", "alice", "id", null, "ISO",
                    null, "dept-1", FunctionAssignmentNames.Active)
            ]);
        var instance = Assignment("ISO", FunctionAssignmentNames.Active, orgUnit: "dept-2");

        await policy.ValidateAsync(instance, requireCompleteScope: true, CancellationToken.None);
    }

    [Fact]
    public async Task Validate_AllowsSameIsoOnCrossingUnit_ForDifferentInstitutions()
    {
        var policy = CreatePolicy(out var store, out _);
        store.Setup(s => s.GetForPerson("alice", It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new FunctionAssignmentRecord("fa-existing", "alice", "id", null, "ISO",
                    "uva-id", "icts", FunctionAssignmentNames.Active)
            ]);
        var instance = Assignment("ISO", FunctionAssignmentNames.Active, orgUnit: "icts", institution: "hva-id",
            id: "fa-new");

        await policy.ValidateAsync(instance, requireCompleteScope: true, CancellationToken.None);
    }

    [Fact]
    public async Task Validate_AllowsOneDpoPerInstitution_OnTheSamePerson()
    {
        var policy = CreatePolicy(out var store, out _);
        store.Setup(s => s.GetForPerson("alice", It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new FunctionAssignmentRecord("fa-existing", "alice", "id", null, "DPO",
                    "uva-id", null, FunctionAssignmentNames.Active)
            ]);
        var instance = Assignment("DPO", FunctionAssignmentNames.Active, institution: "hva-id", id: "fa-new");

        await policy.ValidateAsync(instance, requireCompleteScope: true, CancellationToken.None);
    }

    [Fact]
    public async Task AfterSave_CopiesInstitutionFromOrgUnit_ForIso()
    {
        var policy = CreatePolicy(out var store, out _);
        store.Setup(s => s.FindInstitutionInstanceIdForOrgUnit("dept-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync("uva-id");
        store.Setup(s => s.SetAssignmentProperty(It.IsAny<WorkflowInstance>(), FunctionAssignmentNames.Institution,
                "uva-id", It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask)
            .Callback<WorkflowInstance, string, string, CancellationToken>((instance, property, value, _) =>
                instance.SetProperty(value, property));

        var instance = Assignment("ISO", FunctionAssignmentNames.Active, orgUnit: "dept-1");
        await policy.AfterSaveAsync(instance, null, CancellationToken.None);

        store.Verify(
            s => s.SetAssignmentProperty(instance, FunctionAssignmentNames.Institution, "uva-id",
                It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal("uva-id", instance.GetProperty(FunctionAssignmentNames.Institution)?.AsString);
    }

    [Fact]
    public async Task AfterSave_DoesNotCopyInstitution_ForCiso()
    {
        var policy = CreatePolicy(out var store, out _);
        store.Setup(s => s.FindInstitutionInstanceIdForOrgUnit("dept-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync("uva-id");

        var instance = Assignment("CISO", FunctionAssignmentNames.Active, orgUnit: "dept-1");
        await policy.AfterSaveAsync(instance, null, CancellationToken.None);

        store.Verify(
            s => s.SetAssignmentProperty(It.IsAny<WorkflowInstance>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()), Times.Never);
        store.Verify(s => s.FindInstitutionInstanceIdForOrgUnit(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task AfterSave_SkipsCopy_WhenInstitutionAlreadyMatches()
    {
        var policy = CreatePolicy(out var store, out _);
        store.Setup(s => s.FindInstitutionInstanceIdForOrgUnit("dept-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync("uva-id");

        var instance = Assignment("ISO", FunctionAssignmentNames.Active, orgUnit: "dept-1", institution: "uva-id");
        await policy.AfterSaveAsync(instance, null, CancellationToken.None);

        store.Verify(
            s => s.SetAssignmentProperty(It.IsAny<WorkflowInstance>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AfterSave_DoesNotCopyInstitution_WhenOrgUnitHasNoParent()
    {
        var policy = CreatePolicy(out var store, out _);
        store.Setup(s => s.FindInstitutionInstanceIdForOrgUnit("ac-id", It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        var instance = Assignment("ISO", FunctionAssignmentNames.Active, orgUnit: "ac-id", institution: "uva-id");
        await policy.AfterSaveAsync(instance, null, CancellationToken.None);

        store.Verify(
            s => s.SetAssignmentProperty(It.IsAny<WorkflowInstance>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()), Times.Never);
        Assert.Equal("uva-id", instance.GetProperty(FunctionAssignmentNames.Institution)?.AsString);
    }

    private static FunctionAssignmentPolicy CreatePolicy(out Mock<IFunctionAssignmentStore> store,
        out Mock<IUserService> users, bool imUser = false)
    {
        store = new Mock<IFunctionAssignmentStore>();
        users = new Mock<IUserService>();
        var current = new User
        {
            Id = ObjectId.GenerateNewId().ToString(),
            UserName = imUser ? "im-user" : "admin",
            DisplayName = imUser ? "IM" : "Admin",
            Email = "admin@uva.nl"
        };
        users.Setup(s => s.GetCurrentUser(It.IsAny<CancellationToken>())).ReturnsAsync(current);
        users.Setup(s => s.GetRoles(current, It.IsAny<CancellationToken>()))
            .ReturnsAsync(imUser ? [FunctionAssignmentNames.IM] : [FunctionAssignmentNames.SystemAdmin]);
        store.Setup(s => s.GetAll(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        store.Setup(s => s.GetForPerson(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        return new FunctionAssignmentPolicy(store.Object, users.Object);
    }

    private static WorkflowInstance Assignment(string function, string status, string? orgUnit = null,
        string? institution = null, string id = "fa-1")
    {
        var person = InstanceUser.FromUser(new User
        {
            Id = ObjectId.GenerateNewId().ToString(),
            UserName = "alice",
            DisplayName = "Alice",
            Email = "alice@uva.nl"
        });
        var properties = new Dictionary<string, BsonValue>
        {
            [FunctionAssignmentNames.Person] = person.ToBsonDocument(),
            [FunctionAssignmentNames.Function] = function,
            [FunctionAssignmentNames.Status] = status
        };
        if (orgUnit != null)
            properties[FunctionAssignmentNames.OrgUnit] = orgUnit;
        if (institution != null)
            properties[FunctionAssignmentNames.Institution] = institution;

        return new WorkflowInstance
        {
            Id = id,
            WorkflowDefinition = FunctionAssignmentNames.WorkflowDefinition,
            Properties = properties
        };
    }
}