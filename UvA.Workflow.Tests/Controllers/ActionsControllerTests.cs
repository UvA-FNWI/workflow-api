using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using UvA.Workflow.Api.Actions;
using UvA.Workflow.Api.Actions.Dtos;
using UvA.Workflow.Api.Infrastructure;
using UvA.Workflow.Api.Submissions.Dtos;
using UvA.Workflow.Api.WorkflowInstances.Dtos;
using UvA.Workflow.Events;
using UvA.Workflow.Jobs;
using UvA.Workflow.Tests.Controllers.Helpers;
using UvA.Workflow.Tests.Helpers;
using UvA.Workflow.Users;
using UvA.Workflow.Versioning;
using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel.Conditions;
using DomainAction = UvA.Workflow.WorkflowModel.Action;

namespace UvA.Workflow.Tests.Controllers;

public class ActionsControllerTests : ControllerTestsBase
{
    private readonly WorkflowInstanceDtoFactory _workflowInstanceDtoFactory;

    public ActionsControllerTests() : base()
    {
        var submissionDtoFactory =
            new SubmissionDtoFactory(new ArtifactTokenService(UnitTestsHelpers.TestS3Config), _modelService,
                _instanceService, _rightsService);
        _workflowInstanceDtoFactory =
            new WorkflowInstanceDtoFactory(
                _instanceService,
                _modelService,
                submissionDtoFactory,
                _rightsService,
                new StepVersionService(_modelService),
                new StepProgressResolver(_modelService),
                _workflowInstanceService,
                _loggerFactory.CreateLogger<WorkflowInstanceDtoFactory>(),
                _undoService);
    }

    [Theory]
    [InlineData("Coordinator", "UndoableAction", "Subject")]
    public async Task Actions_ExecuteAction_AllowedForUser(string role, string actionName, string stepName)
    {
        // Arrange
        var (controller, instance) = BuildControllerWithRoles([role], stepName);
        _modelService.WorkflowDefinitions[instance.WorkflowDefinition].AllSteps
            .Single(step => step.Name == stepName).Actions.Add(new DomainAction
            {
                Type = RoleAction.Execute,
                Roles = [role],
                Name = actionName,
                Label = "Undoable action",
                Steps = [stepName]
            });
        var input = new ExecuteActionInputDto(ActionType.Execute, instance.Id, actionName);
        string? operationId = null;
        OperationMetadata? operation = null;
        var occurredAt = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var eventLogs = new List<InstanceEventLogEntry>();
        string? consequenceOperationId = null;
        OperationMetadata? consequenceOperation = null;
        Job? delayedJob = null;
        _eventRepoMock.Setup(r => r.GetEventLogEntriesForInstance(instance.Id, _ct))
            .ReturnsAsync(eventLogs);
        _modelService.WorkflowDefinitions[instance.WorkflowDefinition].Roles.Single(candidate => candidate.Name == role)
            .Actions.AddRange([
                new DomainAction
                {
                    Type = RoleAction.Execute,
                    Name = actionName,
                    Steps = [stepName],
                    OnAction =
                    [
                        new Effect { Event = "ImmediateConsequence" },
                        new Effect { Event = "DelayedConsequence", Delay = "1m" }
                    ]
                },
                new DomainAction { Type = RoleAction.Undo, Name = actionName, Steps = [stepName] }
            ]);
        _eventRepoMock.Setup(r => r.AddOrUpdateEvent(instance,
                It.Is<InstanceEvent>(e => e.Id == "ImmediateConsequence"),
                UnitTestsHelpers.AdminUser,
                _ct,
                It.IsAny<string?>(),
                It.IsAny<OperationMetadata?>()))
            .Callback<WorkflowInstance, InstanceEvent, User, CancellationToken, string?, OperationMetadata
                ?>((_, _, _, _, id, metadata) => (consequenceOperationId, consequenceOperation) = (id, metadata))
            .Returns(Task.CompletedTask);
        _jobRepositoryMock.Setup(repository => repository.Add(It.IsAny<Job>(), _ct))
            .Callback<Job, CancellationToken>((job, _) => delayedJob = job)
            .Returns(Task.CompletedTask);
        _eventRepoMock.Setup(r => r.AddOrUpdateEvent(instance,
                It.Is<InstanceEvent>(e => e.Id == actionName),
                UnitTestsHelpers.AdminUser,
                _ct,
                It.IsAny<string?>(),
                It.IsAny<OperationMetadata?>()))
            .Callback<WorkflowInstance, InstanceEvent, User, CancellationToken, string?, OperationMetadata?>((_, _, _,
                _, id, metadata) =>
            {
                (operationId, operation) = (id, metadata);
                eventLogs.Add(new InstanceEventLogEntry
                {
                    Id = id!,
                    EventId = actionName,
                    Operation = EventLogOperation.Create,
                    Timestamp = occurredAt,
                    OperationId = id,
                    OperationMetadata = metadata
                });
            })
            .Returns(Task.CompletedTask);

        // Act
        var result = await controller.ExecuteAction(input, _ct);

        //Assert
        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var payload = Assert.IsType<ExecuteActionPayloadDto>(okResult.Value);
        Assert.Equal(ActionType.Execute, payload.Type);
        Assert.NotNull(payload.Instance);
        Assert.NotNull(operation);
        Assert.Equal(OperationType.ExecuteAction, operation.Type);
        Assert.Equal(actionName, operation.Source);
        Assert.Equal(stepName, operation.Step);
        Assert.Equal(operation.Id, operationId);
        Assert.Equal(operation.Id, consequenceOperationId);
        Assert.Equal(operation, consequenceOperation);
        Assert.Equal(operation.Id, delayedJob?.OperationId);
        var candidate = Assert.Single(payload.Instance.Steps, step => step.Id == stepName).UndoCandidate;
        Assert.NotNull(candidate);
        Assert.Equal(OperationType.ExecuteAction, candidate.Type);
        Assert.Equal("Subject", candidate.StepTitle.En);
        Assert.Equal("Undoable action", candidate.SourceTitle.En);
        Assert.Equal(occurredAt, candidate.OccurredAt);
        Assert.Equal(operation.Id, candidate.OperationId);
    }

