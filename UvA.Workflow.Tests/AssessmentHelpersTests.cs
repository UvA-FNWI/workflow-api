using MongoDB.Bson;
using UvA.Workflow.Api.Submissions.Dtos;
using UvA.Workflow.Assessments;
using UvA.Workflow.Tools;

namespace UvA.Workflow.Tests;

public class AssessmentHelpersTests
{
    private static QuestionResult[] Page(params (int weight, double answer)[] fields) =>
        fields.Select(f => new QuestionResult { Weight = f.weight, Answer = f.answer }).ToArray();

    private static SourceResult Source(string name, params (string pageName, QuestionResult[] questions)[] pages)
    {
        var pageResults = pages.Select(p =>
        {
            var weight = p.questions.Sum(q => q.Weight!.Value);
            var avg = weight == 0
                ? 0
                : Math.Round(
                    p.questions.Sum(q => (decimal)q.Answer * q.Weight!.Value) / weight,
                    2, MidpointRounding.AwayFromZero);
            return new PageResult
            {
                Name = p.pageName,
                Weight = weight,
                WeightedAverage = avg,
                QuestionResults = p.questions.ToList()
            };
        }).ToList();

        var totalWeight = pageResults.Sum(p => p.Weight!.Value);
        decimal? sourceAverage = totalWeight == 0
            ? null
            : Math.Round(
                pageResults.Sum(p => p.WeightedAverage!.Value * p.Weight!.Value) / totalWeight,
                2, MidpointRounding.AwayFromZero);

        return new SourceResult { Name = name, WeightedAverage = sourceAverage, PageResults = pageResults };
    }

    // Builds an AssessmentPart config with the given source names and weights
    private static AssessmentPart PartConfig(params (string name, decimal weight)[] sources)
        => new()
        {
            Name = "TestPart",
            Sources = sources.Select(s => new AssessmentSource { Name = s.name, Weight = s.weight }).ToList()
        };

    // Builds an AssessmentConfiguration with the given part names and weights
    private static AssessmentConfiguration Config(params (string name, decimal weight)[] parts)
        => new()
        {
            Parts = parts.Select(p => new AssessmentPart { Name = p.name, Weight = p.weight }).ToList()
        };

    // Builds an AssessmentPartResult with a pre-computed weighted average
    private static AssessmentPartResult PartResult(string name, decimal? weightedAverage)
        => new() { Name = name, Combined = new() { WeightedAverage = weightedAverage } };

    // Builds a SubmissionContext from a simple description of pages and answers.
    // Answers are stored in the instance under propertyName (nested) so that
    // GetProperty(propertyName, fieldName) resolves correctly.
    private static (Form, ObjectContext) CreateContext(
        string formName,
        string propertyName,
        params (string pageName, (string fieldName, decimal weight, double answer)[] questions)[] pages)
    {
        var definition = new WorkflowDefinition { Name = formName };
        var form = new Form
        {
            Name = formName,
            PropertyName = propertyName,
            WorkflowDefinition = definition,
            Pages = pages.Select(p => new Page
            {
                Name = p.pageName,
                PageElements = p.questions
                    .Select(q =>
                    {
                        var propDef = new DoublePropertyDefinition
                        {
                            Name = q.fieldName,
                            ParentType = definition,
                            Type = "Double",
                            Calculation = new CalculationSettings { Weight = q.weight }
                        };
                        return new PageElement { Question = propDef.Name, QuestionDefinition = propDef };
                    })
                    .ToArray()
            }).ToList()
        };

        // Store all answers in a BsonDocument nested under propertyName
        var dict = new Dictionary<Lookup, object?>();

        var doc = new BsonDocument();
        foreach (var (_, questions) in pages)
        foreach (var (fieldName, _, answer) in questions)
            dict.Add(new PropertyLookup($"{formName}.{fieldName}"), answer);

        return (form, new ObjectContext(dict));
    }

