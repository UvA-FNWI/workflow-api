using System.Globalization;
using UvA.Workflow.Events;
using UvA.Workflow.Infrastructure;
using UvA.Workflow.Journaling;
using UvA.Workflow.Submissions;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.WorkflowInstances;

public record WorkflowInstanceHistory(
    InstanceJournalEntry? Journal,
    List<InstanceEventLogEntry> EventLogs)
{
    public WorkflowInstance GetInstanceAt(WorkflowInstance instance, DateTime timestamp, ModelService modelService)
    {
        var snapshot = new WorkflowInstance
        {
            Id = instance.Id, WorkflowDefinition = instance.WorkflowDefinition, ParentId = instance.ParentId,
            CreatedOn = instance.CreatedOn, EvaluatedAt = timestamp,
            Properties = instance.Properties.ToDictionary(pair => pair.Key, pair => pair.Value.DeepClone()),
            Events = []
        };
        foreach (var change in (Journal?.PropertyChanges ?? []).Reverse()
                 .OrderByDescending(change => change.Timestamp).Where(change => change.Timestamp > timestamp))
            snapshot.SetProperty(change.OldValue?.DeepClone(), change.Path.Split('.'));
        snapshot.Events = EventHistory.RebuildEvents(EventLogs, timestamp);
        snapshot.CurrentStep = modelService.FindOpenStep(snapshot)?.Name;
        return snapshot;
    }
}

