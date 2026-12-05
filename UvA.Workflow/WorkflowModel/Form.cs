using UvA.Workflow.Expressions;
using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.WorkflowModel;

public enum PageLayout
{
    Normal,
    Condensed
}

public enum FormLayout
{
    Normal,
    Compact,
    Modal
}

/// <summary>
/// Represents a page in a form
/// </summary>
public class Page : INamed
{
    /// <summary>
    /// Internal name of the page
    /// </summary>
    public string Name { get; set; } = null!;

    /// <summary>
    /// Localized title of the page
    /// </summary>
    public BilingualString? Title { get; set; }

    /// <summary>
    /// Localized introduction text at the start of the page.
    /// </summary>
    public BilingualString? Introduction { get; set; }

    /// <summary>
    /// Layout of the page. Condensed will show the questions in a table
    /// </summary>
    public PageLayout Layout { get; set; }

    /// <summary>
    /// Legacy property names to include on the page (resolved to <see cref="PageElements"/>).
    /// </summary>
    [YamlMember(Alias = "fields")]
    public string[] FieldNames { get; set; } = [];

    /// <summary>
    /// List of page elements
    /// </summary>
    [YamlMember(Alias = "elements")]
    public PageElement[] PageElements { get; set; } = [];

    /// <summary>
    /// Calculated list of all questions on this page
    /// </summary>
    [YamlIgnore]
    public IEnumerable<PropertyDefinition> Questions =>
        PageElements.Where(e => e.QuestionDefinition != null).Select(e => e.QuestionDefinition!);

    /// <summary>
    /// If set, this page is included only when editing a matching property
    /// </summary>
    public string[]? Sources { get; set; }

    public BilingualString DisplayTitle => Title ?? Name;

    public bool HasResults => Questions.OfType<WeightedPropertyDefinition>().Any(q => q.Calculation?.Weight != null);

    [YamlIgnore]
    public IEnumerable<Lookup> Lookups =>
    [
        .. PageElements.SelectMany(e => e.Lookups),
        .. Condition?.Properties ?? []
    ];

    /// <summary>
    /// Condition that determines if the page should be shown
    /// </summary>
    public Condition? Condition { get; set; }

    public Page Clone()
    {
        var clone = (Page)MemberwiseClone();
        clone.PageElements = PageElements.Select(e => e.Clone()).ToArray();
        return clone;
    }
}

public class Form : INamed, IDeclaredKeys, ITemplateConsumer
{
    [YamlIgnore] public HashSet<string> DeclaredKeys { get; set; } = new();

    /// <summary>
    /// Internal name of the form
    /// </summary>
    public string Name { get; set; } = null!;

    /// <summary>
    /// Bilingual title of the form
    /// </summary>
    public BilingualString? Title { get; set; }

    public BilingualString DisplayName => Title ?? Name;

    /// <summary>
    ///  Name of the parent form to inherit pages from
    /// </summary>
    public string? InheritsFrom { get; set; }

    /// <summary>
    /// Sets whether this form shows the inherited pages in a normal layout or a compact layout, or opens in a modal
    /// </summary>
    public FormLayout Layout { get; set; }

    /// <summary>
    /// Target reference property. Set this to use the form to update the properties of the referenced entity
    /// </summary>
    [YamlMember(Alias = "property")]
    public string? PropertyName { get; set; }

    /// <summary>
    /// To be used in combination with Property. The name of a form for the referenced entity type
    /// </summary>
    [YamlMember(Alias = "targetForm")]
    public string? TargetFormName { get; set; }

    /// <summary>
    /// Step this form belongs to
    /// </summary>
    public string? Step { get; set; }

    [YamlIgnore] public Form? TargetForm { get; set; }

    public Form ActualForm => TargetForm ?? this;

    /// <summary>
    /// Dictionary of pages of this form
    /// </summary>
    public List<Page> Pages { get; set; } = new();

    [YamlIgnore] public WorkflowDefinition WorkflowDefinition { get; set; } = null!;

    /// <summary>
    /// Effect to run when the form is submitted
    /// </summary>
    public Effect[] OnSubmit { get; set; } = [];

    /// <summary>
    /// Allows the form to be submitted again.
    /// </summary>
    public bool Repeatable { get; set; }

    /// <summary>
    /// Whether submitting the form should emit the form-name event.
    /// </summary>
    public bool EmitFormSubmitEvent { get; set; } = true;