    [Fact]
    public void CalculatePartWeightedAverage_SingleSource_FullyFilled_ReturnsSourceAverage()
    {
        var partConfig = PartConfig(("supervisor", 1));
        var sources = new[]
        {
            Source("supervisor",
                ("Report", Page((1, 3), (1, 3), (2, 4), (1, 5), (2, 4), (1, 7))), // avg = 4.25, weight = 8
                ("Process", Page((1, 7), (1, 7), (1, 7), (2, 7), (1, 7), (1, 7), (1, 7))), // avg = 7,    weight = 8
                ("Presentation", Page((1, 6), (1, 5), (2, 4)))) // avg = 4.75, weight = 4
        };
        // source avg: (4.25 * 8 + 7 * 8 + 4.75 * 4) / 20 = 5.45

        var result = AssessmentHelpers.CalculatePartWeightedAverage(partConfig, sources);

        Assert.Equal(5.45m, result);
    }

    [Fact]
    public void CalculatePartWeightedAverage_TwoSources_EqualWeights_BothFilled_AveragesBothSources()
    {
        var partConfig = PartConfig(("supervisor", 1), ("reader", 1));
        var sources = new[]
        {
            Source("supervisor",
                ("Report", Page((1, 3), (1, 3), (2, 4), (1, 5), (2, 4), (1, 7))), // avg = 4.25, weight = 8
                ("Process", Page((1, 7), (1, 7), (1, 7), (2, 7), (1, 7), (1, 7), (1, 7))), // avg = 7,    weight = 8
                ("Presentation", Page((1, 6), (1, 5), (2, 4)))), // avg = 4.75, weight = 4
            Source("reader",
                ("Report", Page((1, 6), (1, 7), (2, 7), (1, 7), (2, 7), (1, 7))), // avg = 6.88, weight = 8
                ("Process", Page((1, 5), (1, 5), (1, 5), (2, 5), (1, 5), (1, 5), (1, 5))), // avg = 5,    weight = 8
                ("Presentation", Page((1, 5), (1, 6), (2, 7)))) // avg = 6.25, weight = 4
        };
        // supervisor avg: 5.45 (weight 1), reader avg: 6.0 (weight 1)
        // part avg: (5.45 * 1 + 6.0 * 1) / 2 = 5.73

        var result = AssessmentHelpers.CalculatePartWeightedAverage(partConfig, sources);

        Assert.Equal(5.73m, Math.Round(result!.Value, 2, MidpointRounding.AwayFromZero));
    }

    [Fact]
    public void CalculatePartWeightedAverage_TwoSources_DifferentWeights_BothFilled_WeightsSourcesCorrectly()
    {
        var partConfig = PartConfig(("supervisor", 2), ("reader", 1));
        var sources = new[]
        {
            Source("supervisor",
                ("Report", Page((1, 3), (1, 3), (2, 4), (1, 5), (2, 4), (1, 7))), // avg = 4.25, weight = 8
                ("Process", Page((1, 7), (1, 7), (1, 7), (2, 7), (1, 7), (1, 7), (1, 7))), // avg = 7,    weight = 8
                ("Presentation", Page((1, 6), (1, 5), (2, 4)))), // avg = 4.75, weight = 4
            Source("reader",
                ("Report", Page((1, 6), (1, 7), (2, 7), (1, 7), (2, 7), (1, 7))), // avg = 6.88, weight = 8
                ("Process", Page((1, 5), (1, 5), (1, 5), (2, 5), (1, 5), (1, 5), (1, 5))), // avg = 5,    weight = 8
                ("Presentation", Page((1, 5), (1, 6), (2, 7)))) // avg = 6.25, weight = 4
        };
        // supervisor avg: 5.45 (weight 2), reader avg: 6.0 (weight 1)
        // part avg: (5.45 * 2 + 6.0 * 1) / 3 = 16.9 / 3 = 5.63

        var result = AssessmentHelpers.CalculatePartWeightedAverage(partConfig, sources);

        Assert.Equal(5.63m, Math.Round(result!.Value, 2, MidpointRounding.AwayFromZero));
    }

    [Fact]
    public void CalculatePartWeightedAverage_SkipsUngradedSource()
    {
        var partConfig = PartConfig(("supervisor", 1), ("reader", 1));
        var sources = new[]
        {
            Source("supervisor",
                ("Report", Page((1, 3), (1, 3), (2, 4), (1, 5), (2, 4), (1, 7))), // avg = 4.25, weight = 8
                ("Process", Page((1, 7), (1, 7), (1, 7), (2, 7), (1, 7), (1, 7), (1, 7))), // avg = 7,    weight = 8
                ("Presentation", Page((1, 6), (1, 5), (2, 4)))), // avg = 4.75, weight = 4
            new SourceResult { Name = "reader" }
        };

        var result = AssessmentHelpers.CalculatePartWeightedAverage(partConfig, sources);

        Assert.Equal(5.45m, result);
    }

