using System.Globalization;
using UvA.Workflow.Events;
using UvA.Workflow.Expressions;
using UvA.Workflow.WorkflowModel;
using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.WorkflowModel;

public enum StepHierarchyMode
{
    Sequential,
    Parallel
}

public enum StepChildrenLayout
{
    /// <summary>Shows child content together in the parent card.</summary>
    Combined,

    /// <summary>Shows each direct child in its own expandable row.</summary>
    CollapsibleRows
}

/// <summary>
/// Controls how a step participates in the flattened walk.
/// </summary>
public enum StepMode
{
    /// <summary>
    /// Follows the ordered workflow progression. It becomes current when reached, unless its condition skips it,
    /// and progression continues after it ends.
    /// </summary>
    Normal,

    /// <summary>
    /// Becomes active after the nearest preceding normal step ends, or when the workflow starts if there is none.
    /// Normal steps may continue while it remains active. It becomes current when its before target is reached or
    /// when the workflow would otherwise finish, and blocks progression until it ends.
    /// </summary>
    Alongside,

    /// <summary>
    /// Becomes active like an alongside step, but never blocks progression or becomes current. If still active when
    /// the workflow finishes, it closes with the workflow.
    /// </summary>
    Optional
}

public enum StepHeaderPillType
{
    Info,
    Attention,
    Success,
    Error
}

public enum StatusColor
{
    Red,
    Green
}

public record Icon
{
    public string Type { get; init; } = null!;
    public StatusColor Color { get; init; } = StatusColor.Red;
}

public class StepHeaderStatusEntry : ConditionalOption
{
    public StepHeaderPillType Type { get; set; }
    public BilingualString? Label { get; set; }
}

public class ProgressInformation : ConditionalOption
{
    public StatusColor? Color { get; init; }
    public BilingualString? Text { get; init; } = null!;
    [YamlIgnore] public BilingualTemplate? ProgressTextTemplate => field ??= BilingualTemplate.Create(Text);

    public ProgressHeader? Header { get; init; }

    [YamlIgnore] public BilingualTemplate? HeaderLabelTemplate => Header?.LabelTemplate ?? ProgressTextTemplate;

    [YamlIgnore]
    public IEnumerable<Lookup> Lookups =>
    [
        .. EffectiveCondition?.Properties ?? [],
        .. ProgressTextTemplate?.Properties ?? [],
        .. HeaderLabelTemplate?.Properties ?? []
    ];
}

public class ProgressHeader
{
    public StepHeaderPillType Type { get; init; }

    /// <summary>
    /// Optional pill label. Defaults to the progress text of the enclosing entry.
    /// </summary>
    public BilingualString? Label { get; init; }

    [YamlIgnore] public BilingualTemplate? LabelTemplate => field ??= BilingualTemplate.Create(Label);
}

public enum StepResultsType
{
    Normal,
    AssessmentPartOverview,
    AssessmentFinalOverview
}

public enum DeadlineType
{
    Soft,
    Hard
}

public class Deadline
{
    /// <summary>
    /// Expression that resolves to the deadline date.
    /// </summary>
    public string Date { get; set; } = null!;

    /// <summary>
    /// Hard deadlines revoke this step's permissions except View. Separate global/form grants still apply.
    /// Soft deadlines do not change permissions.
    /// </summary>
    public DeadlineType Type { get; set; } = DeadlineType.Soft;

    /// <summary>
    /// Message shown instead of the step content after a hard deadline passes. Supports bilingual text and templates.
    /// </summary>
    public BilingualString? Text { get; set; }

    [YamlIgnore] public BilingualTemplate? TextTemplate => BilingualTemplate.Create(Text);

    private Expression Expression => ExpressionParser.Parse(Date);

    [YamlIgnore]
    public IEnumerable<Lookup> Properties =>
        [.. Expression.Properties, .. TextTemplate?.Properties ?? []];

