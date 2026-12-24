using System.Text.Json;
using Moq;
using UvA.Workflow.Api.WorkflowInstances.Dtos;
using UvA.Workflow.Events;
using UvA.Workflow.Tests.Builders;
using UvA.Workflow.Tests.Controllers.Helpers;
using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Tests;

public class WorkflowDisplayContractTests : ControllerTestsBase
{
    [Fact]
    public async Task AvailabilityIncludesActiveAndCompletedStepsButExcludesFutureChildren()
    {
        var instance = new WorkflowInstanceBuilder().WithWorkflowDefinition("Project").WithCurrentStep("Start").Build();
        var repository = new Mock<IWorkflowInstanceRepository>();
        var factory = StepHeaderStatusTests.CreateWorkflowInstanceDtoFactory(_modelService, repository);

        var dto = await factory.Create(instance, CancellationToken.None);
        var subject = dto.Steps.Single(step => step.Id == "Subject");
        AssertAvailable(subject, true);
        AssertAvailable(subject.Children!.Single(step => step.Id == "Start"), true);
        var feedback = subject.Children!.Single(step => step.Id == "SubjectFeedback");
        AssertAvailable(feedback, false);
        Assert.False(feedback.IsActive);
        AssertAvailable(dto.Steps.Single(step => step.Id == "Upload"), false);

        instance.Events["Start"] = new InstanceEvent { Id = "Start", Date = DateTime.UtcNow.AddMinutes(-1) };
        instance.CurrentStep = "SubjectFeedback";
        dto = await factory.Create(instance, CancellationToken.None);
        subject = dto.Steps.Single(step => step.Id == "Subject");
        var start = subject.Children!.Single(step => step.Id == "Start");
        AssertAvailable(start, true);
        Assert.False(start.IsActive);
        AssertAvailable(subject.Children!.Single(step => step.Id == "SubjectFeedback"), true);
    }

    [Theory]
    [InlineData(StepMode.Alongside)]
    [InlineData(StepMode.Optional)]
    public async Task AlongsideChildIsActiveWhileAnotherStepIsCurrent(StepMode mode)
    {
        var definition = _modelService.WorkflowDefinitions["Project"];
        var first = new Step { Name = "First", Ends = new() { Event = "FirstDone" } };
        var alongside = new Step { Name = "Alongside", Mode = mode };
        var child = new Step
        {
            Name = "Child", ParentStep = alongside, Ends = new() { Event = "ChildDone" },
            Deadline = new() { Date = "=2999-01-01" }
        };
        alongside.Children = [child];
        var current = new Step { Name = "Current", Ends = new() { Event = "CurrentDone" } };
        definition.Steps = [first, alongside, current];
        definition.AllSteps = [first, alongside, child, current];
        var instance = new WorkflowInstanceBuilder().WithWorkflowDefinition("Project").WithCurrentStep("Current")
            .WithEvent("FirstDone", DateTime.UtcNow.AddMinutes(-1)).Build();
        var factory =
            StepHeaderStatusTests.CreateWorkflowInstanceDtoFactory(_modelService,
                new Mock<IWorkflowInstanceRepository>());

        var dto = await factory.Create(instance, CancellationToken.None);

        Assert.Equal("Current", dto.CurrentStep);
        var alongsideDto = dto.Steps.Single(step => step.Id == "Alongside");
        AssertAvailable(alongsideDto, true);
        var childDto = Assert.Single(alongsideDto.Children!);
        var json = JsonSerializer.SerializeToElement(childDto, JsonSerializerOptions.Web);
        Assert.True(json.GetProperty("isActive").GetBoolean());
        Assert.NotNull(childDto.Deadline?.Date);
        AssertAvailable(dto.Steps.Single(step => step.Id == "Current"), true);
    }

