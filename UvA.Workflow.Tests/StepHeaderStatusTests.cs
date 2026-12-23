using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using UvA.Workflow.Api.Infrastructure;
using UvA.Workflow.Api.Submissions.Dtos;
using UvA.Workflow.Api.WorkflowInstances.Dtos;
using UvA.Workflow.Assessments;
using UvA.Workflow.Events;
using UvA.Workflow.Infrastructure.S3;
using UvA.Workflow.Jobs;
using UvA.Workflow.Journaling;
using UvA.Workflow.Notifications;
using UvA.Workflow.Persistence;
using UvA.Workflow.Tests.Helpers;
using UvA.Workflow.Users;
using UvA.Workflow.Versioning;
using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel;
using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.Tests;

public class StepHeaderStatusTests
{
    [Theory]
    [InlineData(true, "Submitted on 14-04-2026")]
    [InlineData(false, "Waiting for submission")]
    public void Resolver_UsesConfiguredProgressHeaderWithDefaultNeutralType(bool submitted, string expectedLabel)
    {
        var modelService = new ModelService(new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = "name: Project\ntitlePlural: Projects\nsteps: [Start]",
            ["Project/Steps/Start.yaml"] = """
                                           name: Start
                                           progress:
                                             - event: Submitted
                                               text: Submitted
                                               header:
                                                 label: Submitted on {{ formatDate(SubmittedEvent, =dd-MM-yyyy) }}
                                             - text: Writing proposal
                                               header:
                                                 label:
                                                   en: Waiting for submission
                                                   nl: Wacht op indiening
                                           """
        })));
        var instance = CreateInstance("Project", "Start", submitted
            ? [("Submitted", new DateTime(2026, 4, 14, 9, 0, 0, DateTimeKind.Utc))]
            : []);

        var status = new StepProgressResolver(modelService).ResolveHeader(GetStep(modelService, "Start"), instance);

        Assert.NotNull(status);
        Assert.Equal(StepHeaderPillType.Neutral, status.Type);
        Assert.NotNull(status.Label);
        Assert.Equal(expectedLabel, status.Label.En);
        if (!submitted)
            Assert.Equal("Wacht op indiening", status.Label.Nl);
    }

    [Theory]
    [InlineData("Grey", "Neutral")]
    [InlineData("Blue", "Info")]
    [InlineData("Orange", "Attention")]
    [InlineData("Green", "Success")]
    [InlineData("Red", "Error")]
    public void Resolver_UsesConfiguredIconAndProgressColorsAndHeaderType(string color, string type)
    {
        var modelService = new ModelService(new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = "name: Project\nsteps: [Start]",
            ["Project/Steps/Start.yaml"] = $"""
                                            name: Start
                                            icon:
                                              type: checkmark-solid
                                              color: {color}
                                            progress:
                                              - color: {color}
                                                header:
                                                  type: {type}
                                            """
        })));
        var instance = CreateInstance("Project", "Start", []);
        var context = modelService.CreateContext(instance);
        var progress =
            StepProgressResolver.ResolveProgress(modelService.WorkflowDefinitions["Project"], "Start", context);
        var step = GetStep(modelService, "Start");
        var header = new StepProgressResolver(modelService).ResolveHeader(step, context);

        Assert.Equal(color, progress.Color.ToString());
        Assert.Equal(progress.Color, step.Icon?.Color);
        Assert.Equal(type, header?.Type.ToString());
    }

    [Fact]
    public void Resolver_ReturnsPendingStatusWhenPendingEventIsActive()
    {
        var modelService = CreateExampleModelService();
        var resolver = new StepProgressResolver(modelService);
        var instance = CreateProjectInstance(("Start", new DateTime(2026, 04, 14, 9, 0, 0, DateTimeKind.Utc)));
        var status = resolver.ResolveHeader(GetStep(modelService, "Subject"), instance);
        var deadlineDate = instance.Events["Start"].Date!.Value.AddDays(14);

        Assert.NotNull(status);
        Assert.NotNull(status.Label);
        Assert.Equal(StepHeaderPillType.Neutral, status!.Type);
        Assert.Equal($"Wait for approval before {deadlineDate:dd/MM}", status.Label.En);
        Assert.Equal($"Wacht op goedkeuring voor {deadlineDate:dd-MM}", status.Label.Nl);
    }

    [Fact]
    public void Resolver_ReturnsRejectedStatusWhenRejectedEventIsActive()
    {
        var modelService = CreateExampleModelService();
        var resolver = new StepProgressResolver(modelService);
        var instance = CreateProjectInstance(
            ("Start", new DateTime(2026, 04, 10, 9, 0, 0, DateTimeKind.Utc)),
            ("RejectSubject", new DateTime(2026, 04, 11, 9, 0, 0, DateTimeKind.Utc))
        );

        var status = resolver.ResolveHeader(GetStep(modelService, "Subject"), instance);

        Assert.NotNull(status);
        Assert.NotNull(status.Label);
        Assert.Equal(StepHeaderPillType.Attention, status!.Type);
        Assert.Equal("Changes needed", status.Label.En);
        Assert.Equal("Aanpassingen nodig", status.Label.Nl);
    }

    [Fact]
    public void Resolver_LetsTemplateControlApprovedDateFormatting()
    {
        var modelService = CreateExampleModelService();
        var step = GetStep(modelService, "Subject");
        SetHeader(step, "ApproveSubject", new ProgressHeader
        {
            Type = StepHeaderPillType.Success,
            Label = new BilingualString(
                "Approved and assigned on {{ formatDate(ApproveSubjectEvent, =dd-MM-yyyy) }}",
                "Goedgekeurd en toegewezen op {{ formatDate(ApproveSubjectEvent, =dd-MM-yyyy) }}")
        });

        var resolver = new StepProgressResolver(modelService);
        var instance = CreateProjectInstance(
            ("Start", new DateTime(2026, 04, 10, 9, 0, 0, DateTimeKind.Utc)),
            ("RejectSubject", new DateTime(2026, 04, 11, 9, 0, 0, DateTimeKind.Utc)),
            ("ApproveSubject", new DateTime(2026, 04, 14, 9, 0, 0, DateTimeKind.Utc))
        );

        var status = resolver.ResolveHeader(step, instance);

        Assert.NotNull(status);
        Assert.NotNull(status.Label);
        Assert.Equal(StepHeaderPillType.Success, status!.Type);
        Assert.Equal("Approved and assigned on 14-04-2026", status.Label.En);
        Assert.Equal("Goedgekeurd en toegewezen op 14-04-2026", status.Label.Nl);
    }

    [Fact]
    public void Resolver_PrefersPendingWhenRejectedEventIsSuppressedByResubmission()
    {
        var modelService = CreateExampleModelService();
        var resolver = new StepProgressResolver(modelService);
        var instance = CreateProjectInstance(
            ("Start", new DateTime(2026, 04, 14, 9, 0, 0, DateTimeKind.Utc)),
            ("RejectSubject", new DateTime(2026, 04, 13, 9, 0, 0, DateTimeKind.Utc))
        );

        var status = resolver.ResolveHeader(GetStep(modelService, "Subject"), instance);

        var deadlineDate = instance.Events["Start"].Date!.Value.AddDays(14);

        Assert.NotNull(status);
        Assert.NotNull(status.Label);
        Assert.Equal(StepHeaderPillType.Neutral, status!.Type);
        Assert.Equal($"Wait for approval before {deadlineDate:dd/MM}", status.Label.En);
        Assert.Equal($"Wacht op goedkeuring voor {deadlineDate:dd-MM}", status.Label.Nl);
    }

    [Fact]
    public void Resolver_ReturnsNullWhenStepHasNoHeaderStatusConfiguration()
    {
        var modelService = CreateExampleModelService();
        var resolver = new StepProgressResolver(modelService);
        var instance = CreateProjectInstance(("Start", new DateTime(2026, 04, 14, 9, 0, 0, DateTimeKind.Utc)));

        var status = resolver.ResolveHeader(GetStep(modelService, "Upload"), instance);

        Assert.Null(status);
    }

    [Fact]
    public void Resolver_UsesConfiguredTypeWithoutChangingLabelResolution()
    {
        var modelService = CreateExampleModelService();
        var step = GetStep(modelService, "Subject");
        SetHeader(step, "Start", new ProgressHeader
        {
            Type = StepHeaderPillType.Attention,
            Label = GetHeader(step, "Start").Label
        });
        var resolver = new StepProgressResolver(modelService);
        var instance = CreateProjectInstance(("Start", new DateTime(2026, 04, 14, 9, 0, 0, DateTimeKind.Utc)));

        var status = resolver.ResolveHeader(step, instance);

        var deadlineDate = instance.Events["Start"].Date!.Value.AddDays(14);

        Assert.NotNull(status);
        Assert.NotNull(status.Label);
        Assert.Equal(StepHeaderPillType.Attention, status!.Type);
        Assert.Equal($"Wait for approval before {deadlineDate:dd/MM}", status.Label.En);
        Assert.Equal($"Wacht op goedkeuring voor {deadlineDate:dd-MM}", status.Label.Nl);
    }

    [Fact]
    public void Resolver_UsesConfiguredLabelTemplateWithoutChangingType()
    {
        var modelService = CreateExampleModelService();
        var step = GetStep(modelService, "Subject");
        SetHeader(step, "Start", new ProgressHeader
        {
            Type = GetHeader(step, "Start").Type,
            Label = new BilingualString(
                "Submitted on {{ formatDate(StartEvent, =dd-MM-yyyy) }}",
                "Ingediend op {{ formatDate(StartEvent, =dd-MM-yyyy) }}")
        });
        var resolver = new StepProgressResolver(modelService);
        var instance = CreateProjectInstance(("Start", new DateTime(2026, 04, 14, 9, 0, 0, DateTimeKind.Utc)));

        var status = resolver.ResolveHeader(step, instance);

        Assert.NotNull(status);
        Assert.NotNull(status.Label);
        Assert.Equal(StepHeaderPillType.Neutral, status!.Type);
        Assert.Equal("Submitted on 14-04-2026", status.Label.En);
        Assert.Equal("Ingediend op 14-04-2026", status.Label.Nl);
    }

    [Fact]
    public async Task Factory_EmitsPendingHeaderStatusForSequentialParentWithoutCompleteVersion()
    {
        var modelService = CreateExampleModelService();
        var instance = CreateProjectInstance(("Start", new DateTime(2026, 04, 14, 9, 0, 0, DateTimeKind.Utc)));
        var repository = new Mock<IWorkflowInstanceRepository>();
        repository.Setup(r => r.GetById(instance.Id, It.IsAny<CancellationToken>())).ReturnsAsync(instance);
        repository
            .Setup(r => r.GetAllById(It.IsAny<string[]>(), It.IsAny<Dictionary<string, string>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var factory = CreateWorkflowInstanceDtoFactory(modelService, repository);

        var dto = await factory.Create(instance, CancellationToken.None);
        var subject = dto.Steps.Single(s => s.Id == "Subject");

        Assert.NotNull(subject.HeaderStatus);
        Assert.NotNull(subject.HeaderStatus.Label);
        Assert.Equal(StepHeaderPillType.Neutral, subject.HeaderStatus!.Type);
        Assert.Contains("Wait for approval", subject.HeaderStatus.Label.En);
        Assert.NotNull(subject.Versions!.Current);
        Assert.Empty(subject.Versions.History);
    }

    [Fact]
    public void Resolver_RmssProposal_StaysWaitingUntilBothApprovalsArePresent()
    {
        var modelService = CreateExampleModelService();
        var resolver = new StepProgressResolver(modelService);
        var instance = CreateRmssInstance(
            ("Start", new DateTime(2026, 04, 10, 9, 0, 0, DateTimeKind.Utc)),
            ("ProposalApprovedSupervisor", new DateTime(2026, 04, 12, 9, 0, 0, DateTimeKind.Utc))
        );

        var status = resolver.ResolveHeader(GetRmssStep(modelService, "ProposalPhase"), instance);

        Assert.NotNull(status);
        Assert.NotNull(status.Label);
        Assert.Equal(StepHeaderPillType.Neutral, status!.Type);
        Assert.Equal("Waiting for approval", status.Label.En);
    }

    [Fact]
    public void Resolver_RmssProposal_ApprovedOnlyWhenBothReviewersApprove()
    {
        var modelService = CreateExampleModelService();
        var resolver = new StepProgressResolver(modelService);
        var instance = CreateRmssInstance(
            ("Start", new DateTime(2026, 04, 10, 9, 0, 0, DateTimeKind.Utc)),
            ("ProposalApprovedSupervisor", new DateTime(2026, 04, 12, 9, 0, 0, DateTimeKind.Utc)),
            ("ProposalApprovedReviewer", new DateTime(2026, 04, 14, 9, 0, 0, DateTimeKind.Utc))
        );

        var status = resolver.ResolveHeader(GetRmssStep(modelService, "ProposalPhase"), instance);

        Assert.NotNull(status);
        Assert.NotNull(status.Label);
        Assert.Equal(StepHeaderPillType.Success, status!.Type);
        Assert.Equal("Approved on 14-04-2026", status.Label.En);
    }

    [Fact]
    public void Resolver_RmssProposal_WaitsForBothAssessmentsAfterASingleRejection()
    {
        var modelService = CreateExampleModelService();
        var resolver = new StepProgressResolver(modelService);
        var instance = CreateRmssInstance(
            ("Start", new DateTime(2026, 04, 10, 9, 0, 0, DateTimeKind.Utc)),
            ("ProposalApprovedSupervisor", new DateTime(2026, 04, 12, 9, 0, 0, DateTimeKind.Utc)),
            ("ProposalRejectedReviewer", new DateTime(2026, 04, 13, 9, 0, 0, DateTimeKind.Utc))
        );

        var status = resolver.ResolveHeader(GetRmssStep(modelService, "ProposalPhase"), instance);

        Assert.NotNull(status);
        Assert.NotNull(status.Label);
        Assert.Equal(StepHeaderPillType.Neutral, status!.Type);
        Assert.Equal("Waiting for approval", status.Label.En);
    }

    [Fact]
    public void Resolver_RmssProposal_ShowsChangesNeededWhenReturnedForRevision()
    {
        var modelService = CreateExampleModelService();
        var resolver = new StepProgressResolver(modelService);
        var instance = CreateRmssInstance(
            ("Start", new DateTime(2026, 04, 10, 9, 0, 0, DateTimeKind.Utc)),
            ("ProposalApprovedSupervisor", new DateTime(2026, 04, 12, 9, 0, 0, DateTimeKind.Utc)),
            ("ProposalRejectedReviewer", new DateTime(2026, 04, 13, 9, 0, 0, DateTimeKind.Utc)),
            ("ProposalReturnedForRevision", new DateTime(2026, 04, 13, 9, 1, 0, DateTimeKind.Utc))
        );

        var status = resolver.ResolveHeader(GetRmssStep(modelService, "ProposalPhase"), instance);

        Assert.NotNull(status);
        Assert.NotNull(status.Label);
        Assert.Equal(StepHeaderPillType.Attention, status!.Type);
        Assert.Equal("Changes needed", status.Label.En);
    }

    [Fact]
    public void Resolver_EvaluatesArbitraryConditionBlocks()
    {
        var modelService = CreateExampleModelService();
        var step = GetRmssStep(modelService, "ProposalPhase");

        // Replace the header status with an arbitrary Or condition to prove the full
        // condition model (not just AND) is honoured: only one of the two events is active.
        step.Progress =
        [
            new ProgressInformation
            {
                Condition = new Condition
                {
                    Or =
                    [
                        new Condition { Event = new EventCondition { Id = "ProposalApprovedSupervisor" } },
                        new Condition { Event = new EventCondition { Id = "ProposalApprovedReviewer" } }
                    ]
                },
                Header = new ProgressHeader
                {
                    Type = StepHeaderPillType.Success,
                    Label = new BilingualString("At least one approval", "Minstens één goedkeuring")
                }
            }
        ];

        var resolver = new StepProgressResolver(modelService);
        var instance = CreateRmssInstance(
            ("Start", new DateTime(2026, 04, 10, 9, 0, 0, DateTimeKind.Utc)),
            ("ProposalApprovedSupervisor", new DateTime(2026, 04, 12, 9, 0, 0, DateTimeKind.Utc))
        );

        var status = resolver.ResolveHeader(step, instance);

        Assert.NotNull(status);
        Assert.NotNull(status.Label);
        Assert.Equal(StepHeaderPillType.Success, status!.Type);
        Assert.Equal("At least one approval", status.Label.En);
    }

    [Fact]
    public void Resolver_FallsBackToParentDefaultHeaderWhenNoChildEntryMatches()
    {
        var modelService = CreateExampleModelService();
        var parent = GetRmssStep(modelService, "ProposalPhase");
        var child = GetRmssStep(modelService, "ProposalAssessmentSupervisor");
        child.Progress = [];
        parent.Progress =
        [
            new ProgressInformation
            {
                Header = new ProgressHeader
                {
                    Type = StepHeaderPillType.Info,
                    Label = new BilingualString("Parent default", "Standaard van bovenliggende stap")
                }
            }
        ];

        var resolver = new StepProgressResolver(modelService);
        var instance = CreateRmssInstance(("Start", new DateTime(2026, 04, 10, 9, 0, 0, DateTimeKind.Utc)));

        var status = resolver.ResolveHeader(child, instance);

        Assert.NotNull(status);
        Assert.NotNull(status.Label);
        Assert.Equal(StepHeaderPillType.Info, status!.Type);
        Assert.Equal("Parent default", status.Label.En);
        Assert.Equal("Standaard van bovenliggende stap", status.Label.Nl);
    }

    [Fact]
    public void Resolver_PrefersChildMatchOverParentDefaultHeader()
    {
        var modelService = CreateExampleModelService();
        var parent = GetRmssStep(modelService, "ProposalPhase");
        var child = GetRmssStep(modelService, "ProposalAssessmentSupervisor");
        child.Progress =
        [
            new ProgressInformation
            {
                Event = "ProposalApprovedSupervisor",
                Header = new ProgressHeader
                {
                    Type = StepHeaderPillType.Success,
                    Label = new BilingualString("Child match", "Match van onderliggende stap")
                }
            }
        ];
        parent.Progress =
        [
            new ProgressInformation
            {
                Header = new ProgressHeader
                {
                    Type = StepHeaderPillType.Info,
                    Label = new BilingualString("Parent default", "Standaard van bovenliggende stap")
                }
            }
        ];

        var resolver = new StepProgressResolver(modelService);
        var instance = CreateRmssInstance(
            ("Start", new DateTime(2026, 04, 10, 9, 0, 0, DateTimeKind.Utc)),
            ("ProposalApprovedSupervisor", new DateTime(2026, 04, 12, 9, 0, 0, DateTimeKind.Utc)));

        var status = resolver.ResolveHeader(child, instance);

        Assert.NotNull(status);
        Assert.Equal(StepHeaderPillType.Success, status!.Type);
        Assert.Equal("Child match", status.Label!.En);
    }

    [Fact]
    public void Resolver_UsesParentConditionalHeaderWhenItIsMostRecent()
    {
        var modelService = CreateExampleModelService();
        var parent = GetRmssStep(modelService, "ProposalPhase");
        var child = GetRmssStep(modelService, "ProposalAssessmentSupervisor");
        child.Progress =
        [
            new ProgressInformation
            {
                Event = "ProposalRejectedSupervisor",
                Header = new ProgressHeader
                {
                    Type = StepHeaderPillType.Attention,
                    Label = new BilingualString("Child rejected", "Afgekeurd door onderliggende stap")
                }
            }
        ];
        parent.Progress =
        [
            new ProgressInformation
            {
                Event = "ProposalApprovedReviewer",
                Header = new ProgressHeader
                {
                    Type = StepHeaderPillType.Success,
                    Label = new BilingualString("Parent approved", "Goedgekeurd door bovenliggende stap")
                }
            }
        ];

        var resolver = new StepProgressResolver(modelService);
        // The child's condition matched first, but the parent's condition matched more recently,
        // so the parent's entry should win even though it is defined on an ancestor step.
        var instance = CreateRmssInstance(
            ("ProposalRejectedSupervisor", new DateTime(2026, 04, 10, 9, 0, 0, DateTimeKind.Utc)),
            ("ProposalApprovedReviewer", new DateTime(2026, 04, 12, 9, 0, 0, DateTimeKind.Utc)));

        var status = resolver.ResolveHeader(child, instance);

        Assert.NotNull(status);
        Assert.NotNull(status.Label);
        Assert.Equal(StepHeaderPillType.Success, status!.Type);
        Assert.Equal("Parent approved", status.Label.En);
        Assert.Equal("Goedgekeurd door bovenliggende stap", status.Label.Nl);
    }

    internal static WorkflowInstanceDtoFactory CreateWorkflowInstanceDtoFactory(
        ModelService modelService,
        Mock<IWorkflowInstanceRepository> repository,
        string[]? roles = null,
        WorkflowInstanceHistory? history = null)
    {
        var userService = new Mock<IUserService>();
        userService.Setup(s => s.GetRolesOfCurrentUser(It.IsAny<CancellationToken>()))
            .ReturnsAsync(roles ?? []);
        userService.Setup(s => s.GetCurrentUser(It.IsAny<CancellationToken>())).ReturnsAsync((User?)null);

        var rightsService = new RightsService(modelService, userService.Object, repository.Object,
            UvA.Workflow.Tests.Helpers.UnitTestsHelpers.CreateStateResolver(modelService, repository.Object));

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FileKey"] = new string('a', 64)
            })
            .Build();

        var layoutResolver = new Mock<IMailLayoutResolver>();
        var assessmentService = new Mock<IAssessmentService>();
        layoutResolver.Setup(r => r.Resolve(It.IsAny<string?>())).Returns(new Mock<IMailLayout>().Object);
        var mailBuilder = UnitTestsHelpers.CreateMailBuilder(layoutResolver.Object, configuration);

        var instanceService = new InstanceService(
            repository.Object,
            modelService,
            userService.Object,
            rightsService,
            mailBuilder,
            new WorkflowContextEnricher(repository.Object, modelService, assessmentService.Object),
            UvA.Workflow.Tests.Helpers.UnitTestsHelpers.CreateStateResolver(modelService, repository.Object));

        var artifactTokenService = new ArtifactTokenService(UnitTestsHelpers.TestS3Config);
        var submissionDtoFactory =
            new SubmissionDtoFactory(artifactTokenService, modelService, instanceService, rightsService);
        var journalService = new Mock<IInstanceJournalService>();
        journalService.Setup(service =>
                service.GetInstanceJournal(It.IsAny<string>(), false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(history?.Journal);
        var eventRepository = new Mock<IInstanceEventRepository>();
        eventRepository.Setup(service =>
                service.GetEventLogEntriesForInstance(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(history?.EventLogs ?? []);

        var workflowInstanceService = new WorkflowInstanceService(
            modelService,
            repository.Object,
            journalService.Object,
            eventRepository.Object,
            userService.Object,
            Mock.Of<IUserRepository>()
        );

        return new WorkflowInstanceDtoFactory(
            instanceService,
            modelService,
            submissionDtoFactory,
            rightsService,
            new StepVersionService(modelService),
            new StepProgressResolver(modelService),
            workflowInstanceService,
            NullLogger<WorkflowInstanceDtoFactory>.Instance,
            new UndoService(Mock.Of<IInstanceEventRepository>(), Mock.Of<IJobRepository>(),
                repository.Object, instanceService, rightsService, modelService)
        );
    }

    private static ModelService CreateExampleModelService()
        => new(new ModelParser(new FileSystemProvider(UnitTestsHelpers.FixturesPath)));

    private static Step GetStep(ModelService modelService, string stepName)
        => modelService.WorkflowDefinitions["Project"].AllSteps.Single(s => s.Name == stepName);

    private static Step GetRmssStep(ModelService modelService, string stepName)
        => modelService.WorkflowDefinitions["Project-RMSS"].AllSteps.Single(s => s.Name == stepName);

    private static WorkflowInstance CreateRmssInstance(params (string EventId, DateTime Date)[] events)
        => CreateInstance("Project-RMSS", "ProposalPhase", events);

    private static ProgressHeader GetHeader(Step step, string eventId)
        => step.Progress.Single(configuration => configuration.Event == eventId).Header!;

    private static void SetHeader(Step step, string eventId, ProgressHeader header)
    {
        var index = step.Progress.FindIndex(p => p.Header != null && p.Event == eventId);
        step.Progress[index] = new ProgressInformation { Event = eventId, Header = header };
    }

    private static WorkflowInstance CreateProjectInstance(params (string EventId, DateTime Date)[] events)
        => CreateInstance("Project", "Subject", events);

    private static WorkflowInstance CreateInstance(string workflowDefinition, string currentStep,
        (string EventId, DateTime Date)[] events)
    {
        var builder = new WorkflowInstanceBuilder()
            .WithWorkflowDefinition(workflowDefinition)
            .WithCurrentStep(currentStep);

        foreach (var (eventId, date) in events)
            builder.WithEvent(eventId, date);

        return builder.Build();
    }
}