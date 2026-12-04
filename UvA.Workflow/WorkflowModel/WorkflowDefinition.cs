using UvA.Workflow.Expressions;
using UvA.Workflow.Migrations;
using UvA.Workflow.WorkflowModel.Conditions;
using Action = UvA.Workflow.WorkflowModel.Action;

namespace UvA.Workflow.WorkflowModel;

/// <summary>
/// Represents a type of object ("entity") in the workflow system
/// </summary>
public partial class WorkflowDefinition : INamed, IDeclaredKeys
{
    [YamlIgnore] public HashSet<string> DeclaredKeys { get; set; } = new();

    /// <summary>
    /// Short internal name of the entity type
    /// </summary>
    public string Name { get; set; } = null!;

    /// <summary>
    /// Localized title of the entity type
    /// </summary>
    public BilingualString? Title { get; set; }

    /// <summary>
    /// Localized plural of the entity type title
    /// </summary>
    public BilingualString TitlePlural { get; set; } = null!;

    public BilingualString DisplayTitle => Title ?? Name;

    /// <summary>
    /// Localized description of the entity type
    /// </summary>
    public BilingualString? Description { get; set; }

    /// <summary>
    /// Integer indicating the tab order in the instance page
    /// </summary>
    public int? Index { get; set; }

    /// <summary>
    /// Optional icon for overview list entries (hub navigation).
    /// </summary>
    public Icon? Icon { get; set; }

    /// <summary>
    /// Always show this entity type to the user, even if the user has no rights 
    /// </summary>
    public bool IsAlwaysVisible { get; set; }

    /// <summary>
    /// Name of the entity type this type inherits from
    /// </summary>
    public string? InheritsFrom { get; set; }

    /// <summary>
    /// Show this definition instead of its descendants in the overviews.
    /// </summary>
    public bool GroupChildScreens { get; set; }

    /// <summary>
    /// Template for the title of an instance
    /// </summary>
    public string? InstanceTitle { get; set; }

    public Template? InstanceTitleTemplate => field ??= Template.Create(InstanceTitle);

    /// <summary>
    /// Dictionary of properties for this entity type
    /// </summary>
    public List<PropertyDefinition> Properties { get; set; } = new();

    [YamlIgnore] public List<PropertyDefinition> ComputedProperties { get; } = [];

    /// <summary>
    /// Dictionary of event definitions for this entity type
    /// </summary>
    public List<EventDefinition> Events { get; set; } = new();

    /// <summary>
    /// List of actions for this entity type
    /// </summary>
    public List<Action> GlobalActions { get; set; } = [];

    public IEnumerable<Action> AllActions => GlobalActions.Concat(AllSteps.SelectMany(s => s.Actions));

    /// <summary>
    /// Condition that computes WorkflowStopped from events and values on the instance.
    /// </summary>
    public Condition? StopWhen { get; set; }

    /// <summary>
    /// List of roles for this entity type. Loaded from the Roles folder of the entity type definition.
    /// </summary>
    [YamlIgnore]
    public List<Role> Roles { get; set; } = [];

    /// <summary>
    /// List of step names for this entity type
    /// </summary>
    [YamlMember(Alias = "steps")]
    public List<string> StepNames { get; set; } = [];

    /// <summary>
    /// List of fields for this entity type
    /// </summary>
    public Field[] Fields { get; set; } = [];

    public InfoCard[] InfoCards { get; set; } = [];

    [YamlIgnore]
    public IEnumerable<RelatedUserGroup> RelatedUserGroups => InfoCards
        .Where(card => card is { Enabled: true, Type: InfoCardType.RelatedUsers })
        .SelectMany(card => card.Groups);

    [YamlIgnore]
    public RelatedUser[] EditableRelatedUsers => RelatedUserGroups
        .Where(group => group.AllowEditing)
        .SelectMany(group => group.Users)
        .ToArray();

    /// <summary>
    /// Indicated whether this entity type is stored as an embedded document in the parent instance
    /// </summary>
    public bool IsEmbedded { get; set; }

