using Microsoft.AspNetCore.Mvc;
using MongoDB.Bson;
using Moq;
using UvA.Workflow.Api.Screens;
using UvA.Workflow.Api.Screens.Dtos;
using UvA.Workflow.Api.WorkflowInstances.Dtos;
using UvA.Workflow.Tests.Controllers.Helpers;
using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.Tests.Controllers;

public class ScreensControllerTests : ControllerTestsBase
{
    private readonly ScreenDataService _screenDataService;

    public ScreensControllerTests() : base()
    {
        _screenDataService = new ScreenDataService(_modelService, _instanceService, _workflowInstanceRepoMock.Object,
            new InstanceAuthorizationFilterService(_rightsService, _modelService, _userServiceMock.Object,
                _workflowInstanceRepoMock.Object), _rightsService);
    }

    [Fact]
    public async Task Screens_ComputedColumnProjectsSourcesAndRendersValue()
    {
        var definition = DerivedPropertyTests.Parse().WorkflowDefinitions["Project"];
        _modelService.WorkflowDefinitions["Project"] = definition;
        definition.Screens.Add(new Screen { Name = "Derived", Columns = [new Column { Property = "Count" }] });
        var controller = BuildControllerWithRoles([], "Project", "Derived");
        _workflowInstanceRepoMock.Setup(repository => repository.GetAllByType("Project",
                It.Is<Dictionary<string, string>>(projection => projection.ContainsKey("Parties") &&
                                                                projection["Parties"] == "$Properties.Parties" &&
                                                                !projection.ContainsKey("Count")),
                It.IsAny<BsonDocument?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new Dictionary<string, BsonValue>(DerivedPropertyTests.Instance().Properties)
                    { ["_id"] = ObjectId.GenerateNewId() }
            ]);

        var result = await controller.GetScreenData("Project", "Derived", _ct);

        var data = Assert.IsType<ScreenDataDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(2, Assert.Single(data.Rows).Values[Assert.Single(data.Columns).Id]);
    }

    [Fact]
    public async Task Screens_ComputesZeroForRequestedButAbsentCollection()
    {
        var definition = DerivedPropertyTests.Parse().WorkflowDefinitions["Project"];
        _modelService.WorkflowDefinitions["Project"] = definition;
        definition.Screens.Add(new Screen { Name = "Derived", Columns = [new Column { Property = "Count" }] });
        var controller = BuildControllerWithRoles([], "Project", "Derived",
            [new() { ["_id"] = ObjectId.GenerateNewId() }]);

        var result = await controller.GetScreenData("Project", "Derived", _ct);
        var data = Assert.IsType<ScreenDataDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(0, Assert.Single(data.Rows).Values[Assert.Single(data.Columns).Id]);
    }

    [Fact]
    public async Task Screens_GetScreenData_NonGroupedScreen_ReturnsFlatRows()
    {
        // Arrange
        const string workflowDefinition = "Context";
        const string screenName = "Default";

        var controller = BuildControllerWithRoles(["Student"], workflowDefinition, screenName);

        // Act
        var result = await controller.GetScreenData(workflowDefinition, screenName, _ct);

        //Assert
        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var screenDataDto = Assert.IsType<ScreenDataDto>(okResult.Value);
        Assert.Equal(screenName, screenDataDto.Name);
        Assert.Equal(workflowDefinition, screenDataDto.WorkflowDefinition.Name);
        Assert.Equal(2, screenDataDto.Rows.Length);
        Assert.Null(screenDataDto.Groups);
        Assert.Empty(screenDataDto.BulkActions!);
    }

