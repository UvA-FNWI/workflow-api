using System.ComponentModel.DataAnnotations;
using Serilog;
using UvA.Workflow.Migrations;
using UvA.Workflow.WorkflowModel.Conditions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization.NamingConventions;
using Path = System.IO.Path;

namespace UvA.Workflow.WorkflowModel;

public partial class ModelParser
{
    private static readonly string[] ReservedEventNames = ["Last"];

    private readonly IContentProvider _contentProvider;

    /// The source the model was parsed from. Exposed so the API can serve the raw files back for editing.
    public IContentProvider ContentProvider => _contentProvider;

    private readonly IDeserializer _deserializer;

    private static readonly Dictionary<string, Type> BuiltInPropertyTypes = new Dictionary<string, Type>
    {
        ["String"] = typeof(StringPropertyDefinition),
        ["Date"] = typeof(DatePropertyDefinition),
        ["DateTime"] = typeof(DateTimePropertyDefinition),
        ["Int"] = typeof(IntPropertyDefinition),
        ["Double"] = typeof(DoublePropertyDefinition),
        ["Check"] = typeof(CheckPropertyDefinition),
        ["Currency"] = typeof(CurrencyPropertyDefinition),
        ["File"] = typeof(FilePropertyDefinition),
        ["User"] = typeof(UserPropertyDefinition),
        ["OrgFunction"] = typeof(ChoicePropertyDefinition),
    }.SelectMany(entry => new[] { entry.Key, $"{entry.Key}!", $"[{entry.Key}]", $"[{entry.Key}]!" }
        .Select(type => new KeyValuePair<string, Type>(type, entry.Value))).ToDictionary();

    public List<Service> Services { get; }
    public List<Role> GlobalRoles { get; }

    public IReadOnlyList<ConfiguredMigration> Migrations =>
        WorkflowDefinitions.Values.SelectMany(definition => definition.Migrations).ToArray();

    public Dictionary<string, WorkflowDefinition> WorkflowDefinitions { get; } = new();

    internal List<ValueSet> ValueSets { get; }
    private List<Condition> NamedConditions { get; }
    private List<StepTemplate> StepTemplates { get; }
    private List<FormTemplate> FormTemplates { get; }
    private List<EmailTemplate> EmailTemplates { get; }
    private List<EmailContentBlock> NamedEmailBlocks { get; }

    public WorkflowSettings? Settings { get; }