    [Fact]
    public void CalculatePartWeightedAverage_NoGradedSources_ReturnsNull()
    {
        var partConfig = PartConfig(("supervisor", 1));
        var result = AssessmentHelpers.CalculatePartWeightedAverage(partConfig, [new() { Name = "supervisor" }]);

        Assert.Null(result);
    }

    [Fact]
    public void CalculatePartWeightedAverage_SourceInConfigHasNoMatchingResult_SkipsMissingSource()
    {
        var partConfig = PartConfig(("supervisor", 1), ("reader", 1));
        var sources = new[]
        {
            Source("supervisor", ("Report", Page((1, 7), (1, 7)))) // avg = 7, weight = 2
            // "reader" has no SourceResult at all in the list
        };
        // reader is null from FirstOrDefault → skipped, only supervisor counted
        // part avg: (7 * 1) / 1 = 7.0

        var result = AssessmentHelpers.CalculatePartWeightedAverage(partConfig, sources);

        Assert.Equal(7.0m, result);
    }

    // ─── CalculateFinalGrade ──────────────────────────────────────────────────

    [Fact]
    public void CalculateFinalGrade_SinglePart_Submitted_ReturnsPartAverage()
    {
        var config = Config(("WrittenReport", 1));
        var parts = new[] { PartResult("WrittenReport", 7.5m) };

        var (resultUnrounded, resultRounded) = AssessmentHelpers.CalculateFinalGrade(config, parts);

        Assert.Equal(7.5m, resultUnrounded);
        Assert.Equal(7.5f, resultRounded);
    }

    [Fact]
    public void CalculateFinalGrade_TwoParts_BothSubmitted_ReturnsWeightedAverage()
    {
        var config = Config(("WrittenReport", 60), ("Presentation", 40));
        var parts = new[]
        {
            PartResult("WrittenReport", 8.0m),
            PartResult("Presentation", 6.0m)
        };
        // (8 * 60 + 6 * 40) / (60 + 40) = 7.2

        var (resultUnrounded, resultRounded) = AssessmentHelpers.CalculateFinalGrade(config, parts);

        Assert.Equal(7.2m, resultUnrounded);
        Assert.Equal(7.2f, resultRounded);
    }

    [Fact]
    public void CalculateFinalGrade_TwoParts_OneNotSubmitted_NormalizesOnlyBySubmittedWeight()
    {
        var config = Config(("WrittenReport", 60), ("Presentation", 40));
        var parts = new[]
        {
            PartResult("WrittenReport", 8.0m),
            PartResult("Presentation", null) // not submitted yet
        };
        // Only WrittenReport submitted → (8 * 60) / 60 = 8.0

        var (resultUnrounded, resultRounded) = AssessmentHelpers.CalculateFinalGrade(config, parts);

        Assert.Equal(8.0m, resultUnrounded);
        Assert.Equal(8.0f, resultRounded);
    }

    [Fact]
    public void CalculateFinalGrade_NothingSubmitted_ReturnsZero()
    {
        var config = Config(("WrittenReport", 60), ("Presentation", 40));
        var parts = new[]
        {
            PartResult("WrittenReport", null),
            PartResult("Presentation", null)
        };

        var (resultUnrounded, resultRounded) = AssessmentHelpers.CalculateFinalGrade(config, parts);

        Assert.Equal(0m, resultUnrounded);
        Assert.Equal(0f, resultRounded);
    }

    [Fact]
    public void CalculateFinalGrade_ThreeParts_AllSubmitted_ReturnsWeightedAverage()
    {
        var config = Config(("Report", 60), ("Presentation", 20), ("Process", 20));
        var parts = new[]
        {
            PartResult("Report", 8.0m),
            PartResult("Presentation", 7.0m),
            PartResult("Process", 6.0m)
        };
        // (8 * 60 + 7 * 20 + 6 * 20) / 100 = 7.4

        var (resultUnrounded, resultRounded) = AssessmentHelpers.CalculateFinalGrade(config, parts);

        Assert.Equal(7.4m, resultUnrounded);
        Assert.Equal(7.4f, resultRounded);
    }

