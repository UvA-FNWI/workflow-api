using Microsoft.AspNetCore.Mvc;
using MongoDB.Bson;
using Moq;
using UvA.Workflow.Api.Assessments;
using UvA.Workflow.Api.Assessments.Dtos;
using UvA.Workflow.Api.Infrastructure;
using UvA.Workflow.Api.Submissions.Dtos;
using UvA.Workflow.Persistence;
using UvA.Workflow.Tests.Controllers.Helpers;
using UvA.Workflow.Tests.Helpers;
using UvA.Workflow.WorkflowModel;
using UvA.Workflow.WorkflowInstances;

namespace UvA.Workflow.Tests.Controllers;

public class HiddenAssessmentTests : ControllerTestsBase
{
    [Theory]
    [InlineData("all", false, false)]
    [InlineData("all", true, false)]
    [InlineData("all", true, true)]
    [InlineData("combined", false, false)]
    [InlineData("combined", true, false)]
    [InlineData("combined", true, true)]
    [InlineData("single", false, false)]
    [InlineData("single", true, false)]
    [InlineData("single", true, true)]
    [InlineData("page", false, false)]
    [InlineData("page", true, false)]
    [InlineData("page", true, true)]
    public async Task Results_HideUnpermittedPropertiesInAnswersAndNumericRows(
        string endpoint, bool firstReader, bool secondReader)
    {
        var (controller, instance, _) = Build(firstReader, secondReader);

        SourceResultDto[] results;
        if (endpoint == "page")
        {
            var response = await controller.GetSubmissionResults(instance.Id, "AssessmentSupervisor", "Content", _ct);
            results = [Assert.IsType<SourceResultDto>(Assert.IsType<OkObjectResult>(response.Result).Value)];
        }
        else
        {
            var response = endpoint == "all"
                ? await controller.GetAssessmentResults(instance.Id, _ct)
                : await controller.GetSubmissionResults(instance.Id,
                    endpoint == "combined" ? "AssessmentThesis" : "AssessmentSupervisor", _ct,
                    combine: endpoint == "combined");
            var dto = Assert.IsType<AssessmentDto>(Assert.IsType<OkObjectResult>(response.Result).Value);
            results = dto.Parts.SelectMany(p => p.SourceResults.Concat(p.Combined == null ? [] : [p.Combined]))
                .ToArray();
        }

        Assert.NotEmpty(results);
        foreach (var result in results)
        {
            var permitted = result.Id == "AssessmentSupervisor" ? firstReader
                : result.Id == "AssessmentSecondAssessor" ? secondReader
                : endpoint == "single" ? firstReader : firstReader && secondReader;
            var grade = Assert.Single(result.Answers, a => a.QuestionName == "ProblemStatement");
            Assert.Equal(permitted, grade.IsVisible);
            var complete = result.Id != "Combined" || endpoint != "single";
            var hasGrade = permitted && complete;
            Assert.Equal(hasGrade, grade.Value.HasValue);
            Assert.Null(Assert.Single(result.Answers, a => a.QuestionName == "TheoreticalFramework").Value);
            Assert.Equal(complete, Assert.Single(result.Answers, a => a.QuestionName == "Methods").Value.HasValue);
            var numericRows = result.PageResults.SelectMany(p => p.QuestionResults).ToArray();
            Assert.Equal(hasGrade, numericRows.Any(q => q.Name == "ProblemStatement"));
            Assert.DoesNotContain(numericRows, q => q.Name == "TheoreticalFramework");
        }

        Assert.Equal("8", instance.Properties["AssessmentSupervisor"]["ProblemStatement"].AsString);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Results_HideConditionalWarningAfterGradePublication(bool combine)
    {
        var (controller, instance, _) = Build(false, false);

        async Task<string[]> GetWarnings()
        {
            var response = combine
                ? await controller.GetSubmissionResults(instance.Id, "AssessmentThesis", _ct, combine: true)
                : await controller.GetAssessmentResults(instance.Id, _ct);
            var dto = Assert.IsType<AssessmentDto>(Assert.IsType<OkObjectResult>(response.Result).Value);
            var part = Assert.Single(dto.Parts, p => p.Id == "AssessmentThesis");
            return part.Warnings.Select(w => w.Label.En).ToArray();
        }

        const string thresholdWarning = "Grades are on opposite sides of the threshold";
        Assert.Equal(["Discuss the grades before publication", thresholdWarning], await GetWarnings());

        instance.Events["FinalGrade"] = new() { Id = "FinalGrade", Date = DateTime.UtcNow };
        Assert.Equal([thresholdWarning], await GetWarnings());
    }

    [Fact]
    public async Task Results_DoNotRevealDiscrepancyWithAnAssessorWhoseFormIsHidden()
    {
        var (controller, instance, viewer) = Build(false, false);
        viewer.Actions.Single().Forms = ["AssessmentSupervisor"];
        viewer.Actions.Add(new() { Type = RoleAction.ViewResults, Form = "AssessmentSecondAssessor" });

        var response = await controller.GetSubmissionResults(instance.Id, "AssessmentThesis", _ct, combine: true);
        var dto = Assert.IsType<AssessmentDto>(Assert.IsType<OkObjectResult>(response.Result).Value);
        var part = Assert.Single(dto.Parts);
        Assert.Equal("AssessmentSupervisor", Assert.Single(part.SourceResults).Id);
        Assert.Empty(part.Warnings);
    }

    [Fact]
    public async Task NamedWarning_UsesTheSameCourseConditionForResultsAndEffects()
    {
        var (controller, instance, _) = Build(false, false);
        var config = _modelService.WorkflowDefinitions[instance.WorkflowDefinition].AssessmentConfiguration!;
        var warning = config.Parts.Single(p => p.Name == "AssessmentThesis").Warnings
            .Single(w => w.Name == "GradeDiscrepancy");
        warning.Condition = new() { Value = new() { Property = "Course.Name", Equal = "=Thesis" } };
        var courseId = ObjectId.GenerateNewId().ToString();
        instance.Properties["Course"] = courseId;
        _workflowInstanceRepoMock.Setup(r => r.GetAllById(new[] { courseId },
                It.Is<Dictionary<string, string>>(projection => projection.ContainsKey("Name")), _ct))
            .ReturnsAsync([new() { ["_id"] = courseId, ["Name"] = "Thesis" }]);

        await AssertDiscrepancyInResultsAndEffects(controller, instance);
    }

    [Fact]
    public async Task NamedWarning_CanDependOnTheCalculatedFinalGrade()
    {
        var (controller, instance, _) = Build(false, false);
        var config = _modelService.WorkflowDefinitions[instance.WorkflowDefinition].AssessmentConfiguration!;
        var warning = config.Parts.Single(p => p.Name == "AssessmentThesis").Warnings
            .Single(w => w.Name == "GradeDiscrepancy");
        warning.Condition = new() { Value = new() { Property = "Assessment.FinalGrade", GreaterThan = "2" } };

        await AssertDiscrepancyInResultsAndEffects(controller, instance);
    }

    [Fact]
    public async Task Results_UnansweredAssessmentsHaveNoAverage()
    {
        var (controller, instance, _) = Build(false, false);
        instance.Properties.Remove("AssessmentSupervisor");
        instance.Properties.Remove("AssessmentSecondAssessor");

        var response = await controller.GetSubmissionResults(instance.Id, "AssessmentThesis", _ct, combine: true);
        var dto = Assert.IsType<AssessmentDto>(Assert.IsType<OkObjectResult>(response.Result).Value);
        var part = Assert.Single(dto.Parts);
        Assert.Equal(2, part.SourceResults.Length);
        Assert.All(part.SourceResults, source => Assert.Null(source.WeightedAverage));
        Assert.Null(part.Combined!.WeightedAverage);
        Assert.Empty(part.Warnings);

        const string lookup = "Assessment.AssessmentThesis.Combined.WeightedAverage";
        var context = await _instanceService.CreateContext(instance, [lookup], _ct);
        Assert.Null(context.Get(lookup));
    }

    [Fact]
    public async Task NamedWarning_IncludesSubmittedGradesReducedToZeroByADeduction()
    {
        var (controller, instance, _) = Build(false, false);
        instance.Properties["AssessmentSecondAssessor"] = new BsonDocument
        {
            ["ProblemStatement"] = "1", ["TheoreticalFramework"] = "1", ["Methods"] = "1",
            ["AnalysisEvaluationResults"] = "1", ["ArgumentationCreativity"] = "1",
            ["ConclusionDiscussion"] = "1", ["Structure"] = "1", ["LayoutLanguage"] = "1",
            ["Process"] = "-1,0"
        };

        var part = await AssertDiscrepancyInResultsAndEffects(controller, instance);
        Assert.Equal(0m, part.SourceResults.Single(s => s.Id == "AssessmentSecondAssessor").WeightedAverage);
    }

    private async Task<AssessmentPartDto> AssertDiscrepancyInResultsAndEffects(
        AssessmentsController controller, WorkflowInstance instance)
    {
        var response = await controller.GetSubmissionResults(instance.Id, "AssessmentThesis", _ct, combine: true);
        var dto = Assert.IsType<AssessmentDto>(Assert.IsType<OkObjectResult>(response.Result).Value);
        var part = Assert.Single(dto.Parts);
        Assert.Contains(part.Warnings, w => w.Label.En == "Discuss the grades before publication");
        const string lookup = "Assessment.AssessmentThesis.Warnings.GradeDiscrepancy";
        var context = await _instanceService.CreateContext(instance, [lookup], _ct);
        Assert.Equal(true, context.Get(lookup));
        return part;
    }

    [Fact]
    public async Task NamedWarning_IsAvailableToWorkflowConditionsUntilPublication()
    {
        var (_, instance, _) = Build(false, false);
        const string warning = "Assessment.AssessmentThesis.Warnings.GradeDiscrepancy";

        var before = await _instanceService.CreateContext(instance, [warning], _ct);
        Assert.Equal(true, before.Get(warning));

        instance.Events["FinalGrade"] = new() { Id = "FinalGrade", Date = DateTime.UtcNow };
        var after = await _instanceService.CreateContext(instance, [warning], _ct);
        Assert.Equal(false, after.Get(warning));
    }

    [Theory]
    [InlineData("draft")]
    [InlineData("ungraded")]
    public async Task NamedWarning_RequiresSubmittedGrades(string state)
    {
        var (_, instance, _) = Build(false, false);
        if (state == "draft")
            instance.Events.Remove("AssessmentSecondAssessor");
        else
            instance.Properties.Remove("AssessmentSecondAssessor");

        const string warning = "Assessment.AssessmentThesis.Warnings.GradeDiscrepancy";
        var context = await _instanceService.CreateContext(instance, [warning], _ct);
        Assert.Equal(false, context.Get(warning));
    }

    [Fact]
    public async Task Results_ShowNoWarningsWhenGradesAgreeBeforePublication()
    {
        var (controller, instance, _) = Build(false, false);
        instance.Properties["AssessmentSecondAssessor"] = instance.Properties["AssessmentSupervisor"];

        var response = await controller.GetAssessmentResults(instance.Id, _ct);
        var dto = Assert.IsType<AssessmentDto>(Assert.IsType<OkObjectResult>(response.Result).Value);

        Assert.Empty(Assert.Single(dto.Parts, p => p.Id == "AssessmentThesis").Warnings);
    }

    [Fact]
    public async Task CombinedResults_ReturnMessageDetailsForEachSourceAnswer()
    {
        const string supervisor = "AssessmentSupervisor";
        const string secondAssessor = "AssessmentSecondAssessor";
        const string question = "Methods";
        var (controller, instance, viewer) = Build(false, false);
        _modelService.WorkflowDefinitions[instance.WorkflowDefinition].Messages = new() { Enabled = true };
        viewer.Actions.Add(new() { Type = RoleAction.ViewMessages, Forms = [supervisor, secondAssessor] });
        viewer.Actions.Add(new()
            { Type = RoleAction.AddMessages, PropertyDefinition = $"{secondAssessor}.{question}" });

        var response = await controller.GetSubmissionResults(instance.Id, "AssessmentThesis", _ct, combine: true);
        var dto = Assert.IsType<AssessmentDto>(Assert.IsType<OkObjectResult>(response.Result).Value);
        var part = Assert.Single(dto.Parts);

        Assert.Collection(part.SourceResults,
            source => Assert.Equal(
                new QuestionMessagesDto(instance.Id, $"{supervisor}.{question}", CanView: true, CanAdd: false),
                Assert.Single(source.Answers, answer => answer.QuestionName == question).Messages),
            source => Assert.Equal(
                new QuestionMessagesDto(instance.Id, $"{secondAssessor}.{question}", CanView: true, CanAdd: true),
                Assert.Single(source.Answers, answer => answer.QuestionName == question).Messages));
        Assert.All(part.Combined!.Answers, answer => Assert.Null(answer.Messages));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("AssessmentSupervisor", false)]
    [InlineData("AssessmentCombined", true)]
    [InlineData("ReviewComments", true)]
    public async Task CombinedSourceAnswer_UsesTheReferencedFormsPropertyGrant(string? grantedForm, bool visible)
    {
        var (controller, instance, viewer) = Build(false, false);
        _modelService.WorkflowDefinitions["Assessment-PP"].Properties
            .Single(p => p.Name == "ProblemStatementComments").Visibility = PropertyVisibility.Hidden;
        instance.Properties["AssessmentCombined"] =
            new BsonDocument { ["ProblemStatementComments"] = "Private comment" };
        if (grantedForm == "ReviewComments")
            _modelService.GetForm(instance, "AssessmentCombined").Name = "ReviewComments";
        if (grantedForm != null)
            viewer.Actions.Add(new()
            {
                Type = RoleAction.ViewHidden, Form = grantedForm, PropertyDefinition = "ProblemStatementComments"
            });

        var response = await controller.GetSubmissionResults(instance.Id, "AssessmentThesis", _ct, combine: true);
        var dto = Assert.IsType<AssessmentDto>(Assert.IsType<OkObjectResult>(response.Result).Value);
        var answer = Assert.Single(Assert.Single(dto.Parts).Combined!.Answers,
            a => a.QuestionName == "ProblemStatementComments");

        Assert.Equal(visible, answer.IsVisible);
        Assert.Equal(visible ? "Private comment" : null, answer.Value?.GetString());
    }

    [Fact]
    public async Task CombinedSourceFile_UsesTheSourcesFileMetadata()
    {
        var (controller, instance, viewer) = Build(false, false);
        var definition = _modelService.WorkflowDefinitions["Assessment-PP"];
        var document = new FilePropertyDefinition
        {
            Name = "PrivateDocument", Type = "File", ParentType = definition,
            Visibility = PropertyVisibility.Hidden,
            Results = new() { Type = ResultType.Source, Source = "AssessmentCombined" }
        };
        definition.Properties.Add(document);
        var page = definition.Forms.Single(f => f.Name == "Assessment").Pages[0];
        page.PageElements = [.. page.PageElements, new() { Question = document.Name, QuestionDefinition = document }];
        instance.Properties["AssessmentSupervisor"][document.Name] =
            new ArtifactInfo("hidden-reader-file", "hidden.pdf").ToBsonDocument();
        instance.Properties["AssessmentCombined"] = new BsonDocument
        {
            [document.Name] = new ArtifactInfo("permitted-source-file", "source.pdf").ToBsonDocument()
        };
        viewer.Actions.Add(new()
        {
            Type = RoleAction.ViewHidden, Form = "AssessmentCombined", PropertyDefinition = document.Name
        });

        var response = await controller.GetSubmissionResults(instance.Id, "AssessmentThesis", _ct, combine: true);
        var dto = Assert.IsType<AssessmentDto>(Assert.IsType<OkObjectResult>(response.Result).Value);
        var answer = Assert.Single(Assert.Single(dto.Parts).Combined!.Answers,
            a => a.QuestionName == document.Name);

        Assert.True(answer.IsVisible);
        Assert.Equal("source.pdf", answer.Value?.GetString());
        var file = Assert.Single(answer.Files!);
        Assert.Equal("permitted-source-file", file.Id);
        Assert.Equal("source.pdf", file.Name);
        Assert.False(string.IsNullOrWhiteSpace(file.AccessToken));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task CombinedNumericRows_RequireContributorGrantsIndependentlyOfTheSourceAnswer(
        bool sourceGranted, bool readersGranted)
    {
        var (controller, instance, viewer) = Build(readersGranted, readersGranted);
        _modelService.WorkflowDefinitions["Assessment-PP"].Properties
                .Single(p => p.Name == "ProblemStatement").Results =
            new() { Type = ResultType.Source, Source = "AssessmentCombined" };
        instance.Properties["AssessmentCombined"] = new BsonDocument { ["ProblemStatement"] = "10" };
        if (sourceGranted)
            viewer.Actions.Add(new()
            {
                Type = RoleAction.ViewHidden, Form = "AssessmentCombined", PropertyDefinition = "ProblemStatement"
            });

        var response = await controller.GetSubmissionResults(instance.Id, "AssessmentThesis", _ct, combine: true);
        var dto = Assert.IsType<AssessmentDto>(Assert.IsType<OkObjectResult>(response.Result).Value);
        var combined = Assert.Single(dto.Parts).Combined!;
        var answer = Assert.Single(combined.Answers, a => a.QuestionName == "ProblemStatement");
        Assert.Equal(sourceGranted, answer.IsVisible);
        Assert.Equal(sourceGranted ? "10" : null, answer.Value?.GetString());
        var rows = combined.PageResults.SelectMany(p => p.QuestionResults)
            .Where(q => q.Name == "ProblemStatement").ToArray();
        if (readersGranted)
            Assert.Equal(7.33, Assert.Single(rows).Answer);
        else
            Assert.Empty(rows);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CombinedOverview_IncludesPagesForBothSources(bool combine)
    {
        var (controller, instance, _) = Build(false, false);
        var assessment = _modelService.WorkflowDefinitions["Assessment-PP"];
        var form = assessment.Forms.Single(f => f.Name == "Assessment");

        Page CreatePage(string name, string questionName, params string[] sources)
        {
            var question = assessment.Properties.Single(p => p.Name == questionName);
            return new Page
            {
                Name = name,
                Sources = sources,
                PageElements =
                [
                    new PageElement
                    {
                        Question = question.Name,
                        QuestionDefinition = question
                    }
                ]
            };
        }

        form.Pages =
        [
            CreatePage("Shared", "Methods", "AssessmentSupervisor", "AssessmentSecondAssessor"),
            CreatePage("SupervisorOnly", "Structure", "AssessmentSupervisor"),
            CreatePage("SecondAssessorOnly", "LayoutLanguage", "AssessmentSecondAssessor")
        ];

        instance.Properties["AssessmentSupervisor"]["Structure"] = "9";
        instance.Properties["AssessmentSecondAssessor"]["LayoutLanguage"] = "8";

        var response = combine
            ? await controller.GetSubmissionResults(instance.Id, "AssessmentThesis", _ct, combine: true)
            : await controller.GetAssessmentResults(instance.Id, _ct);

        var dto = Assert.IsType<AssessmentDto>(Assert.IsType<OkObjectResult>(response.Result).Value);
        var part = Assert.Single(dto.Parts, p => p.Id == "AssessmentThesis");
        var supervisor = Assert.Single(part.SourceResults, s => s.Id == "AssessmentSupervisor");
        var secondAssessor = Assert.Single(part.SourceResults, s => s.Id == "AssessmentSecondAssessor");
        var combined = Assert.IsType<SourceResultDto>(part.Combined);

        Assert.Equal(
            new[] { "Shared", "SupervisorOnly" },
            supervisor.PageResults.Select(p => p.Name).OrderBy(n => n));
        Assert.Equal(
            new[] { "SecondAssessorOnly", "Shared" },
            secondAssessor.PageResults.Select(p => p.Name).OrderBy(n => n));
        Assert.Equal(
            new[] { "SecondAssessorOnly", "Shared", "SupervisorOnly" },
            combined.PageResults.Select(p => p.Name).OrderBy(n => n));

        Assert.Equal(6.33m, combined.PageResults.Single(p => p.Name == "Shared").WeightedAverage);
        Assert.Equal(9m, combined.PageResults.Single(p => p.Name == "SupervisorOnly").WeightedAverage);
        Assert.Equal(8m, combined.PageResults.Single(p => p.Name == "SecondAssessorOnly").WeightedAverage);

        var pages = Assert.IsType<UvA.Workflow.Api.Submissions.Dtos.FormDto>(part.Form).Pages;
        Assert.All(pages, page =>
        {
            Assert.True(page.IsActive);
            Assert.NotEmpty(page.Elements);
        });
    }

    private (AssessmentsController, WorkflowInstance, Role) Build(bool firstReader, bool secondReader)
    {
        var definition = _modelService.WorkflowDefinitions["Project-PP"];
        var assessment = _modelService.WorkflowDefinitions["Assessment-PP"];
        assessment.Properties.Single(p => p.Name == "ProblemStatement").Visibility = PropertyVisibility.Hidden;
        assessment.Properties.Single(p => p.Name == "TheoreticalFramework").Visibility = PropertyVisibility.Hidden;
        var viewer = new Role
        {
            Name = "HiddenViewer",
            Actions = [new() { Type = RoleAction.View, Forms = ["AssessmentSupervisor", "AssessmentSecondAssessor"] }]
        };
        if (firstReader)
            viewer.Actions.Add(new()
            {
                Type = RoleAction.ViewHidden, Form = "AssessmentSupervisor", PropertyDefinition = "ProblemStatement"
            });
        if (secondReader)
            viewer.Actions.Add(new()
            {
                Type = RoleAction.ViewHidden, Form = "AssessmentSecondAssessor", PropertyDefinition = "ProblemStatement"
            });
        definition.Roles.Add(viewer);
        var instance = new WorkflowInstanceBuilder()
            .With("Project-PP", "AssessmentThesis")
            .WithProperties(
                ("AssessmentSupervisor", _ => new BsonDocument
                {
                    ["ProblemStatement"] = "8", ["TheoreticalFramework"] = "9", ["Methods"] = "7"
                }),
                ("AssessmentSecondAssessor", _ => new BsonDocument
                {
                    ["ProblemStatement"] = "6", ["TheoreticalFramework"] = "7", ["Methods"] = "5"
                }))
            .WithEvent("AssessmentSupervisor", DateTime.UtcNow)
            .WithEvent("AssessmentSecondAssessor", DateTime.UtcNow)
            .Build();
        MockCurrentUser("HiddenViewer");
        MockInstance(instance);
        MockEmptyEventLog(instance);
        MockEmptyRelatedInstanceLookups();
        var factory = new AssessmentDtoFactory(new ArtifactTokenService(UnitTestsHelpers.TestS3Config),
            _modelService, _assessmentService, _instanceService);
        var controller = new AssessmentsController(_workflowInstanceService, _userServiceMock.Object,
            _workflowInstanceRepoMock.Object, _assessmentService, _instanceService, factory, _rightsService);

        return (controller, instance, viewer);
    }
}