    [Fact]
    public async Task InfoCardAppearsOnlyWhileItsCancellationConditionMatches()
    {
        const string studentEmail = "student@example.test";
        var model = new ModelService(new ModelParser(new DictionaryProvider(new()
        {
            ["Common/Conditions/Cancelled.yaml"] = "name: Cancelled\nevent: Cancel",
            ["Lifecycle/Entity.yaml"] = """
                                        name: Lifecycle
                                        stopWhen:
                                          or:
                                            - event: Cancel
                                            - event: Pause
                                        events:
                                          - name: Reopen
                                            suppresses: [Cancel]
                                        properties:
                                          - name: Student
                                            type: User
                                        infoCards:
                                          - name: GeneralInformation
                                            type: Text
                                            title: General information
                                            content: Workflow information
                                          - name: StopFollowUp
                                            type: Text
                                            title: Stop follow-up
                                            content:
                                              en: '[Email the student](mailto:{{ Student.Email }})'
                                              nl: '[Mail de student](mailto:{{ Student.Email }})'
                                            condition:
                                              name: Cancelled
                                        """
        })));
        var instance = new WorkflowInstanceBuilder().WithWorkflowDefinition("Lifecycle").WithCurrentStep("")
            .WithProperties(("Student", property => property.Person(email: studentEmail))).Build();
        var factory =
            StepHeaderStatusTests.CreateWorkflowInstanceDtoFactory(model, new Mock<IWorkflowInstanceRepository>());
        var pausedAt = new DateTime(2026, 11, 17, 10, 0, 0, DateTimeKind.Utc);

        await AssertVisibleCards("GeneralInformation");
        instance.RecordEvent("Pause", pausedAt);
        await AssertVisibleCards("GeneralInformation");
        instance.RecordEvent("Cancel", pausedAt.AddHours(1));
        var cards = await AssertVisibleCards("GeneralInformation", "StopFollowUp");
        var content = Assert.IsType<BilingualString>(cards.Single(card => card.Name == "StopFollowUp").Content);
        Assert.Equal($"[Email the student](mailto:{studentEmail})", content.En);
        Assert.Equal($"[Mail de student](mailto:{studentEmail})", content.Nl);
        instance.RecordEvent("Reopen", pausedAt.AddHours(2));
        await AssertVisibleCards("GeneralInformation");

        async Task<InfoCardDto[]> AssertVisibleCards(params string[] names)
        {
            var dto = await factory.Create(instance, CancellationToken.None);
            Assert.Equal(names, dto.InfoCards.Select(card => card.Name));
            Assert.Equal("Workflow information", dto.InfoCards[0].Content?.En);
            return dto.InfoCards;
        }
    }

    [Fact]
    public async Task TextCardKeepsElementOrderAndResolvesTemplatesAndToggleLabels()
    {
        var model = new ModelService(new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = """
                                      name: Project
                                      properties:
                                        - name: Title
                                          type: String
                                      infoCards:
                                        - name: Schedule
                                          type: Text
                                          title: Schedule
                                          elements:
                                            - text: Introduction
                                            - text:
                                                en: 'Schedule for **{{ Title }}**'
                                                nl: 'Planning voor **{{ Title }}**'
                                              collapsible:
                                                expand:
                                                  en: Show schedule
                                                  nl: Toon planning
                                                collapse: Hide
                                      """
        })));
        var instance = new WorkflowInstanceBuilder().WithWorkflowDefinition("Project").WithCurrentStep("")
            .WithProperties(("Title", property => property.Value("Thesis"))).Build();
        var factory =
            StepHeaderStatusTests.CreateWorkflowInstanceDtoFactory(model, new Mock<IWorkflowInstanceRepository>());

        var card = Assert.Single((await factory.Create(instance, CancellationToken.None)).InfoCards);
        Assert.Collection(card.Elements!,
            intro =>
            {
                Assert.Equal("Introduction", intro.Text.En);
                Assert.Null(intro.Collapsible);
            },
            schedule =>
            {
                Assert.Equal("Planning voor **Thesis**", schedule.Text.Nl);
                Assert.Equal("Show schedule", schedule.Collapsible?.Expand.En);
                Assert.Equal("Toon planning", schedule.Collapsible?.Expand.Nl);
                Assert.Equal("Hide", schedule.Collapsible?.Collapse.Nl);
            });
    }

    [Theory]
    [InlineData("true")]
    [InlineData("{ expand: Show }")]
    public void CollapsibleTextRequiresALabelMappingWithBothLabels(string labels)
    {
        Assert.ThrowsAny<Exception>(() => new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = $"""
                                       name: Project
                                       infoCards:
                                         - name: Schedule
                                           type: Text
                                           title: Schedule
                                           elements:
                                             - text: Details
                                               collapsible: {labels}
                                       """
        })));
    }

    private static void AssertAvailable(StepDto step, bool expected)
        => Assert.Equal(expected, JsonSerializer.SerializeToElement(step).GetProperty("IsAvailable").GetBoolean());
}