using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using UvA.Workflow.Api.Infrastructure;
using UvA.Workflow.Api.Submissions;
using UvA.Workflow.Api.Submissions.Dtos;
using UvA.Workflow.Api.WorkflowInstances.Dtos;
using UvA.Workflow.Events;
using UvA.Workflow.Infrastructure;
using UvA.Workflow.Journaling;
using UvA.Workflow.Organizations;
using UvA.Workflow.Persistence;
using UvA.Workflow.Submissions;
using UvA.Workflow.Tests.Controllers.Helpers;
using UvA.Workflow.Tests.Helpers;
using UvA.Workflow.Users;
using UvA.Workflow.Versioning;
using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.Tests.Controllers;

public class SubmissionsControllerTests : ControllerTestsBase
{
    private readonly SubmissionService _submissionService;
    private readonly SubmissionDtoFactory _submissionDtoFactory;
    private readonly WorkflowInstanceDtoFactory _workflowInstanceDtoFactory;
    private readonly DummyAnswerGenerator _dummyAnswerGenerator;
    private readonly AnswerService _answerService;

    public SubmissionsControllerTests()
    {
        _submissionService =
            new SubmissionService(_modelService, _instanceService,
                _instanceJournalServiceMock.Object, _jobService, _effectService);
        _submissionDtoFactory =
            new SubmissionDtoFactory(new ArtifactTokenService(UnitTestsHelpers.TestS3Config), _modelService,
                _instanceService, _rightsService);
        _workflowInstanceDtoFactory =
            new WorkflowInstanceDtoFactory(
                _instanceService,
                _modelService,
                _submissionDtoFactory,
                _rightsService,
                new StepVersionService(_modelService),
                new StepProgressResolver(_modelService),
                _workflowInstanceService,
                _loggerFactory.CreateLogger<WorkflowInstanceDtoFactory>(),
                _undoService);
        _answerService = new AnswerService(
            _modelService,
            _instanceService,
            _rightsService,
            _artifactServiceMock.Object,
            new AnswerConversionService(_userServiceMock.Object, _userRepoMock.Object),
            _workflowInstanceService,
            _instanceEventService.Object,
            _instanceJournalServiceMock.Object,
            _userServiceMock.Object,
            _externalUserServiceMock.Object);
        _dummyAnswerGenerator = new DummyAnswerGenerator();
    }

    [Theory]
    [InlineData("Coordinator")]
    [InlineData("Student")]
    public async Task Submissions_GetSubmission_AllowWithViewRights(string role)
    {
        // Arrange
        const string submissionId = "Start";
        var (controller, instance) = BuildControllerWithRoles([role],
            b => b.WithId(submissionId).AsCompleted(DateTime.Now));
        var definition = _modelService.WorkflowDefinitions[instance.WorkflowDefinition];
        definition.Roles.Single(candidate => candidate.Name == "Coordinator").Actions.Add(new()
        {
            Type = RoleAction.ViewMessages, Form = submissionId, PropertyDefinition = "Title"
        });

        // Act
        var result = await controller.GetSubmission(instance.Id, submissionId, null, _ct);

        //Assert
        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var payload = Assert.IsType<SubmissionDto>(okResult.Value);
        Assert.Equal(submissionId, payload.Id);
        Assert.Equal(instance.Id, payload.InstanceId);
        Assert.Equal(submissionId, payload.FormName);
        Assert.NotNull(payload.Form);
        Assert.NotNull(payload.Answers);
        var title = Assert.Single(payload.Form.Pages.SelectMany(page => page.Elements),
            element => element.Question?.Name == "Title").Question!;
        Assert.Equal(new QuestionMessagesDto(instance.Id, "Title", CanView: role == "Coordinator", CanAdd: false),
            title.Messages);
    }

    [Fact]
    public async Task Submissions_GetSubmission_AllowWithSubmitRights()
    {
        // Arrange
        const string submissionId = "Start";
        var (controller, instance) = BuildControllerWithRoles(["Student"], submissionId);

        // Act
        var result = await controller.GetSubmission(instance.Id, submissionId, null, _ct);

        //Assert
        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var payload = Assert.IsType<SubmissionDto>(okResult.Value);
        Assert.Equal(submissionId, payload.Id);
        Assert.Equal(instance.Id, payload.InstanceId);
        Assert.Equal(submissionId, payload.FormName);
        Assert.NotNull(payload.Form);
        Assert.NotNull(payload.Answers);
    }

    [Fact]
    public async Task Submissions_ExpiredHardDeadline_RejectsDraftReadAndSubmitBeforeLoadingHistory()
    {
        var (controller, instance) = BuildControllerWithRoles(["Student"], "Start");
        _modelService.WorkflowDefinitions["Project"].AllSteps.Single(s => s.Name == "Start").Deadline =
            new Deadline { Type = DeadlineType.Hard, Date = "=2000-01-01" };

        await Assert.ThrowsAsync<ForbiddenWorkflowActionException>(() =>
            controller.GetSubmission(instance.Id, "Start", null, _ct));
        await Assert.ThrowsAsync<ForbiddenWorkflowActionException>(() =>
            controller.SubmitSubmission(instance.Id, "Start", _ct));
        _instanceJournalServiceMock.Verify(j => j.GetInstanceJournal(instance.Id, false, _ct), Times.Never);
    }

    [Fact]
    public async Task Submissions_ExpiredHardDeadline_AllowsSubmittedReadWithStepViewRights()
    {
        var (controller, instance) = BuildControllerWithRoles(["Student"],
            b => b.WithId("Start").AsCompleted(new DateTime(1999, 1, 1)));
        var step = _modelService.WorkflowDefinitions["Project"].AllSteps.Single(s => s.Name == "Start");
        step.Deadline = new Deadline { Type = DeadlineType.Hard, Date = "=2000-01-01" };
        // The form was submitted, but the step still awaits another event.
        step.Ends = new Condition { Event = "NeverCompleted" };
        _modelService.Roles["Student"].Actions =
        [
            new() { Type = RoleAction.View, Form = "Start", Steps = ["Start"] },
            new() { Type = RoleAction.Edit, Form = "Start", Steps = ["Start"] },
            new() { Type = RoleAction.Submit, Form = "Start", Steps = ["Start"] }
        ];
        Assert.True(step.HasPassedHardDeadline(_modelService.CreateContext(instance)));

        var result = await controller.GetSubmission(instance.Id, "Start", null, _ct);

        var payload = Assert.IsType<SubmissionDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal("Start", payload.FormName);
        Assert.Empty(payload.Permissions);
        await Assert.ThrowsAsync<ForbiddenWorkflowActionException>(() =>
            controller.SubmitSubmission(instance.Id, "Start", _ct));
    }