    [Theory]
    [InlineData("Student", "ApproveCoordinator", "ApprovalCoordinator")]
    public async Task Actions_ExecuteAction_ForbiddenForUser(string role, string actionName, string stepName)
    {
        // Arrange
        var (controller, instance) = BuildControllerWithRoles([role], stepName);
        var input = new ExecuteActionInputDto(ActionType.Execute, instance.Id, actionName);

        // Act
        var result = await controller.ExecuteAction(input, _ct);

        //Assert
        var objectResult = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(403, objectResult.StatusCode);
    }

    [Fact]
    public async Task BrokenMailTemplate_ShowsAnErrorWithoutSubmittingTheMarkerAsMail()
    {
        var (controller, instance) = BuildControllerWithRoles(["Coordinator"], "ApprovalCoordinator");
        const string actionName = "CoordinatorApproved";
        var action = (await _instanceService.GetAllowedActions(instance, _ct))
            .Single(candidate => candidate.Action.Name == actionName).Action;
        var email = new Email { To = "student@example.test", Body = "Start: {{ formatDate(StartDate) }}" };
        action.OnAction = [new Effect { SendMail = email }];

        var preview = ActionDto.Create((await _instanceService.GetAllowedActions(instance, _ct))
            .Single(candidate => candidate.Action.Name == actionName));
        var input = new ExecuteActionInputDto(preview.Type, instance.Id, preview.Name, new JobInput(preview.Mail));
        var result = await controller.ExecuteAction(input, _ct);

        var payload = Assert.IsType<ExecuteActionPayloadDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Empty(_mailServiceMock.Invocations);
        Assert.Null(preview.Mail);
        Assert.Contains("[TEMPLATE ERROR]", preview.Title.En);
        Assert.NotNull(payload.Result.Error);
    }

