using UvA.Workflow.Submissions;
using UvA.Workflow.WorkflowModel;
using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.Assessments;

public readonly record struct PercentageBasis(decimal TotalWeight, decimal? PartPercentage = null)
{
    public decimal? PercentageOf(decimal? weight)
    {
        if (TotalWeight == 0) return null;
        return PartPercentage is { } share ? weight * share / TotalWeight : weight / TotalWeight * 100;
    }
}

public static class AssessmentHelpers
{
    public static IEnumerable<(AssessmentWarning Warning, bool IsActive)> EvaluateWarnings(
        this AssessmentPartResult part, ObjectContext context, IEnumerable<SourceResult>? visibleSources = null)
    {
        if (part.PartConfig.Warnings.Length == 0) yield break;

        var partContext = part.Owner?.Context ?? context;
        var grades = (visibleSources ?? part.SourceResults)
            .Where(s => FormSubmissionState.GetSubmissionEventIds(s.Form)
                .Any(id => partContext.Get(id + "Event") is DateTime))
            .Select(s => s.RoundedWeightedAverage)
            .ToArray();
        var lowest = grades.Min();
        var highest = grades.Max();
        foreach (var warning in part.PartConfig.Warnings)
        {
            var discrepancy = warning.MaximumDiscrepancy > 0 && highest - lowest >= warning.MaximumDiscrepancy;
            var crossesThreshold = warning.InflectionPoint != 0 &&
                                   lowest < warning.InflectionPoint && highest > warning.InflectionPoint;
            yield return (warning, (discrepancy || crossesThreshold) && warning.Condition.IsMet(partContext));
        }
    }

    public static (decimal Unrounded, float Rounded) CalculateFinalGrade(AssessmentConfiguration config,
        IEnumerable<AssessmentPartResult> partResults)
    {
        var grades = config.Parts.Join(partResults, part => part.Name, result => result.Name,
            (part, result) => (result.Combined.WeightedAverage, part.Weight));
        var average = CalculateWeightedAverage(grades);
        return average is { } grade ? (grade, ApplyRounding(grade, config)) : (0, 0);
    }

    public static float ApplyRounding(decimal grade, AssessmentConfiguration config)
    {
        var rounded = config switch
        {
            { GradingBasis: GradingBasis.PassFail }
                => grade >= 5.5m ? 1f : 0f,
            { GradeGap: true } when grade is > 5m and < 6m
                => (float)Math.Round(grade, 0, MidpointRounding.AwayFromZero),
            { GradingBasis: GradingBasis.Half }
                => grade is >= 5m and < 5.5m
                    ? 5.0f
                    : (float)Math.Round(grade * 2, 0, MidpointRounding.AwayFromZero) / 2,
            { GradingBasis: GradingBasis.Decimal }
                => (float)Math.Round(grade is > 5.4m and < 5.5m ? 5.4m : grade, 1, MidpointRounding.AwayFromZero),
            _
                => (float)Math.Round(grade, 1, MidpointRounding.AwayFromZero)
        };

        return config.GradingBasis is GradingBasis.PassFail ? rounded : Math.Clamp(rounded, 1f, 10f);
    }

    public static decimal? CalculatePartWeightedAverage(
        AssessmentPart partConfig,
        IEnumerable<SourceResult> sourceResults)
    {
        var sourceList = sourceResults.ToList();
        var gradedSources = new List<(decimal Weight, SourceResult Result)>();

        foreach (var sourceConfig in partConfig.Sources)
        {
            if (sourceConfig.Weight == 0) continue;
            var sourceResult = sourceList.FirstOrDefault(s => s.Name == sourceConfig.Name);
            if (sourceResult?.WeightedAverage == null) continue;

            gradedSources.Add((sourceConfig.Weight, sourceResult));
        }

        var totalSourceWeight = gradedSources.Sum(source => source.Weight);
        if (totalSourceWeight == 0) return null;

        var pagesByName = gradedSources
            .SelectMany(source => source.Result.PageResults
                .Where(page => page.Weight is not null and not 0 && page.WeightedAverage != null)
                .Select(page => (SourceWeight: source.Weight, Page: page)))
            .GroupBy(entry => entry.Page.Name)
            .ToArray();

        // Keep the existing source totals when every assessor grades every weighted page.
        if (pagesByName.All(page => page.Count() == gradedSources.Count))
            return gradedSources.Sum(source => source.Result.WeightedAverage * source.Weight) / totalSourceWeight;

        decimal totalPageWeight = 0;
        decimal weightedPageSum = 0;
        foreach (var page in pagesByName)
        {
            var contributorWeight = page.Sum(entry => entry.SourceWeight);
            if (contributorWeight == 0) continue;

            var pageGrade = page.Sum(entry => entry.Page.WeightedAverage!.Value * entry.SourceWeight)
                            / contributorWeight;
            var pageWeight = page.First().Page.Weight!.Value;
            weightedPageSum += pageGrade * pageWeight;
            totalPageWeight += pageWeight;
        }

        if (totalPageWeight == 0) return null;

        // Additive adjustments are applied to each assessor's grade.
        var adjustment = gradedSources.Sum(source => source.Result.PageResults.Sum(page => page.Sum) * source.Weight)
                         / totalSourceWeight;
        return weightedPageSum / totalPageWeight + adjustment;
    }

