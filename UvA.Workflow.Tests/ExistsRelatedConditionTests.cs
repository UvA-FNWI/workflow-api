using MongoDB.Bson;
using Moq;
using UvA.Workflow.Tools;
using UvA.Workflow.Users;
using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel;
using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.Tests;

public class ExistsRelatedConditionTests
{
    [Fact]
    public void Parser_RejectsExistsOnNonReferenceProperty()
    {
        var exception = Assert.ThrowsAny<Exception>(() => ParseHost("""
                                                                    steps: [Open]
                                                                    properties:
                                                                      - name: Label
                                                                        type: String
                                                                    """, new()
        {
            ["Host/Roles/Registered.yaml"] = """
                                             name: Registered
                                             actions:
                                               - type: Edit
                                                 condition:
                                                   exists:
                                                     property: Label
                                                     where:
                                                       value:
                                                         property: Label
                                                         equal: =x
                                             """
        }));

        Assert.Contains("must be a reference property", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void IsMet_AnyChildMatchingValue_ReturnsExpected(bool childMatches, bool expected)
    {
        var model = CreateModel(singleReference: true);
        var condition = new Condition
        {
            Exists = new ExistsCondition
            {
                Property = "RelatedChild",
                Where = new Condition
                {
                    Value = new Value { Property = "Status", Equal = "=Approved" }
                }
            }
        };
        var context = model.CreateContext(new WorkflowInstance
        {
            WorkflowDefinition = "Host",
            Properties = new() { ["RelatedChild"] = "child-1" },
            Events = []
        });
        context.LoadedReferenceValues["RelatedChild"] = new Dictionary<Lookup, object?>
        {
            [ContextKeys.Id] = "child-1",
            ["Status"] = childMatches ? "Approved" : "Draft"
        };

        Assert.Equal(expected, condition.IsMet(context));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void IsMet_ListReference_AnyChildMatchingEvent(bool approved, bool expected)
    {
        var model = CreateModel(singleReference: false);
        var condition = new Condition
        {
            Exists = new ExistsCondition
            {
                Property = "RelatedChildren",
                Where = new Condition { Event = new EventCondition { Id = "Approved" } }
            }
        };
        var context = model.CreateContext(new WorkflowInstance
        {
            WorkflowDefinition = "Host",
            Properties = new() { ["RelatedChildren"] = new BsonArray { "child-1", "child-2" } },
            Events = []
        });
        context.LoadedReferenceValues["RelatedChildren"] = new[]
        {
            new Dictionary<Lookup, object?>
            {
                [ContextKeys.Id] = "child-1",
                ["ApprovedEvent"] = null,
                ["ApprovedEventActive"] = false
            },
            new Dictionary<Lookup, object?>
            {
                [ContextKeys.Id] = "child-2",
                ["ApprovedEvent"] = approved ? DateTime.UtcNow : null,
                ["ApprovedEventActive"] = approved
            }
        };

        Assert.Equal(expected, condition.IsMet(context));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("empty-array", false)]
    public void IsMet_MissingOrEmptyRelation_ReturnsFalse(object? relatedValue, bool _)
    {
        var model = CreateModel(singleReference: false);
        var condition = new Condition
        {
            Exists = new ExistsCondition
            {
                Property = "RelatedChildren",
                Where = new Condition { Event = new EventCondition { Id = "Approved" } }
            }
        };
        var instance = new WorkflowInstance
        {
            WorkflowDefinition = "Host",
            Properties = new(),
            Events = []
        };
        if (relatedValue is "empty-array")
            instance.Properties["RelatedChildren"] = new BsonArray();

        var context = model.CreateContext(instance);
        if (relatedValue is "empty-array")
            context.LoadedReferenceValues["RelatedChildren"] = Array.Empty<Dictionary<Lookup, object?>>();

        Assert.False(condition.IsMet(context));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Permissions_HideWhenRelatedMatchesWhere(bool childApproved, bool canEdit)
    {
        var (model, repository, instance) = CreatePermissionFixture();
        SetupChildRepository(repository, childApproved);
        var rights = CreateRights(model, repository);

        Assert.Equal(canEdit, await rights.Can(instance, RoleAction.Edit));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Permissions_ShowWhenNoRelatedMatchesWhere(bool childApproved, bool canCreateRelated)
    {
        var (model, repository, instance) = CreatePermissionFixture();
        SetupChildRepository(repository, childApproved);
        var rights = CreateRights(model, repository);

        Assert.Equal(canCreateRelated, await rights.Can(instance, RoleAction.CreateRelatedInstance));
    }

    private static ModelService CreateModel(bool singleReference)
    {
        return ParseHost("""
                         steps: [Open]
                         properties:
                           - name: RelatedChild
                             type: ChildRecord
                           - name: RelatedChildren
                             type: '[ChildRecord]'
                         """, new()
        {
            ["ChildRecord/Entity.yaml"] = """
                                          name: ChildRecord
                                          events:
                                            - name: Approved
                                          properties:
                                            - name: Status
                                              type: String
                                          """,
            ["Host/Conditions/ChildApproved.yaml"] = "event: Approved",
            ["Host/Roles/Registered.yaml"] = """
                                             name: Registered
                                             actions:
                                               - type: Edit
                                                 condition:
                                                   not: true
                                                   exists:
                                                     property: RelatedChild
                                                     where:
                                                       value:
                                                         property: Status
                                                         equal: =Approved
                                               - type: View
                                                 condition:
                                                   value:
                                                     property: countRelated(RelatedChildren, ChildApproved)
                                                     greaterThanOrEqual: "1"
                                               - type: CreateRelatedInstance
                                                 condition:
                                                   not: true
                                                   exists:
                                                     property: RelatedChildren
                                                     where:
                                                       event: Approved
                                             """
        });
    }

    private static (ModelService, Mock<IWorkflowInstanceRepository>, WorkflowInstance) CreatePermissionFixture()
    {
        var model = CreateModel(singleReference: false);
        model.WorkflowDefinitions["Host"].Roles.Single(r => r.Name == "Registered").Actions
            .Single(a => a.Type == RoleAction.Edit).Condition = new Condition
        {
            Not = true,
            Exists = new ExistsCondition
            {
                Property = "RelatedChildren",
                Where = new Condition { Event = new EventCondition { Id = "Approved" } }
            }
        };
        var instance = new WorkflowInstance
        {
            Id = ObjectId.GenerateNewId().ToString(),
            WorkflowDefinition = "Host",
            Properties = new() { ["RelatedChildren"] = new BsonArray { "child-1" } },
            CurrentStep = "Open",
            Events = []
        };
        var repository = new Mock<IWorkflowInstanceRepository>();
        return (model, repository, instance);
    }

    private static void SetupChildRepository(Mock<IWorkflowInstanceRepository> repository, bool childApproved)
    {
        repository.Setup(r => r.GetAllById(It.IsAny<string[]>(),
                It.IsAny<Dictionary<string, string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new Dictionary<string, BsonValue>
                {
                    ["_id"] = "child-1",
                    ["Events"] = childApproved
                        ? new BsonDocument("Approved", new BsonDocument("Date", DateTime.UtcNow))
                        : new BsonDocument()
                }
            ]);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    public void CountRelated_MatchesNamedChildCondition(int approvedCount, bool atLeastOne)
    {
        var model = CreateModel(singleReference: false);
        var condition = model.WorkflowDefinitions["Host"].Roles.Single(r => r.Name == "Registered").Actions
            .Single(a => a.Type == RoleAction.View).Condition!;
        var children = new[]
        {
            Child("child-1", approved: approvedCount > 0),
            Child("child-2", approved: approvedCount > 1)
        };
        var context = model.CreateContext(new WorkflowInstance
        {
            WorkflowDefinition = "Host",
            Properties = new() { ["RelatedChildren"] = new BsonArray { "child-1", "child-2" } },
            Events = []
        });
        context.LoadedReferenceValues["RelatedChildren"] = children;

        Assert.Equal(atLeastOne, condition.IsMet(context));
    }

    [Fact]
    public void Parser_RejectsCountRelatedOnNonReferenceProperty()
    {
        var exception = Assert.ThrowsAny<Exception>(() => ParseHost("""
                                                                    steps: [Open]
                                                                    properties:
                                                                      - name: Label
                                                                        type: String
                                                                    """, new()
        {
            ["Host/Conditions/ChildApproved.yaml"] = "event: Approved",
            ["Host/Roles/Registered.yaml"] = """
                                             name: Registered
                                             actions:
                                               - type: Edit
                                                 condition:
                                                   value:
                                                     property: countRelated(Label, ChildApproved)
                                                     greaterThanOrEqual: "1"
                                             """
        }));

        Assert.Contains("countRelated reference", exception.Message, StringComparison.OrdinalIgnoreCase);
    }


    private static Dictionary<Lookup, object?> Child(string id, bool approved)
        => new()
        {
            [ContextKeys.Id] = id,
            ["ApprovedEvent"] = approved ? DateTime.UtcNow : null,
            ["ApprovedEventActive"] = approved
        };

    private static RightsService CreateRights(ModelService model, Mock<IWorkflowInstanceRepository> repository)
    {
        var user = new Mock<IUserService>();
        user.Setup(u => u.GetRolesOfCurrentUser(It.IsAny<CancellationToken>())).ReturnsAsync(["Registered"]);
        return new RightsService(model, user.Object, repository.Object,
            UvA.Workflow.Tests.Helpers.UnitTestsHelpers.CreateStateResolver(model, repository.Object));
    }

    private static ModelService ParseHost(string hostYaml, Dictionary<string, string> extra)
    {
        var files = new Dictionary<string, string>
        {
            ["Host/Entity.yaml"] = "name: Host\n" + hostYaml,
            ["Host/Steps/Open.yaml"] = """
                                       name: Open
                                       actions:
                                         - name: Open
                                           type: Execute
                                           roles: [Registered]
                                       """
        };
        foreach (var pair in extra)
            files[pair.Key] = pair.Value;
        return new ModelService(new ModelParser(new DictionaryProvider(files)));
    }
}