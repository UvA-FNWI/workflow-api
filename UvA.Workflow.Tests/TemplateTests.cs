using UvA.Workflow.Api.WorkflowInstances.Dtos;
using UvA.Workflow.Expressions;
using UvA.Workflow.Tools;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Tests;

public class TemplateTests
{
    [Theory]
    [InlineData("/reports/{{ typo(Id) }}")]
    [InlineData("/reports/{{ Names[1] }}")]
    public void BrokenLinks_KeepTheLabelAndDisableOnlyTheFailedDestination(string url)
    {
        var context = new ObjectContext(new() { ["Names"] = new[] { "Alex" } });
        var field = new InfoCardField { Value = "Report", Href = url };
        var item = new InfoCardItem
        {
            Name = "Report", Text = "View report", Url = new BilingualString(url, "/nl/{{ Names[0] }}")
        };

        var report = Assert.IsType<InfoCardFieldDto>(InfoCardFieldDto.TryCreate(field, context));
        Assert.Equal("Report", report.Value);
        Assert.Null(report.Href);
        Assert.Equal("[TEMPLATE ERROR]", report.LinkError);

        var link = Assert.IsType<InfoCardItemDto>(InfoCardItemDto.TryCreate(item, context));
        Assert.Equal("View report", link.Text.En);
        Assert.Empty(link.Url.En);
        Assert.Equal("/nl/Alex", link.Url.Nl);
        Assert.Equal("[TEMPLATE ERROR]", link.LinkError?.En);
        Assert.Empty(link.LinkError!.Nl);
    }

    [Fact]
    public void LinkTemplates_DistinguishMissingUrlsFromErrorsAndPreserveLiteralText()
    {
        var item = new InfoCardItem { Name = "Report", Text = "Report", Url = "{{ Path }}" };
        Assert.Null(InfoCardItemDto.TryCreate(item, new ObjectContext(new() { ["Path"] = "" })));

        var context = new ObjectContext(new() { ["Path"] = "/reports/[TEMPLATE ERROR]" });
        var link = Assert.IsType<InfoCardItemDto>(InfoCardItemDto.TryCreate(item, context));
        Assert.Null(link.LinkError);
        Assert.Equal("/reports/[TEMPLATE ERROR]", link.Url.En);
    }

    [Fact]
    public void Field_RendersDataDependentErrorsWithoutExposingValuesOrAffectingOtherInstances()
    {
        var field = new Field { Value = "{{ count(Names) }} in {{ Group }}" };
        var invalid = new ObjectContext(new() { ["Names"] = "private", ["Group"] = "A" });
        var valid = new ObjectContext(new() { ["Names"] = new[] { "Alex", "Blair" }, ["Group"] = "B" });

        Assert.Equal("[TEMPLATE ERROR] in A", field.GetValue(invalid));
        Assert.Equal("2 in B", field.GetValue(valid));
        Assert.Throws<TemplateException>(() => field.ValueTemplate!.Execute(invalid));
    }

