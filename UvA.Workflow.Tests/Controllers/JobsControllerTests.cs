using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Bson;
using Moq;
using UvA.Workflow.Api.Jobs;
using UvA.Workflow.Api.Jobs.Dtos;
using UvA.Workflow.Jobs;
using UvA.Workflow.Notifications;
using UvA.Workflow.Tests.Controllers.Helpers;
using UvA.Workflow.Tests.Helpers;
using UvA.Workflow.Users;
using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel;
using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.Tests.Controllers;

public class JobsControllerTests : ControllerTestsBase
{
    private const string InstanceId = "507f1f77bcf86cd799439012";
    private const string JobId = "507f1f77bcf86cd799439011";

    [Theory]
    [InlineData("Api")]
    [InlineData("Coordinator")]
    public async Task Jobs_GetList_AllowedWithViewAdminRights(string role)
    {
        var job = CreateJob();
        _jobRepositoryMock.Setup(r => r.GetList(InstanceId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([job]);
        _userRepoMock.Setup(r => r.GetByIds(It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([UnitTestsHelpers.AdminUser]);

        var controller = BuildController([role]);
        var result = await controller.GetList(InstanceId, _ct);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var jobs = Assert.IsAssignableFrom<IEnumerable<JobDto>>(okResult.Value).ToList();
        Assert.Single(jobs);
        Assert.True(jobs[0].CanRun);
        Assert.Equal(job.Id, jobs[0].Id);
        Assert.Equal(UnitTestsHelpers.AdminUser.Id, jobs[0].CreatedBy);
        Assert.Equal(UnitTestsHelpers.AdminUser.DisplayName, jobs[0].CreatedByDisplayName);
    }

    [Fact]
    public async Task Jobs_LocalAdminCanOnlyViewJobsForTheirFaculty()
    {
        var faculty = new WorkflowInstance
        {
            Id = ObjectId.GenerateNewId().ToString(),
            WorkflowDefinition = "Faculty",
            Properties = [],
            Events = []
        };
        faculty.Properties["LocalAdmin"] = new BsonArray
        {
            new BsonDocument("_id", ObjectId.Parse(UnitTestsHelpers.AdminUser.Id))
        };
        var programme = new WorkflowInstance
        {
            Id = InstanceId,
            WorkflowDefinition = "Programme",
            Properties = new() { ["Faculty"] = faculty.Id },
            Events = []
        };
        var otherProgramme = new WorkflowInstance
        {
            Id = ObjectId.GenerateNewId().ToString(),
            WorkflowDefinition = "Programme",
            Properties = [],
            Events = []
        };
        MockInstance(programme);
        MockInstance(otherProgramme);
        MockEmptyRelatedInstanceLookups();
        _workflowInstanceRepoMock.Setup(r =>
                r.GetByIds(It.Is<IEnumerable<string>>(ids => ids.SequenceEqual(new[] { faculty.Id })),
                    It.IsAny<CancellationToken>()))
            .ReturnsAsync([faculty]);
        var job = CreateJob();
        _jobRepositoryMock.Setup(r => r.GetList(InstanceId, _ct)).ReturnsAsync([job]);
        _jobRepositoryMock.Setup(r => r.GetById(InstanceId, JobId, _ct)).ReturnsAsync(job);
        _userRepoMock.Setup(r => r.GetByIds(It.IsAny<IReadOnlyList<string>>(), _ct)).ReturnsAsync([]);
        var controller = BuildController([]);

        var list = await controller.GetList(InstanceId, _ct);
        var jobs = Assert.IsAssignableFrom<IEnumerable<JobDto>>(Assert.IsType<OkObjectResult>(list.Result).Value);
        Assert.False(Assert.Single(jobs).CanRun);
        var detail = await controller.GetById(InstanceId, JobId, _ct);
        Assert.False(Assert.IsType<JobDto>(Assert.IsType<OkObjectResult>(detail.Result).Value).CanRun);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => controller.GetList(otherProgramme.Id, _ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => controller.GetById(otherProgramme.Id, JobId, _ct));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => controller.Run(InstanceId, JobId, _ct));
        _jobRepositoryMock.Verify(r => r.GetList(otherProgramme.Id, _ct), Times.Never);
        _jobRepositoryMock.Verify(r => r.GetById(otherProgramme.Id, JobId, _ct), Times.Never);
    }

    [Fact]
    public async Task Jobs_GetList_BatchesUserLookupByCreatedBy()
    {
        var job = CreateJob();
        _jobRepositoryMock.Setup(r => r.GetList(InstanceId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([job]);
        _userRepoMock.Setup(r => r.GetByIds(It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([UnitTestsHelpers.AdminUser]);

        var controller = BuildController(["Api"]);
        await controller.GetList(InstanceId, _ct);

        _userRepoMock.Verify(r => r.GetByIds(
                It.Is<IReadOnlyList<string>>(ids => ids.Count == 1 && ids[0] == UnitTestsHelpers.AdminUser.Id),
                It.IsAny<CancellationToken>()),
            Times.Once);
        _userRepoMock.Verify(r => r.GetById(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Jobs_GetList_ReturnsNullCreatedByDisplayName_WhenUserNotFound()
    {
        var job = CreateJob();
        _jobRepositoryMock.Setup(r => r.GetList(InstanceId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([job]);
        _userRepoMock.Setup(r => r.GetByIds(It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var controller = BuildController(["Api"]);
        var result = await controller.GetList(InstanceId, _ct);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var jobs = Assert.IsAssignableFrom<IEnumerable<JobDto>>(okResult.Value).ToList();
        Assert.Single(jobs);
        Assert.Equal(UnitTestsHelpers.AdminUser.Id, jobs[0].CreatedBy);
        Assert.Null(jobs[0].CreatedByDisplayName);
    }

    [Fact]
    public async Task Jobs_GetList_ReturnsNullCreatedByDisplayName_WhenCreatedByIsMissing()
    {
        var job = CreateJob();
        job.CreatedBy = null;
        _jobRepositoryMock.Setup(r => r.GetList(InstanceId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([job]);

        var controller = BuildController(["Api"]);
        var result = await controller.GetList(InstanceId, _ct);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var jobs = Assert.IsAssignableFrom<IEnumerable<JobDto>>(okResult.Value).ToList();
        Assert.Single(jobs);
        Assert.Null(jobs[0].CreatedBy);
        Assert.Null(jobs[0].CreatedByDisplayName);
        _userRepoMock.Verify(r => r.GetByIds(It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Jobs_GetList_ThrowsUnauthorized_WhenNoAdminRights()
    {
        var controller = BuildController(["Student"]);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => controller.GetList(InstanceId, _ct));
    }

    [Fact]
    public async Task Jobs_GetById_ReturnsJobWithResolvedDisplayName()
    {
        var job = CreateJob();
        _jobRepositoryMock.Setup(r => r.GetById(InstanceId, job.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(job);
        _userRepoMock.Setup(r => r.GetById(UnitTestsHelpers.AdminUser.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(UnitTestsHelpers.AdminUser);

        var controller = BuildController(["Api"]);
        var result = await controller.GetById(InstanceId, job.Id, _ct);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var jobDto = Assert.IsType<JobDto>(okResult.Value);
        Assert.True(jobDto.CanRun);
        Assert.Equal(job.Id, jobDto.Id);
        Assert.Equal(job.InstanceId, jobDto.InstanceId);
        Assert.Equal(UnitTestsHelpers.AdminUser.Id, jobDto.CreatedBy);
        Assert.Equal(UnitTestsHelpers.AdminUser.DisplayName, jobDto.CreatedByDisplayName);
    }

    [Fact]
    public async Task Jobs_GetById_ReturnsNullCreatedByDisplayName_WhenUserNotFound()
    {
        var job = CreateJob();
        _jobRepositoryMock.Setup(r => r.GetById(InstanceId, job.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(job);
        _userRepoMock.Setup(r => r.GetById(UnitTestsHelpers.AdminUser.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);

        var controller = BuildController(["Api"]);
        var result = await controller.GetById(InstanceId, job.Id, _ct);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var jobDto = Assert.IsType<JobDto>(okResult.Value);
        Assert.Equal(UnitTestsHelpers.AdminUser.Id, jobDto.CreatedBy);
        Assert.Null(jobDto.CreatedByDisplayName);
    }

    [Fact]
    public async Task Jobs_GetById_ReturnsNotFound_WhenJobDoesNotExist()
    {
        _jobRepositoryMock.Setup(r => r.GetById(InstanceId, "missing", It.IsAny<CancellationToken>()))
            .ReturnsAsync((Job?)null);

        var controller = BuildController(["Api"]);
        var result = await controller.GetById(InstanceId, "missing", _ct);

        var objectResult = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status404NotFound, objectResult.StatusCode);
    }

    [Fact]
    public async Task Jobs_Run_CopiesJobExecutesCopyAndReturnsUpdatedCopyWithDisplayName()
    {
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "ApprovalCoordinator", id: InstanceId)
            .Build();
        MockInstance(instance);
        MockEmptyRelatedInstanceLookups();
        MockEmptyEventLog(instance);

        _userRepoMock.Setup(r => r.GetById(UnitTestsHelpers.AdminUser.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(UnitTestsHelpers.AdminUser);

        var job = CreateJob();
        job.SourceName = "CoordinatorApproved";
        job.Steps = [];

        Job? runCopy = null;
        _jobRepositoryMock.Setup(r => r.Add(It.IsAny<Job>(), It.IsAny<CancellationToken>()))
            .Callback<Job, CancellationToken>((j, _) => runCopy = j)
            .Returns(Task.CompletedTask);
        _jobRepositoryMock.Setup(r => r.GetById(InstanceId, job.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(job);
        _jobRepositoryMock.Setup(r => r.GetById(InstanceId, It.Is<string>(id => id != job.Id),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string _, CancellationToken _) => runCopy);
        _jobRepositoryMock.Setup(r => r.Update(It.IsAny<Job>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var controller = BuildController(["Api"]);
        var result = await controller.Run(InstanceId, job.Id, _ct);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var jobDto = Assert.IsType<JobDto>(okResult.Value);
        Assert.NotEqual(job.Id, jobDto.Id);
        Assert.Equal(JobStatus.Completed, jobDto.Status);
        Assert.NotNull(jobDto.ExecutedOn);
        Assert.Equal(UnitTestsHelpers.AdminUser.Id, jobDto.CreatedBy);
        Assert.Equal(UnitTestsHelpers.AdminUser.DisplayName, jobDto.CreatedByDisplayName);
        _jobRepositoryMock.Verify(r => r.GetById(InstanceId, job.Id, It.IsAny<CancellationToken>()), Times.Once);
        _jobRepositoryMock.Verify(r =>
            r.Add(It.Is<Job>(j => j.Id != job.Id && j.CreatedBy == UnitTestsHelpers.AdminUser.Id),
                It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(JobStatus.Completed, new[] { "first@example.nl", "second@example.nl" })]
    [InlineData(JobStatus.Failed, new[] { "second@example.nl" })]
    public async Task Jobs_Run_ResendsAccessMailForCompletedJobsAndResumesFailedJobs(
        JobStatus status, string[] expectedRecipients)
    {
        var workflow = _modelService.WorkflowDefinitions["Project"];
        workflow.Properties.Single(p => p.Name == "Supervisor").Type = "[User]!";
        var recipients = new[]
        {
            new InstanceUser
            {
                Id = ObjectId.GenerateNewId().ToString(), Email = "first@example.nl",
                UserName = "1234567", DisplayName = "First"
            },
            new InstanceUser
            {
                Id = ObjectId.GenerateNewId().ToString(), Email = "second@example.nl",
                UserName = "1234568", DisplayName = "Second"
            }
        };
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "ApprovalCoordinator", id: InstanceId)
            .WithProperties(("Supervisor", p => p.Array(recipients.Select(r => r.ToBsonDocument()).ToArray())))
            .Build();
        MockInstance(instance);
        MockEmptyRelatedInstanceLookups();
        MockEmptyEventLog(instance);
        _userRepoMock.Setup(r => r.GetById(UnitTestsHelpers.AdminUser.Id, _ct))
            .ReturnsAsync(UnitTestsHelpers.AdminUser);
        _loginMethodClassifierMock.Setup(c => c.ClassifyAsync(It.IsAny<string>(), _ct)).ReturnsAsync("Uva");

        var effect = new Effect
        {
            SendAccessMail = new Email { To = "Supervisor", Subject = "Access", Body = "Welcome" }
        };
        workflow.AllActions.Single(a => a.Name == "CoordinatorApproved").OnAction = [effect];
        var completedRecipients = status == JobStatus.Completed
            ? new[] { "first@example.nl", "second@example.nl" }
            : new[] { "first@example.nl" };
        var job = CreateJob();
        job.Status = status;
        job.Steps =
        [
            new JobStep
            {
                Identifier = effect.Identifier,
                Status = status,
                Outputs = new Dictionary<string, object> { ["CompletedRecipients"] = completedRecipients }
            }
        ];
        _jobRepositoryMock.Setup(r => r.GetById(InstanceId, job.Id, _ct)).ReturnsAsync(job);
        _jobRepositoryMock.Setup(r => r.Add(It.IsAny<Job>(), _ct))
            .Callback<Job, CancellationToken>((copy, _) => copy.Id = ObjectId.GenerateNewId().ToString())
            .Returns(Task.CompletedTask);

        var sent = new List<MailMessage>();
        _mailServiceMock.Setup(m => m.Send(It.IsAny<MailMessage>(), _ct))
            .Callback<MailMessage, CancellationToken>((mail, _) => sent.Add(mail))
            .ReturnsAsync((MailMessage mail, CancellationToken _) => new MailDispatchResult(mail.To, [], []));
        var logged = new List<MailLogEntry>();
        _mailLogRepositoryMock.Setup(r => r.Log(It.IsAny<MailLogEntry>(), _ct))
            .Callback<MailLogEntry, CancellationToken>((entry, _) => logged.Add(entry))
            .Returns(Task.CompletedTask);

        var result = await BuildController(["Api"]).Run(InstanceId, job.Id, _ct);

        var rerun = Assert.IsType<JobDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(JobStatus.Completed, rerun.Status);
        Assert.Equal(expectedRecipients, sent.Select(mail => Assert.Single(mail.To).MailAddress));
        Assert.Equal(expectedRecipients, logged.Select(entry => Assert.Single(entry.To).MailAddress));
        Assert.All(logged, entry => Assert.Equal(rerun.Id, entry.JobId));
        Assert.NotEqual(job.Id, rerun.Id);
        Assert.Equal(status, job.Status);
        Assert.Equal(completedRecipients, Assert.IsType<string[]>(job.Steps[0].Outputs!["CompletedRecipients"]));
    }

    [Fact]
    public async Task Jobs_RunWhileStopped_DefersEffectsUntilWorkflowReopens()
    {
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "ApprovalCoordinator", id: InstanceId)
            .Build();
        instance.RecordEvent("Pause");
        MockInstance(instance);
        MockEmptyRelatedInstanceLookups();

        var definition = _modelService.WorkflowDefinitions[instance.WorkflowDefinition];
        definition.StopWhen = new Condition { Event = "Pause" };
        var job = CreateJob();
        var action = definition.AllActions.Single(action => action.Name == job.SourceName);
        const string eventId = "DelayedEffect";
        var effect = new Effect { Event = eventId };
        action.OnAction = [effect];
        job.Steps = [new JobStep { Identifier = effect.Identifier }];
        _jobRepositoryMock.Setup(r => r.GetById(InstanceId, job.Id, _ct)).ReturnsAsync(job);
        _userRepoMock.Setup(r => r.GetById(UnitTestsHelpers.AdminUser.Id, _ct))
            .ReturnsAsync(UnitTestsHelpers.AdminUser);

        Job copy = null!;
        DateTime startOn = default;
        _jobRepositoryMock.Setup(r => r.Add(It.IsAny<Job>(), _ct))
            .Callback<Job, CancellationToken>((value, _) =>
            {
                Assert.Equal(JobStatus.Running, value.Status);
                Assert.True(value.ClaimedUntil > DateTime.UtcNow);
                copy = value;
                startOn = value.StartOn;
            })
            .Returns(Task.CompletedTask);

        var controller = BuildController(["Api"]);
        await controller.Run(InstanceId, job.Id, _ct);

        Assert.Equal(JobStatus.Pending, copy.Status);
        Assert.Null(copy.ClaimedUntil);
        Assert.True(copy.DeferredUntil > DateTime.UtcNow);
        Assert.Equal(startOn, copy.StartOn);
        Assert.DoesNotContain(eventId, instance.Events.Keys);

        instance.Events.Remove("Pause");
        await _jobService.RunJob(copy, _ct);

        Assert.Equal(JobStatus.Completed, copy.Status);
        Assert.Null(copy.DeferredUntil);
        Assert.Contains(eventId, instance.Events.Keys);
    }

    [Fact]
    public async Task Jobs_Run_ReturnsNotFound_WhenJobDoesNotExist()
    {
        _jobRepositoryMock.Setup(r => r.GetById(InstanceId, "missing", It.IsAny<CancellationToken>()))
            .ReturnsAsync((Job?)null);

        var controller = BuildController(["Api"]);
        var result = await controller.Run(InstanceId, "missing", _ct);

        var objectResult = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status404NotFound, objectResult.StatusCode);
    }

    [Theory]
    [InlineData(false, "Yes", false, JobStatus.Completed, JobStatus.Completed, JobStatus.Skipped, 1)]
    [InlineData(false, "No", false, JobStatus.Completed, JobStatus.Skipped, JobStatus.Completed, 1)]
    [InlineData(false, "Neither", false, JobStatus.Skipped, JobStatus.Skipped, JobStatus.Skipped, 0)]
    [InlineData(false, "Yes", true, JobStatus.Failed, JobStatus.Failed, JobStatus.Skipped, 1)]
    [InlineData(true, "Neither", false, JobStatus.Skipped, JobStatus.Skipped, JobStatus.Skipped, 0)]
    public async Task ConditionalMailJobs_RecordStepAndJobStatuses(
        bool delayed,
        string title,
        bool failMail,
        JobStatus expectedJobStatus,
        JobStatus expectedYesStatus,
        JobStatus expectedNoStatus,
        int expectedMailAttempts)
    {
        var instance = new WorkflowInstanceBuilder()
            .With(workflowDefinition: "Project", currentStep: "Start", id: InstanceId)
            .WithProperties(("Title", b => b.Value(delayed ? "Yes" : title)))
            .Build();

        MockInstance(instance);
        MockEmptyRelatedInstanceLookups();
        MockEmptyEventLog(instance);
        _userRepoMock.Setup(r => r.GetById(UnitTestsHelpers.AdminUser.Id, _ct))
            .ReturnsAsync(UnitTestsHelpers.AdminUser);

        var yesEffect = new Effect
        {
            Condition = new Condition
            {
                Value = new Value { Property = "Title", Equal = "=Yes" }
            },
            SendMail = new Email { EmailKey = "YesMail" },
            Delay = delayed ? "1m" : null
        };
        var noEffect = new Effect
        {
            Condition = new Condition
            {
                Value = new Value { Property = "Title", Equal = "=No" }
            },
            SendMail = new Email { EmailKey = "NoMail" },
            Delay = delayed ? "1m" : null
        };

        var form = _modelService.WorkflowDefinitions["Project"].Forms.Single(f => f.Name == "Start");
        form.OnSubmit = [yesEffect, noEffect];

        var jobs = new List<Job>();
        _jobRepositoryMock.Setup(r => r.Add(It.IsAny<Job>(), _ct))
            .Callback<Job, CancellationToken>((job, _) => jobs.Add(job))
            .Returns(Task.CompletedTask);
        _jobRepositoryMock.Setup(r => r.Update(It.IsAny<Job>(), _ct))
            .Returns(Task.CompletedTask);

        var mailAttempts = 0;
        _mailServiceMock.Setup(m => m.Send(It.IsAny<MailMessage>(), _ct))
            .Returns((MailMessage mail, CancellationToken _) =>
            {
                mailAttempts++;
                if (failMail)
                    throw new InvalidOperationException("Mail provider unavailable");

                return Task.FromResult(new MailDispatchResult(mail.To, [], []));
            });

        var input = new JobInput(new MailMessage("Subject", "Body")
        {
            To = [new MailRecipient("recipient@example.nl")]
        });

        await _jobService.CreateAndRunJob(
            instance, JobSource.Submit, form.Name, form.OnSubmit,
            UnitTestsHelpers.AdminUser, input, _ct);

        var job = Assert.Single(jobs);
        if (delayed)
        {
            Assert.Equal(JobStatus.Pending, job.Status);
            Assert.All(job.Steps, step => Assert.Equal(JobStatus.Pending, step.Status));

            instance.Properties["Title"] = new BsonString(title);
            await _jobService.RunJob(job, _ct);
        }

        Assert.Equal(expectedJobStatus, job.Status);
        Assert.NotNull(job.ExecutedOn);
        Assert.Equal(expectedYesStatus, job.Steps.Single(s => s.Identifier == yesEffect.Identifier).Status);
        Assert.Equal(expectedNoStatus, job.Steps.Single(s => s.Identifier == noEffect.Identifier).Status);
        Assert.Equal(expectedMailAttempts, mailAttempts);
        _jobRepositoryMock.Verify(r => r.Update(job, _ct), Times.AtLeastOnce);

        var dto = JobDto.Create(job, null, canRun: true);
        Assert.Equal(expectedJobStatus, dto.Status);
        Assert.Equal(expectedYesStatus.ToString(),
            dto.Steps.Single(s => s.Identifier == yesEffect.Identifier).Status);
        Assert.Equal(expectedNoStatus.ToString(),
            dto.Steps.Single(s => s.Identifier == noEffect.Identifier).Status);
    }

    private static Job CreateJob() => new()
    {
        Id = JobId,
        InstanceId = InstanceId,
        SourceType = JobSource.Action,
        SourceName = "CoordinatorApproved",
        StartOn = DateTime.UtcNow,
        CreatedBy = UnitTestsHelpers.AdminUser.Id,
        Status = JobStatus.Pending,
        WorkerGroup = "test",
        Steps = []
    };

    private JobsController BuildController(string[] roles)
    {
        MockCurrentUser(roles);
        return new JobsController(_jobService, _rightsService, _workflowInstanceRepoMock.Object,
            _jobRepositoryMock.Object, _userRepoMock.Object, _userServiceMock.Object);
    }
}