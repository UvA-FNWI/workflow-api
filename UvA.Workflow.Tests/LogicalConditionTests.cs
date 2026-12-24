using UvA.Workflow.Tools;
using UvA.Workflow.WorkflowModel;
using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.Tests;

public class LogicalConditionTests
{
    [Theory]
    [InlineData("Submitted", "Approved", false, true)]
    [InlineData("Resubmitted", "Waived", false, true)]
    [InlineData("Submitted", null, false, false)]
    [InlineData(null, "Approved", false, false)]
    [InlineData("Submitted", "Approved", true, false)]
    public void NestedAndOrConditions_EvaluateNamedChildren(string? submission, string? decision, bool isRejected,
        bool expected)
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = "name: Project\nsteps: [Review]",
            ["Project/Conditions/HasApproved.yaml"] = "event: Approved",
            ["Project/Conditions/HasRejected.yaml"] = "event: Rejected",
            ["Project/Conditions/HasSubmission.yaml"] = """
                                                        or:
                                                          - event: Submitted
                                                          - event: Resubmitted
                                                        """,
            ["Project/Steps/Review.yaml"] = """
                                            ends:
                                              and:
                                                - HasSubmission
                                                - or:
                                                    - HasApproved
                                                    - event: Waived
                                                - name: HasRejected
                                                  not: true
                                              or: null
                                            """
        }));
        var condition = parser.WorkflowDefinitions["Project"].Steps.Single().Ends;
        var context = new ObjectContext(new Dictionary<Lookup, object?>());
        foreach (var eventId in new[] { submission, decision, isRejected ? "Rejected" : null }.OfType<string>())
        {
            context.Values[eventId + "Event"] = DateTime.UnixEpoch;
            context.Values[eventId + "EventActive"] = true;
        }

        Assert.Equal(expected, condition.IsMet(context));
    }

    [Fact]
    public void ModelParser_ResolvesNamedConditionOnStepAction()
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = "name: Project\nsteps: [Review]",
            ["Project/Roles/Reviewer.yaml"] = "name: Reviewer",
            ["Project/Conditions/CanReview.yaml"] = "event: Submitted",
            ["Project/Steps/Review.yaml"] = """
                                            actions:
                                              - name: Approve
                                                roles: [Reviewer]
                                                type: Execute
                                                condition: CanReview
                                            """
        }));
        var action = parser.WorkflowDefinitions["Project"].Steps.Single().Actions.Single();
        var context = new ObjectContext(new());

        Assert.False(action.Condition.IsMet(context));
        context.Values["SubmittedEvent"] = DateTime.UnixEpoch;
        context.Values["SubmittedEventActive"] = true;
        Assert.True(action.Condition.IsMet(context));
    }

    [Fact]
    public void ModelParser_ResolvesConditionsOnStepDescriptionsAndCallouts()
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = "name: Project\nsteps: [Review]",
            ["Project/Conditions/Submitted.yaml"] = "event: Submit",
            ["Project/Steps/Review.yaml"] = """
                                            description:
                                              - text: Hello
                                                condition: Submitted
                                              - callout:
                                                  text: Read first
                                                  condition: Submitted
                                            """
        }));
        var description = parser.WorkflowDefinitions["Project"].Steps.Single().Description;
        Assert.Equal("Submit", description[0].Condition!.NamedCondition!.Event!.Id);
        Assert.Equal("Submit", description[1].Callout!.Condition!.NamedCondition!.Event!.Id);
    }

    [Theory]
    [InlineData("[{text: Hello, callout: {text: Warning}}]", "exactly one")]
    [InlineData("[{}]", "exactly one")]
    [InlineData("[{question: Result}]", "question")]
    public void ModelParser_RejectsInvalidStepDescriptions(string description, string message)
    {
        var error = Assert.ThrowsAny<Exception>(() => new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = "name: Project\nsteps: [Review]",
            ["Project/Steps/Review.yaml"] = $"description: {description}"
        })));
        Assert.Contains(message, error.ToString());
    }

    [Fact]
    public void ModelParser_InlineCheckTakesPrecedenceOverNamedCondition()
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = "name: Project\nsteps: [Review]",
            ["Project/Conditions/HasApproved.yaml"] = "event: Approved",
            ["Project/Steps/Review.yaml"] = "ends:\n  name: HasApproved\n  event: Submitted"
        }));

        var condition = Assert.IsType<Condition>(parser.WorkflowDefinitions["Project"].Steps.Single().Ends);
        var context = new ObjectContext(new Dictionary<Lookup, object?>
        {
            ["ApprovedEvent"] = DateTime.UnixEpoch,
            ["ApprovedEventActive"] = true
        });
        Assert.NotNull(condition.NamedCondition);
        Assert.False(condition.IsMet(context));
    }

    [Fact]
    public void ModelParser_RejectsMissingReferenceInsideInlineGroup()
    {
        var exception = Assert.Throws<Exception>(() => new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = "name: Project\nsteps: [Review]",
            ["Project/Steps/Review.yaml"] = "ends:\n  and:\n    - Missing"
        })));

        Assert.Equal("Condition Missing not found", exception.Message);
    }

    [Fact]
    public void ModelParser_UsesOrGroupEventsForResetParentStep()
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = "name: Project\nsteps: [Flow]",
            ["Project/Steps/Flow.yaml"] = "children: [Submit, Review]",
            ["Project/Steps/Submit.yaml"] = """
                                            ends:
                                              or:
                                                - event: Submitted
                                                - event: Resubmitted
                                            """,
            ["Project/Steps/Review.yaml"] = """
                                            events:
                                              - name: Reset
                                                resetParentStep: true
                                            ends:
                                              event: Approved
                                            """
        }));

        var reset = parser.WorkflowDefinitions["Project"].Events.Single(evt => evt.Name == "Reset");
        Assert.Equal(["Resubmitted", "Submitted"], reset.Suppresses);
    }

    [Theory]
    [InlineData("and: []", "or: []")]
    [InlineData("value:\n    property: Score\n    equal: '1'", "and: []")]
    [InlineData("value:\n    property: Score\n    equal: '1'", "date:\n    source: Deadline")]
    public void ModelParser_RejectsMultipleConditionParts(string firstPart, string secondPart)
    {
        var exception = Assert.Throws<Exception>(() => new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = "name: Project\nsteps: [Review]",
            ["Project/Steps/Review.yaml"] = $"ends:\n  {firstPart}\n  {secondPart}"
        })));

        Assert.Contains("Project/Steps/Review.yaml", exception.Message);
    }

    [Fact]
    public void ModelParser_RejectsLegacyLogicalWrapper()
    {
        var exception = Assert.Throws<Exception>(() => new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = "name: Project\nsteps: [Review]",
            ["Project/Steps/Review.yaml"] = """
                                            ends:
                                              logical:
                                                operator: Or
                                                children:
                                                  - event: Approved
                                                  - event: Waived
                                            """
        })));

        Assert.Contains("Project/Steps/Review.yaml", exception.Message);
        Assert.Contains("logical", exception.Message);
    }
}