    [Fact]
    public void CalculateFinalGrade_PartInConfigHasNoMatchingResult_SkipsMissingPart()
    {
        var config = Config(("WrittenReport", 60), ("Presentation", 40));
        var parts = new[]
        {
            PartResult("WrittenReport", 8.0m)
            // "Presentation" has no AssessmentPartResult at all in the list
        };
        // Presentation is null from FirstOrDefault → filtered by pair.Result != null
        // submittedWeight = 60 → (8 * 60) / 60 = 8.0

        var (resultUnrounded, resultRounded) = AssessmentHelpers.CalculateFinalGrade(config, parts);

        Assert.Equal(8.0m, resultUnrounded);
        Assert.Equal(8.0f, resultRounded);
    }

    [Fact]
    public void CalculateFinalGrade_EmptyConfig_ReturnsZero()
    {
        var config = new AssessmentConfiguration(); // no parts
        var parts = Array.Empty<AssessmentPartResult>();

        var (resultUnrounded, resultRounded) = AssessmentHelpers.CalculateFinalGrade(config, parts);

        Assert.Equal(0m, resultUnrounded);
        Assert.Equal(0f, resultRounded);
    }

    // ─── CalculateSourceResult ────────────────────────────────────────────────

    [Fact]
    public void CalculateSourceResult_AllPagesFilled_ReturnsCorrectPageResultsAndName()
    {
        var (form, context) = CreateContext("supervisor", "supervisor",
            ("Report", [("Quality", 2, 8.0), ("Depth", 1, 7.0)]), // avg = (8*2+7*1)/3 = 7.67, weight = 3
            ("Process", [("Clarity", 1, 6.0)])); // avg = 6.0, weight = 1

        var result = AssessmentHelpers.CalculateSourceResult(form, context, pageName: null);

        // Name must match Form.Name, not PropertyName
        Assert.Equal("supervisor", result.Name);
        Assert.Equal(2, result.PageResults.Count);

        var report = result.PageResults.Single(p => p.Name == "Report");
        Assert.Equal(3m, report.Weight);
        Assert.Equal(7.67m,
            Math.Round(report.WeightedAverage!.Value, 2, MidpointRounding.AwayFromZero)); // (8*2 + 7*1) / 3

        var process = result.PageResults.Single(p => p.Name == "Process");
        Assert.Equal(1m, process.Weight);
        Assert.Equal(6.0m, process.WeightedAverage);
    }

    [Fact]
    public void CalculateSourceResult_AllPagesFilled_ReturnsCorrectSourceWeightedAverage()
    {
        var (form, context) = CreateContext("supervisor", "supervisor",
            ("Report", [("Quality", 2, 8.0), ("Depth", 1, 7.0)]), // avg = 7.67, weight = 3
            ("Process", [("Clarity", 1, 6.0)])); // avg = 6.0, weight = 1

        var result = AssessmentHelpers.CalculateSourceResult(form, context, pageName: null);

        // (7.67 * 3 + 6.0 * 1) / 4 = 29.01 / 4 = 7.25
        Assert.Equal(7.25m, result.WeightedAverage);
    }

    [Fact]
    public void MappedPages_DisplayFinalGradeSharesWithoutChangingGrades()
    {
        var (form, context) = CreateContext("supervisor", "supervisor",
            ("Lab", [("Planning", 1, 8.0), ("Skills", 9, 7.0)]),
            ("Report", [("Title", 1, 6.0), ("Body", 17, 7.0)]),
            ("Writing", [("Language", 1, 9.0)]));
        form.WorkflowDefinition.AssessmentConfiguration =
            Config(("Practical", 80), ("Thesis", 90), ("Guidance", 10), ("Presentation", 20));
        var original = AssessmentHelpers.CalculateSourceResult(form, context, null);
        form.Pages[0].AssessmentPart = "Practical";
        form.Pages[1].AssessmentPart = "Thesis";
        form.Pages[2].AssessmentPart = "Guidance";

        var pages = FormDto.Create(form, context).Pages;
        Assert.Equal(new decimal?[] { 40, 45, 5 }, pages.Select(page => page.Percentage));
        var result = AssessmentHelpers.CalculateSourceResult(form, context, null);
        Assert.Equal(original.WeightedAverage, result.WeightedAverage);
        Assert.Equal(7.1m, result.PageResults[0].WeightedAverage);
        var expected = new decimal?[] { 4, 36, 2.5m, 42.5m, 5 };
        Assert.Equal(expected, pages.SelectMany(p => p.Elements)
            .Select(e => Assert.IsAssignableFrom<WeightedQuestionDto>(e.Question).Percentage));
        Assert.Equal(expected, result.PageResults.SelectMany(p => p.QuestionResults).Select(q => q.Percentage));
    }