    public DateTimeOffset? Evaluate(ObjectContext context)
    {
        if (Type == DeadlineType.Hard)
            context.EnsureInputsAvailable(Expression.Properties);
        return Expression.Execute(context) switch
        {
            DateTimeOffset date => date,
            // DateTime's kind determines its offset; unspecified dates use the server's local timezone.
            DateTime date => new DateTimeOffset(date),
            string value => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal),
            _ => null
        };
    }

    public bool HasPassed(ObjectContext context)
        => Evaluate(context) is { } deadline && deadline <= DateTimeOffset.Now;

    public static implicit operator Deadline(string date) => new() { Date = date };
}

public class StepImport
{
    /// <summary>Single-valued reference property pointing to the owning instance.</summary>
    public string Reference { get; set; } = null!;

    /// <summary>Name of the step in the referenced workflow.</summary>
    public string Step { get; set; } = null!;

    /// <summary>User properties on the referenced workflow that supply participant names.</summary>
    public string[] Participants { get; set; } = [];
}

public class Step : INamed, IDeclaredKeys, ITemplateConsumer
{
    [YamlIgnore] public HashSet<string> DeclaredKeys { get; set; } = new();

    /// <summary>
    /// Internal name of the step
    /// </summary>
    public string Name { get; set; } = null!;

    /// <summary>
    /// Dossier / PDF section id; defaults to <see cref="SectionGroups.DefaultId"/> when omitted.
    /// </summary>
    public string? Group { get; set; }

    /// <summary>Displays a step owned by a referenced instance, retaining local ordering.</summary>
    public StepImport? Import { get; set; }

    /// <summary>
    /// Localized title of the step as shown to user
    /// </summary>
    public BilingualString? Title { get; set; }

    /// <summary>
    /// The progress information about the step
    /// </summary>
    public List<ProgressInformation> Progress { get; set; } = [];

    /// <summary>
    /// YAML shorthand for <see cref="Progress"/> rows that only define a header pill.
    /// Normalized into <see cref="Progress"/> during model preprocessing.
    /// </summary>
    public List<StepHeaderStatusEntry>? HeaderStatus { get; set; }

    /// <summary>
    /// Determines whether assessment results are shown in the step
    /// </summary>
    public StepResultsType ResultsType { get; set; }

    /// <summary>
    /// The icon of the step
    /// </summary>
    public Icon? Icon { get; set; }

    public BilingualString DisplayTitle => Title ?? Name;

    /// <summary>
    /// Name of a step template (Templates/Steps) to resolve this step from
    /// </summary>
    [YamlMember(Alias = "template")]
    public string? TemplateKey { get; set; }

    /// <summary>
    /// Parameter values passed to the resolved template
    /// </summary>
    [YamlMember(Alias = "values")]
    public Dictionary<string, object>? TemplateValues { get; set; }

    /// <summary>
    /// The fully resolved template parameter values (including inherited/default values) after template
    /// resolution. Used to let child steps inherit values from their parent step by parameter name.
    /// </summary>
    [YamlIgnore]
    public Dictionary<string, object>? ResolvedTemplateValues { get; set; }

    /// <summary>
    /// Determines how the child steps of this step are handled
    /// </summary>
    public StepHierarchyMode HierarchyMode { get; set; }

    /// <summary>Controls how child steps appear in the parent card. Defaults to Combined.</summary>
    public StepChildrenLayout ChildrenLayout { get; set; }

    /// <summary>
    /// Child steps of this step
    /// </summary>
    [YamlMember(Alias = "children")]
    public string[] ChildNames { get; set; } = [];

    [YamlIgnore] public Step[] Children { get; set; } = [];

    /// <summary>
    /// Get the direct parent of this step
    /// </summary>
    [YamlIgnore]
    public Step? ParentStep { get; set; }

    // Derived definitions relink Children, so inherited steps cannot be shared.
    public Step Clone() => (Step)MemberwiseClone();

    /// <summary>
    /// Condition requires for this step to start
    /// </summary>
    public Condition? Condition { get; set; }

    /// <summary>
    /// Deadline for completing this step. Defaults to a soft deadline.
    /// </summary>
    public Deadline? Deadline { get; set; }

    /// <summary>
    /// Actions that are possible while this step is active
    /// </summary>
    public List<Action> Actions { get; set; } = [];

    /// <summary>
    /// Condition that determines when the step ends 
    /// </summary>
    public Condition? Ends { get; set; }

