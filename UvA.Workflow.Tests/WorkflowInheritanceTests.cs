namespace UvA.Workflow.Tests;

public class WorkflowInheritanceTests
{
    [Fact]
    public void ModelParser_InheritsPropertyDefault()
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Base/Entity.yaml"] = """
                                   name: Base
                                   titlePlural: Bases
                                   properties:
                                     - name: SharedValue
                                       type: String
                                       default: =Shared
                                   """,
            ["Child/Entity.yaml"] = """
                                    name: Child
                                    titlePlural: Children
                                    inheritsFrom: Base
                                    """
        }));

        Assert.Equal("=Shared",
            parser.WorkflowDefinitions["Child"].Properties.Single(property => property.Name == "SharedValue").Default);
    }

    [Fact]
    public void ModelParser_InheritsOnlyOmittedPropertyDisplayText()
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Base/Entity.yaml"] = """
                                   name: Base
                                   properties:
                                     - name: SharedValue
                                       type: String
                                       text: Parent text
                                       shortText: Parent short text
                                       description: Parent description
                                   """,
            ["Child/Entity.yaml"] = """
                                    name: Child
                                    inheritsFrom: Base
                                    properties:
                                      - name: SharedValue
                                        type: String
                                        shortText: Child short text
                                        description: null
                                    """
        }));

        var property = Assert.Single(parser.WorkflowDefinitions["Child"].Properties);
        Assert.Equal("Parent text", property.Text?.En);
        Assert.Equal("Child short text", property.ShortText?.En);
        Assert.Null(property.Description);
    }

    [Fact]
    public void ModelParser_MergesOverriddenStepWithParentStep()
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Base/Entity.yaml"] = """
                                   name: Base
                                   titlePlural: Bases
                                   steps:
                                     - Review
                                   """,
            ["Base/Steps/Review.yaml"] = """
                                         name: Review
                                         title: Review
                                         hierarchyMode: Parallel
                                         children:
                                           - SupervisorReview
                                           - ExaminerReview
                                         events:
                                           - name: RequestRevision
                                         """,
            ["Base/Steps/SupervisorReview.yaml"] = "name: SupervisorReview",
            ["Base/Steps/ExaminerReview.yaml"] = "name: ExaminerReview",
            ["Child/Entity.yaml"] = """
                                    name: Child
                                    titlePlural: Children
                                    inheritsFrom: Base
                                    """,
            ["Child/Steps/Review.yaml"] = """
                                          name: Review
                                          children:
                                            - SupervisorReview
                                          """
        }));

        var review = parser.WorkflowDefinitions["Child"].AllSteps.Single(step => step.Name == "Review");

        Assert.Equal(["SupervisorReview"], review.Children.Select(child => child.Name).ToArray());
        Assert.Equal(StepHierarchyMode.Parallel, review.HierarchyMode);
        Assert.Equal("Review", review.Title!.En);
        Assert.Contains(review.Events, ev => ev.Name == "RequestRevision");
    }

    [Fact]
    public void ModelParser_RelinksInheritedParentsToOverriddenDescendants()
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Base/Entity.yaml"] = "name: Base\ntitlePlural: Bases\nsteps:\n  - Thesis",
            ["Base/Steps/Thesis.yaml"] = "name: Thesis\nchildren:\n  - Writing",
            ["Base/Steps/Writing.yaml"] = "name: Writing\nchildren:\n  - Review",
            ["Base/Steps/Review.yaml"] = "name: Review\nchildren:\n  - SupervisorReview\n  - ExaminerReview",
            ["Base/Steps/SupervisorReview.yaml"] = "name: SupervisorReview",
            ["Base/Steps/ExaminerReview.yaml"] = "name: ExaminerReview",
            ["Child/Entity.yaml"] = "name: Child\ntitlePlural: Children\ninheritsFrom: Base",
            ["Child/Steps/Review.yaml"] = "name: Review\nchildren:\n  - SupervisorReview"
        }));

        var child = parser.WorkflowDefinitions["Child"];
        var review = child.Steps.Single(s => s.Name == "Thesis")
            .Children.Single(s => s.Name == "Writing")
            .Children.Single(s => s.Name == "Review");

        Assert.Equal(["SupervisorReview"], review.Children.Select(c => c.Name).ToArray());
        Assert.Equal(["SupervisorReview", "ExaminerReview"],
            parser.WorkflowDefinitions["Base"].AllSteps.Single(s => s.Name == "Review")
                .Children.Select(c => c.Name).ToArray());
    }

    [Fact]
    public void ModelParser_IgnoresResetParentStepOnUnusedInheritedStep()
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Base/Entity.yaml"] = "name: Base\ntitlePlural: Bases\nsteps:\n  - Flow",
            ["Base/Steps/Flow.yaml"] = "name: Flow\nchildren:\n  - Submit\n  - Feedback",
            ["Base/Steps/Submit.yaml"] = "name: Submit\nends:\n  event: Submitted",
            ["Base/Steps/Feedback.yaml"] =
                "name: Feedback\nevents:\n  - name: Reset\n    resetParentStep: true\nends:\n  event: Reset",
            // A dormant step may safely reuse an event from the effective hierarchy.
            ["Base/Steps/Dormant.yaml"] = "name: Dormant\nends:\n  event: Submitted",
            ["Child/Entity.yaml"] =
                "name: Child\ntitlePlural: Children\ninheritsFrom: Base\nsteps:\n  - Standalone",
            ["Child/Steps/Standalone.yaml"] = "name: Standalone",
            // The override inherits the reset declaration, but is not part of Child's rooted hierarchy.
            ["Child/Steps/Feedback.yaml"] = "name: Feedback"
        }));

        var child = parser.WorkflowDefinitions["Child"];
        Assert.Null(child.AllSteps.Single(step => step.Name == "Feedback").ParentStep);
        Assert.DoesNotContain(child.Events, ev => ev.Name == "Reset");
    }

    [Fact]
    public void ModelParser_RejectsResetParentStepOnReachableRootStep()
    {
        var exception = Assert.Throws<Exception>(() => new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] =
                "name: Project\ntitlePlural: Projects\nsteps:\n  - Feedback",
            ["Project/Steps/Feedback.yaml"] =
                "name: Feedback\nevents:\n  - name: Reset\n    resetParentStep: true\nends:\n  event: Reset"
        })));

        Assert.Contains("declaring step has no parent step to reset", exception.Message);
    }

    [Fact]
    public void ModelParser_OverridingStep_KeepsInheritedActionsInAllActions()
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Common/Roles/Reviewer.yaml"] = "name: Reviewer",
            ["Base/Entity.yaml"] = "name: Base\ntitlePlural: Bases\nsteps:\n  - Approval",
            ["Base/Steps/Approval.yaml"] =
                "name: Approval\ntitle: Approval\nactions:\n  - name: Approve\n    type: Execute\n    roles: [Reviewer]",
            ["Child/Entity.yaml"] = "name: Child\ntitlePlural: Children\ninheritsFrom: Base",
            ["Child/Steps/Approval.yaml"] = "name: Approval\ntitle: Approved?"
        }));

        var child = parser.WorkflowDefinitions["Child"];
        Assert.Single(child.AllActions, a => a.Name == "Approve");
        Assert.Equal("Approved?", child.AllSteps.Single(s => s.Name == "Approval").Title!.En);
    }

    [Fact]
    public void ModelParser_UsesRelatedUserPropertyDisplayNameAsDefaultTitle()
    {
        var parser = new ModelParser(new RelatedUserTitleContentProvider());
        var workflow = parser.WorkflowDefinitions["Project"];
        var relatedUsers = workflow.RelatedUserGroups.SelectMany(group => group.Users).ToArray();

        var supervisor = relatedUsers.Single(relatedUser => relatedUser.Property == "Supervisor");
        Assert.Equal("Supervisor", supervisor.DisplayTitle.En);
        Assert.Equal("Begeleider", supervisor.DisplayTitle.Nl);

        var coordinator = relatedUsers.Single(relatedUser => relatedUser.Property == "Course.Coordinator");
        Assert.Equal("Coordinator", coordinator.DisplayTitle.En);
        Assert.Equal("Coordinator NL", coordinator.DisplayTitle.Nl);

        var reviewer = relatedUsers.Single(relatedUser => relatedUser.Property == "Reviewer");
        Assert.Equal("Configured reviewer", reviewer.DisplayTitle.En);
        Assert.Equal("Geconfigureerde beoordelaar", reviewer.DisplayTitle.Nl);

        var missing = relatedUsers.Single(relatedUser => relatedUser.Property == "MissingUser");
        Assert.Equal("MissingUser", missing.DisplayTitle.En);
        Assert.Equal("MissingUser", missing.DisplayTitle.Nl);
    }

    private sealed class RelatedUserTitleContentProvider : IContentProvider
    {
        public IEnumerable<string> GetFolders(string? directory = null)
            => directory == null ? ["Context", "Project"] : Array.Empty<string>();

        public IEnumerable<string> GetFiles(string directory) => directory switch
        {
            "Context" => ["Context/Entity.yaml"],
            "Project" => ["Project/Entity.yaml"],
            _ => Array.Empty<string>()
        };

        public string GetFile(string file) => file switch
        {
            "Context/Entity.yaml" => """
                                     name: Context
                                     titlePlural: Contexts
                                     properties:
                                       - name: Coordinator
                                         type: User
                                         text:
                                           en: Coordinator
                                           nl: Coordinator NL
                                     """,
            "Project/Entity.yaml" => """
                                     name: Project
                                     titlePlural: Projects
                                     properties:
                                       - name: Course
                                         type: Context!
                                       - name: Supervisor
                                         type: User
                                         text:
                                           en: Supervisor
                                           nl: Begeleider
                                       - name: Reviewer
                                         type: User
                                         text:
                                           en: Reviewer property
                                           nl: Beoordelaar property
                                     infoCards:
                                       - name: Staff
                                         type: RelatedUsers
                                         title: Staff
                                         groups:
                                           - name: default
                                             title: Staff
                                             users:
                                               - property: Supervisor
                                               - property: Course.Coordinator
                                               - property: Reviewer
                                                 text:
                                                   en: Configured reviewer
                                                   nl: Geconfigureerde beoordelaar
                                               - property: MissingUser
                                     """,
            _ => ""
        };
    }

    [Fact]
    public void ModelParser_InheritsHubMetadataFromAncestor()
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Project-Base/Entity.yaml"] = """
                                           name: Project-Base
                                           titlePlural: Projects
                                           icon:
                                             type: graduate-cap-solid
                                           description:
                                             en: Base description
                                             nl: Basistekst
                                           index: 1
                                           """,
            ["Child/Entity.yaml"] = """
                                    name: Child
                                    titlePlural: Children
                                    inheritsFrom: Project-Base
                                    """,
        }));

        var child = parser.WorkflowDefinitions["Child"];
        Assert.Equal("graduate-cap-solid", child.Icon!.Type);
        Assert.Equal("Base description", child.Description!.En);
        Assert.Equal(1, child.Index);
    }
}