    [Fact]
    public void MappedPage_UsesUnroundedPartShareAndHandlesZeroTotal()
    {
        var (form, context) = CreateContext("supervisor", "supervisor",
            ("Report", [("Title", 1, 6.0), ("Body", 1, 8.0)]));
        form.Pages[0].AssessmentPart = "Thesis";
        form.WorkflowDefinition.AssessmentConfiguration = Config(("Thesis", 1), ("Presentation", 2));
        var page = Assert.Single(FormDto.Create(form, context).Pages);
        Assert.Equal(33.33m, page.Percentage);
        Assert.Equal(1m / 3m * 100 / 2, Assert.IsType<DoubleQuestionDto>(page.Elements[0].Question).Percentage);

        form.WorkflowDefinition.AssessmentConfiguration = Config(("Thesis", 0));
        page = Assert.Single(FormDto.Create(form, context).Pages);
        Assert.Null(page.Percentage);
        Assert.Null(Assert.IsType<DoubleQuestionDto>(page.Elements[0].Question).Percentage);
    }

    [Fact]
    public void CalculateSourceResult_OnlyGradesPagesAssignedToTheSource()
    {
        var (form, context) = CreateContext("assessor", "assessor",
            ("Report", [("Quality", 10, 8.0)]),
            ("Process", [("Clarity", 75, 8.0)]),
            ("Contribution", [("Independence", 15, 0.0)]));
        form.Pages[2].Sources = ["supervisor"];
        var derivedForm = new Form
        {
            Name = form.Name,
            PropertyName = form.PropertyName,
            WorkflowDefinition = form.WorkflowDefinition,
            TargetForm = form
        };

        var result = AssessmentHelpers.CalculateSourceResult(derivedForm, context, pageName: null);

        Assert.Equal(8m, result.WeightedAverage);
        Assert.Equal(2, result.PageResults.Count);
        var pageResult = Assert.Single(
            AssessmentHelpers.CalculateSourceResult(derivedForm, context, pageName: "Report").PageResults);
        Assert.Equal("Report", pageResult.Name);
        var formPages = FormDto.Create(derivedForm, context).Pages;
        Assert.Equal(10m, formPages[0].Percentage);
        var question = Assert.IsAssignableFrom<WeightedQuestionDto>(Assert.Single(formPages[0].Elements).Question);
        Assert.Equal(10m, question.Percentage);
        Assert.Null(formPages[2].Percentage);
    }

    [Fact]
    public void CalculateCombined_KeepsSourceOnlyPagesAndOmitsNonComparableQuestions()
    {
        var supervisor = Source("supervisor", ("Report", Page((85, 8))), ("Contribution", Page((15, 9))));
        var assessor = Source("assessor", ("Report", Page((85, 8))));
        supervisor.PageResults[0].QuestionResults[0].Name = "Holistic";
        assessor.PageResults[0].QuestionResults[0].Name = "Detailed";

        var result = AssessmentHelpers.CalculateCombined(
            PartConfig(("supervisor", 2), ("assessor", 1)), [supervisor, assessor]);

        Assert.Equal(2, result.PageResults.Count);
        Assert.Equal(8m, result.PageResults[0].WeightedAverage);
        Assert.Empty(result.PageResults[0].QuestionResults);
        Assert.Equal(9m, result.PageResults[1].WeightedAverage);
    }

