using UvA.Workflow.Tools;
using UvA.Workflow.WorkflowModel;
using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.Tests;

public class LogicalConditionTests
{
    [Theory]
    [InlineData("Submitted", "Approved", false, false, true)]
    [InlineData("Resubmitted", "Waived", false, false, true)]
    [InlineData("Submitted", null, false, false, false)]
    [InlineData(null, "Approved", false, false, false)]
    [InlineData("Submitted", "Approved", true, false, false)]
    [InlineData("Submitted", "Approved", true, true, true)]
    public void NestedAndOrConditions_EvaluateNamedChildren(string? submission, string? decision, bool isRejected,
        bool negateReference, bool expected)
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = "name: Project\nsteps: [Review]",
            ["Project/Conditions/HasSubmitted.yaml"] = "event: Submitted",
            ["Project/Conditions/NotRejected.yaml"] = "event: Rejected\nnot: true",
            ["Project/Conditions/HasSubmission.yaml"] = """
                                                        or:
                                                          - HasSubmitted
                                                          - event: Resubmitted
                                                        """,
            ["Project/Steps/Review.yaml"] = $$"""
                                              ends:
                                                and:
                                                  - HasSubmission
                                                  - or:
                                                      - event: Approved
                                                      - event: Waived
                                                  - name: NotRejected
                                                    not: {{(negateReference ? "true" : "false")}}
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
    public void ModelParser_InlineCheckTakesPrecedenceOverNamedCondition()
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = "name: Project\nsteps: [Review]",
            ["Project/Conditions/NotSubmitted.yaml"] = "event: Submitted\nnot: true",
            ["Project/Steps/Review.yaml"] = "ends:\n  name: NotSubmitted\n  event: Submitted"
        }));

        var condition = Assert.IsType<Condition>(parser.WorkflowDefinitions["Project"].Steps.Single().Ends);
        Assert.Null(condition.NamedCondition);
        Assert.False(condition.IsMet(new ObjectContext([])));
    }

    [Theory]
    [InlineData("Missing", "Condition Missing not found")]
    [InlineData("Group", "Cyclic condition reference: Group")]
    public void ModelParser_RejectsInvalidReferencesInsideNamedGroups(string reference, string message)
    {
        var exception = Assert.Throws<Exception>(() => new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = "name: Project\nsteps: [Review]",
            ["Project/Conditions/Group.yaml"] = $"and:\n  - {reference}",
            ["Project/Steps/Review.yaml"] = "ends: Group"
        })));

        Assert.Equal(message, exception.Message);
    }

    [Fact]
    public void ModelParser_UsesNamedGroupEventsForResetParentStep()
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = "name: Project\nsteps: [Flow]",
            ["Project/Conditions/Submission.yaml"] = "or:\n  - HasSubmitted\n  - event: Resubmitted",
            ["Project/Conditions/HasSubmitted.yaml"] = "event: Submitted",
            ["Project/Steps/Flow.yaml"] = "children: [Submit, Review]",
            ["Project/Steps/Submit.yaml"] = "ends: Submission",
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