    public ModelParser(IContentProvider contentProvider)
    {
        _contentProvider = contentProvider;
        var folders = GetWorkflowDefinitionFolders().ToArray();
        _deserializer = CreateDeserializer(folders);
        Settings = TryParse<WorkflowSettings>("Settings.yaml");
        GlobalRoles = Read<Role>();
        Services = Read<Service>();
        ValidateServices(Services);
        ValueSets = Read<ValueSet>();
        NamedConditions = Read<Condition>();
        StepTemplates = Read<StepTemplate>();
        FormTemplates = Read<FormTemplate>();
        EmailTemplates = Read<EmailTemplate>();
        NamedEmailBlocks = Read<EmailContentBlock>();

        var parsed = folders
            .Select(folder =>
            {
                var definition = Parse<WorkflowDefinition>(Path.Combine(folder, "Entity.yaml"));
                if (definition == null)
                    throw new Exception($"No valid Entity.yaml in folder {folder}");
                definition.SourceFolder = folder;
                return definition;
            })
            .ToList();

        // Order by inheritance depth so a parent is always processed before its children.
        // Supports chains deeper than one level (base <- mid <- leaf), unlike a simple has-parent sort.
        var byName = parsed.ToDictionary(d => d.Name);
        var definitions = parsed.OrderBy(InheritanceDepth);

        int InheritanceDepth(WorkflowDefinition def)
        {
            var depth = 0;
            var seen = new HashSet<string>();
            var current = def;
            while (current.InheritsFrom != null && byName.TryGetValue(current.InheritsFrom, out var parent))
            {
                if (!seen.Add(current.Name))
                    throw new Exception($"Cyclic inheritsFrom detected involving '{current.Name}'");
                depth++;
                current = parent;
            }

            return depth;
        }

        foreach (var definition in definitions.OrderBy(o => o.InheritsFrom != null))
        {
            Log.Debug("Processing definition {Name}", definition.Name);
            foreach (var file in contentProvider.GetFiles(definition.SourceFolder)
                         .Where(f => Path.GetFileName(f) != "Entity.yaml"))
            {
                var content = Parse<WorkflowDefinition>(file);
                definition.DeclaredKeys.UnionWith(content.DeclaredKeys);
                foreach (var prop in content.Properties)
                {
                    if (definition.Properties.Contains(prop.Name))
                        throw new Exception(
                            $"Definition '{definition.Name}' defines property '{prop.Name}' in multiple files.");
                    definition.Properties.Add(prop);
                }

                if (content.InfoCards.Length > 0)
                {
                    if (definition.InfoCards.Length > 0)
                        throw new Exception(
                            $"Definition '{definition.Name}' defines infoCards in multiple files.");
                    definition.InfoCards = content.InfoCards;
                }

                if (content.GlobalActions.Count == 0) continue;
                if (definition.GlobalActions.Count > 0)
                    throw new Exception(
                        $"Definition '{definition.Name}' defines globalActions in multiple files.");
                definition.GlobalActions = content.GlobalActions;
            }

            definition.Forms = Read<Form>(definition.SourceFolder);
            definition.Screens = Read<Screen>(definition.SourceFolder);
            definition.AllSteps = Read<Step>(definition.SourceFolder);

            var stepTemplatesByName = ReadTemplates(StepTemplates, definition);
            definition.AllSteps = ResolveStepTemplates(definition.AllSteps, stepTemplatesByName, definition.Name);

            var formTemplatesByName = ReadTemplates(FormTemplates, definition);
            definition.Forms = ResolveFormTemplates(definition.Forms, formTemplatesByName,
                definition.Name);

            definition.Emails = Read<NamedEmail>(definition.SourceFolder);
            definition.EmailBlocks = Read<EmailContentBlock>(definition.SourceFolder);
            var emailTemplatesByName = ReadTemplates(EmailTemplates, definition);
            definition.Emails = ResolveEmailTemplates(definition.Emails, emailTemplatesByName, definition.Name);

            var declaredStepNames = definition.AllSteps.Select(s => s.Name).ToHashSet();
            definition.ValueSets = Read<ValueSet>(definition.SourceFolder);
            definition.Migrations = Read<ConfiguredMigration>(definition.SourceFolder);

            foreach (var migration in definition.Migrations)
                migration.Scope = definition.Name;

            foreach (var set in definition.ValueSets)
            {
                if (ValueSets.Contains(set.Name))
                    throw new Exception(
                        $"Definition '{definition.Name}' declares value set '{set.Name}', which already exists in Common.");
                PreProcess(set);
            }

            foreach (var entry in Read<Condition>(definition.SourceFolder))
            {
                if (entry.Name != null && NamedConditions.Contains(entry.Name))
                    throw new Exception(
                        $"Definition '{definition.Name}' declares condition '{entry.Name}', which already exists in Common.");
                NamedConditions.Add(entry);
            }

            definition.Roles = GlobalRoles.Select(r => r.Clone()).ToList();
            foreach (var role in Read<Role>(definition.SourceFolder))
            {
                var target = definition.Roles.GetOrDefault(role.Name);
                if (target != null)
                {
                    ApplyInheritance(target, role);
                    target.DeclaredKeys = [.. target.DeclaredKeys, .. role.DeclaredKeys];
                }
                else
                    definition.Roles.Add(role);
            }

            if (definition.InheritsFrom != null)
                ApplyInheritance(definition, WorkflowDefinitions[definition.InheritsFrom]);

            definition.Steps = definition.StepNames.Select(n => definition.AllSteps.Get(n)).ToList();
            WorkflowDefinitions[definition.Name] = definition;

            foreach (var val in definition.Events)
                val.Name = val.Name;

            foreach (var action in definition.GlobalActions.Except(definition.Parent?.GlobalActions ?? []))
            {
                action.WorkflowDefinition = definition.Name;
                foreach (var role in action.Roles)
                    definition.Roles.Get(role).Actions.Add(action);
            }

            // Inherited parents must resolve child references against this definition's steps.
            foreach (var step in definition.AllSteps)
                step.Children = step.ChildNames.Select(s => definition.AllSteps.Get(s)).ToArray();

            foreach (var step in definition.AllSteps.Where(s => declaredStepNames.Contains(s.Name)))
            {
                foreach (var action in step.Actions)
                {
                    action.WorkflowDefinition = definition.Name;
                    action.Steps = [step.Name];
                    foreach (var role in action.Roles)
                    {
                        var roleObject = definition.Roles.GetOrDefault(role);
                        if (roleObject == null)
                            throw new Exception($"Role {role} is used in action {action.Name} but does not exist");
                        roleObject.Actions.Add(action);
                    }
                }

                foreach (var prop in step.Properties)
                {
                    // The definition's own files are merged first and win every lookup, so a step
                    // redeclaring one only adds an unreachable copy.
                    if (definition.Properties.Contains(prop.Name))
                    {
                        Log.Warning("Step {Step} of {Definition} redeclares property {Property}, ignoring it",
                            step.Name, definition.Name, prop.Name);
                        continue;
                    }

                    definition.Properties.Add(prop);
                }
            }
        }

        GlobalRoles.ForEach(r => PreProcess(r));

        ValueSets.ForEach(PreProcess);

        WorkflowDefinitions.Values.ForEach(PreProcess);
        // All definitions must be prepared before checking inputs of referenced computed properties.
        WorkflowDefinitions.Values.ForEach(ValidateStopWhen);
        WorkflowDefinitions.Values.ForEach(ValidateComputedReads);
        WorkflowDefinitions.Values.ForEach(ValidateImports);

        ValidateUserSources();
    }

    private IEnumerable<string> GetWorkflowDefinitionFolders(string? root = null)
    {
        foreach (var folder in _contentProvider.GetFolders(root))
        {
            if (Path.GetFileName(folder) == "Common")
                continue;

            if (_contentProvider.GetFiles(folder)
                .Any(file => string.Equals(Path.GetFileName(file), "Entity.yaml", StringComparison.OrdinalIgnoreCase)))
            {
                yield return folder;
                continue;
            }

            foreach (var child in GetWorkflowDefinitionFolders(folder))
                yield return child;
        }
    }

    private void PreProcess(Role role, WorkflowDefinition? owner = null)
    {
        if (role.GenericEmail != null && !new EmailAddressAttribute().IsValid(role.GenericEmail))
            throw new Exception(
                $"Role '{role.Name}' has invalid generic email '{role.GenericEmail}'. Generic email should be a valid email address.");

        Role ResolveInherited(string name) => owner?.Roles.GetOrDefault(name) ?? GlobalRoles.GetOrDefault(name)
            ?? throw new Exception($"Role '{name}' referenced in inheritFrom of role '{role.Name}' does not exist");

        role.Actions = role.Actions
            .Union(role.InheritFrom.Select(ResolveInherited).SelectMany(r => r.Actions)).ToList();
        foreach (var act in role.Actions)
        {
            if (act.Type is RoleAction.AccessGlobalAdminTools or RoleAction.ImpersonateUsers &&
                act is { Condition: not null } or { WorkflowDefinition: not null } or
                    { Form: not null } or { Forms.Length: > 0 } or { Steps.Length: > 0 } or
                    { Roles.Length: > 0 } or { Collections.Length: > 0 } or { PropertyDefinition: not null } or
                    { Property: not null } or { UserProperty: not null } or { Limit: not null })
                throw new InvalidOperationException(
                    $"{role.Name}: {act.Type} is an unconditional global grant and cannot have conditions or scope");

            PreProcess(act.Condition, owner);
            PreProcess(act.OnAction, owner);

            if (act.Form is not (null or Action.All) && act.WorkflowDefinition != null &&
                !WorkflowDefinitions[act.WorkflowDefinition].Forms.Contains(act.Form))
                throw new Exception($"{role.Name}: form {act.Form} not found for entity {act.WorkflowDefinition}");
        }
    }