public class WorkflowInstanceService(
    ModelService modelService,
    IWorkflowInstanceRepository repository,
    IInstanceJournalService journalService,
    IInstanceEventRepository eventRepository,
    IUserService userService,
    IUserRepository userRepository)
{
    /// <summary>
    /// Creates a new workflow instance
    /// </summary>
    public async Task<WorkflowInstance> Create(
        string workflowDefinition,
        User? createdBy,
        CancellationToken ct,
        string? userProperty = null,
        string? parentId = null,
        Dictionary<string, BsonValue>? initialProperties = null)
    {
        if (string.IsNullOrWhiteSpace(workflowDefinition))
            throw new ArgumentException("WorkflowDefinition is required", nameof(workflowDefinition));

        var instance = new WorkflowInstance
        {
            WorkflowDefinition = workflowDefinition,
            ParentId = parentId,
            CreatedOn = DateTime.Now,
            Properties = initialProperties ?? new Dictionary<string, BsonValue>(),
            Events = new Dictionary<string, InstanceEvent>()
        };

        // userProperty (e.g. Student) records who an instance is "for". For self-service
        // creation that's the creator, so default it to them. But a caller can also create
        // on someone else's behalf e.g. the API provisioning a Project for a student, and
        // supplies that user in the initial properties; in that case keep what was sent.
        if (userProperty != null && !instance.Properties.ContainsKey(userProperty))
        {
            if (createdBy == null)
                throw new ArgumentException("CreatedBy is required when UserProperty is set", nameof(createdBy));
            var user = InstanceUser.FromUser(createdBy).ToBsonDocument();
            var property = modelService.WorkflowDefinitions[workflowDefinition].Properties.Get(userProperty);
            property.EnsureWritable();
            instance.Properties[userProperty] = property.IsArray ? new BsonArray { user } : user;
        }

        foreach (var name in instance.Properties.Keys)
            modelService.WorkflowDefinitions[workflowDefinition].Properties.GetOrDefault(name)?.EnsureWritable();

        await ApplyDefaults(instance, ct);

        await repository.Create(instance, ct);
        return instance;
    }

    public async Task<WorkflowInstance> CreateRelated(
        WorkflowInstance parent,
        InstanceService.AllowedAction createAction,
        User createdBy,
        CancellationToken ct,
        Dictionary<string, BsonValue>? initialProperties = null)
    {
        if (createAction.WorkflowDefinition == null || createAction.Action.Property == null)
            throw new ArgumentException("CreateRelatedInstance action is missing workflow definition or property");

        var childDefinition = createAction.WorkflowDefinition;
        initialProperties = ApplyParentDefaultsOnRelatedCreate(parent, childDefinition, initialProperties);

        var child = await Create(
            childDefinition.Name,
            createdBy,
            ct,
            createAction.Action.UserProperty,
            parent.Id,
            initialProperties);

        await AppendPropertyValue(parent, [createAction.Action.Property], child.Id, ct);
        return child;
    }

    /// <summary>
    /// When creating a child instance, copy parent workflow references (e.g. Subject on assessments)
    /// and, for same-definition children, single-user fields already set on the parent (e.g. Person).
    /// </summary>
    private Dictionary<string, BsonValue> ApplyParentDefaultsOnRelatedCreate(
        WorkflowInstance parent,
        WorkflowDefinition childDefinition,
        Dictionary<string, BsonValue>? initialProperties)
    {
        initialProperties ??= new Dictionary<string, BsonValue>();
        var sameDefinition = childDefinition.Name == parent.WorkflowDefinition;

        foreach (var property in childDefinition.Properties)
        {
            if (initialProperties.ContainsKey(property.Name) || property.IsComputed)
                continue;

            if (property is ReferencePropertyDefinition reference &&
                reference.WorkflowDefinition?.Name == parent.WorkflowDefinition)
            {
                property.EnsureWritable();
                initialProperties[property.Name] = parent.Id;
                continue;
            }

            if (!sameDefinition || property.DataType != DataType.User || property.IsArray)
                continue;

            if (parent.Properties.TryGetValue(property.Name, out var parentValue) &&
                parentValue is BsonDocument)
            {
                property.EnsureWritable();
                initialProperties[property.Name] = parentValue.DeepClone();
            }
        }

        return initialProperties;
    }

    private async Task ApplyDefaults(WorkflowInstance instance, CancellationToken ct)
    {
        var definition = modelService.WorkflowDefinitions[instance.WorkflowDefinition];
        var properties = definition.Properties
            .Where(property => property.DefaultExpression != null && !instance.Properties.ContainsKey(property.Name))
            .ToArray();
        if (properties.Length == 0)
            return;

        // Defaults are pending inputs until assigned, rather than null sources for computed properties.
        var context = ObjectContext.Create(instance, modelService,
            properties.Select(property => property.Name).ToHashSet());
        await EnrichDefaultReferences(definition, properties, context, ct);
        context.ComputeProperties(definition);
        foreach (var property in properties)
            instance.Properties[property.Name] = await ConvertDefault(
                property, property.DefaultExpression!.Execute(context), ct);
    }

    private async Task EnrichDefaultReferences(WorkflowDefinition definition, PropertyDefinition[] properties,
        ObjectContext context, CancellationToken ct)
    {
        var referenceRoots = definition.GetSourceLookups(properties
                .SelectMany(property => property.DefaultExpression!.Properties))
            .OfType<PropertyLookup>()
            .Where(lookup => lookup.Parts.Length > 1)
            .Select(lookup => lookup.Parts[0])
            .Distinct();

        foreach (var root in referenceRoots)
        {
            var property = definition.Properties.GetOrDefault(root);
            if (property is not ReferencePropertyDefinition reference)
                continue;

            var id = context.Get(root) as string;
            var referenced = id == null ? null : await repository.GetById(id, ct);
            if (referenced == null || referenced.WorkflowDefinition != reference.WorkflowDefinition?.Name)
                throw new InvalidOperationException($"Default reference {root} could not be resolved");

            context.Values[root] = modelService.CreateContext(referenced).Values;
        }
    }

    private async Task<BsonValue> ConvertDefault(PropertyDefinition property, object? value, CancellationToken ct)
    {
        if (property.DataType == DataType.User && value is string email)
        {
            var user = await userRepository.GetByEmail(email.Trim(), ct);
            return user == null
                ? throw new InvalidOperationException($"Default user for property {property.Name} was not found")
                : InstanceUser.FromUser(user).ToBsonDocument();
        }

        if (property is ReferencePropertyDefinition reference && value is string id)
        {
            var target = await repository.GetById(id, ct);
            return target == null || target.WorkflowDefinition != reference.WorkflowDefinition?.Name
                ? throw new InvalidOperationException($"Default reference for property {property.Name} was not found")
                : id;
        }

        return ConvertScalarDefault(property, value);
    }

    private static BsonValue ConvertScalarDefault(PropertyDefinition property, object? value)
    {
        BsonValue? converted = property.DataType switch
        {
            DataType.String when value is string text => text,
            DataType.Choice when value is string choice &&
                                 (property as ChoicePropertyDefinition)?.Values?.Any(v => v.Name == choice) == true =>
                choice,
            DataType.Int when value is int number => number,
            DataType.Check when value is bool boolean => boolean,
            DataType.Double when value is double number => number,
            DataType.Double when value is int number => (double)number,
            DataType.Date or DataType.DateTime when value is DateTime date => date,
            DataType.Date or DataType.DateTime when value is string text && DateTime.TryParse(text,
                CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date) => date,
            _ => null
        };

        return converted ?? throw new InvalidOperationException(
            $"Default for property {property.Name} is not a valid {property.Type} value");
    }

    public async Task<SubmissionContext> GetSubmissionContext(string instanceId, string submissionId,
        int? version = null,
        CancellationToken ct = default)
    {
        // Get the workflow instance
        var instance = version is null
            ? await repository.GetById(instanceId, ct)
            : await GetAsOfVersion(instanceId, version.Value, ct);
        if (instance == null)
            throw new EntityNotFoundException("WorkflowInstance", instanceId);

        var workflowDef = modelService.WorkflowDefinitions[instance.WorkflowDefinition];

        var form = modelService.GetForm(instance, submissionId);
        if (form == null)
            throw new EntityNotFoundException("Form", $"instanceId:{instanceId},submission:{submissionId}");

        var submissionState = FormSubmissionState.Resolve(instance, form, workflowDef);

        return new SubmissionContext(instance, submissionState, form, submissionId);
    }

    /// <summary>
    /// Retrieves a specific version of a workflow instance by replaying property changes
    /// from the audit journal up to the specified version thereby returning a snapshot of the workflow instance at that point in time.
    /// </summary>
    /// <param name="instanceId">The unique identifier of the workflow instance.</param>
    /// <param name="version">The version number of the workflow instance to retrieve.</param>
    /// <param name="ct">A cancellation token to observe while awaiting the task.</param>
    /// <returns>The workflow instance at the specified version.</returns>
    /// <exception cref="EntityNotFoundException">Thrown if the workflow instance with the given ID is not found.</exception>
    public async Task<WorkflowInstance> GetAsOfVersion(string instanceId, int version, CancellationToken ct)
    {
        var workflowInstance = await repository.GetById(instanceId, ct);
        if (workflowInstance == null)
            throw new EntityNotFoundException(nameof(WorkflowInstance), instanceId);

        var journal = await journalService.GetInstanceJournal(instanceId, false, ct);
        EnrichInstanceByJournalEntries(workflowInstance, journal, version);

        return workflowInstance;
    }

    public async Task<WorkflowInstance> GetAsOfTimestamp(
        WorkflowInstance instance,
        DateTime timestamp,
        WorkflowInstanceHistory history,
        CancellationToken ct = default)
    {
        var snapshot = history.GetInstanceAt(instance, timestamp, modelService);
        var context = await ContextLoader.CreateContext(modelService, repository, snapshot,
            modelService.WorkflowDefinitions[snapshot.WorkflowDefinition].PermissionAndStepLookups, ct);
        snapshot.CurrentStep = modelService.FindOpenStep(snapshot, context)?.Name;
        return snapshot;
    }

    public async Task<WorkflowInstanceHistory> GetInstanceHistory(string instanceId, CancellationToken ct)
    {
        var journal = await journalService.GetInstanceJournal(instanceId, false, ct);
        var eventLogs = await eventRepository.GetEventLogEntriesForInstance(instanceId, ct) ?? [];

        return new WorkflowInstanceHistory(journal, eventLogs);
    }

    private static void EnrichInstanceByJournalEntries(
        WorkflowInstance instance,
        InstanceJournalEntry? journal,
        int version)
    {
        if (journal == null)
            return;

        // Revert all changes after the target version against the current instance state.
        foreach (var change in journal.PropertyChanges
                     .OrderByDescending(p => p.Timestamp)
                     .Where(p => p.Version > version))
        {
            instance.SetProperty(change.OldValue, change.Path.Split('.'));
        }
    }

    public async Task AppendPropertyValue(WorkflowInstance instance, string[] pathParts, BsonValue newValue,
        CancellationToken ct)
    {
        modelService.EnsureWritable(instance, pathParts);
        var user = await userService.GetCurrentUser(ct);
        if (user == null)
            throw new InvalidOperationException("User not logged in");

        var oldValue = instance.GetProperty(pathParts);
        var values = oldValue is BsonArray array ? new BsonArray(array) : new BsonArray();
        values.Add(newValue);
        instance.SetProperty(values, pathParts);

        var propertyPath = $"Properties.{string.Join('.', pathParts)}";
        var update = oldValue is BsonArray
            ? Builders<WorkflowInstance>.Update.Push(propertyPath, newValue)
            : Builders<WorkflowInstance>.Update.Set(propertyPath, values);

        await repository.UpdateFields(instance.Id, update, ct);

        var realUser = await userService.GetRealUser(ct);
        if (realUser == null)
            throw new Exception("Could not resolve real user");
        await journalService.LogPropertyChange(instance.Id,
            PropertyChangeEntry.Create(string.Join('.', pathParts), oldValue, realUser), ct);
    }
}