    [Theory]
    [InlineData("Coordinator", true)]
    [InlineData("Unknown", false)]
    public async Task Submissions_ExpiredHardDeadline_HistoricalAccessRequiresViewRightsAndReturnsNoPermissions(
        string role, bool permitted)
    {
        var (controller, instance) = BuildControllerWithRoles([role], "Start");
        _modelService.WorkflowDefinitions["Project"].AllSteps.Single(s => s.Name == "Start").Deadline =
            new Deadline { Type = DeadlineType.Hard, Date = "=2000-01-01" };

        if (!permitted)
        {
            await Assert.ThrowsAsync<ForbiddenWorkflowActionException>(() =>
                controller.GetSubmission(instance.Id, "Start", 1, _ct));
            return;
        }

        var result = await controller.GetSubmission(instance.Id, "Start", 1, _ct);

        var payload = Assert.IsType<SubmissionDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Empty(payload.Permissions);
    }

    [Fact]
    public async Task Submissions_GetSubmission_LiveRequestIncludesGroupedAnswerHistory()
    {
        const string submissionId = "Start";
        var submittedAt = DateTime.UtcNow.AddMinutes(-10);
        var (controller, instance) = BuildControllerWithRoles(["Coordinator"],
            b => b.WithId(submissionId).AsCompleted(submittedAt), "Start",
            ("EC", _ => 12));
        var change = PropertyChangeEntry.Create("EC", 6, UnitTestsHelpers.AdminUser);
        _instanceJournalServiceMock
            .Setup(service => service.GetInstanceJournal(instance.Id, false, _ct))
            .ReturnsAsync(new InstanceJournalEntry { PropertyChanges = [change] });
        _eventRepoMock
            .Setup(repository => repository.GetEventLogEntriesForInstance(instance.Id, _ct))
            .ReturnsAsync(
            [
                new InstanceEventLogEntry
                {
                    WorkflowInstanceId = instance.Id,
                    EventId = submissionId,
                    Timestamp = submittedAt,
                    EventDate = submittedAt,
                    Operation = EventLogOperation.Create
                }
            ]);

        var result = await controller.GetSubmission(instance.Id, submissionId, null, _ct);

        var payload = Assert.IsType<SubmissionDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        var ec = payload.Answers.Single(answer => answer.QuestionName == "EC");
        Assert.Single(ec.Changes!);
    }

    [Fact]
    public async Task Submissions_SubmitSubmission_DeniedOnInvalidForm()
    {
        // Arrange
        const string submissionId = "Start";
        var (controller, instance) = BuildControllerWithRoles(["Student"], submissionId);

        // Act
        var result = await controller.SubmitSubmission(instance.Id, submissionId, _ct);

        //Assert
        var actionResult = Assert.IsType<ActionResult<SubmitSubmissionResult>>(result);
        var unprocessableResult = Assert.IsType<UnprocessableEntityObjectResult>(actionResult.Result);

        Assert.Equal(StatusCodes.Status422UnprocessableEntity, unprocessableResult.StatusCode);
    }

    [Fact]
    public async Task DateBounds_RetainedAnswerDoesNotBlockSubmissionWhenQuestionConditionIsFalse()
    {
        var (controller, instance) = BuildControllerWithRoles(["Student"], "Start", "Start", RequiredStartProperties());
        var end = Assert.IsType<DatePropertyDefinition>(_modelService.GetProperty(instance, "EndDate"));
        end.MaxDate = "2056-12-31";
        end.Condition = new Condition { Event = new EventCondition { Id = "Start" } };

        var result = await controller.SubmitSubmission(instance.Id, "Start", _ct);

        Assert.IsType<OkObjectResult>(result.Result);
    }

    [Fact]
    public async Task DateBounds_SaveRetainsInvalidAnswerAndSubmitRejectsItUntilSourceIsCleared()
    {
        var (controller, instance) = BuildControllerWithRoles(["Student"], "Start", "Start", RequiredStartProperties());
        var start = Assert.IsType<DatePropertyDefinition>(_modelService.GetProperty(instance, "StartDate"));
        var end = Assert.IsType<DatePropertyDefinition>(_modelService.GetProperty(instance, "EndDate"));
        start.Type = "Date";
        end.Type = "Date";
        end.MinDate = "StartDate";
        end.MaxDate = "addDays(StartDate, 30)";
        start.DependentQuestions.Add(end);
        var answers = new AnswersController(_answerService, _rightsService, _submissionDtoFactory,
            _instanceService, _modelService, _workflowInstanceRepoMock.Object, _workflowInstanceService,
            _workflowInstanceDtoFactory);

        var originalEnd = instance.GetProperty("EndDate")!.ToUniversalTime();
        var update = await SaveStart("2057-01-02");
        var raw = Assert.Single(update.Answers, a => a.QuestionName == "EndDate");
        var saved = Assert.Single(update.Submission.Answers, a => a.QuestionName == "EndDate");
        Assert.Equal(new DateOnly(2057, 1, 2), raw.MinDate);
        Assert.Equal(new DateOnly(2057, 2, 1), saved.MaxDate);
        Assert.NotNull(saved.ValidationError);
        Assert.Equal(saved.ValidationError.En, raw.ValidationError?.En);
        Assert.Equal(originalEnd, saved.Value!.Value.GetDateTime().ToUniversalTime());

        var rejected = await controller.SubmitSubmission(instance.Id, "Start", _ct);
        var invalid = Assert.IsType<UnprocessableEntityObjectResult>(rejected.Result);
        var failure = Assert.IsType<SubmitSubmissionResult>(invalid.Value);
        var error = Assert.Single(failure.ValidationErrors!);
        Assert.Equal("EndDate", error.QuestionName);
        Assert.Equal(saved.ValidationError.En, error.ValidationMessage.En);
        Assert.Null(failure.Submission.DateSubmitted);

        var cleared = await SaveStart(null);
        var open = Assert.Single(cleared.Submission.Answers, a => a.QuestionName == "EndDate");
        Assert.Null(open.MinDate);
        Assert.Null(open.MaxDate);
        Assert.Null(open.ValidationError);
        Assert.Equal(saved.Value.Value.GetDateTime(), open.Value?.GetDateTime());
        var accepted = await controller.SubmitSubmission(instance.Id, "Start", _ct);
        Assert.IsType<OkObjectResult>(accepted.Result);

        async Task<SaveAnswerResponse> SaveStart(string? value)
        {
            var result = await answers.SaveAnswer(instance.Id, "Start", "StartDate",
                new SaveAnswerRequest(JsonSerializer.SerializeToElement(value)), _ct);
            return Assert.IsType<SaveAnswerResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        }
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task Submissions_SubmitSubmission_RejectsUncheckedRequiredCheck(bool? value, bool dutchOnly)
    {
        IncludeCheckInStartForm();
        const string submissionId = "Start";
        var (controller, instance) = BuildControllerWithRoles(["Student"], submissionId, "Start",
            RequiredStartProperties());
        if (dutchOnly)
            _modelService.WorkflowDefinitions[instance.WorkflowDefinition].Languages = ["nl"];
        instance.Properties["CanBePublished"] = value.HasValue ? new BsonBoolean(value.Value) : BsonNull.Value;

        var result = await controller.SubmitSubmission(instance.Id, submissionId, _ct);

        var response = Assert.IsType<UnprocessableEntityObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, response.StatusCode);
        var payload = Assert.IsType<SubmitSubmissionResult>(response.Value);
        Assert.False(payload.Success);
        var error = Assert.Single(payload.ValidationErrors!);
        Assert.Equal("CanBePublished", error.QuestionName);
        Assert.Equal(dutchOnly ? "Verplicht veld" : "Required field", error.ValidationMessage.En);
        Assert.Equal("Verplicht veld", error.ValidationMessage.Nl);
        Assert.Null(payload.Submission.DateSubmitted);
        _instanceJournalServiceMock.Verify(service => service.IncrementVersion(instance.Id, _ct), Times.Never);
    }