    [Fact]
    public void ModelParser_ReportsServiceTemplatesWithoutMakingARequest()
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Common/Services/Calendar.yaml"] = """
                                                operations:
                                                  - name: Save
                                                    url: events/{{ Id }}
                                                    body:
                                                      dates:
                                                        - start: "{{ formatDate(StartDate) }}"
                                                    outputs:
                                                      - name: Label
                                                        template: "{{ dateShort() }}"
                                                """
        }));

        Assert.Equal(2, parser.TemplateErrors.Count);
        Assert.Contains(parser.TemplateErrors, error => error.Contains("Calendar.Save.body.dates[0].start"));
        Assert.Contains(parser.TemplateErrors, error => error.Contains("Calendar.Save.outputs.Label"));
    }

    [Fact]
    public void ModelParser_ReportsBothPathsWhenFieldsShareAYamlAlias()
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = """
                                      name: Project
                                      fields:
                                        - &shared
                                          value: '{{ typo(Name) }}'
                                        - *shared
                                      """
        }));

        Assert.Equal(2, parser.TemplateErrors.Count);
        Assert.Contains(parser.TemplateErrors, error => error.StartsWith("Project.fields[0].value:"));
        Assert.Contains(parser.TemplateErrors, error => error.StartsWith("Project.fields[1].value:"));
    }

    [Fact]
    public void ModelParser_ChecksUnlistedStepsWithoutActivatingThem()
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = "name: Project",
            ["Project/Steps/Review.yaml"] = """
                                            progress:
                                              - text:
                                                  en: '{{ typo(Name) }}'
                                            deadline:
                                              date: DueDate
                                              text:
                                                nl: '{{ dateShort() }}'
                                            """
        }));

        Assert.Empty(parser.WorkflowDefinitions["Project"].Steps);
        Assert.Equal(2, parser.TemplateErrors.Count);
        Assert.Contains(parser.TemplateErrors, error => error.StartsWith("Project.steps.Review.progress[0].text.en:"));
        Assert.Contains(parser.TemplateErrors, error => error.StartsWith("Project.steps.Review.deadline.text.nl:"));
    }

    [Fact]
    public void ModelParser_ReportsEachActionOnceAcrossRoles()
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = """
                                      name: Project
                                      globalActions:
                                        - name: Approve
                                          type: Execute
                                          roles: [Reviewer, Supervisor]
                                          onAction:
                                            - redirect:
                                                url: '{{ typo(Id) }}'
                                      """,
            ["Project/Roles/Reviewer.yaml"] = """
                                              actions:
                                                - name: Reject
                                                  type: Execute
                                                  onAction:
                                                    - toast:
                                                        message:
                                                          en: '{{ typo(Name) }}'
                                              """,
            ["Project/Roles/Supervisor.yaml"] = "inheritFrom: [Reviewer]"
        }));

        Assert.Equal(2, parser.TemplateErrors.Count);
        Assert.Contains(parser.TemplateErrors,
            error => error.StartsWith("Project.actions.Approve.onAction[0].redirect.url:"));
        Assert.Contains(parser.TemplateErrors,
            error => error.StartsWith("Project.actions.Reject.onAction[0].toast.message.en:"));
    }

    [Fact]
    public void ModelParser_ChecksTheAssembledEmailBodyAfterResolvingInheritedBlocks()
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Base/Entity.yaml"] = "name: Base",
            ["Base/Emails/Welcome.yaml"] = "blocks:\n  - name: Signature",
            ["Base/Templates/EmailBlocks/Signature.yaml"] = "content: Kind regards",
            ["Project/Entity.yaml"] = "name: Project\ninheritsFrom: Base",
            ["Project/Templates/EmailBlocks/Signature.yaml"] = "content:\n  en: '{{ typo(Name) }}'"
        }));

        Assert.StartsWith("Project.emails.Welcome.body.en:", Assert.Single(parser.TemplateErrors));
    }

    [Fact]
    public void ModelParser_ReportsMailAndToastTemplateErrors()
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = """
                                      name: Project
                                      globalActions:
                                        - name: Approve
                                          type: Execute
                                          onAction:
                                            - toast:
                                                message:
                                                  nl: '{{ dateShort() }}'
                                            - sendMail:
                                                subject:
                                                  en: '{{ unknown(Name) }}'
                                      """,
            ["Project/Emails/Reminder.yaml"] = """
                                               body:
                                                 en: 'Deadline: {{ formatDate(Deadline) }}'
                                               """
        }));

        Assert.Contains(parser.TemplateErrors, error => error.Contains("Approve") && error.Contains("dateShort"));
        Assert.Contains(parser.TemplateErrors, error => error.Contains("Approve") && error.Contains("unknown"));
        Assert.Contains(parser.TemplateErrors, error => error.Contains("Reminder") && error.Contains("formatDate"));
    }

    [Theory]
    [InlineData("""template("{{ formatDate(StartDate) }}")""")]
    [InlineData("""coalesce(template("{{ formatDate(StartDate) }}"), =Fallback)""")]
    public void ModelParser_ReportsTemplatesInsidePropertyDefaults(string expression)
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = $"""
                                       name: Project
                                       properties:
                                         - name: Title
                                           type: String
                                           default: '{expression}'
                                       """
        }));

        var error = Assert.Single(parser.TemplateErrors);
        Assert.Contains("Project.properties.Title.default", error);
        Assert.Contains("formatDate", error);
    }

    [Fact]
    public void StopWhen_ReportsTemplatesInNestedComparisonsDeadlinesAndMessages()
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = """
                                      name: Project
                                      properties:
                                        - name: Title
                                          type: String
                                      stopWhen:
                                        or:
                                          - and:
                                              - value:
                                                  property: Title
                                                  equal: 'coalesce(template("{{ typo(Title) }}"), =Fallback)'
                                              - deadline: 'template("{{ dateShort() }}")'
                                            message:
                                              en: '{{ badMessage(Title) }}'
                                          - value:
                                              property: 'template("{{ badProperty(Title) }}")'
                                              isEmpty: true
                                      """
        }));

        Assert.Contains(parser.TemplateErrors, e => e.StartsWith("Project.stopWhen.or[0].and[0].value.equal:"));
        Assert.Contains(parser.TemplateErrors, e => e.StartsWith("Project.stopWhen.or[0].and[1].deadline:"));
        Assert.Contains(parser.TemplateErrors, e => e.StartsWith("Project.stopWhen.or[0].message.en:"));
        Assert.Contains(parser.TemplateErrors, e => e.StartsWith("Project.stopWhen.or[1].value.property:"));
    }

    [Fact]
    public void StopWhen_ValidTemplateUsesTheInstanceValue()
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = """
                                      name: Project
                                      properties:
                                        - name: Title
                                          type: String
                                      stopWhen:
                                        value:
                                          property: 'template("{{ Title }}")'
                                          equal: =Closed
                                      """
        }));

        Assert.Empty(parser.TemplateErrors);
        var definition = parser.WorkflowDefinitions["Project"];
        Assert.True(ObjectContext.Create(definition, new() { ["Title"] = "Closed" }).WorkflowStopped);
        Assert.False(ObjectContext.Create(definition, new() { ["Title"] = "Open" }).WorkflowStopped);
    }

    [Fact]
    public void ModelParser_ReportsMultipleErrorsWithoutEvaluatingInstanceData()
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = """
                                      name: Project
                                      instanceTitle: '{{ formatDate( }}'
                                      fields:
                                        - value: '{{ count(Names) }}'
                                      """,
            ["Project/Screens/Overview.yaml"] = """
                                                columns:
                                                  - value: '{{ coalesce(dateLong(), =pending) }}'
                                                """,
            ["Project/Forms/Submit.yaml"] = """
                                            pages:
                                              - name: Details
                                                elements:
                                                  - callout:
                                                      text:
                                                        nl: '{{ template("{{ typo(Name) }}") }}'
                                            """
        }));

        Assert.Equal(3, parser.TemplateErrors.Count);
        Assert.Contains(parser.TemplateErrors,
            error => error.Contains("instanceTitle") && error.Contains("formatDate"));
        Assert.Contains(parser.TemplateErrors, error => error.Contains("Overview") && error.Contains("dateLong"));
        Assert.Contains(parser.TemplateErrors, error => error.Contains("Submit") && error.Contains("typo"));
    }

    [Fact]
    public void ModelParser_AllowsAnEmptyTranslation()
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = "name: Project\nsteps: [Start]",
            ["Project/Steps/Start.yaml"] = "progress:\n  - text:\n      en: Hello {{ Name }}\n      nl:"
        }));

        Assert.Empty(parser.TemplateErrors);
        var progress = parser.WorkflowDefinitions["Project"].Steps.Single().Progress.Single();
        var text = progress.ProgressTextTemplate!.Apply(new ObjectContext(new() { ["Name"] = "Alex" }));
        Assert.Equal("Hello Alex", text.En);
        Assert.Equal("", text.Nl);
    }

    [Fact]
    public void ModelParser_ReportsTheInvalidTranslationBeforeRenderingAndKeepsTheWorkflowAvailable()
    {
        var parser = new ModelParser(new DictionaryProvider(new()
        {
            ["Project/Entity.yaml"] = "name: Project\nsteps: [Start]",
            ["Project/Steps/Start.yaml"] = """
                                           progress:
                                             - text:
                                                 en: Started {{ formatDate(StartDate) }}
                                                 nl: Gestart {{ dateShort(StartDate) }}
                                           """
        }));

        var error = Assert.Single(parser.TemplateErrors);
        Assert.Contains("Project", error);
        Assert.Contains("Start.progress[0].text.en", error);
        Assert.Contains("formatDate", error);
        Assert.Contains("expected 2, got 1", error);

        var progress = parser.WorkflowDefinitions["Project"].Steps.Single().Progress.Single();
        var context = new ObjectContext(new() { ["StartDate"] = new DateTime(2026, 9, 7) });
        var text = progress.ProgressTextTemplate!.Apply(context);
        Assert.Equal("Started [TEMPLATE ERROR]", text.En);
        Assert.Equal("Gestart 07-09", text.Nl);
    }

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
    [InlineData("{{ dateLong(,) }}")]
    [InlineData("{{ dateLong(StartDate,) }}")]
    [InlineData("{{ formatDate(StartDate, ) }}")]
    [InlineData("{{ dateLong(StartDate] }}")]
    [InlineData("{{ Names[0, 1] }}")]
    [InlineData("{{ formatDate(StartDate) }}")]
    [InlineData("{{ dateLong() }}")]
    [InlineData("{{ dateShort(LastEvent, LastEvent) }}")]
    [InlineData("{{ formatDate( }}")]
    [InlineData("{{ unknown(StartDate) }}")]
    [InlineData("{{ }}")]
    [InlineData("""{{ template("{{ formatDate(StartDate) }}") }}""")]
    public void Apply_MarksOnlyTheInvalidExpression(string source)
    {
        var template = new Template("Start: " + source + " for {{ Name }}");
        var context = new ObjectContext(new() { ["Name"] = "Alex" });

        Assert.Equal("Start: [TEMPLATE ERROR] for Alex", template.Apply(context));
    }

    [Fact]
    public void Apply_MarksAnUnclosedExpression()
    {
        var template = new Template("{{ Name }} starts {{ dateLong(StartDate)");
        var context = new ObjectContext(new() { ["Name"] = "Alex" });

        Assert.Equal("Alex starts [TEMPLATE ERROR]", template.Apply(context));
        Assert.Contains("Unclosed", Assert.Throws<ArgumentException>(() => template.Validate()).Message);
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