    [Theory]
    [InlineData(50, 50, null, 5.964, 6.0f)]
    [InlineData(70, 30, null, 6.4296, 6.4f)]
    [InlineData(70, 30, 6.0, 6.6096, 6.6f)]
    public void CalculateCombined_AppliesPageWeightsToTheFinalGrade(
        int supervisorWeight, int reviewerWeight, double? reviewerProcess, double expectedUnrounded,
        float expectedRounded)
    {
        var part = PartConfig(("supervisor", supervisorWeight), ("reviewer", reviewerWeight));
        part.Weight = 1;
        var config = new AssessmentConfiguration { Parts = [part], GradingBasis = GradingBasis.Decimal };
        var supervisor = GradeSource("supervisor", ("Product", 60, 8.88), ("Process", 40, 4.5));
        var reviewer = reviewerProcess is { } process
            ? GradeSource("reviewer", ("Product", 60, 5), ("Process", 40, process))
            : GradeSource("reviewer", ("Product", 60, 5));

        var combined = AssessmentHelpers.CalculateCombined(part, [supervisor, reviewer]);
        var finalGrade =
            AssessmentHelpers.CalculateFinalGrade(config, [new() { Name = part.Name, Combined = combined }]);

        Assert.Equal((decimal)expectedUnrounded, combined.WeightedAverage);
        Assert.Equal(((decimal)expectedUnrounded, expectedRounded), finalGrade);
    }

