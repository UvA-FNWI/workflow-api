using UvA.Workflow.Api.WorkflowInstances.Dtos;

namespace UvA.Workflow.Tests;

public class InstancePageConfigurationTests
{
    private const string Page = """
                                roles: [Student]
                                condition: { event: Published }
                                title: Result
                                highlight: "{{ Grade }}"
                                buttons:
                                  - label: Open
                                    url: "/instance/{{ Id }}"
                                variants:
                                  - condition: Passed
                                    message: Well done
                                  - message: Try again
                                animations:
                                  - type: Confetti
                                    condition: Passed
                                """;

    private static Dictionary<string, string> Files(string page = Page) => new()
    {
        ["Common/Roles/Student.yaml"] = "name: Student",
        ["Project/Entity.yaml"] = """
                                  name: Project
                                  events: [{ name: Published }]
                                  properties: [{ name: Grade, type: Double }, { name: Reference, type: String }]
                                  """,
        ["Project/Conditions/Passed.yaml"] = "value: { property: Grade, greaterThanOrEqual: 5.5 }",
        ["Project/Pages/Outcome.yaml"] = page
    };

    private static WorkflowDefinition ParsePage(string yaml) =>
        new ModelParser(new DictionaryProvider(Files(yaml))).WorkflowDefinitions["Project"];

    private static ObjectContext PublishedContext() => new(new()
    {
        ["PublishedEvent"] = DateTime.UtcNow, ["PublishedEventActive"] = true, ["Id"] = "case-1", ["Grade"] = 6
    });

    [Theory]
    [InlineData("roles: [Student]", "roles: []", "role")]
    [InlineData("[Student]", "[Unknown]", "role")]
    [InlineData("title: Result", "title: Result\nlayout: 99", "layout")]
    [InlineData("label: Open", "label: ' '", "label")]
    [InlineData("url: \"/instance/{{ Id }}\"", "", "url")]
    [InlineData("label: Open", "label: Open\n    condition: Missing", "Condition Missing")]
    [InlineData("label: Open", "label: Open\n    intent: 99", "intent")]
    [InlineData("buttons:", "button: {label: View, url: /}\nbuttons:", "button and buttons")]
    [InlineData("/instance/{{ Id }}", "/case/{{ Unknown }}", "Unknown property")]
    [InlineData("/instance/{{ Id }}", "javascript:alert(1)", "url")]
    [InlineData("/instance/{{ Id }}", "//example.org", "url")]
    [InlineData("/instance/{{ Id }}", "https://{{ Id }}.example.org", "url")]
    [InlineData("{ event: Published }", "{ event: Unknown }", "Unknown event")]
    [InlineData("{ event: Published }", "{ and: [] }", "non-empty condition")]
    [InlineData("{ event: Published }", "{ value: { property: Grade } }", "one comparison")]
    [InlineData("{{ Grade }}", "{{ Secret }}", "Unknown property")]
    [InlineData("condition: Passed", "condition: Missing", "Condition Missing")]
    [InlineData("condition: Passed\n    message", "message", "unconditional variant")]
    [InlineData("type: Confetti", "type: 0", "supported type")]
    [InlineData("type: Confetti\n    condition: Passed", "type: Confetti\n    condition: {}", "non-empty condition")]
    public void InvalidPage_IsRejectedAtLoad(string original, string replacement, string reason)
    {
        var exception = Assert.ThrowsAny<Exception>(() => ParsePage(Page.Replace(original, replacement)));
        Assert.Contains("Outcome", exception.Message);
        Assert.Contains(reason, exception.Message);
    }

    [Fact]
    public void PageAndAnimations_CanBeShownWithoutWorkflowConditions()
    {
        var definition = ParsePage("""
                                   roles: [Student]
                                   title: Example grade
                                   highlight: "7.5"
                                   variants:
                                     - message: Congratulations!
                                   animations:
                                     - type: Confetti
                                     - type: Graduation
                                   """);
        var page = Assert.Single(definition.InstancePages);

        Assert.False(page.IsVisibleToRoles(["Supervisor"]));
        Assert.True(page.IsVisibleToRoles(["Student"]));
        Assert.Empty(page.Lookups);
        var dto = Assert.IsType<InstancePageDto>(InstancePageDto.Resolve(definition, page, new ObjectContext(new())));
        Assert.Equal("7.5", dto.Highlight?.En);
        Assert.Equal([PageAnimationType.Confetti, PageAnimationType.Graduation], dto.Animations);
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("buttons: []", 0)]
    [InlineData("button: {label: View, url: /}", 1)]
    public void Confirmation_CanHaveNoButtonsOrASingleShortcut(string buttons, int count)
    {
        var definition = ParsePage($$"""
                                     roles: [Student]
                                     condition: { event: Published }
                                     title: Submitted
                                     variants:
                                       - message: We received your request.
                                     {{buttons}}
                                     """);
        var dto = Assert.IsType<InstancePageDto>(
            InstancePageDto.Resolve(definition, Assert.Single(definition.InstancePages), PublishedContext()));
        Assert.Equal(count, dto.Buttons.Length);
        Assert.Equal(InstancePageLayout.Normal, dto.Layout);
        Assert.Equal("We received your request.", dto.Message.En);
    }