    [Fact]
    public async Task Submissions_SubmitSubmission_RejectsMissingRequiredCheck()
    {
        IncludeCheckInStartForm();
        const string submissionId = "Start";
        var (controller, instance) = BuildControllerWithRoles(["Student"], submissionId, "Start",
            RequiredStartProperties());
        instance.Properties.Remove("CanBePublished");

        var result = await controller.SubmitSubmission(instance.Id, submissionId, _ct);

        var response = Assert.IsType<UnprocessableEntityObjectResult>(result.Result);
        var payload = Assert.IsType<SubmitSubmissionResult>(response.Value);
        Assert.Equal("CanBePublished", Assert.Single(payload.ValidationErrors!).QuestionName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Submissions_SubmitSubmission_AllowsUncheckedOptionalOrHiddenCheck(bool hidden)
    {
        IncludeCheckInStartForm();
        const string submissionId = "Start";
        var question = _modelService.WorkflowDefinitions["Project"].Properties
            .Single(q => q.Name == "CanBePublished");
        if (hidden)
            question.Condition = new Condition { Event = new EventCondition { Id = "Start" } };
        else
            question.Type = "Check";
        var (controller, instance) = BuildControllerWithRoles(["Student"], submissionId, "Start",
            RequiredStartProperties());
        instance.Properties["CanBePublished"] = false;

        var result = await controller.SubmitSubmission(instance.Id, submissionId, _ct);

        var response = Assert.IsType<OkObjectResult>(result.Result);
        Assert.True(Assert.IsType<SubmitSubmissionResult>(response.Value).Success);
        Assert.False(instance.Properties["CanBePublished"].AsBoolean);
    }

    [Fact]
    public async Task Submissions_SubmitSubmission_AllowedWithValidForm()
    {
        IncludeCheckInStartForm();
        // Arrange
        const string submissionId = "Start";

        // Supply the instance with a full list of properties
        var (controller, instance) = BuildControllerWithRoles(["Student"], submissionId, "Start",
            ("Title", _ => "Title"),
            ("Subject", _ => "Subject"),
            ("Description", _ => new BsonDocument
            {
                { "ArtifactId", "ArtifactId" },
                { "Name", "Name" }
            }),
            ("Examiner", _ => new BsonDocument()),
            ("Reviewer", _ => new BsonDocument()),
            ("Supervisor", _ => new BsonDocument()),
            ("StartDate", _ => new DateTime(2056, 01, 01, 9, 0, 0, DateTimeKind.Utc)),
            ("EndDate", _ => new DateTime(2057, 01, 01, 9, 0, 0, DateTimeKind.Utc)),
            ("Deadline", _ => new DateTime(2058, 01, 01, 9, 0, 0, DateTimeKind.Utc)),
            ("CanBePublished", _ => true),
            ("EC", _ => 1)
        );

        // Act
        var result = await controller.SubmitSubmission(instance.Id, submissionId, _ct);

        // Assert
        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var submissionResult = Assert.IsType<SubmitSubmissionResult>(okResult.Value);

        Assert.True(submissionResult.Success);
        Assert.True(submissionResult.Success);
        Assert.NotNull(submissionResult.Submission);
        Assert.Equal(submissionId, submissionResult.Submission.Id);
        Assert.Equal(instance.Id, submissionResult.Submission.InstanceId);
        Assert.NotNull(submissionResult.UpdatedInstance);
        Assert.Null(submissionResult.ValidationErrors);
    }

    [Fact]
    public async Task Submissions_SubmitSubmission_UsesConfiguredSubmittedWhen_WhenFormEventIsNotEmitted()
    {
        const string submissionId = "Start";
        const string markerEventId = "SubmittedByEffect";
        ConfigureAlternateSubmissionMarker(submissionId, markerEventId);

        var (controller, instance) = BuildControllerWithRoles(["Student"], submissionId, "Start",
            RequiredStartProperties());

        var result = await controller.SubmitSubmission(instance.Id, submissionId, _ct);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var submissionResult = Assert.IsType<SubmitSubmissionResult>(okResult.Value);

        Assert.True(submissionResult.Success);
        Assert.Null(instance.Events[submissionId].Date);
        Assert.Equal(instance.Events[markerEventId].Date, submissionResult.Submission.DateSubmitted);
    }

    [Fact]
    public async Task Submissions_SubmitSubmission_ThrowsWhenNoSubmissionMarkerIsActivated()
    {
        const string submissionId = "Start";
        ConfigureAlternateSubmissionMarker(submissionId, "SubmittedByEffect", emitOnSubmit: false);

        var (controller, instance) = BuildControllerWithRoles(["Student"], submissionId, "Start",
            RequiredStartProperties());

        var exception = await Assert.ThrowsAsync<InvalidWorkflowStateException>(() =>
            controller.SubmitSubmission(instance.Id, submissionId, _ct));

        Assert.Contains("did not activate any submission event", exception.Message);
    }

    [Fact]
    public async Task Submissions_SubmitSubmission_DeniesDuplicateSubmit_WhenConfiguredMarkerIsActive()
    {
        const string submissionId = "Start";
        const string markerEventId = "SubmittedByEffect";
        ConfigureAlternateSubmissionMarker(submissionId, markerEventId);

        var (controller, instance) = BuildControllerWithRoles(["Student"], submissionId, "Start",
            RequiredStartProperties());
        instance.Events[markerEventId] = new InstanceEvent
        {
            Id = markerEventId,
            Date = DateTime.UtcNow.AddMinutes(-5)
        };

        await Assert.ThrowsAsync<InvalidWorkflowStateException>(() =>
            controller.SubmitSubmission(instance.Id, submissionId, _ct));
    }

    [Fact]
    public async Task Submissions_SubmitSubmission_AllowsResubmission_WhenConfiguredMarkerIsSuppressed()
    {
        const string submissionId = "Start";
        const string markerEventId = "SubmittedByEffect";
        const string suppressingEventId = "RejectedAfterSubmit";
        ConfigureAlternateSubmissionMarker(submissionId, markerEventId, suppressingEventId);

        var (controller, instance) = BuildControllerWithRoles(["Student"], submissionId, "Start",
            RequiredStartProperties());
        instance.Events[markerEventId] = new InstanceEvent
        {
            Id = markerEventId,
            Date = DateTime.UtcNow.AddMinutes(-10)
        };
        instance.Events[suppressingEventId] = new InstanceEvent
        {
            Id = suppressingEventId,
            Date = DateTime.UtcNow.AddMinutes(-5)
        };

        var result = await controller.SubmitSubmission(instance.Id, submissionId, _ct);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var submissionResult = Assert.IsType<SubmitSubmissionResult>(okResult.Value);

        Assert.True(submissionResult.Success);
        Assert.True(EventSuppressionHelper.IsEventActive(markerEventId, instance,
            _modelService.WorkflowDefinitions[instance.WorkflowDefinition]));
    }

    [Fact]
    public async Task GetAllowedSubmissions_UsesConfiguredSubmittedWhenEvents()
    {
        const string submissionId = "Start";
        const string markerEventId = "SubmittedByEffect";
        ConfigureAlternateSubmissionMarker(submissionId, markerEventId);
        MockCurrentUser("Student");

        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Start")
            .WithEvents(b => b.WithId(submissionId))
            .WithEvent(markerEventId, DateTime.UtcNow.AddMinutes(-1))
            .Build();

        var submissions = (await _instanceService.GetAllowedSubmissions(instance, _ct)).ToArray();

        var submission = Assert.Single(submissions);
        Assert.Equal(submissionId, submission.Form.Name);
        Assert.Equal(instance.Events[markerEventId].Date, submission.SubmissionState.DateSubmitted);
    }

    [Theory]
    [InlineData("Coordinator", "Start")]
    [InlineData("Student", "Upload")]
    public async Task Submissions_SubmitSubmission_ThrowsForbiddenException(string role, string stepName)
    {
        // Arrange
        const string submissionId = "Start";
        var (controller, instance) = BuildControllerWithRoles([role], submissionId, stepName);

        // Act and Assert
        await Assert.ThrowsAsync<ForbiddenWorkflowActionException>(() =>
            controller.SubmitSubmission(instance.Id, submissionId, _ct));
    }

    [Fact]
    public async Task Submissions_SubmitSubmission_ReturnsUnauthorized_WhenNoCurrentUser()
    {
        const string submissionId = "Start";
        var (controller, instance) = BuildControllerWithRoles(["Student"], submissionId);

        _userServiceMock.Setup(s => s.GetCurrentUser(It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);

        var result = await controller.SubmitSubmission(instance.Id, submissionId, _ct);

        Assert.IsType<UnauthorizedResult>(result.Result);
        _instanceJournalServiceMock.Verify(s => s.IncrementVersion(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task GenerateDummyData_FillsRequiredFileQuestionsOnly()
    {
        var (controller, instance) = BuildControllerWithRoles(["SystemAdmin"], "Start");
        _userServiceMock.Setup(s => s.AddOrUpdateUser(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<Organization?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UnitTestsHelpers.AdminUser);

        await controller.GenerateDummyData(instance.Id, "Start", _ct);

        var description = ArtifactInfo.FromBson(instance.Properties["Description"]);
        Assert.NotNull(description);
        Assert.Equal("dummy-file.pdf", description.Name);
        Assert.False(instance.Properties.ContainsKey("TestDocument"));
        _artifactServiceMock.Verify(
            service => service.SaveArtifact(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(),
                It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task GenerateDummyData_FillsRequiredReferenceWithPossibleChoice()
    {
        var (controller, instance) = BuildControllerWithRoles(["SystemAdmin"], "Start");
        MockAddOrUpdateUser();
        IncludeCourseInStartForm();
        instance.Properties.Remove("Course");
        var courses = new[] { "Course A", "Course B" }
            .Select(name => new WorkflowInstanceBuilder()
                .With(workflowDefinition: "Course", currentStep: "Start")
                .WithProperties(("Name", b => b.Value(name)))
                .Build())
            .ToList();
        MockContextChoices(courses);

        await controller.GenerateDummyData(instance.Id, "Start", _ct);

        var courseId = instance.Properties["Course"].AsString;
        Assert.Contains(courses, course => course.Id == courseId);
    }

    [Fact]
    public async Task GenerateDummyData_SkipsReferenceWhenNoChoices()
    {
        var (controller, instance) = BuildControllerWithRoles(["SystemAdmin"], "Start");
        MockAddOrUpdateUser();
        IncludeCourseInStartForm();
        instance.Properties.Remove("Course");
        MockContextChoices([]);

        await controller.GenerateDummyData(instance.Id, "Start", _ct);

        Assert.False(instance.Properties.ContainsKey("Course"));
    }

    [Fact]
    public async Task GenerateDummyData_SkipsQuestionsOnPagesExcludedBySources()
    {
        var (controller, instance) =
            BuildControllerWithRoles(["SystemAdmin"], "AssessmentSupervisor", "AssessmentSupervisor");
        var assessmentForm = _modelService.WorkflowDefinitions["Assessment"]
            .Forms.Single(form => form.Name == "Assessment");

        assessmentForm.Pages.Single(page => page.Name == "Consent").Sources = ["AssessmentReviewer"];

        await controller.GenerateDummyData(instance.Id, "AssessmentSupervisor", _ct);

        Assert.Null(instance.GetProperty("AssessmentSupervisor", "Consent"));
    }

    [Fact]
    public async Task GenerateDummyData_SkipsQuestionsWhenPageConditionIsNotMet()
    {
        var (controller, instance) =
            BuildControllerWithRoles(["SystemAdmin"], "AssessmentSupervisor", "AssessmentSupervisor");
        var form = _modelService.WorkflowDefinitions["Assessment"].Forms.Single(f => f.Name == "Assessment");
        form.Pages.Single(page => page.Name == "Consent").Condition = new() { Event = "NeverCompleted" };

        await controller.GenerateDummyData(instance.Id, "AssessmentSupervisor", _ct);

        Assert.Null(instance.GetProperty("AssessmentSupervisor", "Consent"));
    }

    [Fact]
    public async Task GenerateDummyData_FillsOnlyAuthorizedHiddenQuestions()
    {
        var (controller, instance) = BuildControllerWithRoles(["Impersonator", "Coordinator"], "Start");
        MockAddOrUpdateUser();
        ConfigureHiddenProperties("Start", "Title");

        await controller.GenerateDummyData(instance.Id, "Start", _ct);

        Assert.True(instance.Properties.ContainsKey("Title"));
        Assert.False(instance.Properties.ContainsKey("Description"));
    }

    private void MockAddOrUpdateUser() =>
        _userServiceMock.Setup(s => s.AddOrUpdateUser(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<Organization?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UnitTestsHelpers.AdminUser);

    private void MockContextChoices(List<WorkflowInstance> choices) =>
        _workflowInstanceRepoMock
            .Setup(r => r.GetByWorkflowDefinition(
                "Course",
                It.IsAny<FilterDefinition<WorkflowInstance>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(choices);

    private void IncludeCourseInStartForm()
    {
        var workflow = _modelService.WorkflowDefinitions["Project"];
        var page = workflow.Forms.Single(form => form.Name == "Start").Pages[0];
        var prop = workflow.Properties.Single(q => q.Name == "Course");
        page.PageElements = [.. page.PageElements, new PageElement { Question = prop.Name, QuestionDefinition = prop }];
    }

    [Theory]
    [InlineData("Start", "Title", true, false)]
    [InlineData("Start", "Description", false, true)]
    [InlineData("Start", null, true, true)]
    [InlineData("<All>", "Title", true, false)]
    [InlineData("<All>", null, true, true)]
    [InlineData(null, "Title", true, false)]
    [InlineData(null, null, false, false)]
    [InlineData("OtherForm", "Title", false, false)]
    public async Task Submissions_HiddenProperties_RespectPropertyAndFormScope(
        string? grantedForm, string? grantedProperty, bool titleVisible, bool descriptionVisible)
    {
        var (controller, instance) = BuildControllerWithRoles(["Coordinator"],
            b => b.WithId("Start").AsCompleted(DateTime.UtcNow), "Start",
            ("Title", _ => "Private title"), ("EC", _ => 6));
        ConfigureHiddenProperties(grantedForm, grantedProperty);
        instance.Properties["Description"] = new ArtifactInfo("private-file", "private.pdf").ToBsonDocument();

        foreach (var version in new int?[] { null, 0 })
        {
            var result = await controller.GetSubmission(instance.Id, "Start", version, _ct);
            var dto = Assert.IsType<SubmissionDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
            AssertHiddenAnswer(dto, "Title", titleVisible);
            AssertHiddenAnswer(dto, "Description", descriptionVisible);
            Assert.Equal(6, dto.Answers.Single(a => a.QuestionName == "EC").Value?.GetInt32());
        }

        var summary = (await _instanceService.GetAllowedSubmissions(instance, _ct))
            .Single(s => s.Form.Name == "Start");
        Assert.Equal(titleVisible, summary.QuestionStatus["Title"].IsVisible);
        Assert.Equal(descriptionVisible, summary.QuestionStatus["Description"].IsVisible);
    }

    [Fact]
    public async Task Submissions_HiddenProperties_SaveResponseDoesNotRevealOtherHiddenAnswers()
    {
        var (_, instance) = BuildControllerWithRoles(["Coordinator"],
            b => b.WithId("Start").AsCompleted(DateTime.UtcNow), "Start",
            ("Title", _ => "Private title"), ("EC", _ => 6));
        ConfigureHiddenProperties("Start", "Title");
        var definition = _modelService.WorkflowDefinitions["Project"];
        definition.Properties.Single(p => p.Name == "Title").DependentQuestions
            .Add(definition.Properties.Single(p => p.Name == "Description"));
        var controller = new AnswersController(_answerService, _rightsService, _submissionDtoFactory,
            _instanceService, _modelService, _workflowInstanceRepoMock.Object, _workflowInstanceService,
            _workflowInstanceDtoFactory);

        var result = await controller.SaveAnswer(instance.Id, "Start", "Title",
            new SaveAnswerRequest(Value: JsonSerializer.SerializeToElement("Updated title")), _ct);

        var response = Assert.IsType<SaveAnswerResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
        AssertHiddenAnswer(response.Submission, "Title", true);
        AssertHiddenAnswer(response.Submission, "Description", false);
        var update = Assert.Single(response.Answers, a => a.QuestionName == "Description");
        Assert.False(update.IsVisible);
        Assert.Null(update.Value);
    }

    [Theory]
    [InlineData(true, false, true, false, true)]
    [InlineData(false, true, true, true, false)]
    [InlineData(true, true, false, true, false)]
    public async Task Submissions_HistoricalHiddenRightsUseCurrentRolesAndSnapshotConditions(
        bool assignedNow, bool assignedThen, bool releasedThen, bool releasedNow, bool visible)
    {
        var (controller, instance) = BuildControllerWithRoles(["Student"],
            b => b.WithId("Start").AsCompleted(DateTime.UtcNow.AddMinutes(-10)), "Start",
            ("Title", _ => releasedNow ? "Released" : "Private"), ("EC", _ => 6));
        var user = InstanceUser.FromUser(UnitTestsHelpers.AdminUser).ToBsonDocument();
        instance.Properties["Supervisor"] = assignedNow ? user : BsonNull.Value;
        var definition = _modelService.WorkflowDefinitions["Project"];
        definition.Properties.Single(p => p.Name == "EC").Visibility = PropertyVisibility.Hidden;
        definition.Roles.Single(r => r.Name == "Supervisor").Actions.Add(new()
        {
            Type = RoleAction.ViewHidden, Form = "Start", PropertyDefinition = "EC",
            Condition = new() { Value = new() { Property = "Title", Equal = "=Released" } }
        });
        _instanceJournalServiceMock.Setup(s => s.GetInstanceJournal(instance.Id, false, _ct))
            .ReturnsAsync(new InstanceJournalEntry
            {
                InstanceId = instance.Id, CurrentVersion = 1,
                PropertyChanges =
                [
                    PropertyChangeEntry.Create("Supervisor", assignedThen ? user : BsonNull.Value,
                        UnitTestsHelpers.AdminUser),
                    PropertyChangeEntry.Create("Title", releasedThen ? "Released" : "Private",
                        UnitTestsHelpers.AdminUser)
                ]
            });
        _workflowInstanceRepoMock.Setup(r => r.GetById(instance.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => BsonSerializer.Deserialize<WorkflowInstance>(instance.ToBsonDocument()));

        var result = await controller.GetSubmission(instance.Id, "Start", version: 0, _ct);

        var dto = Assert.IsType<SubmissionDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        var grade = dto.Answers.Single(a => a.QuestionName == "EC");
        Assert.Equal(visible, grade.IsVisible);
        Assert.Equal(visible ? 6 : (int?)null, grade.Value?.GetInt32());
        Assert.Null(grade.Changes);
        Assert.Empty(dto.Permissions);
    }

    [Fact]
    public async Task Submissions_HistoricalViewRequiresViewBeyondTheHiddenPropertyGrant()
    {
        var (controller, instance) = BuildControllerWithRoles(["Coordinator"],
            b => b.WithId("Start").AsCompleted(DateTime.UtcNow));
        ConfigureHiddenProperties("Start", "Title");
        foreach (var role in _modelService.WorkflowDefinitions["Project"].Roles)
            role.Actions.RemoveAll(a => a.Type == RoleAction.View);

        await Assert.ThrowsAsync<ForbiddenWorkflowActionException>(() =>
            controller.GetSubmission(instance.Id, "Start", version: 0, _ct));
    }

    private void ConfigureHiddenProperties(string? form, string? property)
    {
        var definition = _modelService.WorkflowDefinitions["Project"];
        foreach (var name in new[] { "Title", "Description" })
            definition.Properties.Single(p => p.Name == name).Visibility = PropertyVisibility.Hidden;
        definition.Roles.Single(r => r.Name == "Coordinator").Actions.Add(new()
        {
            Type = RoleAction.ViewHidden, Form = form, PropertyDefinition = property
        });
    }

    private static void AssertHiddenAnswer(SubmissionDto dto, string question, bool visible)
    {
        var answer = dto.Answers.Single(a => a.QuestionName == question);
        Assert.Equal(visible, answer.IsVisible);
        if (visible) return;
        Assert.Null(answer.Value);
        Assert.Null(answer.Files);
        Assert.Null(answer.Changes);
        Assert.Null(answer.ValidationError);
        Assert.Null(answer.VisibleChoices);
    }

    private (SubmissionsController Controller, WorkflowInstance Instance) BuildControllerWithRoles(
        string[] roles, string submissionId, string stepName = "Start",
        params (string name, Func<PropertyBuilder, BsonValue> builder)[] props)
        => BuildControllerWithRoles(roles, b => b.WithId(submissionId), stepName, props);

    private (SubmissionsController Controller, WorkflowInstance Instance) BuildControllerWithRoles(
        string[] roles, Func<EventBuilder, EventBuilder> eventBuilder, string stepName = "Start",
        params (string name, Func<PropertyBuilder, BsonValue> builder)[] props)
    {
        var courseInstance = new WorkflowInstanceBuilder()
            .With("Course", "Start")
            .WithProperties(
                ("Name", _ => "CourseTitle"),
                ("ExternalId", _ => "DummyId"),
                ("Type", _ => "Course"),
                ("Coordinator", _ => new BsonDocument()))
            .Build();

        MockInstance(courseInstance);

        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: stepName)
            .WithEvents(eventBuilder)
            .WithProperties(("Course", _ => courseInstance.Id))
            .WithProperties(props)
            .Build();

        MockInstance(instance);
        MockEmptyEventLog(instance);
        MockCurrentUser(roles);
        MockEmptyRelatedInstanceLookups();

        var controller = new SubmissionsController(_userServiceMock.Object, _modelService, _rightsService,
            _submissionService, _workflowInstanceService, _submissionDtoFactory, _workflowInstanceDtoFactory,
            _answerService, _dummyAnswerGenerator, _instanceService);

        return (controller, instance);
    }

    private void IncludeCheckInStartForm()
    {
        var workflow = _modelService.WorkflowDefinitions["Project"];
        var page = workflow.Forms.Single(form => form.Name == "Start").Pages[0];
        var prop = workflow.Properties.Single(q => q.Name == "CanBePublished");
        page.PageElements = [.. page.PageElements, new PageElement { Question = prop.Name, QuestionDefinition = prop }];
    }

    private void ConfigureAlternateSubmissionMarker(string formName, string markerEventId,
        string? suppressingEventId = null, bool emitOnSubmit = true)
    {
        var workflowDef = _modelService.WorkflowDefinitions["Project"];
        var form = workflowDef.Forms.Single(f => f.Name == formName);

        form.EmitFormSubmitEvent = false;
        form.SubmittedWhenEvents = [markerEventId];
        form.OnSubmit = emitOnSubmit ? [new Effect { Event = markerEventId }] : [];

        var markerEvent = workflowDef.Events.FirstOrDefault(e => e.Name == markerEventId);
        if (markerEvent == null)
        {
            markerEvent = new EventDefinition { Name = markerEventId };
            workflowDef.Events.Add(markerEvent);
        }

        if (suppressingEventId != null)
        {
            markerEvent.Suppresses = [suppressingEventId];

            var suppressingEvent = workflowDef.Events.FirstOrDefault(e => e.Name == suppressingEventId);
            if (suppressingEvent == null)
            {
                suppressingEvent = new EventDefinition { Name = suppressingEventId };
                workflowDef.Events.Add(suppressingEvent);
            }

            suppressingEvent.Suppresses = [markerEventId];
        }
    }

    [Fact]
    public async Task Submissions_SubmitSubmission_AttributesRealAdmin_WhenImpersonating()
    {
        const string submissionId = "Start";
        var (controller, instance) = BuildControllerWithRoles(
            ["Student"], submissionId, "Start",
            ("Title", _ => "Title"),
            ("Subject", _ => "Subject"),
            ("Description", _ => new BsonDocument { { "ArtifactId", "ArtifactId" }, { "Name", "Name" } }),
            ("Examiner", _ => new BsonDocument()),
            ("Reviewer", _ => new BsonDocument()),
            ("Supervisor", _ => new BsonDocument()),
            ("StartDate", _ => new DateTime(2056, 01, 01, 9, 0, 0, DateTimeKind.Utc)),
            ("EndDate", _ => new DateTime(2057, 01, 01, 9, 0, 0, DateTimeKind.Utc)),
            ("Deadline", _ => new DateTime(2058, 01, 01, 9, 0, 0, DateTimeKind.Utc)),
            ("EC", _ => 1));
        MockImpersonation("Student"); // overrides MockCurrentUser set by BuildControllerWithRoles

        User? capturedEventUser = null;
        _eventRepoMock
            .Setup(r => r.AddOrUpdateEvent(
                It.IsAny<WorkflowInstance>(), It.IsAny<InstanceEvent>(),
                It.IsAny<User>(), It.IsAny<CancellationToken>(), It.IsAny<string?>(),
                It.IsAny<OperationMetadata?>()))
            .Callback<WorkflowInstance, InstanceEvent, User, CancellationToken, string?,
                OperationMetadata?>((_, _, user, _, _, _) =>
                capturedEventUser = user)
            .Returns(Task.CompletedTask);

        var result = await controller.SubmitSubmission(instance.Id, submissionId, _ct);

        Assert.IsType<OkObjectResult>(result.Result);
        Assert.NotNull(capturedEventUser);
        Assert.Equal(UnitTestsHelpers.AdminUser.Id, capturedEventUser.Id);
        Assert.NotEqual(UnitTestsHelpers.ImpersonatedTarget.Id, capturedEventUser.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PinnedActions_SubmittedFormsDisappearAndCannotBeSubmittedAgain(bool alternateMarker)
    {
        var (controller, instance) = BuildControllerWithRoles(["Student"], "Start");
        ConfigurePinnedSubmit();
        if (alternateMarker)
            ConfigureAlternateSubmissionMarker("Start", "PinnedSubmitted");
        Assert.Single((await _workflowInstanceDtoFactory.Create(instance, _ct)).PinnedActions);

        var result = Assert.IsType<SubmitSubmissionResult>(Assert.IsType<OkObjectResult>(
            (await controller.SubmitSubmission(instance.Id, "Start", _ct)).Result).Value);

        await Assert.ThrowsAsync<InvalidWorkflowStateException>(() =>
            controller.SubmitSubmission(instance.Id, "Start", _ct));
        Assert.Empty(Assert.IsType<WorkflowInstanceDto>(result.UpdatedInstance).PinnedActions);
        _instanceJournalServiceMock.Verify(service => service.IncrementVersion(instance.Id, _ct), Times.Once);
    }

    [Fact]
    public async Task RepeatableForm_KeepsAnswersEditableAndRunsEffectsOnEachSubmission()
    {
        const string formName = "Start";
        var firstDeadline = new DateTime(2058, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        var secondDeadline = firstDeadline.AddDays(2);
        var (controller, instance) = BuildControllerWithRoles(["Student"], formName, "Start",
            ("Deadline", _ => firstDeadline), ("Title", _ => "First reason"), ("Subject", _ => "Explanation"));
        ConfigurePinnedSubmit();

        var definition = _modelService.WorkflowDefinitions[instance.WorkflowDefinition];
        var form = definition.Forms.Single(form => form.Name == formName);
        form.Repeatable = true;
        form.Step = null;
        form.Pages.Add(new Page
        {
            Name = formName,
            PageElements = new[] { "Deadline", "Title", "Subject" }.Select(name => new PageElement
            {
                Question = name, QuestionDefinition = definition.Properties.Single(property => property.Name == name)
            }).ToArray()
        });
        form.OnSubmit = [new Effect { SetProperty = new SetProperty { Property = "EndDate", Value = "Deadline" } }];
        var answers = new AnswersController(_answerService, _rightsService, _submissionDtoFactory,
            _instanceService, _modelService, _workflowInstanceRepoMock.Object, _workflowInstanceService,
            _workflowInstanceDtoFactory);

        var firstResult = await controller.SubmitSubmission(instance.Id, formName, _ct);
        var first = Assert.IsType<SubmitSubmissionResult>(Assert.IsType<OkObjectResult>(firstResult.Result).Value);
        Assert.True(first.Success);
        Assert.Equal(formName, Assert.Single(first.UpdatedInstance!.PinnedActions).Form);
        Assert.Equal(firstDeadline, instance.GetProperty("EndDate")!.ToUniversalTime());

        var reopened = await controller.GetSubmission(instance.Id, formName, null, _ct);
        var draft = Assert.IsType<SubmissionDto>(Assert.IsType<OkObjectResult>(reopened.Result).Value);
        Assert.Null(draft.DateSubmitted);
        Assert.Equal(firstDeadline,
            draft.Answers.Single(a => a.QuestionName == "Deadline").Value?.GetDateTime().ToUniversalTime());
        Assert.Equal("First reason", draft.Answers.Single(a => a.QuestionName == "Title").Value?.GetString());
        Assert.Equal("Explanation", draft.Answers.Single(a => a.QuestionName == "Subject").Value?.GetString());

        var savedDate = await answers.SaveAnswer(instance.Id, formName, "Deadline",
            new SaveAnswerRequest(JsonSerializer.SerializeToElement(secondDeadline)), _ct);
        Assert.IsType<OkObjectResult>(savedDate.Result);
        var savedReason = await answers.SaveAnswer(instance.Id, formName, "Title",
            new SaveAnswerRequest(JsonSerializer.SerializeToElement("Second reason")), _ct);
        Assert.IsType<OkObjectResult>(savedReason.Result);

        var secondResult = await controller.SubmitSubmission(instance.Id, formName, _ct);
        var second = Assert.IsType<SubmitSubmissionResult>(Assert.IsType<OkObjectResult>(secondResult.Result).Value);
        Assert.True(second.Success);
        Assert.Equal(formName, Assert.Single(second.UpdatedInstance!.PinnedActions).Form);
        Assert.Equal(secondDeadline, instance.GetProperty("EndDate")!.ToUniversalTime());
        Assert.Equal(secondDeadline, instance.GetProperty("Deadline")!.ToUniversalTime());
        Assert.Equal("Second reason", instance.GetProperty("Title")?.AsString);
        Assert.Equal("Explanation", instance.GetProperty("Subject")?.AsString);
        _instanceJournalServiceMock.Verify(service => service.IncrementVersion(instance.Id, _ct), Times.Exactly(2));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RepeatableForm_ReopenedDeadlineValidatesOnlyWhenAnswered(bool hasAnswer)
    {
        const string formName = "Start";
        var deadline = new BsonDateTime(new DateTime(2058, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        var (controller, instance) = BuildControllerWithRoles(["Student"],
            builder => builder.WithId(formName).AsCompleted(), "Start",
            ("Deadline", _ => hasAnswer ? deadline : BsonNull.Value), ("EndDate", _ => deadline));
        var form = _modelService.GetForm(instance, formName);
        form.Repeatable = true;
        form.Step = null;
        _modelService.WorkflowDefinitions[instance.WorkflowDefinition].Roles.Single(role => role.Name == "Student")
            .Actions = [new() { Type = RoleAction.Submit, Form = formName }];
        var question = form.PropertyDefinitions.Single(property => property.Name == "Deadline");
        question.Type = "Date";
        question.Validation = new Condition { Value = new Value { Property = "Deadline", GreaterThan = "EndDate" } };

        var result = await controller.GetSubmission(instance.Id, formName, null, _ct);

        var submission = Assert.IsType<SubmissionDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        var answer = submission.Answers.Single(answer => answer.QuestionName == question.Name);
        Assert.Equal(hasAnswer, answer.Value.HasValue);
        Assert.Equal(hasAnswer, answer.ValidationError is not null);
    }

    [Theory]
    [InlineData("read")]
    [InlineData("save")]
    [InlineData("clear")]
    public async Task PinnedActions_SubmitPermissionDoesNotGrantAccessToSubmittedForms(string operation)
    {
        var (controller, instance) = BuildControllerWithRoles(["Student"],
            builder => builder.WithId("Start").AsCompleted());
        ConfigurePinnedSubmit();
        var answers = new AnswersController(_answerService, _rightsService, _submissionDtoFactory,
            _instanceService, _modelService, _workflowInstanceRepoMock.Object, _workflowInstanceService,
            _workflowInstanceDtoFactory);

        await Assert.ThrowsAsync<ForbiddenWorkflowActionException>(async () =>
        {
            switch (operation)
            {
                case "read":
                    await controller.GetSubmission(instance.Id, "Start", null, _ct);
                    break;
                case "save":
                    await answers.SaveAnswer(instance.Id, "Start", "Title",
                        new SaveAnswerRequest(Value: JsonSerializer.SerializeToElement("New title")), _ct);
                    break;
                case "clear":
                    await answers.ClearAnswers(instance.Id, "Start", _ct);
                    break;
            }
        });
    }

    private void ConfigurePinnedSubmit()
    {
        var definition = _modelService.WorkflowDefinitions["Project"];
        var form = definition.Forms.Single(form => form.Name == "Start");
        form.Pages.Clear();
        form.OnSubmit = [];
        definition.Roles.Single(role => role.Name == "Student").Actions =
            [new() { Type = RoleAction.Submit, Form = "Start" }];
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task PinnedActions_InstanceApiSeparatesAuthorizedActionsAndExcludesUnnamedExecutePermissions(
        string? permissionName)
    {
        var (_, instance) = BuildControllerWithRoles(["Student"], "Start");
        ConfigurePinnedSubmit();
        var definition = _modelService.WorkflowDefinitions["Project"];
        definition.Forms.Single(form => form.Name == "Start").Step = "Start";
        var role = definition.Roles.Single(role => role.Name == "Student");
        role.Actions.AddRange([
            new() { Type = RoleAction.Execute, Name = permissionName },
            new() { Type = RoleAction.Execute, Name = permissionName },
            new() { Type = RoleAction.Execute, Name = permissionName },
            new() { Type = RoleAction.Execute, Name = "Global" },
            new() { Type = RoleAction.Execute, Name = "Scoped", Steps = ["Start"] },
            new() { Type = RoleAction.Execute, Name = "Hidden", Condition = new Condition { Event = "Never" } }
        ]);

        var dto = await _workflowInstanceDtoFactory.Create(instance, _ct);
        var json = JsonSerializer.SerializeToElement(dto);

        Assert.True(json.TryGetProperty("PinnedActions", out var pinned));
        Assert.Equal(2, pinned.GetArrayLength());
        Assert.All(dto.PinnedActions, action =>
        {
            Assert.Empty(action.Steps);
            Assert.False(action.AutoOpenForm);
        });
        Assert.Equal("Scoped", Assert.Single(dto.Actions).Name);
        Assert.Equal("Global", Assert.Single(dto.PinnedActions, action => action.Type == ActionType.Execute).Name);
        var permissions = await _rightsService.GetAllowedActions(instance, RoleAction.Execute);
        Assert.Equal(3, permissions.Count(action => action.Name == permissionName));
    }

    private static (string name, Func<PropertyBuilder, BsonValue> builder)[] RequiredStartProperties() =>
    [
        ("Title", _ => "Title"),
        ("Subject", _ => "Subject"),
        ("Description", _ => new BsonDocument
        {
            { "ArtifactId", "ArtifactId" },
            { "Name", "Name" }
        }),
        ("Examiner", _ => new BsonDocument()),
        ("Reviewer", _ => new BsonDocument()),
        ("Supervisor", _ => new BsonDocument()),
        ("StartDate", _ => new DateTime(2056, 01, 01, 9, 0, 0, DateTimeKind.Utc)),
        ("EndDate", _ => new DateTime(2057, 01, 01, 9, 0, 0, DateTimeKind.Utc)),
        ("Deadline", _ => new DateTime(2058, 01, 01, 9, 0, 0, DateTimeKind.Utc)),
        ("CanBePublished", _ => true),
        ("EC", _ => 1)
    ];
}