    /// <summary>
    /// Data to be automatically created on app start. Will match existing data by external ID
    /// </summary>
    public Dictionary<string, string>[]? SeedData { get; set; }

    [YamlMember(Alias = "assessments")] public AssessmentConfiguration? AssessmentConfiguration { get; set; }

    /// <summary>
    /// Optional instance/field discussion threads. Omitted or Enabled=false means off.
    /// </summary>
    public MessagesSettings? Messages { get; set; }

    public bool MessagesEnabled => Messages?.Enabled == true;

    public bool AllowsInstanceMessages() =>
        MessagesEnabled && InfoCards.Any(card => card.Enabled && card.Type == InfoCardType.Messages);

    public bool MessagesAllowClose => Messages?.Close ?? true;

    public bool MessagesUseFlatLayout =>
        string.Equals(Messages?.Layout, "flat", StringComparison.OrdinalIgnoreCase);

    public bool AllowsMessages(string? questionName)
    {
        if (!MessagesEnabled)
            return false;
        if (string.IsNullOrEmpty(questionName))
            return AllowsInstanceMessages();

        // Field threads use the instance path (Title, or AssessmentSupervisor.Consent).
        // Embedded types do not need their own messages.enabled.
        var fieldsAllowAll = Messages?.Fields ?? true;
        var type = this;
        var parts = questionName.Split('.');
        for (var i = 0; i < parts.Length; i++)
        {
            if (string.IsNullOrEmpty(parts[i]) || !type.Properties.TryGetValue(parts[i], out var property))
                return false;
            if (!PropertyAllowsFieldMessages(property, fieldsAllowAll))
                return false;
            if (i == parts.Length - 1)
                return true;
            if (property is not ObjectPropertyDefinition embedded || embedded.WorkflowDefinition == null)
                return false;
            type = embedded.WorkflowDefinition;
        }

        return false;
    }

    private static bool PropertyAllowsFieldMessages(PropertyDefinition property, bool fieldsAllowAll)
    {
        if (property.Visibility == PropertyVisibility.Hidden)
            return false;
        return fieldsAllowAll
            ? property.Messages != false
            : property.Messages == true;
    }

    [YamlMember(Alias = "pdfExport")] public PdfExportConfiguration? PdfExport { get; set; }

    [YamlIgnore] public bool IsPdfExportEnabled => PdfExport?.Enabled == true;

    [YamlMember(Alias = "documentVersions")]
    public DocumentVersionsConfiguration? DocumentVersions { get; set; }

    [YamlIgnore] public bool IsDocumentVersionsEnabled => DocumentVersions is { Enabled: true };

    [YamlIgnore] public ModelParser ModelParser { get; set; } = null!;
    [YamlIgnore] public string SourceFolder { get; set; } = null!;

    /// <summary>
    /// Value sets declared in this definition's own ValueSets folder, plus the ones it inherits.
    /// </summary>
    [YamlIgnore]
    public List<ValueSet> ValueSets { get; set; } = [];

    [YamlIgnore] public List<Form> Forms { get; set; } = null!;
    [YamlIgnore] public List<Step> AllSteps { get; set; } = null!;
    [YamlIgnore] public bool HasImportedSteps => AllSteps.Any(step => step.Import != null);
    [YamlIgnore] public List<Screen> Screens { get; set; } = null!;
    [YamlIgnore] public List<Step> Steps { get; set; } = [];
    [YamlIgnore] public List<NamedEmail> Emails { get; set; } = null!;
    [YamlIgnore] public List<EmailContentBlock> EmailBlocks { get; set; } = null!;
    [YamlIgnore] public List<ConfiguredMigration> Migrations { get; set; } = [];
    [YamlIgnore] public WorkflowDefinition? Parent { get; set; }

    [YamlIgnore]
    public IEnumerable<Lookup> ProgressLookups => AllSteps
        .SelectMany(step => step.Progress)
        .SelectMany(progress => progress.Lookups)
        .Concat(StopWhen?.MessageLookups ?? [])
        .Distinct();