    [Fact]
    public async Task Actions_ExecuteAction_LocalizesRenderedToast()
    {
        var (controller, instance) = BuildControllerWithRoles(["Coordinator"], "ApprovalCoordinator");
        _modelService.WorkflowDefinitions[instance.WorkflowDefinition].Languages = ["nl"];
        const string actionName = "CoordinatorApproved";
        var action = (await _instanceService.GetAllowedActions(instance, _ct))
            .Single(candidate => candidate.Action is { Type: RoleAction.Execute, Name: actionName }).Action;
        var toast = new Toast { Type = ToastType.Success, Message = new("Approved {{ Id }}", "Goedgekeurd {{ Id }}") };
        action.OnAction = [new Effect { Toast = toast }];

        var result = await controller.ExecuteAction(new ExecuteActionInputDto(ActionType.Execute, instance.Id,
            actionName), _ct);

        var payload = Assert.IsType<ExecuteActionPayloadDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        var message = Assert.IsType<ToastResult>(payload.Result.Toast);
        Assert.Equal(ToastType.Success, message.Type);
        Assert.Equal($"Goedgekeurd {instance.Id}", message.Message.En);
        Assert.Equal($"Goedgekeurd {instance.Id}", message.Message.Nl);
        Assert.Equal("Approved {{ Id }}", toast.Message.En);
    }

