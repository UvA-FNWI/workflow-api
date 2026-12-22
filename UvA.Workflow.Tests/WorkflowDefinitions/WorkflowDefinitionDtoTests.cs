using UvA.Workflow.Api.WorkflowDefinitions.Dtos;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Tests.WorkflowDefinitions;

public class WorkflowDefinitionDtoTests
{
    [Fact]
    public void Create_ExposesMessagesEnabled()
    {
        var definition = new WorkflowDefinition
        {
            Name = "Project",
            TitlePlural = new BilingualString("Projects", "Projecten"),
            Screens = [new Screen { Name = "Projects", Columns = [] }],
            Steps = [],
            Messages = new MessagesSettings { Enabled = true }
        };

        var dto = WorkflowDefinitionDto.Create(definition);

        Assert.True(dto.MessagesEnabled);
        var screen = Assert.Single(dto.Screens);
        Assert.Equal("Projects", screen.Name);
    }

    [Fact]
    public void Create_ExposesScreenSummariesIconAndDescription()
    {
        var definition = new WorkflowDefinition
        {
            Name = "Project",
            TitlePlural = new BilingualString("Projects", "Projecten"),
            Description = new BilingualString("Workflow projects", "Workflowprojecten"),
            Icon = new Icon { Type = "shield-check-line" },
            Screens =
            [
                new Screen
                {
                    Name = "Projects",
                    Title = new BilingualString("Projects", "Projecten"),
                    Description = new BilingualString("All projects", "Alle projecten"),
                    Index = 1,
                    Columns = []
                }
            ],
            Steps = []
        };

        var dto = WorkflowDefinitionDto.Create(definition);

        Assert.Equal("shield-check-line", dto.Icon!.Type);
        Assert.Equal("Workflow projects", dto.Description!.En);
        var screen = Assert.Single(dto.Screens);
        Assert.Equal("Projects", screen.Name);
        Assert.Equal("Projects", screen.Title!.En);
        Assert.Equal("All projects", screen.Description!.En);
        Assert.Equal(1, screen.Index);
    }

    [Fact]
    public void CreateForAccessibleOverview_ExcludesRelationScreens()
    {
        var definition = new WorkflowDefinition
        {
            Name = "Membership",
            TitlePlural = new BilingualString("Memberships", "Lidmaatschappen"),
            Screens =
            [
                new Screen { Name = "Memberships", Columns = [] },
                new Screen
                {
                    Name = "OtherMemberships",
                    Relation = "Membership",
                    MatchProperty = "Person",
                    Columns = []
                },
            ],
            Steps = []
        };

        var dto = WorkflowDefinitionDto.CreateForAccessibleOverview(definition);

        Assert.Single(dto.Screens);
        Assert.Equal("Memberships", dto.Screens[0].Name);
    }

    [Fact]
    public void CreateForAccessibleOverview_IncludesRelationScreens_WhenOverviewIsTrue()
    {
        var definition = new WorkflowDefinition
        {
            Name = "Task",
            TitlePlural = new BilingualString("Tasks", "Taken"),
            Screens =
            [
                new Screen { Name = "Tasks", Relation = "Project", Overview = true, Columns = [] },
            ],
            Steps = []
        };

        var dto = WorkflowDefinitionDto.CreateForAccessibleOverview(definition);

        Assert.Single(dto.Screens);
        Assert.Equal("Tasks", dto.Screens[0].Name);
    }

    [Fact]
    public void CreateForAccessibleOverview_ExcludesRelationScreens_WhenOverviewIsFalse()
    {
        var definition = new WorkflowDefinition
        {
            Name = "Note",
            TitlePlural = new BilingualString("Notes", "Notities"),
            Screens =
            [
                new Screen { Name = "Notes", Relation = "Project", Columns = [] },
            ],
            Steps = []
        };

        var dto = WorkflowDefinitionDto.CreateForAccessibleOverview(definition);

        Assert.Empty(dto.Screens);
    }
}