    private static IEnumerable<Step> GetWalkSteps(Step s) =>
        s.IsAlongside
            ? [s]
            : s.Children.Any() && s.HierarchyMode == StepHierarchyMode.Sequential
                ? s.Children.SelectMany(GetWalkSteps)
                : [s];

    /// <summary>
    /// Flattened walk: sequential children replace their parent, except an alongside parent stays one position.
    /// </summary>
    public IEnumerable<Step> WalkSteps => Steps.SelectMany(GetWalkSteps);

    public DataType GetDataType(string property)
    {
        if (property is ContextKeys.LastEvent or ContextKeys.CreateDate)
            return DataType.DateTime;
        if (Properties.TryGetValue(property, out var prop))
            return prop.DataType;
        if (property.EndsWith("Event") && Events.Contains(property[..^5]))
            return DataType.DateTime;
        return DataType.String;
    }

    public string GetKey(string property)
    {
        if (property == ContextKeys.CreateDate)
            return "$CreatedOn";
        if (Properties.Contains(property))
            return $"$Properties.{property}";
        if (property.EndsWith("Event") && Events.Contains(property[..^5]))
            return $"$Events.{property[..^5]}.Date";
        return "$" + property;
    }
}

public class MessagesSettings
{
    public bool Enabled { get; set; }

    /// <summary>
    /// When true (default), visible fields allow messages unless opted out with <c>messages: false</c> on the property.
    /// When false, field messages are off unless opted in with <c>messages: true</c> on the property.
    /// </summary>
    public bool Fields { get; set; } = true;

    /// <summary><c>threaded</c> (default) or <c>flat</c>.</summary>
    public string Layout { get; set; } = "threaded";

    /// <summary>When false, conversations cannot be closed or reopened.</summary>
    public bool Close { get; set; } = true;

    /// <summary>Nonnegative maximum reply depth. Direct replies have depth 1. Null means unlimited.</summary>
    public int? MaxReplyDepth { get; set; }

    /// <summary>Optional callout in the message composer.</summary>
    public MessageCalloutSettings? Callout { get; set; }

    /// <summary>Localized singular term used by Messages cards and field comments.</summary>
    public BilingualString? Term { get; set; }

    /// <summary>Localized plural term used by Messages cards and field comments.</summary>
    public BilingualString? TermPlural { get; set; }
}

public class MessageCalloutSettings
{
    public CalloutVariant Variant { get; set; } = CalloutVariant.Info;

    /// <summary>Localized callout heading.</summary>
    public BilingualString? Title { get; set; }

    /// <summary>Localized callout body.</summary>
    public BilingualString? Text { get; set; }
}

public class EventDefinition : INamed
{
    /// <summary>
    /// Name of the event
    /// </summary>
    public string Name { get; set; } = null!;

    /// <summary>
    /// Localized label describing the event
    /// </summary>
    public BilingualString? Label { get; set; }

    /// <summary>
    /// List of event names that are suppressed when this event occurs. Only the most recent event will be suppressed.
    /// </summary>
    public List<string>? Suppresses { get; set; }

    /// <summary>
    /// When declared on a step event, restarts the sequential parent of the declaring step; the suppression rules are generated from the effective hierarchy (see docs/reset-parent-step.md).
    /// </summary>
    public bool ResetParentStep { get; set; }

    /// <summary>
    /// Step names whose open version is frozen when this event is recorded. Used to snapshot parallel assurance tracks on document release.
    /// </summary>
    public List<string>? FreezesStepVersions { get; set; }

    public EventDefinition Clone() => new()
    {
        Name = Name,
        Label = Label,
        Suppresses = Suppresses == null ? null : [.. Suppresses],
        ResetParentStep = ResetParentStep,
        FreezesStepVersions = FreezesStepVersions == null ? null : [.. FreezesStepVersions]
    };
}