    [Fact]
    public void CalculateCombined_ThreeAssessors_NormalizesWeightsForEachPage()
    {
        var part = PartConfig(("supervisor", 50), ("reviewer", 30), ("third", 20));
        var supervisor = GradeSource("supervisor", ("Product", 60, 9), ("Process", 40, 5));
        var reviewer = GradeSource("reviewer", ("Product", 60, 5));
        var third = GradeSource("third", ("Process", 40, 1.5));

        var combined = AssessmentHelpers.CalculateCombined(part, [supervisor, reviewer, third]);

        // Product is 7.5 using weights 50/80 and 30/80. Process is 4 using 50/70 and 20/70.
        Assert.Equal(6.1m, combined.WeightedAverage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CalculateCombined_ProvisionalGradeIgnoresMissingOrBlankAssessors(bool includeBlankSource)
    {
        var part = PartConfig(("supervisor", 1), ("reviewer", 1), ("third", 1));
        var sources = new List<SourceResult>
        {
            GradeSource("supervisor", ("Product", 60, 8.88), ("Process", 40, 4.5)),
            GradeSource("reviewer", ("Product", 60, 5))
        };
        if (includeBlankSource) sources.Add(new SourceResult { Name = "third" });

        var combined = AssessmentHelpers.CalculateCombined(part, sources);

        Assert.Equal(5.964m, combined.WeightedAverage);
        if (!includeBlankSource) Assert.Empty(combined.PageResults);
    }

    [Fact]
    public void CalculateCombined_PreservesSourceWeightedAdditiveAdjustments()
    {
        var part = PartConfig(("supervisor", 1), ("reviewer", 1));
        var (form, context) = CreateContext("supervisor", "supervisor",
            ("Product", [("ProductGrade", 60, 8.88)]),
            ("Process", [("ProcessGrade", 40, 4.5)]),
            ("Penalties", [("Penalty", 0, -1.0)]));
        var penalty = (DoublePropertyDefinition)form.Pages[2].PageElements.Single().QuestionDefinition!;
        penalty.Calculation = new CalculationSettings { Type = CalculationType.Sum };
        var supervisor = AssessmentHelpers.CalculateSourceResult(form, context, pageName: null);
        var reviewer = GradeSource("reviewer", ("Product", 60, 5));

        var combined = AssessmentHelpers.CalculateCombined(part, [supervisor, reviewer]);

        Assert.Equal(5.464m, combined.WeightedAverage);
    }

    private static SourceResult GradeSource(string name, params (string Name, decimal Weight, double Grade)[] pages)
    {
        var (form, context) = CreateContext(name, name,
            pages.Select(page => (page.Name, new[] { (page.Name + "Grade", page.Weight, page.Grade) })).ToArray());
        return AssessmentHelpers.CalculateSourceResult(form, context, pageName: null);
    }

    [Fact]
    public void CalculateSourceResult_WithPageNameFilter_ReturnsOnlyFilteredPage()
    {
        var (form, context) = CreateContext("supervisor", "supervisor",
            ("Report", [("Quality", 2, 8.0), ("Depth", 1, 7.0)]),
            ("Process", [("Clarity", 1, 6.0)]));

        var result = AssessmentHelpers.CalculateSourceResult(form, context, pageName: "Report");

        Assert.Single(result.PageResults);
        Assert.Equal("Report", result.PageResults[0].Name);
    }

    [Fact]
    public void CalculateSourceResult_AnUnansweredPageDoesNotCountAsZero()
    {
        var (form, context) = CreateContext("supervisor", "supervisor",
            ("Report", [("Quality", 1, 8.0)]), ("Process", [("Clarity", 1, 0.0)]));
        context.Values.Remove("supervisor.Clarity");

        var result = AssessmentHelpers.CalculateSourceResult(form, context, pageName: null);

        Assert.Null(result.PageResults.Single(page => page.Name == "Process").WeightedAverage);
        Assert.Equal(8m, result.WeightedAverage);
    }

    [Fact]
    public void CalculateSourceResult_ExplicitZeroGrades_ReturnsZeroWeightedAverage()
    {
        var (form, context) = CreateContext("supervisor", "supervisor",
            ("Report", [("Quality", 2, 0.0), ("Depth", 1, 0.0)]));

        var result = AssessmentHelpers.CalculateSourceResult(form, context, pageName: null);

        Assert.Equal(0m, result.WeightedAverage);
    }

    [Fact]
    public void CalculateSourceResult_Percentages_AreRelativeToAllPagesNotJustFilteredPage()
    {
        // Total weight across ALL pages = 2 + 1 + 1 = 4
        var (form, context) = CreateContext("supervisor", "supervisor",
            ("Report", [("Quality", 2, 8.0), ("Depth", 1, 7.0)]),
            ("Process", [("Clarity", 1, 6.0)]));

        var result = AssessmentHelpers.CalculateSourceResult(form, context, pageName: null);

        var allQuestions = result.PageResults.SelectMany(p => p.QuestionResults).ToList();
        Assert.Equal(50m, allQuestions.Single(q => q.Name == "Quality").Percentage); // 2/4 * 100
        Assert.Equal(25m, allQuestions.Single(q => q.Name == "Depth").Percentage); // 1/4 * 100
        Assert.Equal(25m, allQuestions.Single(q => q.Name == "Clarity").Percentage); // 1/4 * 100
    }


    public static IEnumerable<object[]> RoundingTestCases =>
    [
        [3.3m, new AssessmentConfiguration { GradingBasis = GradingBasis.Half }, 3.5f],
        [4.444m, new AssessmentConfiguration { GradingBasis = GradingBasis.Half }, 4.5f],
        [5.25m, new AssessmentConfiguration { GradingBasis = GradingBasis.Half, GradeGap = false }, 5.0f],
        [5.30m, new AssessmentConfiguration { GradingBasis = GradingBasis.Half, GradeGap = false }, 5.0f],
        [5.40m, new AssessmentConfiguration { GradingBasis = GradingBasis.Half, GradeGap = false }, 5.0f],
        [5.45m, new AssessmentConfiguration { GradingBasis = GradingBasis.Half, GradeGap = false }, 5.0f],
        [5.4999m, new AssessmentConfiguration { GradingBasis = GradingBasis.Half }, 5.0f],
        [5.5m, new AssessmentConfiguration { GradingBasis = GradingBasis.Half }, 5.5f],
        [5.6m, new AssessmentConfiguration { GradingBasis = GradingBasis.Half }, 5.5f],
        [5.8m, new AssessmentConfiguration { GradingBasis = GradingBasis.Half }, 6.0f],
        [5.5m, new AssessmentConfiguration { GradingBasis = GradingBasis.Half, GradeGap = true }, 6.0f],
        [5.4m, new AssessmentConfiguration { GradingBasis = GradingBasis.Half, GradeGap = true }, 5.0f],
        [4.444m, new AssessmentConfiguration { GradingBasis = GradingBasis.Decimal }, 4.4f],
        [5.4999m, new AssessmentConfiguration { GradingBasis = GradingBasis.Decimal }, 5.4f],
        [5.5m, new AssessmentConfiguration { GradingBasis = GradingBasis.Decimal, GradeGap = true }, 6.0f],
        [5.4m, new AssessmentConfiguration { GradingBasis = GradingBasis.Decimal, GradeGap = true }, 5.0f],
        [9.99m, new AssessmentConfiguration { GradingBasis = GradingBasis.Decimal }, 10f],
    ];

    [Theory]
    [MemberData(nameof(RoundingTestCases))]
    public void ApplyRoundingOfFinalGrade(decimal input, AssessmentConfiguration config, float expected)
    {
        Assert.Equal(expected, AssessmentHelpers.ApplyRounding(input, config));
    }
}