    /// <summary>
    /// Determines whether this is a regular, required alongside, or optional alongside step.
    /// </summary>
    public StepMode Mode { get; set; }

    [YamlIgnore] public bool IsAlongside => Mode is StepMode.Alongside or StepMode.Optional;
    [YamlIgnore] public bool BlocksWorkflow => Mode == StepMode.Alongside;

    /// <summary>
    /// Named step that must not become current until this alongside step has ended.
    /// </summary>
    public string? Before { get; set; }

    /// <summary>
    /// Properties related to this step. These will become properties of the corresponding entity 
    /// </summary>
    public List<PropertyDefinition> Properties { get; set; } = new();

    /// <summary>
    /// Events defined within this step. These will be merged into the workflow definition's events.
    /// </summary>
    public List<EventDefinition> Events { get; set; } = new();

    public IEnumerable<Lookup> Lookups =>
    [
        .. Ends?.Properties ?? [],
        .. Condition?.Properties ?? [],
        .. Deadline?.Properties ?? [],
        .. Progress.SelectMany(progress => progress.Lookups),
        .. Children.SelectMany(c => c.Lookups)
    ];

    public string? EndEvent => Ends?.Event?.Id;

    public DateTime? GetEndDate(WorkflowInstance instance, WorkflowDefinition workflowDef,
        ObjectContext? context = null)
    {
        if (Import != null)
            return context?.ImportedSteps.GetValueOrDefault(Name) is { } owner
                ? owner.Step.GetEndDate(owner.Instance, owner.Definition, owner.Context)
                : null;
        if (Ends?.Composite is { Count: > 0 } composite && composite.All(c => c.Event != null))
        {
            var dates = composite
                .Select(c => instance.Events.GetValueOrDefault(c.Event!.Id))
                .Where(evt => evt?.Date != null && EventSuppressionHelper.IsEventActive(evt.Id, instance, workflowDef))
                .Select(evt => evt!.Date!.Value)
                .ToArray();

            if (dates.Length == 0) return null;

            return composite switch
            {
                And => dates.Max(),
                Or => dates.Min(),
                _ => null
            };
        }

        if (Ends?.Event != null)
        {
            var evt = instance.Events.GetValueOrDefault(Ends.Event.Id);
            // Only consider the event if it's active (not suppressed)
            if (evt?.Date != null && EventSuppressionHelper.IsEventActive(Ends.Event.Id, instance, workflowDef))
                return evt.Date;
            return null;
        }

        if (Children.Any())
        {
            var dates = Children.Where(child => child.Mode != StepMode.Optional &&
                                                (context == null || child.IsVisible(context)))
                .Select(c => c.GetEndDate(instance, workflowDef, context)).ToArray();
            if (dates.Length == 0)
                return null;
            if (dates.Any(d => d == null))
                return null;
            return dates.Max();
        }

        return null;
    }

    public bool HasPassedHardDeadline(ObjectContext context)
        // Completed submissions remain available to subsequent steps. If rejection reopens
        // this step, HasEnded becomes false and its hard deadline applies again.
        => Import != null
            ? context.ImportedSteps.GetValueOrDefault(Name) is { } owner &&
              owner.Step.HasPassedHardDeadline(owner.Context)
            : (Deadline?.Type == DeadlineType.Hard && !HasEnded(context) && Deadline.HasPassed(context)) ||
              ParentStep?.HasPassedHardDeadline(context) == true;

    public bool IsVisible(ObjectContext context)
        => Import != null
            ? context.ImportedSteps.GetValueOrDefault(Name) is not { } owner || owner.Step.IsVisible(owner.Context)
            : Condition.IsMet(context);

    public bool HasEnded(ObjectContext context)
    {
        if (Import != null)
            return context.ImportedSteps.GetValueOrDefault(Name) is { } owner && owner.Step.HasEnded(owner.Context);
        if (Ends != null)
            return Ends.IsMet(context);
        if (Children.Any())
            return Children.Where(c => c.Mode != StepMode.Optional && c.IsVisible(context))
                .All(c => c.HasEnded(context));
        return false;
    }
}