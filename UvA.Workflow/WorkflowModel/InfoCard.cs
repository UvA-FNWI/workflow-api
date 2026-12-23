using UvA.Workflow.Expressions;
using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.WorkflowModel;

public class InfoCard : INamed
{
    public string Name { get; set; } = null!;
    public InfoCardType? Type { get; set; }

    /// <summary>Localized card title. Use plain text for Messages cards.</summary>
    public BilingualString? Title { get; set; }

    [YamlIgnore]
    public BilingualTemplate? TitleTemplate =>
        Type == InfoCardType.Messages ? null : field ??= BilingualTemplate.Create(Title);

    public bool Enabled { get; set; } = true;
    public string[]? Sources { get; set; }
    public string[]? ExcludedSources { get; set; }
    public string? User { get; set; }
    public InfoCardField[] Fields { get; set; } = [];
    public BilingualString? EmptyText { get; set; }

    public RelatedUserGroup[] Groups { get; set; } = [];
    public InfoCardItem[] Items { get; set; } = [];
    public BilingualString? Content { get; set; }
    [YamlIgnore] public BilingualTemplate? ContentTemplate => field ??= BilingualTemplate.Create(Content);

    /// <summary>Ordered Markdown blocks for a text card.</summary>
    public InfoCardTextElement[] Elements { get; set; } = [];

    public Condition? Condition { get; set; }

    public bool IsVisibleToRoles(IEnumerable<string> viewerRoles)
        => Enabled && Type != null && RoleVisibility.Matches(viewerRoles, Sources, ExcludedSources);

    [YamlIgnore]
    public IEnumerable<Lookup> Properties =>
    [
        .. (User == null ? Enumerable.Empty<Lookup>() : [(Lookup)new PropertyLookup(User)]),
        .. Fields.SelectMany(configuredField => configuredField.Properties),
        .. Groups.SelectMany(group => group.Users).Select(user => (Lookup)new PropertyLookup(user.Property)),
        .. Items.SelectMany(item => item.UrlTemplate?.Properties ?? []),
        .. TitleTemplate?.Properties ?? [],
        .. (Type == InfoCardType.Text ? ContentTemplate?.Properties ?? [] : []),
        .. Elements.SelectMany(element => element.TextTemplate.Properties)
    ];
}

public class InfoCardTextElement
{
    public BilingualString Text { get; set; } = null!;
    [YamlIgnore] public BilingualTemplate TextTemplate => field ??= BilingualTemplate.Create(Text);

    /// <summary>Show a toggle above this block and hide its text initially.</summary>
    public CollapsibleLabels? Collapsible { get; set; }
}

public record CollapsibleLabels
{
    public BilingualString Expand { get; init; } = null!;
    public BilingualString Collapse { get; init; } = null!;
}

public static class RoleVisibility
{
    public static bool Matches(IEnumerable<string> viewerRoles, string[]? sources, string[]? excludedSources)
        => (sources is not { Length: > 0 } || sources.Intersect(viewerRoles).Any()) &&
           (excludedSources is not { Length: > 0 } || !excludedSources.Intersect(viewerRoles).Any());
}

public enum InfoCardType
{
    User,
    RelatedUsers,
    Links,
    Text,
    Progress,
    Messages
}

public class InfoCardField : Field
{
    public string? Icon { get; set; }
}

public class InfoCardItem : INamed
{
    public string Name { get; set; } = null!;
    public InfoCardItemType Type { get; set; }
    public BilingualString Text { get; set; } = null!;
    public BilingualString? Url { get; set; }

    [YamlIgnore] public BilingualTemplate? UrlTemplate => field ??= BilingualTemplate.Create(Url);
}

public enum InfoCardItemType
{
    Link,
    Download
}