    [Theory]
    [InlineData(true, false, "Paused (01/08), 42 EC", "Gepauzeerd (01-08), 42 EC")]
    [InlineData(true, true, "Paused (01/08), 42 EC", "Gepauzeerd (01-08), 42 EC")]
    [InlineData(false, false, "Stopped (01/08)", "Gestopt (01/08)")]
    [InlineData(true, false, "Paused (01/08), 42 EC", "Paused (01/08), 42 EC", true)]
    public async Task Screens_GetScreenData_ReturnsDatedStoppedProgress(
        bool hasStopMessage, bool messageOnBranch, string english, string dutch, bool englishOnly = false)
    {
        var definition = _modelService.WorkflowDefinitions["Project"];
        if (englishOnly)
            definition.Languages = ["en"];
        var stopCondition = new Condition
        {
            Event = "RejectSubject",
            Message = hasStopMessage
                ? new BilingualString(
                    "Paused ({{ dateShort(RejectSubjectEvent) }}), {{ EC }} EC",
                    "Gepauzeerd ({{ dateShort(RejectSubjectEvent) }}), {{ EC }} EC")
                : null
        };
        definition.StopWhen = messageOnBranch
            ? new Condition
            {
                Or = [new Condition { Event = "Start" }, stopCondition]
            }
            : stopCondition;
        var rejectedAt = new DateTime(2026, 8, 1, 10, 0, 0, DateTimeKind.Utc);
        var controller = BuildControllerWithRoles(["Student"], "Project", "Projects",
        [
            new Dictionary<string, BsonValue>
            {
                ["CurrentStep"] = "Start",
                ["EC"] = 42,
                ["Events"] = new BsonDocument("RejectSubject", new BsonDocument("Date", rejectedAt))
            },
            new Dictionary<string, BsonValue> { ["CurrentStep"] = "Start" }
        ]);

        var result = await controller.GetScreenData("Project", "Projects", _ct);

        var response = Assert.IsType<ScreenDataDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        var group = response.Groups!.Single(group => group.Name == "approve-subject");
        var column = Assert.Single(group.Columns, column => column.ColumnType == ColumnType.CurrentStep);
        var rows = group.Rows;
        Assert.Collection(rows, row =>
            {
                var progress = Assert.IsType<ProgressInformationDto>(row.Values[column.Id]);
                Assert.Equal(english, progress.Text.En);
                Assert.Equal(dutch, progress.Text.Nl);
                Assert.Equal(StatusColor.None, progress.Color);
                Assert.Equal("RejectSubject", progress.Event);
                Assert.Same(progress, row.StoppedProgress);
            },
            row =>
            {
                var progress = Assert.IsType<ProgressInformationDto>(row.Values[column.Id]);
                Assert.Equal("Writing proposal", progress.Text.En);
                Assert.Null(progress.Event);
                Assert.Null(row.StoppedProgress);
            });
        _workflowInstanceRepoMock.Verify(repository => repository.GetAllByType("Project",
            It.Is<Dictionary<string, string>>(projection =>
                projection.GetValueOrDefault("EC") == (hasStopMessage ? "$Properties.EC" : null)),
            It.IsAny<BsonDocument?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Screens_GetScreenData_ReturnsStoppedProgressWithoutCurrentStepColumn()
    {
        var definition = _modelService.WorkflowDefinitions["Project"];
        definition.Screens.Add(new Screen
        {
            Name = "Titles",
            Columns = [new Column { Property = "Title", Type = ColumnType.Identifier }]
        });
        definition.StopWhen = new Condition
        {
            Or =
            [
                new Condition { Event = "Cancel", Message = "Stopped in {{ Course.Name }}" },
                new Condition { Event = "Pause", Message = "Paused in {{ Course.Name }}" }
            ]
        };
        var courseId = ObjectId.GenerateNewId();
        var eventDate = new DateTime(2026, 8, 1, 10, 0, 0, DateTimeKind.Utc);
        var controller = BuildControllerWithRoles(["Student"], "Project", "Titles",
            [StoppedRow("Pause"), StoppedRow("Cancel"), new() { ["_id"] = "running" }]);
        _workflowInstanceRepoMock.Setup(repository => repository.GetAllById(
                It.Is<string[]>(ids => ids.SequenceEqual(new[] { courseId.ToString() })),
                It.Is<Dictionary<string, string>>(projection =>
                    projection.GetValueOrDefault("Name") == "$Properties.Name"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new() { ["_id"] = courseId, ["Name"] = "Software Engineering" }]);

        var result = await controller.GetScreenData("Project", "Titles", _ct);

        var response = Assert.IsType<ScreenDataDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        var column = Assert.Single(response.Columns);
        Assert.Equal("Title", column.Property);
        Assert.Equal(ColumnType.Identifier, column.ColumnType);
        Assert.Collection(response.Rows,
            row => AssertStoppedProgress(row, "Pause", "Paused in Software Engineering"),
            row => AssertStoppedProgress(row, "Cancel", "Stopped in Software Engineering"),
            row => Assert.Null(row.StoppedProgress));
        _workflowInstanceRepoMock.Verify(repository => repository.GetAllByType("Project",
            It.Is<Dictionary<string, string>>(projection =>
                projection.GetValueOrDefault("Course") == "$Properties.Course"),
            It.IsAny<BsonDocument?>(), It.IsAny<CancellationToken>()), Times.Once);

        Dictionary<string, BsonValue> StoppedRow(string eventId) => new()
        {
            ["_id"] = eventId,
            ["Course"] = courseId.ToString(),
            ["Events"] = new BsonDocument(eventId, new BsonDocument("Date", eventDate))
        };

        static void AssertStoppedProgress(ScreenRowDto row, string eventId, string text)
        {
            var progress = Assert.IsType<ProgressInformationDto>(row.StoppedProgress);
            Assert.Equal(eventId, progress.Event);
            Assert.Equal(text, progress.Text.En);
        }
    }

    [Fact]
    public async Task Screens_GetScreenData_ReturnsConfiguredBulkButtonsInOrder()
    {
        var controller = BuildControllerWithRoles(["Coordinator"], "Project", "Projects");
        _modelService.WorkflowDefinitions["Project"].Screens.Single(s => s.Name == "Projects").BulkActions =
        [
            new BulkAction
            {
                Action = "Second", Label = new BilingualString("Second", "Tweede"),
                Icon = new Icon { Type = "checkmark-line" }
            },
            new BulkAction { Action = "First", Label = "First", Icon = new Icon { Type = "send-line" } }
        ];

        var result = await controller.GetScreenData("Project", "Projects", _ct);

        var dto = Assert.IsType<ScreenDataDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(["Second", "First"], dto.BulkActions!.Select(action => action.Action));
        Assert.Equal("Tweede", dto.BulkActions![0].Label.Nl);
        Assert.Equal("checkmark-line", dto.BulkActions![0].Icon.Type);
    }

    [Fact]
    public async Task Screens_GetScreenData_GroupedScreen_ReturnsGroups()
    {
        // Arrange
        const string workflowDefinition = "Project";
        const string screenName = "Projects";

        var controller = BuildControllerWithRoles(["Student"], workflowDefinition, screenName);

        // Act
        var result = await controller.GetScreenData(workflowDefinition, screenName, _ct);

        //Assert
        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var screenDataDto = Assert.IsType<ScreenDataDto>(okResult.Value);
        Assert.Equal(screenName, screenDataDto.Name);
        Assert.Equal(workflowDefinition, screenDataDto.WorkflowDefinition.Name);
        Assert.Empty(screenDataDto.Columns);
        Assert.Empty(screenDataDto.Rows);

        var groups = screenDataDto.Groups;
        Assert.NotNull(groups);
        Assert.Equal(3, groups.Length);
        Assert.Contains(groups, g => g.Name == "approve-subject");
        Assert.Contains(groups, g => g.Name == "thesis-in-progress");
        Assert.Contains(groups, g => g.Name == "completed");
        // Both mocked instances are in the "Start" step, which maps to the approve-subject group
        Assert.Equal(2, groups.Single(g => g.Name == "approve-subject").Rows.Length);
    }

    [Fact]
    public async Task Screens_GetScreenData_EvaluatesOnlyColumnsForEachGroup()
    {
        _modelService.WorkflowDefinitions["Project"].Screens.Single(screen => screen.Name == "Projects").Columns =
        [
            new Column { Property = "Title" },
            new Column { Value = "{{ PracticalSupervisor[0] }}", Groups = ["completed"] },
            new Column { Value = "Shared", Groups = [] },
            new Column { Value = "Two groups", Groups = ["approve-subject", "completed"] }
        ];
        var controller = BuildControllerWithRoles(["Student"], "Project", "Projects",
        [
            new()
            {
                ["CurrentStep"] = "Start",
                ["PracticalSupervisor"] = new BsonArray()
            },
            new()
            {
                ["CurrentStep"] = "Publication",
                ["PracticalSupervisor"] = new BsonArray
                {
                    new BsonDocument { ["_id"] = ObjectId.GenerateNewId(), ["DisplayName"] = "Alice" }
                }
            }
        ]);

        var result = await controller.GetScreenData("Project", "Projects", _ct);

        var response = Assert.IsType<ScreenDataDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        var proposal = response.Groups!.Single(group => group.Name == "approve-subject");
        var completed = response.Groups!.Single(group => group.Name == "completed");
        var empty = response.Groups!.Single(group => group.Name == "thesis-in-progress");
        Assert.Equal([0, 2, 3], proposal.Columns.Select(column => column.Id));
        Assert.Equal([0, 2, 3], Assert.Single(proposal.Rows).Values.Keys);
        Assert.Equal([0, 1, 2, 3], completed.Columns.Select(column => column.Id));
        Assert.Equal("Alice", Assert.Single(completed.Rows).Values[1]);
        Assert.Equal([0, 2], empty.Columns.Select(column => column.Id));
        Assert.Empty(empty.Rows);
    }

    [Fact]
    public async Task Screens_GetScreenData_GroupsChildWorkflowByParentStep()
    {
        var definition = _modelService.WorkflowDefinitions["Project-Base"];
        definition.GroupChildScreens = true;
        definition.Screens.Add(new Screen
        {
            Name = "GroupedChildren",
            Columns = [new Column { Property = "Title" }],
            Grouping = new ScreenGrouping
            {
                Groups = [new StepGroup { Name = "subject", Title = "Subject", Steps = ["Subject"] }]
            }
        });
        var controller = BuildControllerWithRoles(["Student"], "Project", rows:
            [new() { ["_id"] = "child", ["CurrentStep"] = "Start" }]);

        var result = await controller.GetScreenData(definition.Name, "GroupedChildren", _ct);

        var response = Assert.IsType<ScreenDataDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal("child", Assert.Single(Assert.Single(response.Groups!).Rows).Id);
    }

    [Fact]
    public async Task Screens_GetScreenData_GroupsByComputedWorkflowStoppedBeforeStep()
    {
        var definition = _modelService.WorkflowDefinitions["Project"];
        definition.StopWhen = new Condition { Value = new Value { Property = "EC", Equal = "42" } };
        var grouping = definition.Screens.Single(screen => screen.Name == "Projects").Grouping!;
        grouping.Groups =
        [
            .. grouping.Groups,
            new StepGroup
            {
                Name = "stopped",
                Title = "Stopped",
                Condition = new Condition
                {
                    Value = new Value { Property = ContextKeys.WorkflowStopped, Equal = "true" }
                }
            }
        ];
        var controller = BuildControllerWithRoles(["Student"], "Project", "Projects",
        [
            new Dictionary<string, BsonValue> { ["_id"] = "stopped", ["CurrentStep"] = "Start", ["EC"] = 42 },
            new Dictionary<string, BsonValue> { ["_id"] = "running", ["CurrentStep"] = "Start", ["EC"] = 30 }
        ]);

        var result = await controller.GetScreenData("Project", "Projects", _ct);

        var response = Assert.IsType<ScreenDataDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        var groups = Assert.IsType<ScreenGroupDto[]>(response.Groups);
        var stoppedGroup = groups.Single(group => group.Name == "stopped");
        var stopped = Assert.Single(stoppedGroup.Rows);
        Assert.Equal("stopped", stopped.Id);
        Assert.Equal("running", Assert.Single(groups.Single(group => group.Name == "approve-subject").Rows).Id);
        Assert.Equal(2, groups.Sum(group => group.Rows.Length));

        var progressColumn = Assert.Single(stoppedGroup.Columns, column => column.ColumnType == ColumnType.CurrentStep);
        var progress = Assert.IsType<ProgressInformationDto>(stopped.Values[progressColumn.Id]);
        Assert.Equal("Stopped", progress.Text.En);
        Assert.Equal("Gestopt", progress.Text.Nl);
        Assert.Equal(StatusColor.None, progress.Color);
        Assert.Null(progress.Event);

        _workflowInstanceRepoMock.Verify(repository => repository.GetAllByType("Project",
            It.Is<Dictionary<string, string>>(projection =>
                projection["EC"] == "$Properties.EC" && !projection.ContainsKey(ContextKeys.WorkflowStopped)),
            It.IsAny<BsonDocument?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Screens_GetScreenData_UsesConditionalProgressForActiveEvent()
    {
        var rejectedAt = new DateTime(2026, 8, 1, 10, 0, 0, DateTimeKind.Utc);
        var controller = BuildControllerWithRoles(["Student"], "Project", "Projects",
        [
            new Dictionary<string, BsonValue>
            {
                ["CurrentStep"] = "Start",
                ["Events"] = new BsonDocument
                {
                    ["RejectSubject"] = new BsonDocument("Date", rejectedAt)
                }
            }
        ]);

        var result = await controller.GetScreenData("Project", "Projects", _ct);

        var response = Assert.IsType<ScreenDataDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        var group = response.Groups!.Single(group => group.Name == "approve-subject");
        var progressColumn = group.Columns.Single(column => column.ColumnType == ColumnType.CurrentStep);
        var row = Assert.Single(group.Rows);
        var progress = Assert.IsType<ProgressInformationDto>(row.Values[progressColumn.Id]);
        Assert.Equal("Revising proposal", progress.Text.En);
        Assert.Equal(StatusColor.Red, progress.Color);
    }

    [Fact]
    public async Task Screens_GetScreenData_RendersLastEventWithCreationDateFallback()
    {
        var createdAt = new DateTime(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);
        var latest = createdAt.AddDays(6);
        _modelService.WorkflowDefinitions["Project"].AllSteps.Single(step => step.Name == "Start").Progress =
        [
            new ProgressInformation
            {
                Color = StatusColor.Green,
                Text = new BilingualString(
                    "Working ({{ dateShort(LastEvent) }}) on proposal",
                    "Werkt ({{ dateShort(LastEvent) }}) aan voorstel")
            }
        ];
        var controller = BuildControllerWithRoles(["Student"], "Project", "Projects",
        [
            new Dictionary<string, BsonValue>
            {
                ["CurrentStep"] = "Start",
                ["CreateDate"] = new BsonDateTime(createdAt),
                ["Events"] = new BsonDocument
                {
                    ["RejectSubject"] = new BsonDocument("Date", latest),
                    ["Start"] = new BsonDocument("Date", createdAt.AddDays(1))
                }
            },
            new Dictionary<string, BsonValue>
            {
                ["CurrentStep"] = "Start",
                ["CreateDate"] = new BsonDateTime(createdAt),
                ["Events"] = new BsonDocument()
            },
            new Dictionary<string, BsonValue>
            {
                ["CurrentStep"] = "Start",
                ["CreateDate"] = new BsonDateTime(createdAt),
                ["Events"] = BsonNull.Value
            },
            new Dictionary<string, BsonValue>
            {
                ["CurrentStep"] = "Start",
                ["CreateDate"] = new BsonDateTime(createdAt)
            }
        ]);

        var result = await controller.GetScreenData("Project", "Projects", _ct);

        var response = Assert.IsType<ScreenDataDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        var group = response.Groups!.Single(group => group.Name == "approve-subject");
        var column = group.Columns.Single(column => column.ColumnType == ColumnType.CurrentStep);
        var rows = group.Rows;
        var revised = Assert.IsType<ProgressInformationDto>(rows[0].Values[column.Id]);
        Assert.Equal("Working (07/09) on proposal", revised.Text.En);
        Assert.Equal("Werkt (07-09) aan voorstel", revised.Text.Nl);
        Assert.Equal(4, rows.Length);
        Assert.All(rows.Skip(1), row =>
        {
            var initial = Assert.IsType<ProgressInformationDto>(row.Values[column.Id]);
            Assert.Equal("Working (01/09) on proposal", initial.Text.En);
            Assert.Equal("Werkt (01-09) aan voorstel", initial.Text.Nl);
        });
        _workflowInstanceRepoMock.Verify(repository => repository.GetAllByType("Project",
            It.Is<Dictionary<string, string>>(projection =>
                projection["Events"] == "$Events" && projection["CreateDate"] == "$CreatedOn" &&
                !projection.ContainsKey("LastEvent")),
            It.IsAny<BsonDocument?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Screens_GetScreenData_IgnoresSuppressedProgressEvent()
    {
        var rejectedAt = new DateTime(2026, 8, 1, 10, 0, 0, DateTimeKind.Utc);
        var controller = BuildControllerWithRoles(["Student"], "Project", "Projects",
        [
            new Dictionary<string, BsonValue>
            {
                ["CurrentStep"] = "Start",
                ["Events"] = new BsonDocument
                {
                    ["RejectSubject"] = new BsonDocument("Date", rejectedAt),
                    ["Start"] = new BsonDocument("Date", rejectedAt.AddDays(1))
                }
            }
        ]);

        var result = await controller.GetScreenData("Project", "Projects", _ct);

        var response = Assert.IsType<ScreenDataDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        var group = response.Groups!.Single(group => group.Name == "approve-subject");
        var progressColumn = group.Columns.Single(column => column.ColumnType == ColumnType.CurrentStep);
        var row = Assert.Single(group.Rows);
        var progress = Assert.IsType<ProgressInformationDto>(row.Values[progressColumn.Id]);
        Assert.Equal("Writing proposal", progress.Text.En);
        Assert.Equal(StatusColor.Green, progress.Color);
    }

    private ScreensController BuildControllerWithRoles(
        string[] roles,
        string workflowDefinition,
        string screenName = "Projects",
        List<Dictionary<string, BsonValue>>? rows = null)
    {
        MockCurrentUser(roles);
        MockEmptyRelatedInstanceLookups();

        _workflowInstanceRepoMock.Setup(r => r.GetAllByType(
                It.IsAny<string>(),
                It.IsAny<Dictionary<string, string>>(),
                It.IsAny<BsonDocument?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        _workflowInstanceRepoMock.Setup(r => r.GetAllByType(workflowDefinition,
                It.IsAny<Dictionary<string, string>>(),
                It.IsAny<BsonDocument?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(rows ??
            [
                new Dictionary<string, BsonValue>()
                {
                    { "CurrentStep", "Start" }
                },
                new Dictionary<string, BsonValue>()
                {
                    { "CurrentStep", "Start" }
                }
            ]);

        return new ScreensController(_screenDataService);
    }
}