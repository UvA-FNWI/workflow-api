using UvA.Workflow.Submissions;
using UvA.Workflow.WorkflowModel;
using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.Assessments;

public static class AssessmentHelpers
{
    private const decimal PassThreshold = 5.5m;

    public static (decimal Unrounded, float Rounded) CalculateFinalGrade(AssessmentConfiguration config,
        IEnumerable<AssessmentPartResult> partResults)
    {
        var totalPartWeight = config.Parts.Sum(p => p.Weight);
        if (totalPartWeight <= 0) return (0, 0);

        var partsWithResults = config.Parts
            .Select(part => (Part: part, Result: partResults.FirstOrDefault(r => r.Name == part.Name)))
            .Where(pair => pair.Result != null && pair.Result.Combined.WeightedAverage != 0)
            .ToList();

        if (partsWithResults.Count == 0) return (0, 0);

        var submittedWeight = partsWithResults.Sum(pair => pair.Part.Weight);
        var weightedSum = partsWithResults
            .Sum(pair => pair.Result!.Combined.WeightedAverage * pair.Part.Weight);

        var unrounded = weightedSum / submittedWeight;
        return (unrounded, ApplyRounding(unrounded, config));
    }

    public static float ApplyRounding(decimal grade, AssessmentConfiguration config)
    {
        var rounded = config switch
        {
            { GradingBasis: GradingBasis.PassFail }
                => grade >= PassThreshold ? 1f : 0f,
            { GradeGap: true } when grade is > 5m and < 6m
                => (float)Math.Round(grade, 0, MidpointRounding.AwayFromZero),
            { GradingBasis: GradingBasis.Half }
                => grade is > 5.4m and < 5.5m
                    ? 5.0f
                    : (float)Math.Round(grade * 2, 0, MidpointRounding.AwayFromZero) / 2,
            { GradingBasis: GradingBasis.Decimal }
                => (float)Math.Round(grade is > 5.4m and < 5.5m ? 5.4m : grade, 1, MidpointRounding.AwayFromZero),
            _
                => (float)Math.Round(grade, 1, MidpointRounding.AwayFromZero)
        };

        return config.GradingBasis is GradingBasis.PassFail ? rounded : Math.Clamp(rounded, 1f, 10f);
    }