    private void PreProcess(ValueSet set)
    {
        foreach (var entry in set.Values)
            PreProcess(entry);

        ValidateSorting(set);
    }

    private static readonly Dictionary<ChoiceSortField, Func<Choice, object?>> ChoiceFieldSelectors = new()
    {
        [ChoiceSortField.Name] = c => c.Name,
        [ChoiceSortField.Text] = c => c.Text,
        [ChoiceSortField.Value] = c => c.Value,
        [ChoiceSortField.Description] = c => c.Description
    };

    private static void ValidateSorting(ValueSet set)
    {
        if (set.Sorting == null)
            return;

        var selector = ChoiceFieldSelectors[set.Sorting.Field];
        var missing = set.Values.Where(v => selector(v) == null).Select(v => v.Name).ToList();
        if (missing.Count > 0)
            throw new Exception(
                $"ValueSet '{set.Name}': cannot sort on field '{set.Sorting.Field}' because it is not present on all values. " +
                $"Missing for: {string.Join(", ", missing)}");
    }

    private void PreProcess(Form form, WorkflowDefinition workflowDefinition)
    {
        form.WorkflowDefinition = workflowDefinition;

        if (form.SubmittedWhenEvents is { Length: 0 })
            throw new Exception($"Form {form.Name} has an empty submittedWhenEvents list");

        if (!form.Pages.Any() && form.TargetFormName == null)
            form.Pages.Add(new Page
            {
                PageElements = workflowDefinition.Properties.Where(v => !v.IsComputed)
                    .Select(v => new PageElement { Question = v.Name })
                    .ToArray()
            });

        foreach (var ent in form.Pages)
        {
            if (ent.FieldNames is { Length: > 0 })
            {
                var fromFields = ent.FieldNames.Select(name => new PageElement { Question = name }).ToArray();
                ent.PageElements = ent.PageElements.Length == 0
                    ? fromFields
                    : [.. fromFields, .. ent.PageElements];
                ent.FieldNames = [];
            }

            foreach (var element in ent.PageElements)
            {
                ValidatePageElement(element, form.Name);

                if (element.Callout?.Condition != null)
                    PreProcess(element.Callout.Condition, workflowDefinition);

                if (element.Question == null)
                    continue;

                element.QuestionDefinition = workflowDefinition.Properties.GetOrDefault(element.Question!)
                                             ?? throw new Exception(
                                                 $"Form {form.Name} references unknown property {element.Question}");
                EnsureStoredProperty(workflowDefinition, element.Question, $"Form '{form.Name}' question");
            }

            PreProcess(ent.Condition, workflowDefinition);
        }

        workflowDefinition.Events.Add(new() { Name = form.Name });
        EnsureEffectEventsExist(form.OnSubmit, workflowDefinition);
        EnsureEffectEventsExist(form.OnSave, workflowDefinition);

        if (form is { PropertyName: not null, TargetFormName: not null })
            form.TargetForm = WorkflowDefinitions[workflowDefinition.Properties.Get(form.PropertyName).UnderlyingType]
                .Forms.Get(form.TargetFormName);

        PreProcess(form.OnSubmit, workflowDefinition);
        PreProcess(form.OnSave, workflowDefinition);
    }

    private static void ValidatePageElement(PageElement element, string formName)
    {
        var setKinds = new List<string>();
        if (element.Question != null) setKinds.Add("question");
        if (element.Callout != null) setKinds.Add("callout");
        if (element.Text != null) setKinds.Add("text");

        if (setKinds.Count == 0)
            throw new Exception(
                $"Form {formName} has a page element that is missing a type: set one of 'question', 'callout' or 'text'.");

        if (setKinds.Count > 1)
            throw new Exception(
                $"Form {formName} has a page element that mixes types ({string.Join(", ", setKinds)}). " +
                "A page element must be exactly one of 'question', 'callout' or 'text'.");
    }

    private void PreProcess(Effect[] effects, WorkflowDefinition? workflowDefinition = null)
    {
        foreach (var effect in effects)
        {
            if (effect == null)
                throw new Exception("Empty effect found");
            PreProcess(effect.Condition, workflowDefinition);
        }
    }

    private void PreProcess(InfoCard card, WorkflowDefinition workflowDefinition)
    {
        if (!card.Enabled)
            return;
        if (card.Type == null || (card.Type != InfoCardType.Messages && card.Title == null))
            throw new Exception($"Info card '{card.Name}' in '{workflowDefinition.Name}' requires type and title.");

        switch (card.Type)
        {
            case InfoCardType.User:
                if (string.IsNullOrWhiteSpace(card.User))
                    throw new Exception($"Info card '{card.Name}' in '{workflowDefinition.Name}' requires a user.");
                foreach (var field in card.Fields)
                    PreProcess(field, workflowDefinition);
                break;
            case InfoCardType.RelatedUsers:
                foreach (var user in card.Groups.SelectMany(group => group.Users))
                    PreProcess(user, workflowDefinition);
                break;
            case InfoCardType.Text:
                if (card.Content == null ||
                    (string.IsNullOrWhiteSpace(card.Content.En) && string.IsNullOrWhiteSpace(card.Content.Nl)))
                    throw new Exception(
                        $"Info card '{card.Name}' in '{workflowDefinition.Name}' has type 'Text' but no content.");
                break;
            case InfoCardType.Links:
                if (card.Items.Length == 0)
                    throw new Exception(
                        $"Info card '{card.Name}' in '{workflowDefinition.Name}' has type 'Links' but contains no items.");
                break;
            case InfoCardType.Progress:
                break;
        }
    }

