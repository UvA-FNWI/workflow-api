using Moq;
using UvA.Workflow.Notifications;
using UvA.Workflow.Submissions;
using UvA.Workflow.Tests.Controllers.Helpers;
using UvA.Workflow.Tests.Helpers;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Tests.WorkflowInstances;

public class AssessmentWarningTests : ControllerTestsBase
{
    [Theory]
    [InlineData("GradeGap", "First")]
    [InlineData("Other", "Warnings")]
    [InlineData("Other.Warning", "First")]
    public void WarningNames_MustResolveUnambiguouslyWithinTheirPart(string name, string source)
    {
        var files = new DictionaryProvider(new()
        {
            ["Thesis/Entity.yaml"] = $$"""
                                       name: Thesis
                                       assessments:
                                         parts:
                                           - name: Assess
                                             sources: [{ name: {{source}} }]
                                             warnings:
                                               - { name: GradeGap, maximumDiscrepancy: 1.5, label: Discuss }
                                               - { name: {{name}}, inflectionPoint: 5.5, label: Review }
                                       """
        });

        var error = Assert.Throws<Exception>(() => new ModelParser(files));
        Assert.Contains("Assess", error.Message);
        Assert.Contains("warning", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("First", "Second", 7.495, "Review")]
    [InlineData("Second", "First", 7.495, "Review")]
    [InlineData("First", "Second", 7.494, "Complete")]
    [InlineData("Second", "First", 7.494, "Complete")]
    public async Task LastSubmission_SendsOneEmailBasedOnTheDisplayedGrades(
        string first, string last, double grade, string expectedSubject)
    {
        var definition = new ModelParser(new DictionaryProvider(new()
        {
            ["Thesis/Entity.yaml"] = """
                                     name: Thesis
                                     steps: [Assess]
                                     properties:
                                       - { name: FirstGrade, type: Double, calculation: { weight: 1 } }
                                       - { name: SecondGrade, type: Double, calculation: { weight: 1 } }
                                     assessments:
                                       parts:
                                         - name: Assess
                                           sources: [{ name: First }, { name: Second }]
                                           warnings:
                                             - name: GradeDiscrepancy
                                               maximumDiscrepancy: 1.5
                                               label: Discuss the grades
                                     """,
            ["Thesis/Steps/Assess.yaml"] = "ends: { and: [{ event: First }, { event: Second }] }",
            ["Thesis/Conditions/NeedsReview.yaml"] = """
                                                     value:
                                                       property: Assessment.Assess.Warnings.GradeDiscrepancy
                                                       equal: "true"
                                                     """,
            ["Thesis/Emails/Review.yaml"] = "subject: Review\nbody: Discuss the grades",
            ["Thesis/Emails/Complete.yaml"] = "subject: Complete\nbody: Publish the grade",
            ["Thesis/Forms/First.yaml"] = AssessorForm("First", "Second"),
            ["Thesis/Forms/Second.yaml"] = AssessorForm("Second", "First")
        })).WorkflowDefinitions["Thesis"];
        _modelService.WorkflowDefinitions.Add(definition.Name, definition);
        var instance = new WorkflowInstanceBuilder().With("Thesis", "Assess")
            .WithProperties(("FirstGrade", _ => 6d), ("SecondGrade", _ => grade)).Build();
        var submissions = new SubmissionService(_modelService, _instanceService, _instanceJournalServiceMock.Object,
            _jobService, _effectService);
        var sent = new List<MailMessage>();
        _mailServiceMock.Setup(m => m.Send(It.IsAny<MailMessage>(), _ct))
            .Callback<MailMessage, CancellationToken>((mail, _) => sent.Add(mail))
            .ReturnsAsync((MailMessage mail, CancellationToken _) => new MailDispatchResult(mail.To, [], []));

        async Task Submit(string name)
        {
            var form = definition.Forms.Single(f => f.Name == name);
            var state = FormSubmissionState.Resolve(instance, form, definition);
            var result = await submissions.SubmitSubmission(new(instance, state, form, name),
                UnitTestsHelpers.AdminUser, _ct);
            Assert.True(result.Success);
            Assert.Null(result.EffectResult?.Error);
        }

        await Submit(first);
        Assert.Empty(sent);
        await Submit(last);
        Assert.Equal(expectedSubject, Assert.Single(sent).Subject);
    }

    private static string AssessorForm(string name, string other) => $$"""
                                                                       name: {{name}}
                                                                       step: Assess
                                                                       pages:
                                                                         - name: Assessment
                                                                           elements:
                                                                             - question: {{name}}Grade
                                                                       onSubmit:
                                                                         - condition:
                                                                             and: [{ event: {{other}} }, { name: NeedsReview }]
                                                                           sendMail: { email: Review, to: examiner@example.org }
                                                                         - condition:
                                                                             and: [{ event: {{other}} }, { name: NeedsReview, not: true }]
                                                                           sendMail: { email: Complete, to: examiner@example.org }
                                                                       """;
}