using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using Moq;
using UvA.Workflow.Api.Infrastructure;
using UvA.Workflow.Api.Personal;
using UvA.Workflow.Api.Screens;
using UvA.Workflow.Api.Submissions.Dtos;
using UvA.Workflow.Api.WorkflowInstances.Dtos;
using UvA.Workflow.Events;
using UvA.Workflow.Jobs;
using UvA.Workflow.Journaling;
using UvA.Workflow.Notifications;
using UvA.Workflow.Tests.Helpers;
using UvA.Workflow.Tests.WorkflowInstances;
using UvA.Workflow.Users;
using UvA.Workflow.Versioning;
using UvA.Workflow.WorkflowInstances;

namespace UvA.Workflow.Tests.Controllers;

public class LinkedStepPresentationTests
{
    [Theory]
    [InlineData("Sequential", true)]
    [InlineData("Parallel", true)]
    [InlineData("Sequential", false)]
    public async Task Instance_GroupRendersFromTheSourceWithItsChildActionsAndSubmissions(
        string hierarchyMode, bool explicitFormStep)
    {
        var files = GroupedSubmissionFiles(hierarchyMode);
        files["Shared/Steps/Upload.yaml"] += "\nsingleProgressMarker: true";
        if (!explicitFormStep)
            files["Shared/Forms/Uploaded.yaml"] = files["Shared/Forms/Uploaded.yaml"]
                .Replace("step: UploadDocument\n", "");
        var api = new LinkedStepApiSetup(files: files);

        var host = await api.Factory.Create(api.Core.Student, default);
        var imported = host.Steps.Single(step => step.Id == "SharedUpload");
        Assert.Equal(api.Core.Source.Id, imported.ImportedFrom!.InstanceId);
        Assert.Equal("Upload", imported.ImportedFrom.StepId);
        Assert.True(imported.ExpectsSubmission);
        Assert.False(imported.HasSubmission);
        Assert.Null(imported.Children);
        Assert.Empty(host.Actions);
        Assert.Empty(host.Submissions);

        var source = await api.Factory.Create(api.Core.Source, default);
        var parent = source.Steps.Single(step => step.Id == "Upload");
        Assert.Equal(StepChildrenLayout.CollapsibleRows, parent.ChildrenLayout);
        Assert.True(parent.SingleProgressMarker);
        Assert.Equal(["UploadDocument", "ReviewDocument"], parent.Children!.Select(child => child.Id));
        Assert.Equal(["UploadDocument"], Assert.Single(source.Actions).Steps);
        Assert.True(await api.Rights.Can(api.Core.Source, RoleAction.Submit, "Uploaded"));
        Assert.False(await api.Rights.Can(api.Core.Student, RoleAction.Submit, "Uploaded"));

        api.Core.Source.Properties["DocumentText"] = "Joint document";
        api.Core.Complete("Uploaded", 20);
        host = await api.Factory.Create(api.Core.Student, default);
        Assert.True(host.Steps.Single(step => step.Id == "SharedUpload").HasSubmission);
        source = await api.Factory.Create(api.Core.Source, default);
        var submission = Assert.Single(source.Submissions);
        Assert.Equal("UploadDocument", submission.Form.Step);
        Assert.Empty(host.Submissions);
        Assert.False(api.Core.Student.Properties.ContainsKey("DocumentText"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Instance_GroupDoesNotExpectSubmissionFromSkippedOrExpiredChildren(
        bool visible, bool expired)
    {
        var files = GroupedSubmissionFiles();
        files["Shared/Entity.yaml"] += "\n  - name: Visible\n    type: Check";
        files["Shared/Steps/UploadDocument.yaml"] +=
            "\ncondition:\n  value:\n    property: Visible\n    equal: true";
        if (expired)
            files["Shared/Steps/UploadDocument.yaml"] +=
                "\ndeadline:\n  date: '=2000-01-01'\n  type: Hard";
        var api = new LinkedStepApiSetup(files: files);
        api.Core.Source.Properties["Visible"] = visible;

        var dto = await api.Factory.Create(api.Core.Student, default);

        Assert.False(dto.Steps.Single(step => step.Id == "SharedUpload").ExpectsSubmission);
    }

    [Theory]
    [InlineData(false, false, StepImportStatus.Restricted)]
    [InlineData(true, true, StepImportStatus.Unavailable)]
    public async Task Instance_UnavailableGroupDoesNotExposeItsSourceChildren(
        bool sourceAccess, bool missing, StepImportStatus status)
    {
        var api = new LinkedStepApiSetup(sourceAccess: sourceAccess,
            files: LinkedStepConfigurationTests.GroupedFiles());
        if (missing) api.Core.Sources.Clear();

        var host = await api.Factory.Create(api.Core.Student, default);
        var imported = host.Steps.Single(step => step.Id == "SharedUpload");

        Assert.Equal(status, imported.ImportStatus);
        Assert.Equal("Shared step", imported.Title.En);
        Assert.Null(imported.ImportedFrom);
        Assert.Null(imported.Children);
        Assert.Empty(host.Actions);
        Assert.Empty(host.Submissions);
    }

    private static Dictionary<string, string> GroupedSubmissionFiles(string hierarchyMode = "Sequential")
    {
        var files = LinkedStepConfigurationTests.GroupedFiles(hierarchyMode);
        files["Shared/Entity.yaml"] += "\n  - name: DocumentText\n    type: String";
        files["Shared/Steps/UploadDocument.yaml"] +=
            "\nactions:\n  - type: Submit\n    roles: [Student]\n    form: Uploaded";
        files["Shared/Forms/Uploaded.yaml"] =
            "name: Uploaded\nstep: UploadDocument\npages:\n  - name: Document\n    elements:\n      - question: DocumentText";
        files["Shared/Actions.yaml"] =
            "globalActions:\n  - type: View\n    roles: [Registered, Student]\n    form: Uploaded";
        return files;
    }

    [Fact]
    public async Task Instance_ProjectsSourceMetadataWithoutTakingOwnershipOfSubmissions()
    {
        var api = new LinkedStepApiSetup(participants: ["Student"]);
        api.Core.Complete("Uploaded", 20);

        var dto = await api.Factory.Create(api.Core.Student, default);
        var imported = dto.Steps.Single(step => step.Id == "SharedUpload");

        Assert.Equal("SharedAssessment", dto.CurrentStep);
        Assert.Equal("Joint upload", imported.Title.En);
        Assert.Equal(api.Core.Source.Id, imported.ImportedFrom!.InstanceId);
        Assert.Equal("Upload", imported.ImportedFrom.StepId);
        Assert.Equal("Student A", Assert.Single(imported.ImportedFrom.Participants).DisplayName);
        Assert.Equal(api.Core.Source.Events["Uploaded"].Date, imported.DateCompleted);
        Assert.True(imported.IsAvailable);
        Assert.Null(imported.Versions);
        Assert.Null(imported.UndoCandidate);
        Assert.Empty(dto.Submissions);
        Assert.Empty(dto.Actions);
    }

    [Fact]
    public async Task Instance_LocalizesLinkedStepAndInheritedDisplayTextUsingTheConsumingWorkflow()
    {
        var files = LinkedStepConfigurationTests.Files();
        files["Shared/Entity.yaml"] += "\n  - name: Caption\n    type: String\nlanguages: [en]";
        files["Shared/Steps/Upload.yaml"] = """
                                            name: Upload
                                            title:
                                              en: Joint upload
                                              nl: Gezamenlijke upload
                                            ends:
                                              event: Uploaded
                                            progress:
                                              - text:
                                                  en: Waiting for {{ Caption }}
                                                  nl: Wachten op {{ Caption }}
                                                header:
                                                  type: Info
                                            """;
        files["Individual/Entity.yaml"] += "\ninheritsFrom: Display\nlanguages: [nl]";
        files["Display/Entity.yaml"] = """
                                       name: Display
                                       fields:
                                         - property: CurrentStep
                                           title:
                                             en: Current step
                                             nl: Huidige stap
                                       infoCards:
                                         - name: Help
                                           type: Text
                                           title:
                                             en: Help
                                             nl: Hulp
                                           content:
                                             en: Upload a document
                                             nl: Upload een document
                                       """;
        var api = new LinkedStepApiSetup(files: files);
        api.Core.Source.Properties["Caption"] = "PDF";

        var instance = await api.Factory.Create(api.Core.Student, default);

        var step = Assert.Single(instance.Steps, step => step.Id == "SharedUpload");
        AssertDutch("Gezamenlijke upload", step.Title);
        AssertDutch("Wachten op PDF", step.HeaderStatus?.Label);
        var field = Assert.Single(instance.Fields);
        AssertDutch("Huidige stap", field.Title);
        AssertDutch("Gezamenlijke upload", Assert.IsType<BilingualString>(field.Value));
        var card = Assert.Single(instance.InfoCards);
        AssertDutch("Hulp", card.Title);
        AssertDutch("Upload een document", card.Content);
        Assert.Equal("Joint upload", api.Core.Model.WorkflowDefinitions["Shared"].Steps[0].Title!.En);
        Assert.Equal("Help", Assert.Single(api.Core.Model.WorkflowDefinitions["Display"].InfoCards).Title!.En);

        static void AssertDutch(string expected, BilingualString? text)
        {
            Assert.NotNull(text);
            Assert.Equal(expected, text.En);
            Assert.Equal(expected, text.Nl);
        }
    }

    [Fact]
    public async Task Instance_CombinesConfiguredParticipantRolesAndDeduplicatesByUserId()
    {
        var api = new LinkedStepApiSetup(participants: ["Members", "Supervisor"]);
        var student = api.Core.Source.Properties["Student"].AsBsonArray[0];
        var other = InstanceUser.FromUser(new User
        {
            Id = ObjectId.GenerateNewId().ToString(), UserName = "b", DisplayName = "Student A"
        }).ToBsonDocument();
        api.Core.Source.Properties["Members"] = new BsonArray { student, other };
        api.Core.Source.Properties["Supervisor"] = student;

        var dto = await api.Factory.Create(api.Core.Student, default);

        Assert.Equal(["Student A", "Student A"],
            dto.Steps.Single(step => step.Id == "SharedUpload").ImportedFrom!.Participants
                .Select(user => user.DisplayName));
    }

    [Fact]
    public async Task Instance_OmittedParticipantsDoesNotAssumeStudent()
    {
        var api = new LinkedStepApiSetup();

        var dto = await api.Factory.Create(api.Core.Student, default);

        Assert.Empty(dto.Steps.Single(step => step.Id == "SharedUpload").ImportedFrom!.Participants);
    }

    [Fact]
    public async Task Instance_RestrictedSourceDoesNotExposeItsIdentityOrParticipants()
    {
        var api = new LinkedStepApiSetup(sourceAccess: false, participants: ["Student"]);
        api.Core.Complete("Uploaded", 20);
        api.Core.Complete("Assessed", 21);

        var dto = await api.Factory.Create(api.Core.Student, default);
        var imported = dto.Steps.Single(step => step.Id == "SharedUpload");

        Assert.Equal("After", dto.CurrentStep);
        Assert.Equal(StepImportStatus.Restricted, imported.ImportStatus);
        Assert.Null(imported.ImportedFrom);
        Assert.Null(imported.Versions);
        Assert.Null(imported.UndoCandidate);
    }

    [Fact]
    public async Task Overviews_ResolveSourceStateWithoutADetailPageVisit()
    {
        var api = new LinkedStepApiSetup();
        api.Core.Complete("Uploaded", 20);
        api.Core.Complete("Assessed", 21);
        api.Core.Repository.Setup(repo => repo.GetByWorkflowDefinition("Individual",
                It.IsAny<MongoDB.Driver.FilterDefinition<WorkflowInstance>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([api.Core.Student]);
        var screens = new ScreenDataService(api.Core.Model, api.Instances, api.Core.Repository.Object,
            new InstanceAuthorizationFilterService(api.Rights, api.Core.Model, api.Users.Object,
                api.Core.Repository.Object), api.Rights);

        var data = await screens.GetScreenData("Overview", "Individual", default);

        var group = Assert.Single(data.Groups!, group => group.Rows.Length > 0);
        Assert.Equal("after", group.Name);
        api.Core.Repository.Verify(repo => repo.GetByIds(
            It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal("Before", api.Core.Student.CurrentStep);
    }

    [Fact]
    public async Task ParentOverview_LocalizesScreenLabelsAndChildProgressUsingTheirWorkflows()
    {
        var api = new LinkedStepApiSetup();
        var child = api.Core.Model.WorkflowDefinitions["Individual"];
        child.Languages = ["nl"];
        var source = api.Core.Model.WorkflowDefinitions["Shared"];
        source.Languages = ["en"];
        source.Steps[0].Progress = [new ProgressInformation { Text = new("Joint upload", "Samen uploaden") }];
        var overview = Assert.Single(child.Screens);
        Assert.Single(overview.Columns).Title = new("Progress", "Voortgang");
        overview.Grouping!.Groups.Single(group => group.Name == "shared").Title = new("Shared", "Gedeeld");
        overview.BulkActions = [new BulkAction { Action = "Print", Label = new("Print", "Afdrukken") }];
        var parent = new WorkflowDefinition
        {
            Name = "Parent", GroupChildScreens = true, Screens = child.Screens, Roles = child.Roles,
            AllSteps = [], Languages = ["en"]
        };
        child.Parent = parent;
        api.Core.Model.WorkflowDefinitions.Add(parent.Name, parent);
        api.Core.Repository.Setup(repo => repo.GetByWorkflowDefinition("Individual",
                It.IsAny<MongoDB.Driver.FilterDefinition<WorkflowInstance>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([api.Core.Student]);
        var screens = new ScreenDataService(api.Core.Model, api.Instances, api.Core.Repository.Object,
            new InstanceAuthorizationFilterService(api.Rights, api.Core.Model, api.Users.Object,
                api.Core.Repository.Object), api.Rights);

        var data = await screens.GetScreenData("Overview", "Parent", default);

        Assert.Equal("Print", Assert.Single(data.BulkActions!).Label.Nl);
        Assert.Equal("Afdrukken", Assert.Single(overview.BulkActions).Label.Nl);
        var group = Assert.Single(data.Groups!, group => group.Rows.Length > 0);
        Assert.Equal("Shared", group.Title.Nl);
        Assert.Equal("Progress", Assert.Single(group.Columns).Title.Nl);
        var row = Assert.Single(group.Rows);
        var progress = Assert.IsType<ProgressInformationDto>(Assert.Single(row.Values).Value);
        Assert.Equal("Samen uploaden", progress.Text.En);
        Assert.Equal("Samen uploaden", progress.Text.Nl);
        Assert.Equal("Before", api.Core.Student.CurrentStep);
    }

    [Fact]
    public async Task CompletedProgress_DoesNotUseAnEarlierLocalEventDate()
    {
        var api = new LinkedStepApiSetup(finalImport: true);
        api.Core.Complete("Uploaded", 20);
        api.Core.Complete("Assessed", 21);
        var context = await api.Core.Resolver.Resolve(api.Core.Student, default);

        var progress = StepProgressResolver.ResolveProgress(api.Core.Model.WorkflowDefinitions["Individual"],
            null, context, api.Core.Model.GetCompletionDate(api.Core.Student, context));

        Assert.Contains("21/06", progress.Text.En);
        Assert.DoesNotContain("01/06", progress.Text.En);
    }

    [Fact]
    public async Task PersonalOverview_UsesTheSharedStateOnItsFirstRead()
    {
        var api = new LinkedStepApiSetup();
        api.Core.Complete("Uploaded", 20);
        api.Core.Complete("Assessed", 21);
        api.Core.Repository.Setup(repo => repo.GetByFilter(
                It.IsAny<MongoDB.Driver.FilterDefinition<WorkflowInstance>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([api.Core.Student]);
        var user = await api.Users.Object.GetCurrentUser(default);

        var dto = await new PersonalInstanceService(api.Core.Model, api.Instances, api.Core.Repository.Object,
                api.Rights)
            .GetInstances(user!, default);

        Assert.Equal("After", Assert.Single(dto.Instances).CurrentStep);
        Assert.Equal("Before", api.Core.Student.CurrentStep);
    }

    [Fact]
    public async Task PersonalOverview_LocalizesEachRowAndUsesTheFirstMatchingWorkflowForTheRoleFilter()
    {
        var api = new LinkedStepApiSetup();
        var shared = api.Core.Model.WorkflowDefinitions["Shared"];
        shared.Languages = ["en"];
        shared.Title = new("Shared project", "Gedeeld project");
        shared.Steps[0].Progress = [new ProgressInformation { Text = new("Joint upload", "Samen uploaden") }];
        var individual = api.Core.Model.WorkflowDefinitions["Individual"];
        individual.Languages = ["nl"];
        individual.Title = new("Individual project", "Individueel project");
        individual.Roles.Single(role => role.Name == "Student").Title = new("Individual student", "Eigen student");
        individual.InfoCards =
        [
            new InfoCard
            {
                Type = InfoCardType.RelatedUsers,
                Groups =
                [
                    new RelatedUserGroup
                    {
                        Name = "default",
                        Users = [new RelatedUser { Property = "Student", Text = new("Student", "Deelnemer") }]
                    }
                ]
            }
        ];
        api.Core.Source.CurrentStep = "Upload";
        api.Core.Student.CreatedOn = api.Core.Source.CreatedOn.AddDays(1);
        api.Core.Repository.Setup(repo => repo.GetByFilter(
                It.IsAny<MongoDB.Driver.FilterDefinition<WorkflowInstance>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([api.Core.Source, api.Core.Student]);
        var user = await api.Users.Object.GetCurrentUser(default);

        var data = await new PersonalInstanceService(api.Core.Model, api.Instances, api.Core.Repository.Object,
            api.Rights).GetInstances(user!, default);

        var sharedRow = Assert.Single(data.Instances, row => row.WorkflowDefinition == "Shared");
        Assert.Equal("Shared project", sharedRow.WorkflowDefinitionTitle.Nl);
        Assert.Equal("Joint upload", sharedRow.Progress.Text.Nl);
        var individualRow = Assert.Single(data.Instances, row => row.WorkflowDefinition == "Individual");
        Assert.Equal("Individueel project", individualRow.WorkflowDefinitionTitle.En);
        Assert.Equal("Samen uploaden", individualRow.Progress.Text.En);
        Assert.Equal("Deelnemer", Assert.Single(Assert.Single(individualRow.Staff).Roles).En);
        Assert.Equal("Eigen student", Assert.Single(data.Roles).Title.En);
    }

    [Theory]
    [InlineData(true, "Joint assessment")]
    [InlineData(false, "Shared step")]
    public async Task CurrentStepField_OnlyShowsTheSourceTitleWhenTheViewerCanAccessIt(bool canView, string title)
    {
        var api = new LinkedStepApiSetup(sourceAccess: canView);
        api.Core.Model.WorkflowDefinitions["Individual"].Fields = [new Field { Property = "CurrentStep" }];
        api.Core.Complete("Uploaded", 20);

        var dto = await api.Factory.Create(api.Core.Student, default);

        Assert.Equal(title, Assert.IsType<BilingualString>(Assert.Single(dto.Fields).Value).En);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OverviewProgress_OnlyRendersSourceValuesWhenTheViewerCanAccessTheSource(bool canView)
    {
        var api = new LinkedStepApiSetup(sourceAccess: canView);
        var sourceDefinition = api.Core.Model.WorkflowDefinitions["Shared"];
        sourceDefinition.Properties.Add(new StringPropertyDefinition { Name = "SourceSecret", Type = "String" });
        sourceDefinition.Steps[0].Progress = [new ProgressInformation { Text = "Source says {{ SourceSecret }}" }];
        api.Core.Source.Properties["SourceSecret"] = "protected-value";
        api.Core.Repository.Setup(repo => repo.GetByWorkflowDefinition("Individual",
                It.IsAny<MongoDB.Driver.FilterDefinition<WorkflowInstance>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([api.Core.Student]);
        api.Core.Repository.Setup(repo => repo.GetByFilter(
                It.IsAny<MongoDB.Driver.FilterDefinition<WorkflowInstance>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([api.Core.Student]);
        var screens = new ScreenDataService(api.Core.Model, api.Instances, api.Core.Repository.Object,
            new InstanceAuthorizationFilterService(api.Rights, api.Core.Model, api.Users.Object,
                api.Core.Repository.Object), api.Rights);

        var screen = await screens.GetScreenData("Overview", "Individual", default);
        var row = Assert.Single(Assert.Single(screen.Groups!, group => group.Rows.Length > 0).Rows);
        var screenProgress = Assert.IsType<ProgressInformationDto>(Assert.Single(row.Values).Value);
        var user = await api.Users.Object.GetCurrentUser(default);
        var personal = await new PersonalInstanceService(api.Core.Model, api.Instances, api.Core.Repository.Object,
                api.Rights)
            .GetInstances(user!, default);

        Assert.Equal(canView, screenProgress.Text.En.Contains("protected-value", StringComparison.Ordinal));
        Assert.Equal(canView,
            Assert.Single(personal.Instances).Progress.Text.En.Contains("protected-value", StringComparison.Ordinal));
        Assert.Equal("SharedUpload", Assert.Single(personal.Instances).CurrentStep);
    }
}

internal sealed class LinkedStepApiSetup
{
    public LinkedStepTestSetup Core { get; }
    public Mock<IUserService> Users { get; } = new();
    public RightsService Rights { get; }
    public InstanceService Instances { get; }
    public WorkflowInstanceDtoFactory Factory { get; }

    public LinkedStepApiSetup(bool sourceAccess = true, bool finalImport = false, string[]? participants = null,
        Dictionary<string, string>? files = null)
    {
        files ??= LinkedStepConfigurationTests.Files();
        if (participants != null)
        {
            files["Shared/Entity.yaml"] +=
                "\n  - name: Members\n    type: '[User]'\n  - name: Supervisor\n    type: User";
            files["Individual/Steps/SharedUpload.yaml"] +=
                "\n  participants: [" + string.Join(", ", participants) + "]";
        }

        files["Common/Roles/Registered.yaml"] = "name: Registered";
        files["Common/Roles/Student.yaml"] = "name: Student";
        files["Individual/Actions.yaml"] = "globalActions:\n  - type: View\n    roles: [Registered, Student]";
        if (sourceAccess) files.TryAdd("Shared/Actions.yaml", files["Individual/Actions.yaml"]);
        var groups = new List<string>
        {
            "      - name: before\n        title: Before\n        steps: [Before]",
            "      - name: shared\n        title: Shared\n        steps: [SharedUpload, SharedAssessment]"
        };
        if (!finalImport)
            groups.Add("      - name: after\n        title: After\n        steps: [After]");
        files["Individual/Screens/Overview.yaml"] =
            "name: Overview\ncolumns:\n  - type: CurrentStep\ngrouping:\n  groups:\n" +
            string.Join("\n", groups);
        if (finalImport)
            files["Individual/Entity.yaml"] = files["Individual/Entity.yaml"].Replace(
                "[Before, SharedUpload, SharedAssessment, After]", "[Before, SharedUpload, SharedAssessment]");
        Core = new LinkedStepTestSetup(files);
        Core.Repository.Setup(repo => repo.GetAllByType(It.IsAny<string>(),
            It.IsAny<Dictionary<string, string>>(), It.IsAny<BsonDocument?>(),
            It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var student = new User { Id = ObjectId.GenerateNewId().ToString(), UserName = "a", DisplayName = "Student A" };
        Core.Source.Properties["Student"] = new BsonArray { InstanceUser.FromUser(student).ToBsonDocument() };
        Core.Student.Properties["Student"] = InstanceUser.FromUser(student).ToBsonDocument();
        Users.Setup(service => service.GetRolesOfCurrentUser()).ReturnsAsync(Array.Empty<string>());
        Users.Setup(service => service.GetCurrentUser(It.IsAny<CancellationToken>())).ReturnsAsync(student);
        Rights = new RightsService(Core.Model, Users.Object, Core.Repository.Object, Core.Resolver);
        var layouts = new Mock<IMailLayoutResolver>();
        layouts.Setup(service => service.Resolve(It.IsAny<string?>())).Returns(Mock.Of<IMailLayout>());
        Instances = new InstanceService(Core.Repository.Object, Core.Model, Users.Object, Rights,
            UnitTestsHelpers.CreateMailBuilder(layouts.Object), Core.Enricher, Core.Resolver);
        var events = new Mock<IInstanceEventRepository>();
        events.Setup(service =>
                service.GetEventLogEntriesForInstance(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var workflows = new WorkflowInstanceService(Core.Model, Core.Repository.Object,
            Mock.Of<IInstanceJournalService>(), events.Object, Users.Object, Mock.Of<IUserRepository>());
        var submissions = new SubmissionDtoFactory(new ArtifactTokenService(UnitTestsHelpers.TestS3Config),
            Core.Model, Instances, Rights);
        var undo = new UndoService(events.Object, Mock.Of<IJobRepository>(), Core.Repository.Object,
            Instances, Rights, Core.Model);
        Factory = new WorkflowInstanceDtoFactory(Instances, Core.Model, submissions, Rights,
            new StepVersionService(Core.Model), new StepProgressResolver(Core.Model), workflows,
            NullLogger<WorkflowInstanceDtoFactory>.Instance, undo);
    }
}