    private void PreProcess(WorkflowDefinition workflowDefinition)
    {
        if (workflowDefinition.Messages?.MaxReplyDepth is < 0)
            throw new Exception(
                $"Definition '{workflowDefinition.Name}' contains an invalid messages.maxReplyDepth. Use a nonnegative integer.");

        ValidateReservedPropertyNames(workflowDefinition);
        PreProcess(workflowDefinition.StopWhen, workflowDefinition);
        foreach (var action in workflowDefinition.AllActions.Where(a => a.Type == RoleAction.Preview))
        {
            if (!workflowDefinition.GlobalActions.Contains(action) || action.Steps.Length != 0)
                throw new Exception("Preview actions must be global and cannot restrict steps.");
            foreach (var form in action.AllForms.Where(form => form != Action.All))
                if (!workflowDefinition.Forms.Contains(form))
                    throw new Exception($"Preview form '{form}' does not exist in '{workflowDefinition.Name}'.");
        }

        foreach (var role in workflowDefinition.Roles)
            PreProcess(role, workflowDefinition);

        for (var i = 0; i < workflowDefinition.Properties.Count; i++)
        {
            var ent = workflowDefinition.Properties[i];
            ent.ParentType = workflowDefinition;
            workflowDefinition.Properties[i] = PreProcess(ent);
        }

        foreach (var form in workflowDefinition.Forms)
            PreProcess(form, workflowDefinition);
        foreach (var screen in workflowDefinition.Screens)
            PreProcess(screen, workflowDefinition);
        foreach (var step in workflowDefinition.Steps)
            PreProcess(step, workflowDefinition);
        foreach (var field in workflowDefinition.Fields)
            PreProcess(field, workflowDefinition);
        foreach (var card in workflowDefinition.InfoCards)
            PreProcess(card, workflowDefinition);
        foreach (var email in workflowDefinition.Emails)
            PreProcess(email, workflowDefinition);
        if (workflowDefinition.InfoCards.Count(card => card.Enabled && card.Type == InfoCardType.User) > 1)
            throw new Exception($"Definition '{workflowDefinition.Name}' has more than one enabled User info card.");
        foreach (var form in workflowDefinition.Forms)
            ValidateSubmittedWhenEvents(form, workflowDefinition);

        BindRelatedCountExpressions(workflowDefinition);
        PreparePropertyDependencies(workflowDefinition);

        ExpandResetParentSteps(workflowDefinition);
        ValidateReservedEventNames(workflowDefinition);
        ValidateComputedWrites(workflowDefinition);

        workflowDefinition.ModelParser = this;
    }

    private static void ValidateStopWhen(WorkflowDefinition definition)
    {
        if (definition.StopWhen == null)
            return;

        var lookups = definition.StopWhen.Properties.ToArray();
        if (lookups.Any(lookup => lookup is PropertyLookup { Property: ContextKeys.WorkflowStopped }))
            throw new Exception(
                $"Definition '{definition.Name}': stopWhen cannot refer to {ContextKeys.WorkflowStopped}.");
        if (lookups.Any(lookup => lookup is ComplexLookup))
            throw new Exception($"Definition '{definition.Name}': stopWhen can only read values on this instance.");

        try
        {
            definition.ValidateReadLookups(lookups, allowReference: false, allowAssessment: false);
        }
        catch (Exception exception)
        {
            throw new Exception($"Definition '{definition.Name}': stopWhen can only read values on this instance.",
                exception);
        }
    }

    private static void ValidateReservedPropertyNames(WorkflowDefinition definition)
    {
        var reservedName = ContextKeys.Reserved.FirstOrDefault(name => definition.Properties.Contains(name));
        if (reservedName != null)
            throw new Exception(
                $"Definition '{definition.Name}': property name '{reservedName}' is reserved.");
    }

    private static void ValidateReservedEventNames(WorkflowDefinition definition)
    {
        var effects = definition.AllActions.SelectMany(action => action.OnAction)
            .Concat(definition.Forms.SelectMany(form => form.OnSubmit.Concat(form.OnSave)));
        var eventNames = definition.Events.Select(ev => ev.Name)
            .Concat(definition.AllSteps.SelectMany(step => step.Events).Select(ev => ev.Name))
            .Concat(definition.Forms.Select(form => form.Name))
            .Concat(effects.SelectMany(effect => new[] { effect.Event, effect.UndoEvent }));

        foreach (var reservedName in ReservedEventNames)
        {
            if (eventNames.Contains(reservedName))
                throw new Exception(
                    $"Event name '{reservedName}' is reserved in workflow '{definition.Name}'.");
        }
    }

    private static void EnsureEffectEventsExist(IEnumerable<Effect> effects, WorkflowDefinition workflowDefinition)
    {
        foreach (var eventId in effects
                     .SelectMany(effect => new[] { effect?.Event, effect?.UndoEvent })
                     .Where(eventId => !string.IsNullOrWhiteSpace(eventId))
                     .Cast<string>())
        {
            if (workflowDefinition.Events.All(e => e.Name != eventId))
                workflowDefinition.Events.Add(new EventDefinition { Name = eventId });
        }
    }

    private static void ValidateSubmittedWhenEvents(Form form, WorkflowDefinition workflowDefinition)
    {
        if (form.SubmittedWhenEvents == null)
            return;

        var unknownEvents = form.SubmittedWhenEvents
            .Where(string.IsNullOrWhiteSpace)
            .Concat(form.SubmittedWhenEvents.Where(eventId => workflowDefinition.Events.All(e => e.Name != eventId)))
            .Distinct()
            .ToArray();

        if (unknownEvents.Any())
            throw new Exception(
                $"Form {form.Name} references unknown submittedWhenEvents event {unknownEvents.ToSeparatedString()}");
    }

