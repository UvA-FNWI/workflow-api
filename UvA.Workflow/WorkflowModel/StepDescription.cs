using UvA.Workflow.Expressions;
using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.WorkflowModel;

public class StepDescription
{
    public BilingualString? Text { get; set; }
    [YamlIgnore] public BilingualTemplate? TextTemplate => field ??= BilingualTemplate.Create(Text);
    public Callout? Callout { get; set; }

    public Condition? Condition { get; set; }
    public string[]? Sources { get; set; }
    public string[]? ExcludedSources { get; set; }

    [YamlIgnore]
    public IEnumerable<Lookup> ConditionLookups =>
    [
        .. Condition?.Properties ?? [],
        .. Callout?.Condition?.Properties ?? []
    ];

    [YamlIgnore]
    public IEnumerable<Lookup> ContentLookups =>
    [
        .. TextTemplate?.Properties ?? [],
        .. Callout?.TitleTemplate?.Properties ?? [],
        .. Callout?.TextTemplate?.Properties ?? []
    ];

    public bool IsVisible(ObjectContext context) =>
        Condition.IsMet(context) && (Callout?.Condition).IsMet(context);
}