    public static decimal CalculatePartWeightedAverage(
        AssessmentPart partConfig,
        IEnumerable<SourceResult> sourceResults)
    {
        var sourceList = sourceResults.ToList();
        var gradedSources = new List<(decimal Weight, SourceResult Result)>();

        foreach (var sourceConfig in partConfig.Sources)
        {
            if (sourceConfig.Weight == 0) continue;
            var sourceResult = sourceList.FirstOrDefault(s => s.Name == sourceConfig.Name);
            if (sourceResult == null || sourceResult.WeightedAverage == 0) continue;

            gradedSources.Add((sourceConfig.Weight, sourceResult));
        }

        var totalSourceWeight = gradedSources.Sum(source => source.Weight);
        if (totalSourceWeight == 0) return 0;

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

        if (totalPageWeight == 0) return 0;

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
                            WeightedAverage = totalWeight != 0 &&
                                              results.Any(entry => entry.Page.WeightedAverage != null)
                                ? results.Sum(entry => entry.Page.WeightedAverage * entry.Weight) / totalWeight
                                : null,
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
                                }).ToList(),
                            PassFail = CombinePassFail(results.Select(entry => entry.Page.PassFail).ToArray())
                        };
                    }).ToList()
                : [],
            Form = sourceResults.FirstOrDefault()?.Form!
        };
    }

    public static Dictionary<Page, decimal?> GetPageWeights(IEnumerable<Page> pages, ObjectContext context) =>
        pages.ToDictionary(page => page, page =>
        {
            var weights = page.Questions.OfType<WeightedPropertyDefinition>()
                .Where(field => field.Condition.IsMet(context))
                .Select(field => field.Calculation?.Weight)
                .OfType<decimal>()
                .ToArray();
            return weights.Length == 0 ? (decimal?)null : weights.Sum();
        });

    public static SourceResult CalculateSourceResult(Form form, ObjectContext context,
        string? pageName)
    {
        var formContext = form.GetContext(context);
        var pages = form.GetCurrentPages().Where(page => page.Condition.IsMet(formContext)).ToArray();
        var pageWeights = GetPageWeights(pages, formContext);
        var totalWeight = pageWeights.Values.Sum() ?? 0;

        var pageResults = pages
            .Where(page => string.IsNullOrEmpty(pageName) || page.Name == pageName)
            .Select(page =>
            {
                var calculated = page.Questions.OfType<WeightedPropertyDefinition>()
                    .Where(field => field.Calculation != null)
                    .ToArray();
                if (calculated.Length == 0)
                    return null;
                if (calculated.Any(IsPassFailQuestion))
                    return CalculatePassFailPageResult(page, form, context);

                var questions = page.Questions
                    .OfType<WeightedPropertyDefinition>()
                    .Where(field => field.Calculation != null)
                    .Where(field => field.Condition.IsMet(formContext))
                    .Select(field =>
                    {
                        var answerKey = context.Get(
                            form.PropertyName != null ? $"{form.PropertyName}.{field.Name}" : field.Name);
                        var weight = field.Calculation?.Weight;
                        return new QuestionResult
                        {
                            Name = field.Name,
                            Weight = weight,
                            Type = field.Calculation!.Type,
                            Percentage = totalWeight == 0 || weight == null
                                ? null
                                : weight / totalWeight * 100,
                            Answer = answerKey switch
                            {
                                double d => d,
                                string s => (field as ChoicePropertyDefinition)?.Values
                                    ?.FirstOrDefault(v => v.Name == s)?.Value ?? 0,
                                _ => 0
                            }
                        };
                    }).ToList();

                return new PageResult
                {
                    Name = page.Name,
                    Weight = pageWeights[page],
                    WeightedAverage = CalculatePageWeightedAverage(questions),
                    Sum = CalculatePageSum(questions),
                    QuestionResults = questions
                };
            })
            .OfType<PageResult>()
            .ToList();

        return new SourceResult
        {
            Name = form.Name,
            WeightedAverage = CalculateSourceWeightedAverage(pageResults),
            PageResults = pageResults,
            Form = form
        };
    }

    private static PageResult? CalculatePassFailPageResult(Page page, Form form, ObjectContext context)
    {
        var questions = page.Questions
            .OfType<ChoicePropertyDefinition>()
            .Where(IsPassFailQuestion)
            .Where(field => field.Condition.IsMet(context))
            .ToArray();
        if (questions.Length == 0) return null;

        var chosen = questions.Select(field =>
        {
            var answer = context.Get(form.PropertyName != null
                ? $"{form.PropertyName}.{field.Name}"
                : field.Name) as string;
            return field.Values!.FirstOrDefault(v => v.Name == answer);
        }).ToArray();
        if (chosen.Any(choice => choice == null))
            return new PageResult { Name = page.Name };

        var outcome = chosen.FirstOrDefault(choice => !IsPass(choice!)) ?? chosen[0]!;
        return new PageResult
        {
            Name = page.Name,
            PassFail = new PassFailResult
            {
                Name = outcome.Name,
                Text = outcome.Text ?? outcome.Name,
                Passed = IsPass(outcome),
                QuestionNames = questions.Select(field => field.Name).ToList()
            }
        };
    }

    public static bool IsPassFailQuestion(WeightedPropertyDefinition field) =>
        field.Calculation?.Type == CalculationType.PassFail;

    public static bool IsPassFailValueSet(IReadOnlyCollection<Choice>? values) =>
        values is { Count: 2 }
        && values.All(v => v.Value != null)
        && values.Count(IsPass) == 1;

    private static bool IsPass(Choice choice) => (decimal)choice.Value!.Value >= PassThreshold;

    private static PassFailResult? CombinePassFail(IReadOnlyCollection<PassFailResult?> results) =>
        results.Count == 0 || results.Any(result => result == null)
            ? null
            : results.FirstOrDefault(result => !result!.Passed) ?? results.First();

    private static decimal CalculatePageSum(ICollection<QuestionResult> results) =>
        results
            .Where(r => r.Type is CalculationType.Sum)
            .Sum(r => (decimal)r.Answer);

    private static decimal? CalculatePageWeightedAverage(ICollection<QuestionResult> results)
    {
        var totalWeight = results.Where(r => r.Weight != null).Sum(r => r.Weight);
        var weightedSum = results.Where(r => r.Weight != null).Sum(r => (decimal)r.Answer * r.Weight);

        return totalWeight == 0 ? null : weightedSum / totalWeight;
    }

    private static decimal CalculateSourceWeightedAverage(IEnumerable<PageResult> pages)
    {
        var pageList = pages.ToList();

        decimal totalWeight = pageList.Where(p => p.Weight != null).Sum(p => p.Weight!.Value);
        if (totalWeight == 0) return 0;

        decimal weightedSum = pageList
            .Where(p => p.Weight != null && p.WeightedAverage != null)
            .Sum(p => p.WeightedAverage!.Value * p.Weight!.Value);
        return weightedSum / totalWeight + pageList.Sum(s => s.Sum);
    }
}