    private void PreProcess(Step step, WorkflowDefinition workflowDefinition)
    {
        PreProcess(step.Condition, workflowDefinition);
        PreProcess(step.Ends, workflowDefinition);

        if (step.Progress.Count(progress => progress.EffectiveCondition == null) > 1)
            throw new Exception($"Step {step.Name} has more than one fallback progress entry");

        var fallbackIndex = step.Progress.FindIndex(progress => progress.EffectiveCondition == null);
        if (fallbackIndex >= 0 && fallbackIndex != step.Progress.Count - 1)
            throw new Exception($"Fallback progress entry in step {step.Name} must be last");

        foreach (var progress in step.Progress)
            PreProcess(progress.EffectiveCondition, workflowDefinition);

        if (step.IsAlongside)
        {
            if (step.Mode == StepMode.Optional && step.Before != null)
                throw new Exception($"Step {step.Name}: optional and before cannot both be set");
            if (step.Before != null && !workflowDefinition.AllSteps.Contains(step.Before))
                throw new Exception($"Step {step.Name}: before '{step.Before}' does not exist");
            if (workflowDefinition.WalkSteps.All(s => s.Name != step.Name))
                throw new Exception(step.ParentStep != null
                    ? $"Step {step.Name}: alongside is only valid on a listed step, not on a child of '{step.ParentStep.Name}'"
                    : $"Step {step.Name}: alongside is only valid on a listed step");
        }

        foreach (var ev in step.Events)
        {
            var existing = workflowDefinition.Events.Find(e => e.Name == ev.Name);
            if (existing != null)
            {
                if (existing.Suppresses != null && ev.Suppresses != null)
                    throw new InvalidOperationException(
                        $"Event '{ev.Name}' in workflow '{workflowDefinition.Name}' already has a suppresses value defined.");
                if (ev.Suppresses != null)
                    existing.Suppresses = ev.Suppresses;
                if (ev.ResetParentStep)
                    existing.ResetParentStep = true;
                existing.Label ??= ev.Label;
            }
            else
            {
                workflowDefinition.Events.Add(ev);
            }
        }

        foreach (var ev in step.Actions.SelectMany(a => a.OnAction.Select(t => t.Event)).Where(t => t != null))
            if (workflowDefinition.Events.All(e => e.Name != ev!))
                workflowDefinition.Events.Add(new EventDefinition { Name = ev! });

        foreach (var child in step.Children)
        {
            child.ParentStep = step;
            PreProcess(child, workflowDefinition);
        }
    }

    private void PreProcess(Field field, WorkflowDefinition workflowDefinition)
    {
        if (field.Property != null)
            field.PropertyDefinition = ResolvePropertyDefinition(workflowDefinition, field.Property);
    }

    private void PreProcess(RelatedUser relatedUser, WorkflowDefinition workflowDefinition)
    {
        relatedUser.PropertyDefinition = ResolvePropertyDefinition(workflowDefinition, relatedUser.Property);
    }

    private static PropertyDefinition? ResolvePropertyDefinition(WorkflowDefinition workflowDefinition,
        string propertyPath)
    {
        var type = workflowDefinition;
        var parts = propertyPath.Split('.');
        PropertyDefinition? property = null;

        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            property = type.Properties.GetOrDefault(part);
            if (property == null)
                return null;

            if (i < parts.Length - 1)
            {
                if (property is not WorkflowPropertyDefinition { WorkflowDefinition: not null } workflowProperty)
                    return null;

                type = workflowProperty.WorkflowDefinition;
            }
        }

