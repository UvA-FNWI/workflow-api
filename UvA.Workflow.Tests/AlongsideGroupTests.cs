using UvA.Workflow.Events;
using UvA.Workflow.Versioning;
using UvA.Workflow.WorkflowInstances;

namespace UvA.Workflow.Tests;

public class AlongsideGroupTests
{
    [Theory]
    [InlineData("Plan,Agreement")]
    [InlineData("Plan", "AgreementApproved")]
    [InlineData("Agreement", "PlanApproved")]
    [InlineData("Evaluation,Report", "PlanApproved", "AgreementApproved")]
    public void BeforeAnAlongsideStepHoldsThatStepAndLaterSteps(string activeSteps, params string[] approvals)
    {
        var model = CreateModel("Plan, Agreement, Evaluation, Report, Assessment");
        var (instance, _) = Record(approvals);
        instance.CurrentStep = "Evaluation"; // Simulate a saved current step from before an approval was undone.
        var expectedActive = activeSteps.Split(',');

        Assert.Equal(expectedActive[0], model.FindOpenStep(instance)?.Name);
        Assert.Equal(expectedActive[0], model.GetCurrentStep(instance)?.Name);
        Assert.Equal(expectedActive, model.GetActiveSteps(instance));
    }

    [Theory]
    [InlineData(null, "ContractReview", "Preparation", "CheckIn")]
    [InlineData("ContractReturned", "Contract", "Preparation")]
    [InlineData("ContractApproved", "Evaluation", "CheckIn", "Survey")]
    public void OutsideStepsWaitForTheGroupWhileInsideStepsFollowTheirSiblings(
        string? reviewEvent, params string[] expectedActive)
    {
        var model = CreateModel();
        var (instance, _) = Record(reviewEvent == null ? ["ContractSubmitted"] : ["ContractSubmitted", reviewEvent]);
        if (reviewEvent != null)
            instance.CurrentStep = "Evaluation";

        Assert.Equal(expectedActive[0], model.GetCurrentStep(instance)?.Name);
        Assert.Equal(expectedActive, model.GetActiveSteps(instance));
    }

    [Theory]
    [InlineData("Evaluation")]
    [InlineData("EvaluationGroup")]
    public void PreviouslySubmittedEvaluationRemainsInHistoryAndCountsAsComplete(string versionOwner)
    {
        var model = CreateModel($"Preparation, {versionOwner}, Survey, Assessment");
        var (instance, history) = Record("ContractSubmitted", "ContractReturned", "EvaluationSubmitted",
            "ContractSubmitted", "ContractApproved");

        var evaluation = new StepVersionService(model).GetStepVersions(instance, history)[versionOwner].Current;

        Assert.NotNull(evaluation);
        Assert.Equal("Evaluation", Assert.Single(evaluation.Submissions).FormName);
        Assert.Equal(At(3), evaluation.CompletionTimestamp);
        Assert.Equal("Assessment", model.FindOpenStep(instance)?.Name);
    }

    private static ModelService CreateModel(string steps = "Preparation, Evaluation, Survey, Assessment") =>
        new(new ModelParser(new DictionaryProvider(new Dictionary<string, string>
        {
            ["Entity"] = $"name: Internship\nsteps: [{steps}]",
            ["Steps/Preparation"] = "children: [Contract, CheckIn, ContractReview]",
            ["Steps/Contract"] = "ends: {event: ContractSubmitted}",
            ["Steps/CheckIn"] = "mode: Optional\nends: {event: CheckInSubmitted}",
            ["Steps/ContractReview"] = """
                                       events: [{name: ContractReturned, resetParentStep: true}]
                                       ends: {or: [{event: ContractApproved}, {event: ContractReturned}]}
                                       """,
            ["Steps/Plan"] = "mode: Alongside\nbefore: Evaluation\nends: {event: PlanApproved}",
            ["Steps/Agreement"] = "mode: Alongside\nbefore: Evaluation\nends: {event: AgreementApproved}",
            ["Steps/EvaluationGroup"] = "children: [Evaluation]",
            ["Steps/Evaluation"] = """
                                   mode: Alongside
                                   before: Assessment
                                   events: [{name: EvaluationSubmitted}]
                                   ends: {event: EvaluationSubmitted}
                                   """,
            ["Steps/Report"] = "mode: Alongside\nbefore: Assessment",
            ["Steps/Survey"] = "mode: Optional",
            ["Steps/Assessment"] = "name: Assessment",
            ["Forms/Evaluation"] = "step: Evaluation\nsubmittedWhenEvents: [EvaluationSubmitted]"
        }.ToDictionary(file => $"Internship/{file.Key}.yaml", file => file.Value))));

    private static (WorkflowInstance, WorkflowInstanceHistory) Record(params string[] events)
    {
        var logs = events.Select((name, index) => new InstanceEventLogEntry
        {
            Id = (index + 1).ToString(),
            EventId = name,
            Timestamp = At(index + 1),
            EventDate = At(index + 1),
            Operation = EventLogOperation.Create
        }).ToList();
        var instance = new WorkflowInstance
        {
            WorkflowDefinition = "Internship",
            CreatedOn = At(0),
            Properties = [],
            Events = EventHistory.RebuildEvents(logs)
        };
        return (instance, new WorkflowInstanceHistory(null, logs));
    }

    private static DateTime At(int minute) => new(2026, 1, 1, 0, minute, 0, DateTimeKind.Utc);
}