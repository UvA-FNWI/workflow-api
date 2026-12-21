using UvA.Workflow.Tools;

namespace UvA.Workflow.Tests;

public class PassFailCalculationTests
{
    private const string PassFailValues = "[{ name: Pass, value: 6 }, { name: Fail, value: 1 }]";

    [Fact]
    public void Parser_AcceptsPassFailCalculationOnPassFailValueSet()
    {
        var parser = Parse($$"""
                             - name: Conduct
                               type: Conduct
                               values: {{PassFailValues}}
                               calculation: { type: PassFail }
                             """);

        var property = Assert.IsType<ChoicePropertyDefinition>(
            parser.WorkflowDefinitions["Project"].Properties.Get("Conduct"));
        Assert.Equal(CalculationType.PassFail, property.Calculation!.Type);
    }

    [Theory]
    [InlineData("[{ name: A, value: 9 }, { name: B, value: 7 }, { name: C, value: 6 }, { name: D, value: 1 }]")]
    [InlineData("[{ name: A, value: 6 }, { name: B, value: 12 }]")]
    [InlineData("[{ name: A, value: 5 }, { name: B, value: 1 }]")]
    [InlineData("[{ name: Pass, value: 6 }, { name: Unknown }]")]
    [InlineData("[{ name: En }, { name: Nl }]")]
    public void Parser_RejectsPassFailCalculationOnOtherValueSets(string values)
    {
        var exception = Assert.Throws<Exception>(() => Parse($$"""
                                                               - name: Conduct
                                                                 type: Conduct
                                                                 values: {{values}}
                                                                 calculation: { type: PassFail }
                                                               """));

        Assert.Contains("is not pass/fail", exception.Message);
    }

    [Fact]
    public void Parser_RejectsPassFailCalculationOnNonChoiceProperty()
    {
        var exception = Assert.Throws<Exception>(() => Parse("""
                                                             - name: Conduct
                                                               type: Double
                                                               calculation: { type: PassFail }
                                                             """));

        Assert.Contains("is not a choice property", exception.Message);
    }

    [Fact]
    public void Parser_RejectsPassFailCalculationWithWeight()
    {
        var exception = Assert.Throws<Exception>(() => Parse($$"""
                                                               - name: Conduct
                                                                 type: Conduct
                                                                 values: {{PassFailValues}}
                                                                 calculation: { type: PassFail, weight: 1 }
                                                               """));

        Assert.Contains("Remove the weight", exception.Message);
    }

    [Fact]
    public void Parser_RejectsPageMixingPassFailAndGradedQuestions()
    {
        var exception = Assert.Throws<Exception>(() => Parse($$"""
                                                               - name: Conduct
                                                                 type: Conduct
                                                                 values: {{PassFailValues}}
                                                                 calculation: { type: PassFail }
                                                               - name: Quality
                                                                 type: Double
                                                                 calculation: { weight: 1 }
                                                               """, "[Conduct, Quality]"));

        Assert.Contains("mixes PassFail questions with graded questions", exception.Message);
    }

    [Fact]
    public void Parser_AcceptsPassFailAndGradedQuestionsOnSeparatePages()
    {
        var parser = Parse($$"""
                             - name: Conduct
                               type: Conduct
                               values: {{PassFailValues}}
                               calculation: { type: PassFail }
                             - name: Quality
                               type: Double
                               calculation: { weight: 1 }
                             """, "[Conduct]", "[Quality]");

        Assert.Equal(2, parser.WorkflowDefinitions["Project"].Forms.Get("Assessment").Pages.Count);
    }

    private static ModelParser Parse(string properties, params string[] pages)
    {
        var entity = "name: Project\ntitlePlural: Projects\nproperties:\n  " + properties.Replace("\n", "\n  ");
        var files = new Dictionary<string, string> { ["Project/Entity.yaml"] = entity };
        if (pages.Length > 0)
            files["Project/Forms/Assessment.yaml"] =
                "name: Assessment\npages:\n" + string.Join("\n", pages.Select(PageYaml));
        return new ModelParser(new DictionaryProvider(files));
    }

    private static string PageYaml(string questions, int index)
    {
        var elements = questions.Trim('[', ']').Split(", ").Select(question => "{ question: " + question + " }");
        return $"  - name: Page{index}\n    elements: [{string.Join(", ", elements)}]";
    }
}