        return property;
    }

    private void PreProcess(Screen screen, WorkflowDefinition workflowDefinition)
    {
        PreProcess(screen.Condition, workflowDefinition);

        foreach (var group in screen.Grouping?.Groups ?? [])
            PreProcess(group.Condition, workflowDefinition);

        var actionNames = new HashSet<string>();
        foreach (var bulkAction in screen.BulkActions)
        {
            var actions = workflowDefinition.AllActions.Where(a => a.Name == bulkAction.Action).ToArray();
            string? error = null;
            if (string.IsNullOrWhiteSpace(bulkAction.Action))
                error = "action is required.";
            else if (!actionNames.Add(bulkAction.Action))
                error = "action is configured more than once.";
            else if (bulkAction.Label == null)
                error = "label is required.";
            else if (string.IsNullOrWhiteSpace(bulkAction.Icon?.Type))
                error = "icon.type is required.";
            else if (actions.Length == 0)
                error = "action does not exist.";
            else if (actions.Any(a => a.Type != RoleAction.Execute))
                error = "only Execute actions are supported.";
            else if (actions.Any(a => a.OnAction.Any(e => e.SendMail?.SendAutomatically == false ||
                                                          e.SendAccessMail?.SendAutomatically == false)))
                error =
                    "sendMail and sendAccessMail must use sendAutomatically: true; composing mail is not supported.";

            if (error != null)
                throw new Exception($"Invalid bulk action '{bulkAction.Action}' on screen '{screen.Name}' in " +
                                    $"'{workflowDefinition.Name}': {error}");
        }

        screen.Columns = screen.Columns.OrderBy(column => column.Order ?? 0).ToArray();

        var duplicateColumn = screen.Columns.Where(column => column.Name != null)
            .GroupBy(column => column.Name)
            .FirstOrDefault(group => group.Count() > 1);

        if (duplicateColumn != null)
            throw new Exception(
                $"Screen '{screen.Name}' in '{workflowDefinition.Name}' " +
                $"has duplicate column name '{duplicateColumn.Key}'.");

        if (screen.BulkEdit != null)
        {
            var unknownProps = screen.BulkEdit.EditableProperties
                .Where(p => workflowDefinition.Properties.GetOrDefault(p) == null)
                .ToArray();
            if (unknownProps.Length > 0)
                throw new Exception(
                    $"Screen '{screen.Name}' in '{workflowDefinition.Name}' has bulkEditProperties that do not exist: " +
                    $"{unknownProps.ToSeparatedString()}");
        }

        var groupNames = (screen.Grouping?.Groups ?? []).Select(group => group.Name).ToHashSet();

        foreach (var col in screen.Columns)
        {
            var unknownGroups = (col.Groups ?? []).Where(group => !groupNames.Contains(group)).ToArray();
            if (unknownGroups.Length > 0)
                throw new Exception(
                    $"Screen '{screen.Name}' in '{workflowDefinition.Name}' column " +
                    $"'{col.Name ?? col.Property ?? col.Type.ToString()}' references unknown group(s): " +
                    $"{unknownGroups.ToSeparatedString()}.");

            if (col.Property != null)
            {
                col.PropertyDefinition = workflowDefinition.Properties.GetOrDefault(col.Property.Split('.')[0]);
                if (col.Property.EndsWith("Event"))
                    col.Event = workflowDefinition.Events.FirstOrDefault(e => e.Name == col.Property[..^5]);
            }
        }

        if (screen.Grouping != null)
            ValidateScreenGrouping(screen, workflowDefinition);
    }

    /// <summary>
    /// Validates that all steps in the screen are part of the workflow definition, and all steps are included in the screen
    /// </summary>
    private static void ValidateScreenGrouping(Screen screen, WorkflowDefinition workflowDefinition)
    {
        var context = $"Screen '{screen.Name}' in '{workflowDefinition.Name}'";

        var parentByChild = new Dictionary<string, string>();
        var reachableSteps = new HashSet<string>();

        void Visit(Step step, Step? parent)
        {
            reachableSteps.Add(step.Name);
            if (parent != null)
                parentByChild[step.Name] = parent.Name;
            foreach (var child in step.Children)
                Visit(child, step);
        }

        foreach (var step in workflowDefinition.Steps)
            Visit(step, null);

        var mappedSteps = screen.Grouping!.Groups
            .SelectMany(group => group.Steps)
            .OfType<string>()
            .ToHashSet();

        var unknownSteps = mappedSteps.Where(step => !reachableSteps.Contains(step)).ToArray();
        if (unknownSteps.Length > 0)
            throw new Exception($"{context} maps unknown step(s): {unknownSteps.ToSeparatedString()}.");

        // Mirrors ScreenDataService.BuildGroups, which walks up through parent steps when an instance's
        // current step isn't directly mapped to a group.
        bool IsMapped(string? stepName)
        {
            for (var current = stepName; current != null; current = parentByChild.GetValueOrDefault(current))
                if (mappedSteps.Contains(current))
                    return true;
            return false;
        }

        var unmappedSteps = workflowDefinition.WalkSteps.Select(step => step.Name)
            .Where(name => !IsMapped(name))
            .ToArray();
        if (unmappedSteps.Length > 0)
            throw new Exception(
                $"{context} does not map step(s) to any group: {unmappedSteps.ToSeparatedString()}. " +
                "Instances currently on these steps would be silently excluded from the screen.");
    }

    private void PreProcess(NamedEmail email, WorkflowDefinition workflowDefinition)
    {
        if (email.ContentBlocks.Length == 0) return;
        if (email.Body != null)
            throw new Exception(
                $"Email '{email.Name}' in '{workflowDefinition.Name}' has both body and content blocks");

        var removed = email.ContentBlocks.FirstOrDefault(b => b.Remove == true);
        if (removed != null)
            throw new Exception(
                $"Email '{email.Name}' in '{workflowDefinition.Name}' removes block '{removed.Name}' but does not inherit it");

        var positioned = email.ContentBlocks.FirstOrDefault(b => b.After != null);
        if (positioned != null)
            throw new Exception(
                $"Email '{email.Name}' in '{workflowDefinition.Name}' places block '{positioned.Name}' " +
                $"after '{positioned.After}' but does not inherit it");

        var contents = email.ContentBlocks
            .Select(b => b.Content ?? ResolveNamedBlock(b.Name, email, workflowDefinition)).ToList();
        email.Body = new BilingualString(
            string.Join("\n\n", contents.Select(c => c.En)),
            string.Join("\n\n", contents.Select(c => c.Nl)));
    }

    private BilingualString ResolveNamedBlock(string name, NamedEmail email, WorkflowDefinition definition)
    {
        var block = GetInheritanceChain(definition).AsEnumerable().Reverse()
                        .SelectMany(d => d.EmailBlocks).FirstOrDefault(b => b.Name == name)
                    ?? NamedEmailBlocks.FirstOrDefault(b => b.Name == name)
                    ?? throw new Exception(
                        $"Email block '{name}' used in '{email.Name}' of '{definition.Name}' not found");
        return block.Content ?? throw new Exception(
            $"Email block '{name}' used in '{email.Name}' of '{definition.Name}' has no content");
    }

    private PropertyDefinition PreProcess(PropertyDefinition propertyDefinition)
    {
        propertyDefinition = CoerceInlineChoice(propertyDefinition);

        if (propertyDefinition is ChoicePropertyDefinition choice)
        {
            foreach (var entry in choice.Values ?? [])
                PreProcess(entry);

            if (string.Equals(choice.UnderlyingType, "OrgFunction", StringComparison.OrdinalIgnoreCase))
            {
                choice.Values = GlobalRoles
                    .Where(role => role.Assignable)
                    .OrderBy(role => role.Order)
                    .ThenBy(role => role.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(role => new Choice { Name = role.Name, Text = role.DisplayTitle })
                    .ToList();
            }
            else if (choice.ParentType.ValueSets.TryGetValue(choice.UnderlyingType, out var set) ||
                     ValueSets.TryGetValue(choice.UnderlyingType, out set))
            {
                choice.Values = set.Values;
                choice.Sorting = set.Sorting;
                foreach (var entry in choice.Values)
                    PreProcess(entry);
            }

            if (choice.Values == null)
                throw new Exception($"Invalid data type {choice.Type} for property {choice.Name}");
            if (choice.Rubric != null)
                PreProcess(choice.Rubric, choice);
        }

        if (propertyDefinition is WorkflowPropertyDefinition workflow)
            workflow.WorkflowDefinition = WorkflowDefinitions.GetValueOrDefault(workflow.UnderlyingType)
                                          ?? throw new Exception(
                                              $"Invalid data type {workflow.Type} for property {workflow.Name}");

        PreProcess(propertyDefinition.Condition, propertyDefinition.ParentType);
        PreProcess(propertyDefinition.Validation, propertyDefinition.ParentType);
        PreProcess(propertyDefinition.OnSave, propertyDefinition.ParentType);

        if (propertyDefinition.LinkedTo != null &&
            propertyDefinition.ParentType.Properties.GetOrDefault(propertyDefinition.LinkedTo) == null)
            throw new Exception(
                $"Property '{propertyDefinition.Name}' in '{propertyDefinition.ParentType.Name}' has linkedTo '{propertyDefinition.LinkedTo}', but that property does not exist.");

        if (propertyDefinition.IsComputed && propertyDefinition.Default != null)
            throw new Exception($"Computed property '{propertyDefinition.Name}' cannot define a default");

        if (string.IsNullOrWhiteSpace(propertyDefinition.Default))
        {
            propertyDefinition.Default = null;
        }
        else
        {
            try
            {
                _ = propertyDefinition.DefaultExpression;
            }
            catch (Exception exception)
            {
                throw new Exception(
                    $"Invalid default for property {propertyDefinition.Name}: {exception.Message}", exception);
            }

            if (propertyDefinition.IsArray || propertyDefinition.DataType is DataType.Object or DataType.Currency
                    or DataType.File)
                throw new Exception(
                    $"Defaults are not supported for property {propertyDefinition.Name} of type {propertyDefinition.Type}");
        }

        if (propertyDefinition is FilePropertyDefinition file)
        {
            NormalizeAllowedFileTypes(file);
            ValidateAllowedFileSize(file);
        }

        if (propertyDefinition is StringPropertyDefinition text &&
            text.Control == null &&
            LayoutRequestsMultiline(propertyDefinition.Layout))
            text.Control = StringControl.TextArea;

        return propertyDefinition;
    }

    private static bool LayoutRequestsMultiline(Dictionary<string, object>? layout)
    {
        if (layout == null || !layout.TryGetValue("multiline", out var flag))
            return false;

        return flag switch
        {
            bool enabled => enabled,
            string text when bool.TryParse(text, out var enabled) => enabled,
            _ => false
        };
    }

    private static PropertyDefinition CoerceInlineChoice(PropertyDefinition propertyDefinition)
    {
        if (propertyDefinition.Values is not { Count: > 0 } || propertyDefinition is ChoicePropertyDefinition)
            return propertyDefinition;

        if (propertyDefinition is not StringPropertyDefinition)
            throw new Exception(
                $"Property '{propertyDefinition.Name}' defines inline values but type is {propertyDefinition.Type}");

        var choice = new ChoicePropertyDefinition();
        CopyPropertyDefinition(propertyDefinition, choice);
        choice.Values = propertyDefinition.Values;
        if (propertyDefinition.Layout?.TryGetValue("type", out var layoutType) == true &&
            Enum.TryParse<ChoiceControl>(layoutType?.ToString(), true, out var control))
            choice.Control = control;

        return choice;
    }

    private static void CopyPropertyDefinition(PropertyDefinition from, PropertyDefinition to)
    {
        to.Name = from.Name;
        to.Text = from.Text;
        to.Visibility = from.Visibility;
        to.ShortText = from.ShortText;
        to.Type = from.Type;
        to.Default = from.Default;
        to.Expression = from.Expression;
        to.Description = from.Description;
        to.ParentType = from.ParentType;
        to.Condition = from.Condition;
        to.Validation = from.Validation;
        to.OnSave = from.OnSave;
        to.HideInResults = from.HideInResults;
        to.Results = from.Results;
        to.Sources = from.Sources;
        to.LinkedTo = from.LinkedTo;
        to.Layout = from.Layout;
        to.Messages = from.Messages;
        to.Values = from.Values;
    }

    private void PreProcess(Condition? condition, WorkflowDefinition? workflowDefinition = null)
    {
        if (condition == null) return;
        if (condition.Name is not null)
        {
            var named = NamedConditions.FirstOrDefault(c => c.Name == condition.Name);
            if (named == null)
                throw new Exception($"Condition {condition.Name} not found");
            if (!ReferenceEquals(condition, named))
            {
                condition.NamedCondition = named;
                PreProcess(named, workflowDefinition);
                return;
            }
        }

        if (condition.Exists != null)
        {
            if (workflowDefinition == null)
                throw new Exception("exists conditions require a workflow definition context");
            ValidateExistsProperty(workflowDefinition, condition.Exists);
            var relatedDefinition = condition.Exists.ReferenceProperty!.WorkflowDefinition!;
            PreProcess(condition.Exists.Where, relatedDefinition);
        }

        condition.Composite?.ForEach(child => PreProcess(child, workflowDefinition));
    }

    private static void ValidateExistsProperty(WorkflowDefinition workflowDefinition, ExistsCondition exists)
    {
        if (workflowDefinition.Properties.GetOrDefault(exists.Property) is not ReferencePropertyDefinition reference)
            throw new Exception(
                $"exists condition property '{exists.Property}' must be a reference property in workflow '{workflowDefinition.Name}'");
        exists.ReferenceProperty = reference;
    }

    private void PreProcess(Choice choice, WorkflowDefinition? workflowDefinition = null)
    {
        PreProcess(choice.Condition, workflowDefinition);
    }

    private void PreProcess(List<RubricEntry> rubric, ChoicePropertyDefinition propertyDefinition)
    {
        if (propertyDefinition.Values == null)
            throw new Exception(
                $"Property '{propertyDefinition.Name}' has rubric entries defined but no values. Rubrics can only be used on properties with predefined values.");

        var control = propertyDefinition.Control;

        if (control == ChoiceControl.Rubric && rubric == null)
            throw new Exception(
                $"Property '{propertyDefinition.Name}' has control 'Rubric' but no rubric entries defined.");

        if (propertyDefinition.Rubric != null && control != ChoiceControl.Rubric)
            throw new Exception(
                $"Property '{propertyDefinition.Name}' has rubric entries but control is '{control?.ToString() ?? "not set"}'. Set control to 'Rubric'.");

        var validNames = propertyDefinition.Values.Select(v => v.Name).ToHashSet();
        var unknownGrades = rubric
            .SelectMany(e => e.Grades
                .Where(g => !validNames.Contains(g))
                .Select(g => $"'{g}' in entry '{e.Name}'"))
            .ToList();

        if (unknownGrades.Count > 0)
            throw new Exception(
                $"Property '{propertyDefinition.Name}' has rubric grades not found in type '{propertyDefinition.UnderlyingType}': " +
                $"{string.Join(", ", unknownGrades)}. Valid options are: {string.Join(", ", validNames)}");

        var duplicateGrades = rubric
            .SelectMany(e => e.Grades.Select(g => (Grade: g, Entry: e.Name)))
            .GroupBy(g => g.Grade)
            .Where(g => g.Count() > 1)
            .Select(g => $"'{g.Key}' in entries {string.Join(", ", g.Select(x => $"'{x.Entry}'"))}")
            .ToList();

        if (duplicateGrades.Count > 0)
            throw new Exception(
                $"Property '{propertyDefinition.Name}' has rubric grades assigned to multiple entries: " +
                $"{string.Join(", ", duplicateGrades)}");
    }

    private static void ValidateServices(List<Service> services)
    {
        foreach (var service in services)
        foreach (var operation in service.Operations)
        foreach (var output in operation.Outputs)
        {
            if (output.Path != null && output.Template != null)
                throw new Exception(
                    $"ServiceOutput '{output.Name}' in '{service.Name}.{operation.Name}' has both 'path' and 'template' set — use one or the other.");
            if (output.Path == null && output.Template == null)
                throw new Exception(
                    $"ServiceOutput '{output.Name}' in '{service.Name}.{operation.Name}' requires either 'path' or 'template'.");
        }
    }

    private T Parse<T>(string file)
    {
        var content = _contentProvider.GetFile(file);
        try
        {
            Log.Debug("Parsing {File} for {Type}", file, typeof(T).Name);
            var obj = _deserializer.Deserialize<T>(content);
            if (obj is IDeclaredKeys tracked)
                tracked.DeclaredKeys = ReadMappingKeys(content);
            if (obj is Screen { BulkEdit: not null } screen)
                screen.BulkEdit.DeclaredKeys = ReadMappingKeys(content, "bulkEdit");
            if (obj is ITemplate template)
                template.RootFile = content;
            return obj;
        }
        catch (YamlException ex)
        {
            throw new Exception($"Failed to parse {file}:{ex.Start.Line}:{ex.Start.Column}. {ex.Message}");
        }
    }

    // Deserialization loses the distinction between omitted keys and explicit default values.
    private static HashSet<string> ReadMappingKeys(string content, string? mappingName = null)
    {
        var parser = new Parser(new StringReader(content));
        parser.Consume<StreamStart>();
        if (!parser.TryConsume<DocumentStart>(out _) || !parser.TryConsume<MappingStart>(out _))
            return [];

        if (mappingName == null)
            return ReadMappingKeys(parser);


        while (parser.TryConsume<Scalar>(out var key))
        {
            if (key.Value == mappingName)
            {
                parser.Consume<MappingStart>();
                return ReadMappingKeys(parser);
            }

            parser.SkipThisAndNestedEvents();
        }

        return [];
    }

    private static HashSet<string> ReadMappingKeys(IParser parser)
    {
        var keys = new HashSet<string>();

        while (parser.TryConsume<Scalar>(out var key))
        {
            keys.Add(key.Value);
            parser.SkipThisAndNestedEvents();
        }

        return keys;
    }

    private List<T> Read<T>(string? root = null, string? folder = null)
    {
        Log.Debug("Reading {Type} from {Root}", typeof(T).Name, root);
        root ??= "Common";

        var typeName = typeof(T).Name;
        folder ??= typeName switch
        {
            nameof(StepTemplate) => "Templates/Steps",
            nameof(FormTemplate) => "Templates/Forms",
            nameof(EmailTemplate) => "Templates/Emails",
            nameof(EmailContentBlock) => "Templates/EmailBlocks",
            nameof(NamedEmail) => "Emails",
            nameof(ConfiguredMigration) => "Migrations",
            _ when typeName.StartsWith("Variant") => typeName.Replace("Variant", "") + "s",
            _ => typeName + "s"
        };
        var result = new List<T>();
        var nameProperty = typeof(T).GetProperty("Name");
        foreach (var filePath in GetFilesRecursively($"{root}/{folder}"))
        {
            var obj = Parse<T>(filePath);
            if (obj == null)
                throw new Exception($"Invalid file: {filePath}");

            // Set the entity name to the filename when the name is not defined in the file
            if (nameProperty?.PropertyType == typeof(string) && nameProperty.GetValue(obj)?.ToString() == null)
                nameProperty.SetValue(obj, Path.GetFileNameWithoutExtension(filePath));

            result.Add(obj);
        }

        return result;
    }

    private IEnumerable<string> GetFilesRecursively(string path)
    {
        foreach (var file in _contentProvider.GetFiles(path))
            yield return file;

        foreach (var subfolder in _contentProvider.GetFolders(path))
        foreach (var file in GetFilesRecursively(subfolder))
            yield return file;
    }

    private T? TryParse<T>(string file) where T : class
    {
        try
        {
            return Parse<T>(file);
        }
        catch (Exception ex) when (ex is FileNotFoundException or KeyNotFoundException)
        {
            return null;
        }
    }
}