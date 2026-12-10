using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.WorkflowModel;

public class ModelService(Func<ModelParser> resolveParser, IReadOnlyList<Role>? baselineGlobalRoles = null)
{
    public ModelService(ModelParser parser, IReadOnlyList<Role>? baselineGlobalRoles = null)
        : this(() => parser, baselineGlobalRoles)
    {
    }

    private ModelParser Parser => resolveParser();

    public Dictionary<string, WorkflowDefinition> WorkflowDefinitions => Parser.WorkflowDefinitions;

    public Dictionary<string, Role> Roles => Parser.GlobalRoles.ToDictionary(r => r.Name, r => r);

    /// <summary>
    /// Global roles from the active default configuration. Loading a preview with a role's actions
    /// changed lets users test workflow permissions. Global admin tools and user impersonation
    /// use the baseline grants while the preview is active.
    /// </summary>
    public IReadOnlyList<Role> BaselineGlobalRoles { get; } = baselineGlobalRoles ?? [];

    public List<Service> Services => Parser.Services;

    public Form GetForm(WorkflowInstance instance, string formName)
    {
        var form = WorkflowDefinitions[instance.WorkflowDefinition].Forms.GetOrDefault(formName);
        return form ?? throw new ArgumentException($"Form {formName} not found");
    }

    public Form? TryGetForm(WorkflowInstance instance, string formName)
        => WorkflowDefinitions[instance.WorkflowDefinition].Forms.GetOrDefault(formName);

    public IEnumerable<Form> GetDerivedForms(WorkflowInstance instance, string formName)
        => WorkflowDefinitions[instance.WorkflowDefinition].Forms
            .Where(f => f.Name == formName || f.TargetFormName == formName);

    /// <summary>
    /// Resolves a <see cref="PropertyDefinition"/> by traversing a dotted property path on the given instance's
    /// workflow definition. Supports Reference and Object traversal (e.g. <c>Course.Title</c>), and User
    /// sub-fields (e.g. <c>Student.UserName</c>), which are returned as a synthesized <c>String</c> property.
    /// Returns <c>null</c> if any part of the path cannot be resolved.
    /// </summary>
    public PropertyDefinition? GetProperty(WorkflowInstance instance, params string?[] parts)
        => GetProperty(WorkflowDefinitions[instance.WorkflowDefinition], parts);

    public PropertyDefinition? GetProperty(WorkflowDefinition definition, params string?[] parts)
    {
        WorkflowDefinition? type = definition;
        foreach (var part in parts.Take(parts.Length - 1).Where(p => p != null))
        {
            var prop = type!.Properties.GetOrDefault(part!);
            if (prop == null) return null;

            if (prop.DataType == DataType.User)
                return new StringPropertyDefinition
                {
                    Name = parts[^1]!,
                    Text = new BilingualString(parts[^1]!, parts[^1]!),
                    Type = "String"
                };

            type = (prop as WorkflowPropertyDefinition)?.WorkflowDefinition;
            if (type == null) return null;
        }

        return parts.Length == 0 || parts[^1] == null ? null : type.Properties.GetOrDefault(parts[^1]!);
    }

    public ObjectContext CreateContext(WorkflowInstance instance)
        => ObjectContext.Create(instance, this);

    public bool IsWorkflowStopped(WorkflowInstance instance) => CreateContext(instance).WorkflowStopped;

    public ObjectContext CreateContext(string workflowDefinition, Dictionary<string, BsonValue> rawData,
        IEnumerable<string>? projectedProperties = null)
        => ObjectContext.Create(WorkflowDefinitions[workflowDefinition], rawData, projectedProperties);

    public void EnsureWritable(WorkflowInstance instance, params string[] path)
    {
        for (var length = 1; length <= path.Length; length++)
            GetProperty(instance, path[..length])?.EnsureWritable();
    }

    /// <summary>Returns visibility, validation errors, and available choices keyed by question name.</summary>
    public Dictionary<string, QuestionStatus> GetQuestionStatus(WorkflowInstance instance, Form form,
        bool canViewHidden,
        IEnumerable<PropertyDefinition>? questions = null, ObjectContext? context = null)
        => GetQuestionStatus(instance, form, _ => canViewHidden, questions, context);

    public Dictionary<string, QuestionStatus> GetQuestionStatus(WorkflowInstance instance, Form form,
        IEnumerable<Action> allowedHidden,
        IEnumerable<PropertyDefinition>? questions = null, ObjectContext? context = null,
        bool includeSourceFields = false)
    {
        var actions = allowedHidden.Where(a => a.Type == RoleAction.ViewHidden &&
                                               (a.MatchesForm(form.Name) || a.AllForms.Length == 0 &&
                                                   a.PropertyDefinition != null)).ToArray();
        return GetQuestionStatus(instance, form,
            q => actions.Any(a => a.PropertyDefinition == null || a.PropertyDefinition == q.Name), questions, context,
            includeSourceFields);
    }

    private Dictionary<string, QuestionStatus> GetQuestionStatus(WorkflowInstance instance, Form form,
        Func<PropertyDefinition, bool> canViewHidden, IEnumerable<PropertyDefinition>? questions,
        ObjectContext? context, bool includeSourceFields = false)
    {
        context = form.GetContext(context ?? CreateContext(instance));
        return (questions ?? (form.TargetForm ?? form).PropertyDefinitions)
            .ToDictionary(q => q.Name, q => new QuestionStatus(
                q.Condition.IsMet(context) && (q.Visibility != PropertyVisibility.Hidden || canViewHidden(q))
                                           && (includeSourceFields || q.Sources == null ||
                                               q.Sources.Contains(form.PropertyName)),
                instance.GetProperty(form.PropertyName, q.Name) is null or BsonNull
                    ? null
                    : q.GetValidationError(context),
                (q as ChoicePropertyDefinition)?.Values?.Where(v => v.Condition.IsMet(context))
                .Select(v => v.Name).ToArray()
            ));
    }

