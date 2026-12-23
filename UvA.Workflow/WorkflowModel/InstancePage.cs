using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using UvA.Workflow.Expressions;
using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.WorkflowModel;

/// <summary>A read-only page at /instance/{id}/pages/{name}. Its content is visible only to the configured audience.</summary>
public class InstancePage : INamed
{
    [DefaultValue(null)] public string Name { get; set; } = null!;

    /// <summary>The viewer must hold at least one of these roles and be able to view the instance.</summary>
    [Required]
    public string[] Roles { get; set; } = [];

    public bool IsVisibleToRoles(IEnumerable<string> viewerRoles) => viewerRoles.Any(Roles.Contains);

    /// <summary>Omit to show the page to the configured roles at any step. For unpublished results, require the release event.</summary>
    public Condition? Condition { get; set; }

    /// <summary>Normal keeps the app navigation. FullScreen dedicates the viewport to the page.</summary>
    public InstancePageLayout Layout { get; set; } = InstancePageLayout.Normal;

    [Required] public BilingualString Title { get; set; } = null!;
    public BilingualString? Highlight { get; set; }

    /// <summary>Optional navigation links in display order. Omit for a message without buttons.</summary>
    public InstancePageButton[]? Buttons { get; set; }

    /// <summary>Shorthand for one button. Use either button or buttons.</summary>
    public InstancePageButton? Button { get; set; }

    [YamlIgnore]
    public IReadOnlyList<InstancePageButton> ConfiguredButtons => field ??= Buttons ?? (Button == null ? [] : [Button]);

    /// <summary>The first matching variant supplies the message and footer. No match hides the page.</summary>
    [Required]
    public InstancePageVariant[] Variants { get; set; } = [];

    /// <summary>Each animation is evaluated independently. Multiple animations can play together.</summary>
    public InstancePageAnimation[] Animations { get; set; } = [];

    [YamlIgnore] public BilingualTemplate TitleTemplate => field ??= BilingualTemplate.Create(Title);
    [YamlIgnore] public BilingualTemplate? HighlightTemplate => field ??= BilingualTemplate.Create(Highlight);

    [YamlIgnore]
    public IReadOnlyList<Lookup> Lookups => field ??=
    [
        .. Condition?.Properties ?? [],
        .. TitleTemplate.Properties,
        .. HighlightTemplate?.Properties ?? [],
        .. ConfiguredButtons.SelectMany(button => button.Lookups),
        .. Variants.SelectMany(variant => variant.Lookups),
        .. Animations.SelectMany(animation => animation.Condition?.Properties ?? [])
    ];
}

public enum InstancePageLayout
{
    Normal,
    FullScreen
}

public class InstancePageButton
{
    /// <summary>Only show this link when the condition matches. Omit to always show it.</summary>
    public Condition? Condition { get; set; }

    /// <summary>By default the first visible button is primary and subsequent buttons are secondary.</summary>
    public PageButtonIntent? Intent { get; set; }

    [Required] public BilingualString Label { get; set; } = null!;

    /// <summary>An app path starting with / or an HTTPS URL with a fixed host. Template values are URL encoded.</summary>
    [Required]
    public string Url { get; set; } = null!;

    [YamlIgnore] public BilingualTemplate LabelTemplate => field ??= BilingualTemplate.Create(Label);
    [YamlIgnore] public Template UrlTemplate => field ??= Template.Create(Url);

    [YamlIgnore]
    public IEnumerable<Lookup> Lookups =>
    [
        .. Condition?.Properties ?? [],
        .. LabelTemplate.Properties,
        .. UrlTemplate.Properties
    ];
}

public enum PageButtonIntent
{
    Primary,
    Secondary
}

public class InstancePageVariant
{
    public Condition? Condition { get; set; }
    [Required] public BilingualString Message { get; set; } = null!;
    public BilingualString? Footer { get; set; }

    [YamlIgnore] public BilingualTemplate MessageTemplate => field ??= BilingualTemplate.Create(Message);
    [YamlIgnore] public BilingualTemplate? FooterTemplate => field ??= BilingualTemplate.Create(Footer);

    [YamlIgnore]
    public IEnumerable<Lookup> Lookups =>
    [
        .. Condition?.Properties ?? [],
        .. MessageTemplate.Properties,
        .. FooterTemplate?.Properties ?? []
    ];
}

public class InstancePageAnimation
{
    [Required] public PageAnimationType Type { get; set; }

    /// <summary>Omit to play this animation whenever the page is shown.</summary>
    public Condition? Condition { get; set; }
}

public enum PageAnimationType
{
    Confetti = 1,
    Graduation
}