    public static SourceResult CalculateCombined(AssessmentPart partConfig, ICollection<SourceResult> sourceResults)
    {
        var sources = partConfig.Sources
            .Join(sourceResults, config => config.Name, result => result.Name,
                (config, result) => (config.Weight, result.PageResults))
            .ToArray();

        return new SourceResult
        {
            Name = SourceResult.Combined,
            WeightedAverage = CalculatePartWeightedAverage(partConfig, sourceResults),
            PageResults = sources.Length == partConfig.Sources.Count
                ? sources.SelectMany(source => source.PageResults.Select(page => (source.Weight, Page: page)))
                    .GroupBy(entry => entry.Page.Name)
                    .Select(group =>
                    {
                        var results = group.ToArray();
                        var totalWeight = results.Sum(entry => entry.Weight);
                        var firstPage = results[0].Page;
                        return new PageResult
                        {
                            Name = group.Key,
                            WeightedAverage = CalculateWeightedAverage(results.Select(entry =>
                                (entry.Page.WeightedAverage, entry.Weight))),
                            Weight =
                                results.Select(entry => entry.Page.Weight).FirstOrDefault(weight => weight != null),
                            Sum = totalWeight == 0
                                ? 0
                                : results.Sum(entry => entry.Page.Sum * entry.Weight) / totalWeight,
                            QuestionResults = firstPage.QuestionResults
                                .Where(question => totalWeight != 0 && results.All(entry =>
                                    entry.Page.QuestionResults.Any(candidate => candidate.Name == question.Name)))
                                .Select(question => new QuestionResult
                                {
                                    Name = question.Name,
                                    Answer = results.Sum(entry => entry.Page.QuestionResults
                                                                      .First(candidate =>
                                                                          candidate.Name == question.Name).Answer *
                                                                  (double)entry.Weight) / (double)totalWeight,
                                    Weight = question.Weight,
                                    Percentage = question.Percentage
                                }).ToList()
                        };
                    }).ToList()
                : [],
            Form = sourceResults.FirstOrDefault()?.Form!
        };
    }

    public static Dictionary<Page, decimal?> GetPageWeights(IEnumerable<Page> pages, ObjectContext context,
        bool includeConditionalQuestions = false) =>
        pages.ToDictionary(page => page, page =>
        {
            var weights = page.Questions.OfType<WeightedPropertyDefinition>()
                .Where(field => includeConditionalQuestions || field.Condition.IsMet(context))
                .Select(field => field.Calculation?.Weight)
                .OfType<decimal>()
                .ToArray();
            return weights.Length == 0 ? (decimal?)null : weights.Sum();
        });

    public static PercentageBasis GetPercentageBasis(Form form, Page page, decimal? pageWeight, decimal formWeight)
    {
        if (page.AssessmentPart == null) return new PercentageBasis(formWeight);

        var parts = form.ActualForm.WorkflowDefinition.AssessmentConfiguration!.Parts;
        var total = parts.Sum(part => part.Weight);
        if (total == 0) return default;

        var share = parts.Get(page.AssessmentPart).Weight / total * 100;
        return new PercentageBasis(pageWeight ?? 0, share);
    }

    public static SourceResult CalculateSourceResult(Form form, ObjectContext context,
        string? pageName)
    {
        var formContext = form.GetContext(context);
        var pages = form.GetCurrentPages().Where(page => page.Condition.IsMet(formContext)).ToArray();
        var pageWeights = GetPageWeights(pages, formContext);
        var totalWeight = pageWeights.Values.Sum() ?? 0;

        var pageResults = pages
            .Where(page =>
                page.Questions.OfType<WeightedPropertyDefinition>().Any(field =>
                    field.Calculation != null)) // Filter out pages without calculation
            .Where(page => string.IsNullOrEmpty(pageName) || page.Name == pageName)
            .Select(page =>
            {
                var pageWeight = pageWeights[page];
                var basis = GetPercentageBasis(form, page, pageWeight, totalWeight);
                decimal? weightedSum = null;
                var questions = new List<QuestionResult>();
                foreach (var field in page.Questions.OfType<WeightedPropertyDefinition>())
                {
                    if (field.Calculation == null || !field.Condition.IsMet(formContext)) continue;
                    var answerKey = context.Get(
                        form.PropertyName != null ? $"{form.PropertyName}.{field.Name}" : field.Name);
                    var answer = answerKey switch
                    {
                        double d => d,
                        string s => (field as ChoicePropertyDefinition)?.Values
                            ?.FirstOrDefault(v => v.Name == s)?.Value,
                        _ => null
                    };
                    var weight = field.Calculation.Weight;
                    if (weight is not null and not 0 && answer.HasValue)
                        weightedSum = (weightedSum ?? 0) + (decimal)answer.Value * weight.Value;

                    questions.Add(new QuestionResult
                    {
                        Name = field.Name,
                        Weight = weight,
                        Type = field.Calculation.Type,
                        Percentage = basis.PercentageOf(weight),
                        Answer = answer ?? 0
                    });
                }

                return new PageResult
                {
                    Name = page.Name,
                    Weight = pageWeight,
                    WeightedAverage = pageWeight == 0 ? null : weightedSum / pageWeight,
                    Sum = CalculatePageSum(questions),
                    QuestionResults = questions
                };
            }).ToList();

        return new SourceResult
        {
            Name = form.Name,
            WeightedAverage = CalculateWeightedAverage(pageResults.Select(page =>
                (page.WeightedAverage, page.Weight ?? 0))) + pageResults.Sum(page => page.Sum),
            PageResults = pageResults,
            Form = form
        };
    }

    private static decimal CalculatePageSum(ICollection<QuestionResult> results) =>
        results
            .Where(r => r.Type is CalculationType.Sum)
            .Sum(r => (decimal)r.Answer);

    private static decimal? CalculateWeightedAverage(IEnumerable<(decimal? Grade, decimal Weight)> values)
    {
        decimal weightedSum = 0;
        decimal totalWeight = 0;
        foreach (var (grade, weight) in values)
        {
            if (grade == null) continue;
            weightedSum += grade.Value * weight;
            totalWeight += weight;
        }

        return totalWeight == 0 ? null : weightedSum / totalWeight;
    }
}