    [Fact]
    public void Buttons_FilterIndependentlyAndKeepTheConfiguredOrder()
    {
        var definition = ParsePage("""
                                   roles: [Student]
                                   condition: { event: Published }
                                   title: Submitted
                                   buttons:
                                     - label: Download
                                       condition: Passed
                                       url: "/report/{{ Id }}"
                                     - label: Open
                                       url: "/instance/{{ Id }}"
                                     - label: Help
                                       intent: Secondary
                                       condition: { value: { property: Reference, isEmpty: false } }
                                       url: "https://example.org/help"
                                   variants:
                                     - message: Received
                                   """);
        var page = Assert.Single(definition.InstancePages);
        Assert.Contains(page.Lookups, lookup => lookup.ToString() == "Reference");
        var context = PublishedContext();
        context.Values["Reference"] = "ABC";

        InstancePageButtonDto[] Resolve() => Assert.IsType<InstancePageDto>(
            InstancePageDto.Resolve(definition, page, context)).Buttons;

        var buttons = Resolve();
        Assert.Equal(["Download", "Open", "Help"], buttons.Select(button => button.Label.En));
        Assert.Equal([PageButtonIntent.Primary, PageButtonIntent.Secondary, PageButtonIntent.Secondary],
            buttons.Select(button => button.Intent));

        context.Values["Grade"] = 4;
        context.Values["Reference"] = null;
        var remaining = Assert.Single(Resolve());
        Assert.Equal("Open", remaining.Label.En);
        Assert.Equal(PageButtonIntent.Primary, remaining.Intent);

        context.Values["Id"] = null;
        Assert.Empty(Resolve());
        context.Values["Reference"] = "ABC";
        Assert.Equal(PageButtonIntent.Secondary, Assert.Single(Resolve()).Intent);
    }

    [Fact]
    public void ExplicitPrimary_TakesPrecedenceOnlyWhenVisible()
    {
        var definition = ParsePage(Page.Replace("variants:", """
                                                               - label: Report
                                                                 url: /report
                                                                 intent: Primary
                                                                 condition: Passed
                                                             variants:
                                                             """));
        var page = Assert.Single(definition.InstancePages);
        var context = PublishedContext();
        var dto = Assert.IsType<InstancePageDto>(InstancePageDto.Resolve(definition, page, context));
        Assert.Equal([PageButtonIntent.Secondary, PageButtonIntent.Primary], dto.Buttons.Select(b => b.Intent));
        context.Values["Grade"] = 4;
        var fallback = Assert.IsType<InstancePageDto>(InstancePageDto.Resolve(definition, page, context));
        Assert.Equal(PageButtonIntent.Primary, Assert.Single(fallback.Buttons).Intent);
    }

    [Fact]
    public void Button_ResolvesEncodedValuesInConfiguredDestination()
    {
        var definition = ParsePage(Page.Replace("/instance/{{ Id }}",
            "https://example.org/cases/{{ Id }}?ref={{ Reference }}#status"));
        var page = Assert.Single(definition.InstancePages);
        Assert.Contains(page.Lookups, lookup => lookup.ToString() == "Reference");
        var context = PublishedContext();
        context.Values["Reference"] = "A/B & C#2";

        var dto = Assert.IsType<InstancePageDto>(InstancePageDto.Resolve(definition, page, context));
        Assert.Equal("https://example.org/cases/case-1?ref=A%2FB%20%26%20C%232#status",
            Assert.Single(dto.Buttons).Url);

        context.Values["Reference"] = null;
        Assert.Empty(Assert.IsType<InstancePageDto>(InstancePageDto.Resolve(definition, page, context)).Buttons);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData(".")]
    [InlineData("..")]
    public void MissingOrDotPathValue_OmitsOnlyTheLink(string? id)
    {
        var definition = ParsePage(Page);
        var context = PublishedContext();
        context.Values["Id"] = id;
        var dto = Assert.IsType<InstancePageDto>(
            InstancePageDto.Resolve(definition, Assert.Single(definition.InstancePages), context));
        Assert.Empty(dto.Buttons);
        Assert.Equal("Well done", dto.Message.En);
    }

    [Fact]
    public void InheritsNamedConditionsAndReplacesWholePageInChild()
    {
        var files = Files();
        files["Child/Entity.yaml"] = "name: Child\ninheritsFrom: Project";
        files["Override/Entity.yaml"] = "name: Override\ninheritsFrom: Project";
        files["Override/Pages/Outcome.yaml"] = Page.Split("animations:")[0];
        var model = new ModelParser(new DictionaryProvider(files));

        var child = model.WorkflowDefinitions["Child"];
        var page = Assert.Single(child.InstancePages);
        var context = PublishedContext();
        context.Values["Grade"] = 5.5;
        var dto = Assert.IsType<InstancePageDto>(InstancePageDto.Resolve(child, page, context));
        Assert.Equal("5.5", dto.Highlight?.En);
        Assert.Equal("5,5", dto.Highlight?.Nl);
        Assert.Equal("Well done", dto.Message.En);
        Assert.Equal([PageAnimationType.Confetti], dto.Animations);
        Assert.Empty(Assert.Single(model.WorkflowDefinitions["Override"].InstancePages).Animations);

        context.Values["Grade"] = null;
        Assert.Null(InstancePageDto.Resolve(child, page, context));
    }
}