    /// <summary>
    /// Event ids that determine whether the form is considered submitted.
    /// If omitted, the form-name event is used.
    /// </summary>
    public string[]? SubmittedWhenEvents { get; set; }

    /// <summary>
    /// Effect to run when a change is made in the form
    /// </summary>
    public Effect[] OnSave { get; set; } = [];

    /// <summary>
    /// Optional confirmation dialog to show when the form is submitted
    /// </summary>
    public FormConfirmation? Confirmation { get; set; }

    /// <summary>
    /// Name of a form template (Templates/Forms) to resolve this form from
    /// </summary>
    [YamlMember(Alias = "template")]
    public string? TemplateKey { get; set; }

    /// <summary>
    /// Values for the template's parameters
    /// </summary>
    [YamlMember(Alias = "values")]
    public Dictionary<string, object>? TemplateValues { get; set; }

    /// <summary>
    /// Values used to resolve the template, including defaults. Set during parsing.
    /// </summary>
    [YamlIgnore]
    public Dictionary<string, object>? ResolvedTemplateValues { get; set; }

    public IEnumerable<PropertyDefinition> PropertyDefinitions =>
        Pages.SelectMany(p => p.Questions)
            .Distinct();

    [YamlIgnore]
    public IEnumerable<Lookup> Lookups =>
    [
        .. Pages.SelectMany(p => p.Lookups),
        .. Confirmation?.Lookups ?? []
    ];

    public IEnumerable<Page> GetCurrentPages() =>
        ActualForm.Pages.Where(page => TargetForm == null || page.Sources == null ||
                                       (PropertyName != null && page.Sources.Contains(PropertyName)));

    public ObjectContext GetContext(ObjectContext context)
    {
        if (TargetForm == null)
            return context;

        return context.WithPropertyValues(PropertyName!, ActualForm.WorkflowDefinition);
    }

    public Form Clone()
    {
        var clone = (Form)MemberwiseClone();
        clone.WorkflowDefinition = null!;
        clone.TargetForm = null;
        clone.Pages = Pages.Select(p => p.Clone()).ToList();
        return clone;
    }
}

public enum CalloutVariant
{
    Info,
    Warning,
    Error,
    Success,
    Note
}

public class Callout
{
    public CalloutVariant Variant { get; set; } = CalloutVariant.Info;
    public BilingualString? Title { get; set; }
    [YamlIgnore] public BilingualTemplate? TitleTemplate => field ??= BilingualTemplate.Create(Title);
    public BilingualString? Text { get; set; }
    [YamlIgnore] public BilingualTemplate? TextTemplate => field ??= BilingualTemplate.Create(Text);

    /// <summary>
    /// Condition that determines if the callout is shown
    /// </summary>
    public Condition? Condition { get; set; }

    [YamlIgnore]
    public IEnumerable<Lookup> Lookups =>
    [
        .. Condition?.Properties ?? [],
        .. TitleTemplate?.Properties ?? [],
        .. TextTemplate?.Properties ?? []
    ];
}

public class PageElement
{
    /// <summary>
    /// Localized text of the element
    /// </summary>
    public BilingualString? Text { get; set; }

    [YamlIgnore] public BilingualTemplate? TextTemplate => field ??= BilingualTemplate.Create(Text);

    /// <summary>
    /// Name of the property definition
    /// </summary>
    public string? Question { get; set; }

    [YamlIgnore] public PropertyDefinition? QuestionDefinition { get; set; }

    public Callout? Callout { get; set; }

    [YamlIgnore]
    public IEnumerable<Lookup> Lookups =>
    [
        .. TextTemplate?.Properties ?? [],
        .. Callout?.Lookups ?? []
    ];

    public PageElement Clone() => (PageElement)MemberwiseClone();
}

public class FormConfirmation
{
    public required BilingualString Title { get; set; }
    [YamlIgnore] public BilingualTemplate TitleTemplate => field ??= BilingualTemplate.Create(Title);
    public required BilingualString Text { get; set; }
    [YamlIgnore] public BilingualTemplate TextTemplate => field ??= BilingualTemplate.Create(Text);

    [YamlIgnore]
    public IEnumerable<Lookup> Lookups =>
    [
        .. TitleTemplate.Properties,
        .. TextTemplate.Properties
    ];
}