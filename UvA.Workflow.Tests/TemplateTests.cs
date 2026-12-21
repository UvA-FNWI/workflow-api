using UvA.Workflow.Expressions;
using UvA.Workflow.Tools;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Tests;

public class TemplateTests
{
    [Theory]
    [InlineData("dateLong", "07/09/2026", "07-09-2026")]
    [InlineData("dateShort", "07/09", "07-09")]
    public void DateHelpers_FormatDatesAndTrackLookup(string helper, string english, string dutch)
    {
        var source = "{{ " + helper + "(LastEvent) }}";
        var template = new Template(source);
        var context = new ObjectContext(new Dictionary<Lookup, object?>
        {
            ["LastEvent"] = new DateTime(2026, 9, 7)
        });

        Assert.Equal(english, template.Apply(context));
        Assert.Equal(["LastEvent"], template.Properties.AsSpan());

        var translated = BilingualTemplate.Create(new BilingualString(source, source)).Apply(context);
        Assert.Equal(english, translated.En);
        Assert.Equal(dutch, translated.Nl);
    }

    [Theory]
    [InlineData("{{ formatDate(DateText, =d MMMM yyyy) }}", "10 December 2026", "10 december 2026")]
    [InlineData("{{ Amount }} / {{ min(Amounts) }}", "12.5 / 2.75", "12,5 / 2,75")]
    [InlineData("{{ Amounts }}", "12.5, 2.75", "12,5, 2,75")]
    public void BilingualTemplates_UseEachTranslationsCulture(string source, string english, string dutch)
    {
        var template = BilingualTemplate.Create(new BilingualString(source, source));
        var context = new ObjectContext(new Dictionary<Lookup, object?>
        {
            ["DateText"] = "10/12/2026",
            ["Amount"] = 12.5m,
            ["Amounts"] = new[] { 12.5m, 2.75m }
        });

        var result = template.Apply(context);

        Assert.Equal(english, result.En);
        Assert.Equal(dutch, result.Nl);
    }

    [Theory]
    [InlineData("dateLong")]
    [InlineData("dateShort")]
    public void DateHelpers_RenderMissingDatesAsEmpty(string helper)
    {
        var template = new Template("{{ " + helper + "(LastEvent) }}");
        Assert.Equal("", template.Apply(new ObjectContext([])));
    }

    [Theory]
    [InlineData("{{ dateLong() }}")]
    [InlineData("{{ dateShort(LastEvent, LastEvent) }}")]
    public void DateHelpers_RejectWrongNumberOfArguments(string source)
    {
        var exception = Assert.Throws<Exception>(() => new Template(source).Apply(new ObjectContext([])));
        Assert.Equal("Invalid number of arguments", exception.Message);
    }

    [Theory]
    [InlineData("""{{ template("({{ Field }})") }}""", "(test)")]
    [InlineData("""{{ template("bah: ({{ Field }}") }}""", "bah: (test")]
    [InlineData("""{{ template("{{ Field }}")}}""", "test")]
    [InlineData("""{{ template("{{ Field }}")}} {{ Field }}""", "test test")]
    public void TestNested(string templateString, string expected)
    {
        var template = new Template(templateString);

        var context = new ObjectContext(new Dictionary<Lookup, object?>
        {
            ["Field"] = "test"
        });

        var result = template.Apply(context);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void TestProperties()
    {
        var template = new Template("""
                                    Dear {{ Submitter }},

                                    Your proposal {{ Request.Title }} has unfortunately been rejected. Comment: {{ Decision.Comment }}.

                                    Have a good 2024!
                                    """);
        Assert.Equal(["Submitter", "Request.Title", "Decision.Comment"], template.Properties.AsSpan());
    }

    [Fact]
    public void TestApply()
    {
        var template = new Template("{{a}} is a {{b}}, yes?");
        var objectContext = new ObjectContext(new Dictionary<Lookup, object?>
        {
            ["a"] = "rabbit",
            ["b"] = "donkey"
        });
        var result = template.Apply(objectContext);

        Assert.Equal("rabbit is a donkey, yes?", result);
    }
}