    [Fact]
    public async Task Actions_StoppedWorkflow_OnlyAllowsConfiguredRecovery()
    {
        var (controller, instance) = BuildControllerWithRoles(["Coordinator"], "Subject");
        await _instanceService.UpdateCurrentStep(instance, _ct);
        var definition = _modelService.WorkflowDefinitions[instance.WorkflowDefinition];
        definition.InfoCards = [];
        definition.StopWhen = new Condition
        {
            Or =
            [
                new Condition { Event = "Cancel", Message = new BilingualString("Cancelled", "Geannuleerd") },
                new Condition { Event = "Pause", Message = new BilingualString("Paused", "Gepauzeerd") }
            ]
        };
        definition.Events.AddRange([
            new EventDefinition { Name = "Resume", Suppresses = ["Pause"] },
            new EventDefinition { Name = "Reopen", Suppresses = ["Cancel"] }
        ]);
        var pause = new DomainAction { Type = RoleAction.Execute, Name = "Pause" };
        var resume = new DomainAction { Type = RoleAction.Execute, Name = "Resume", AllowWhenStopped = true };
        var cancel = new DomainAction { Type = RoleAction.Execute, Name = "Cancel", AllowWhenStopped = true };
        var reopen = new DomainAction
        {
            Type = RoleAction.Execute, Name = "Reopen", AllowWhenStopped = true,
            Condition = new Condition { Event = "Cancel" }
        };
        definition.GlobalActions.AddRange([pause, resume, cancel, reopen]);
        definition.Roles.Single(role => role.Name == "Coordinator").Actions.AddRange([pause, resume, cancel]);
        definition.Roles.Single(role => role.Name == "LocalAdmin").Actions.Add(reopen);

        var paused = await Execute("Pause");
        var pausedProgress = Assert.IsType<ProgressInformationDto>(paused.StoppedProgress);
        Assert.Equal("Paused", pausedProgress.Text.En);
        Assert.Equal("Gepauzeerd", pausedProgress.Text.Nl);
        Assert.Equal("Pause", pausedProgress.Event);
        await AssertForbidden("Pause");
        var cancelled = await Execute("Cancel");
        var cancelledProgress = Assert.IsType<ProgressInformationDto>(cancelled.StoppedProgress);
        Assert.Equal("Cancelled", cancelledProgress.Text.En);
        Assert.Equal("Cancel", cancelledProgress.Event);
        await AssertForbidden("Reopen");

        MockCurrentUser("LocalAdmin");
        var reopened = await Execute("Reopen");
        var reopenedProgress = Assert.IsType<ProgressInformationDto>(reopened.StoppedProgress);
        Assert.Equal("Paused", reopenedProgress.Text.En);
        Assert.Equal("Pause", reopenedProgress.Event);
        Assert.Equal(cancelled.CurrentStep, reopened.CurrentStep);
        Assert.False(reopen.Condition.IsMet(_modelService.CreateContext(instance)));
        MockCurrentUser("Coordinator");
        var resumed = await Execute("Resume");
        Assert.Null(resumed.StoppedProgress);

        async Task<WorkflowInstanceDto> Execute(string name)
        {
            var result =
                await controller.ExecuteAction(new ExecuteActionInputDto(ActionType.Execute, instance.Id, name), _ct);
            var payload = Assert.IsType<ExecuteActionPayloadDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
            return Assert.IsType<WorkflowInstanceDto>(payload.Instance);
        }

        async Task AssertForbidden(string name)
        {
            var result =
                await controller.ExecuteAction(new ExecuteActionInputDto(ActionType.Execute, instance.Id, name), _ct);
            Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(result.Result).StatusCode);
        }
    }

    [Fact]
    public async Task Actions_ExecuteAction_RejectsExpiredStepDespiteRolePermission()
    {
        var (controller, instance) = BuildControllerWithRoles(["Coordinator"], "ApprovalCoordinator");
        var action = (await _instanceService.GetAllowedActions(instance, _ct))
            .First(a => a.Action.Type == RoleAction.Execute).Action;
        _modelService.WorkflowDefinitions[instance.WorkflowDefinition].AllSteps
                .Single(step => step.Name == "ApprovalCoordinator").Deadline =
            new Deadline { Date = "=2000-01-01", Type = DeadlineType.Hard };

        var result = await controller.ExecuteAction(
            new ExecuteActionInputDto(ActionType.Execute, instance.Id, action.Name), _ct);

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(result.Result).StatusCode);
        Assert.DoesNotContain(action.Name!, instance.Events.Keys);
    }

    [Fact]
    public async Task Actions_ExecuteAction_DeleteInstance_ReturnsForbidden_WhenUserLacksDeleteRights()
    {
        var (controller, instance) = BuildControllerWithRoles(["Student"], "ApprovalCoordinator");
        var input = new ExecuteActionInputDto(ActionType.DeleteInstance, instance.Id, null);

        var result = await controller.ExecuteAction(input, _ct);

        var objectResult = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, objectResult.StatusCode);
    }

    [Fact]
    public async Task Actions_ExecuteAction_ReturnsUnauthorized_WhenNoCurrentUser()
    {
        var (controller, instance) = BuildControllerWithRoles(["Coordinator"], "ApprovalCoordinator");
        _userServiceMock.Setup(s => s.GetCurrentUser(It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);
        var input = new ExecuteActionInputDto(ActionType.Execute, instance.Id, "ApproveCoordinator");

        var result = await controller.ExecuteAction(input, _ct);

        Assert.IsType<UnauthorizedResult>(result.Result);
    }

    [Fact]
    public async Task Actions_ExecuteAction_ReturnsNotFound_WhenInstanceDoesNotExist()
    {
        var (controller, instance) = BuildControllerWithRoles(["Coordinator"], "ApprovalCoordinator");

        _workflowInstanceRepoMock.Setup(r => r.GetById(instance.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync((WorkflowInstance?)null);

        var input = new ExecuteActionInputDto(ActionType.Execute, instance.Id, "ApproveCoordinator");

        var result = await controller.ExecuteAction(input, _ct);

        var badRequest = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status404NotFound, badRequest.StatusCode);
    }

    [Fact]
    public async Task Actions_ExecuteAction_ReturnsBadRequest_WhenActionNameMissing()
    {
        var (controller, instance) = BuildControllerWithRoles(["Coordinator"], "ApprovalCoordinator");
        var input = new ExecuteActionInputDto(ActionType.Execute, instance.Id, null);

        var result = await controller.ExecuteAction(input, _ct);

        var badRequest = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status400BadRequest, badRequest.StatusCode);
    }

    [Fact]
    public async Task Actions_ExecuteAction_CreateExternalSupervisorAccount_RunsEffectAndLogsEvent()
    {
        var (controller, instance) = BuildControllerWithRoles(["Coordinator"], "ApprovalCoordinator");
        var supervisorId = ObjectId.GenerateNewId().ToString();
        instance.Properties["Supervisor"] =
            new PropertyBuilder().Person("External Supervisor", "supervisor@external.org",
                "supervisor@external.org", objectId: supervisorId);
        var invitedSupervisor = new User
        {
            Id = supervisorId,
            UserName = "supervisor@external.org",
            DisplayName = "External Supervisor",
            Email = "supervisor@external.org",
            ProviderKey = "eduid",
            InvitationState = UserInvitationState.Pending
        };
        _externalUserServiceMock.Setup(s => s.PrepareAccess(
                "supervisor@external.org",
                "External Supervisor",
                ExternalUserAccessMode.SendInstructions,
                _ct))
            .ReturnsAsync(new ExternalUserAccessResult(invitedSupervisor, null, "EduId"));
        _workflowInstanceRepoMock.Setup(r => r.UpdateFields(instance.Id,
                It.IsAny<UpdateDefinition<WorkflowInstance>>(),
                _ct))
            .Returns(Task.CompletedTask);

        var result = await controller.ExecuteAction(
            new ExecuteActionInputDto(ActionType.Execute, instance.Id, "CoordinatorApproved"),
            _ct);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        Assert.IsType<ExecuteActionPayloadDto>(okResult.Value);
        var supervisor = BsonSerializer.Deserialize<InstanceUser>(instance.Properties["Supervisor"].AsBsonDocument);
        Assert.Equal(UserInvitationState.Pending, supervisor.InvitationState);
        Assert.True(supervisor.IsExternal);
        _externalUserServiceMock.VerifyAll();
        _workflowInstanceRepoMock.Verify(r => r.UpdateFields(instance.Id,
            It.IsAny<UpdateDefinition<WorkflowInstance>>(),
            _ct), Times.Once);
        _eventRepoMock.Verify(r => r.AddOrUpdateEvent(instance,
            It.Is<InstanceEvent>(e => e.Id == "CoordinatorApproved"),
            It.IsAny<User>(),
            _ct,
            It.IsAny<string?>(),
            It.IsAny<OperationMetadata?>()), Times.Once);
    }

    private (ActionsController Controller, WorkflowInstance Instance) BuildControllerWithRoles(
        string[] roles, string stepName = "Start", string workflowDefinition = "Project")
    {
        var contextInstance = new WorkflowInstanceBuilder()
            .With("Context", stepName)
            .WithProperties(
                ("Name", _ => "CourseTitle"),
                ("ExternalId", _ => "DummyId"),
                ("Type", _ => "Course"),
                ("Coordinator", _ => ""))
            .Build();

        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition, stepName)
            .WithProperties(("Course", _ => contextInstance.Id))
            .Build();

        MockInstance(instance);
        MockEmptyEventLog(instance);
        MockEmptyRelatedInstanceLookups();
        MockInstance(contextInstance);
        MockCurrentUser(roles);

        var controller =
            new ActionsController(_workflowInstanceRepoMock.Object, _userServiceMock.Object, _rightsService,
                new ActionExecutionService(_effectService, _jobService, _instanceService, _modelService),
                _workflowInstanceDtoFactory, _modelService);

        return (controller, instance);
    }

    [Fact]
    public async Task Actions_ExecuteAction_AttributesRealAdmin_WhenImpersonating()
    {
        // "CoordinatorApproved" is the action defined on the "ApprovalCoordinator" step
        const string stepName = "ApprovalCoordinator";
        const string actionName = "CoordinatorApproved";

        // BuildControllerWithRoles calls MockCurrentUser internally; MockImpersonation
        // must come after to override GetCurrentUser/GetRealUser for the impersonation scenario.
        var (controller, instance) = BuildControllerWithRoles(["Coordinator"], stepName);
        MockImpersonation("Coordinator");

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

        var result = await controller.ExecuteAction(
            new ExecuteActionInputDto(ActionType.Execute, instance.Id, actionName), _ct);

        Assert.IsType<OkObjectResult>(result.Result);

        // The real admin (who is impersonating) must be attributed on the event log,
        // not the impersonated target user.
        Assert.NotNull(capturedEventUser);
        Assert.Equal(UnitTestsHelpers.AdminUser.Id, capturedEventUser.Id);
        Assert.NotEqual(UnitTestsHelpers.ImpersonatedTarget.Id, capturedEventUser.Id);

        // Verify the service was asked for the real user, not just the current (impersonated) user.
        _userServiceMock.Verify(s => s.GetRealUser(It.IsAny<CancellationToken>()), Times.AtLeastOnce);
    }
}