    /// <summary>
    /// Returns the action's linked step names that are active, or completed for persistent actions.
    /// Evaluates step availability only; roles, action conditions and deadline restrictions are checked by RightsService.
    /// </summary>
    public string[] GetAvailableStepsForAction(WorkflowInstance instance, Action action, string[] activeSteps,
        ObjectContext context)
    {
        if (!action.Persistent)
            return action.Steps.Intersect(activeSteps).ToArray();

        var definition = WorkflowDefinitions[instance.WorkflowDefinition];
        return action.Steps.Where(name => activeSteps.Contains(name) ||
                                          definition.AllSteps.GetOrDefault(name) is { } step &&
                                          step.IsVisible(context) && step.HasEnded(context)).ToArray();
    }

    public string[] GetActiveSteps(WorkflowInstance instance, ObjectContext? context = null)
    {
        var (step, resolvedContext) = ResolveCurrentStep(instance, context);
        context = resolvedContext;
        context ??= CreateContext(instance);
        var walk = WorkflowDefinitions[instance.WorkflowDefinition].WalkSteps.ToList();
        var alongside = walk
            .Where(s => IsAvailableAlongside(s, walk, context))
            .SelectMany(s => OpenDescendantNames(s, context).Append(s.Name));

        if (step == null)
            return alongside.ToArray();

        return OpenDescendantNames(step, context)
            .Append(step.Name)
            .Append(step.ParentStep?.Name)
            .Concat(alongside)
            .Where(s => s != null)
            .Distinct()
            .ToArray()!;
    }

    /// <summary>
    /// Refreshes reference-backed step rules from a supplied context; otherwise uses CurrentStep when it resolves.
    /// </summary>
    public Step? GetCurrentStep(WorkflowInstance instance, ObjectContext? context = null)
        => ResolveCurrentStep(instance, context).Step;

    private (Step? Step, ObjectContext? Context) ResolveCurrentStep(WorkflowInstance instance,
        ObjectContext? context = null)
    {
        var workflowDefinition = WorkflowDefinitions[instance.WorkflowDefinition];
        var refreshStep = context != null && workflowDefinition.GetSourceLookups(workflowDefinition.AllSteps
                .SelectMany(step => (step.Condition?.Properties ?? []).Concat(step.Ends?.Properties ?? [])))
            .OfType<PropertyLookup>()
            .Any(lookup => lookup.Parts.Length > 1 &&
                           workflowDefinition.Properties.GetOrDefault(lookup.Parts[0]) is ReferencePropertyDefinition);
        if (!workflowDefinition.HasImportedSteps && !refreshStep && !string.IsNullOrEmpty(instance.CurrentStep) &&
            workflowDefinition.AllSteps.GetOrDefault(instance.CurrentStep) is { } currentStep)
            return (currentStep, context);

        context ??= CreateContext(instance);
        return (FindOpenStep(instance, context), context);
    }

    public Step? FindOpenStep(WorkflowInstance instance, ObjectContext? context = null)
    {
        var workflowDefinition = WorkflowDefinitions[instance.WorkflowDefinition];
        context ??= CreateContext(instance);
        var walk = workflowDefinition.WalkSteps.ToList();
        var unfinishedAlongside = walk
            .Where(step => step.IsAlongside && step.IsVisible(context) && !step.HasEnded(context))
            .ToList();

        foreach (var step in walk)
        {
            if (step.IsAlongside || !step.IsVisible(context) || step.HasEnded(context))
                continue;

            var blocker = unfinishedAlongside.FirstOrDefault(a => a.Before == step.Name);
            return blocker ?? step;
        }

        return unfinishedAlongside.FirstOrDefault(step => step.BlocksWorkflow);
    }

    public DateTime? GetCompletionDate(WorkflowInstance instance, ObjectContext context)
    {
        var definition = WorkflowDefinitions[instance.WorkflowDefinition];
        var steps = definition.WalkSteps.Where(step => step.Mode != StepMode.Optional && step.IsVisible(context))
            .ToArray();
        if (steps.Length == 0 || steps.Any(step => !step.HasEnded(context)))
            return null;
        var dates = steps.Select(step => step.GetEndDate(instance, definition, context)).ToArray();
        return dates.Any(date => date == null) ? null : dates.Max();
    }

    private static IEnumerable<string> OpenDescendantNames(Step step, ObjectContext context) =>
        step.Children
            .Where(s => s.IsVisible(context) && !s.HasEnded(context))
            .Take(step.HierarchyMode == StepHierarchyMode.Sequential ? 1 : int.MaxValue)
            .SelectMany(s => OpenDescendantNames(s, context).Prepend(s.Name));

    private static bool IsAvailableAlongside(Step step, List<Step> walk, ObjectContext context)
    {
        if (!step.IsAlongside || !step.IsVisible(context) || step.HasEnded(context))
            return false;

        for (var i = walk.IndexOf(step) - 1; i >= 0; i--)
        {
            if (walk[i].IsAlongside || !walk[i].Condition.IsMet(context))
                continue;
            return walk[i].HasEnded(context);
        }

        return true;
    }
}

public record QuestionStatus(bool IsVisible, BilingualString? ValidationError, string[]? Choices);