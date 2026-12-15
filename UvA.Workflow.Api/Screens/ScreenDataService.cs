using UvA.Workflow.Api.Screens.Dtos;
using UvA.Workflow.Api.WorkflowInstances.Dtos;
using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.Api.Screens;

public class ScreenDataService(
    ModelService modelService,
    InstanceService instanceService,
    IWorkflowInstanceRepository repository,
    InstanceAuthorizationFilterService instanceAuthorizationFilterService,
    RightsService rightsService)
{
    private static readonly string EmptyStepId = "null";

    /// <summary>
    /// Gets screen data for the given screen. When the screen defines a grouping configuration,
    /// each group has its own columns and rows, and the top-level columns and rows are empty.
    /// Otherwise, columns and rows are returned at the top level.
    /// </summary>
    public async Task<ScreenDataDto> GetScreenData(string screenName, string workflowDefinition, CancellationToken ct,
        string? parentId = null)
    {
        // Get the screen definition
        var screen = GetScreen(screenName, workflowDefinition);
        if (screen == null)
            throw new ArgumentException($"Screen '{screenName}' not found for entity type '{workflowDefinition}'");
        var definition = modelService.WorkflowDefinitions[workflowDefinition];

        var canCreateInstance = parentId != null
            ? await CanCreateRelatedOnParent(parentId, workflowDefinition, ct)
            : await rightsService.CanAny(workflowDefinition, RoleAction.CreateInstance);

        var contexts = parentId != null
            ? await LoadParentScopedData(screen, workflowDefinition, ct, parentId)
            : await LoadData(screen, definition, ct);
        contexts = FilterRowsByScreenCondition(screen, contexts);
        var viewableSources = await StepProgressResolver.GetViewableSources(contexts, rightsService);

        // Process the data and apply templates/expressions
        var columns = screen.Columns.Select(ScreenColumnDto.Create).ToArray();

        var canBulkEdit = await instanceAuthorizationFilterService.HasEditableInstances(workflowDefinition, ct);

        // When the screen is grouped, return groups instead of a flat row list
        if (screen.Grouping != null)
        {
            var groups = BuildGroups(definition, contexts, screen, columns, viewableSources);
            return ScreenDataDto.Create(screen, definition, [], [], canBulkEdit, groups, canCreateInstance);
        }

        var rows = ProcessRows(definition, contexts, screen, columns, viewableSources);
        return ScreenDataDto.Create(screen, definition, columns, rows, canBulkEdit,
            canCreateInstance: canCreateInstance);
    }

    private Screen? GetScreen(string screenName, string workflowDefinition)
    {
        if (!modelService.WorkflowDefinitions.TryGetValue(workflowDefinition, out var entity))
            return null;

        return entity.Screens.GetOrDefault(screenName);
    }

    private static List<ObjectContext> FilterRowsByScreenCondition(Screen screen, List<ObjectContext> contexts) =>
        screen.Condition == null
            ? contexts
            : contexts.Where(context => screen.Condition.IsMet(context)).ToList();

    private Dictionary<string, string> BuildProjection(
        Column[] columns,
        string workflowDefinition,
        IEnumerable<Lookup> progressLookups,
        IEnumerable<Lookup> conditionLookups)
    {
        if (!modelService.WorkflowDefinitions.TryGetValue(workflowDefinition, out var entity))
            throw new ArgumentException($"Entity type '{workflowDefinition}' not found");

        var projection = new Dictionary<string, string>();

        foreach (var column in columns)
        {
            if (column.Type == ColumnType.CurrentStep)
                projection["CurrentStep"] = "$CurrentStep";
            if (column.Type == ColumnType.RelatedUsers)
                foreach (var relatedUser in GetDefaultRelatedUsers(entity))
                    AddLookupToProjection(projection, new PropertyLookup(relatedUser.Property), entity);
            foreach (var prop in column.Properties)
                AddLookupToProjection(projection, prop, entity);
        }

        foreach (var lookup in progressLookups)
            AddLookupToProjection(projection, lookup, entity);

        foreach (var lookup in conditionLookups)
            AddLookupToProjection(projection, lookup, entity);

        return projection;
    }

    private void AddLookupToProjection(Dictionary<string, string> projection, Lookup lookup, WorkflowDefinition entity)
    {
        switch (lookup)
        {
            case PropertyLookup propertyLookup:
                var propertyName = propertyLookup.Property.Split('.')[0];
                // ObjectContext computes LastEvent from Events, which LoadData always projects.
                if (propertyName == "LastEvent")
                    break;

                var mongoPath = entity.GetKey(propertyName);
                projection.TryAdd(propertyName, mongoPath);
                break;
            case ComplexLookup complexLookup:
                // For complex lookups, we need to add properties from their arguments
                foreach (var arg in complexLookup.Arguments)
                {
                    foreach (var prop in arg.Properties)
                    {
                        AddLookupToProjection(projection, prop, entity);
                    }
                }

                break;
        }
    }

    private ScreenRowDto[] ProcessRows(
        WorkflowDefinition definition,
        ICollection<ObjectContext> contexts,
        Screen screen,
        ScreenColumnDto[] columns,
        IReadOnlySet<string> viewableSources
    )
    {
        var rows = new List<ScreenRowDto>();

        foreach (var context in contexts)
        {
            var rowDefinition = definition.GroupChildScreens
                ? modelService.WorkflowDefinitions[(string)context.Get("Type")!]
                : definition;
            var id = context.Id!;
            var processedValues = new Dictionary<int, object?>();

            foreach (var columnDto in columns)
            {
                var column = screen.Columns[columnDto.Id];
                object? value = column.Type switch
                {
                    ColumnType.CurrentStep => StepProgressResolver.ResolveProgress(rowDefinition, context.CurrentStep,
                        context, viewableSources: viewableSources),
                    ColumnType.RelatedUsers => GetRelatedUsersScreen(definition, context),
                    ColumnType.WorkflowType => rowDefinition.DisplayTitle,
                    _ => column.GetValue(context)
                };
                processedValues[columnDto.Id] = value;
            }

            rows.Add(new ScreenRowDto(id, processedValues));
        }

        return rows.ToArray();
    }

    public static ScreenRelatedUserDto[] GetRelatedUsersScreen(WorkflowDefinition definition, ObjectContext context) =>
        GetDefaultRelatedUsers(definition)
            .SelectMany(relatedUser => GetUsersForRole(relatedUser, context))
            .GroupBy(user => user.UserName)
            .Select(group => new ScreenRelatedUserDto(
                group.Key,
                group.First().DisplayName,
                group.SelectMany(user => user.Roles).ToArray(),
                group.First().Organisation))
            .ToArray();

    private static RelatedUser[] GetDefaultRelatedUsers(WorkflowDefinition definition) => definition.RelatedUserGroups
        .Where(group => group.Name == "default")
        .SelectMany(group => group.Users)
        .ToArray();

    private static IEnumerable<ScreenRelatedUserDto> GetUsersForRole(RelatedUser relatedUser, ObjectContext context)
    {
        var value = context.Get(relatedUser.Property);
        var users = value switch
        {
            InstanceUser user => [user],
            InstanceUser[] userArray => userArray.OfType<InstanceUser>(),
            _ => []
        };

        return users.Select(user => new ScreenRelatedUserDto(
            user.UserName,
            user.DisplayName,
            [relatedUser.DisplayTitle],
            user.Organization?.Name));
    }

    private async Task<List<ObjectContext>> LoadParentScopedData(Screen screen, string workflowDefinition,
        CancellationToken ct, string? parentId)
    {
        var listWorkflowDefinition = screen.WorkflowDefinition ?? workflowDefinition;
        var definition = modelService.WorkflowDefinitions[listWorkflowDefinition];
        var hasProgressColumn = screen.Columns.Any(column => column.Type == ColumnType.CurrentStep);
        var progressLookups = hasProgressColumn
            ? definition.ProgressLookups.ToArray()
            : [];

        var projection = BuildProjection(
            screen.Columns,
            listWorkflowDefinition,
            progressLookups,
            screen.Condition?.Properties ?? []);
        projection.TryAdd("CurrentStep", "$CurrentStep");
        projection.TryAdd("Events", "$Events");
        if (!string.IsNullOrEmpty(screen.MatchProperty))
        {
            var matchKey = screen.MatchProperty.Split('.')[0];
            projection.TryAdd(matchKey, definition.GetKey(matchKey));
        }

        List<Dictionary<string, BsonValue>> rawData;
        if (parentId != null && !string.IsNullOrEmpty(screen.MatchProperty))
        {
            var parent = await repository.GetById(parentId, ct);
            if (parent == null)
                return [];

            var parentContext = (await instanceService.ResolveContexts([parent], ct)).Values.First();
            var matchValue = parentContext.Get(screen.MatchProperty);
            var matchKey = screen.MatchProperty.Split('.')[0];

            var authorizationFilter =
                await instanceAuthorizationFilterService.BuildAuthorizationFilter(listWorkflowDefinition,
                    RoleAction.View, ct);
            rawData = await repository.GetAllByType(listWorkflowDefinition, projection, authorizationFilter, ct);
            rawData = rawData
                .Where(row => RowMatchesProperty(row, matchKey, matchValue) &&
                              !string.Equals(row.GetValueOrDefault("_id")?.ToString(), parentId,
                                  StringComparison.Ordinal))
                .ToList();
        }
        else if (parentId != null)
        {
            rawData = await repository.GetAllByParentId(parentId, listWorkflowDefinition, projection, ct);
        }
        else
        {
            var authorizationFilter =
                await instanceAuthorizationFilterService.BuildAuthorizationFilter(listWorkflowDefinition,
                    RoleAction.View, ct);
            rawData = await repository.GetAllByType(listWorkflowDefinition, projection, authorizationFilter, ct);
        }

        var contexts = rawData.Select(row => modelService.CreateContext(listWorkflowDefinition, row)).ToList();
        if (definition.GroupChildScreens)
        {
            foreach (var context in contexts)
                context.Values["Type"] = listWorkflowDefinition;
        }

        var lookups = screen.Columns.SelectMany(c => c.Properties).Concat(progressLookups).ToArray();
        await instanceService.Enrich(definition, contexts, lookups, ct, false);
        return contexts;
    }

    private static bool RowMatchesProperty(Dictionary<string, BsonValue> row, string propertyKey, object? expected)
    {
        if (expected == null || !row.TryGetValue(propertyKey, out var actual))
            return false;

        var expectedKey = NormalizePropertyMatchValue(expected);
        var actualKey = NormalizePropertyMatchValue(actual);
        if (expectedKey == null || actualKey == null)
            return false;

        return string.Equals(actualKey, expectedKey, StringComparison.Ordinal);
    }

    private static string? NormalizePropertyMatchValue(object? value)
    {
        if (value == null)
            return null;

        if (value is BsonValue bson)
            value = bson.IsBsonDocument ? bson.AsBsonDocument : BsonTypeMapper.MapToDotNetValue(bson);

        switch (value)
        {
            case InstanceUser user:
                return user.UserName;
            case User user:
                return user.UserName;
            case BsonDocument document when document.TryGetValue("UserName", out var userName) &&
                                            userName.IsString:
                return userName.AsString;
            case IDictionary<string, object> map when map.TryGetValue("UserName", out var userNameObj):
                return userNameObj?.ToString();
            default:
                return value.ToString();
        }
    }

    private async Task<List<ObjectContext>> LoadData(Screen screen, WorkflowDefinition workflowDefinition,
        CancellationToken ct)
    {
        var definitions = modelService.WorkflowDefinitions.Values.Where(definition =>
        {
            if (!workflowDefinition.GroupChildScreens)
                return definition == workflowDefinition;

            if (definition.IsEmbedded)
                return false;

            for (var current = definition; current != null; current = current.Parent)
            {
                if (ReferenceEquals(current, workflowDefinition))
                    return true;
            }

            return false;
        });

        var contexts = new List<ObjectContext>();
        var groupLookups = screen.Grouping?.Groups.SelectMany(group => group.Condition?.Properties ?? []).ToArray()
                           ?? [];

        foreach (var definition in definitions)
        {
            var hasProgressColumn = screen.Columns.Any(column => column.Type == ColumnType.CurrentStep);
            var progressLookups = hasProgressColumn
                ? definition.ProgressLookups.ToArray()
                : [];

            var relatedUserLookups = screen.Columns.Any(c => c.Type == ColumnType.RelatedUsers)
                ? GetDefaultRelatedUsers(definition).Select(u => (Lookup)new PropertyLookup(u.Property)).ToArray()
                : [];

            var conditionLookups = screen.Condition?.Properties ?? [];
            var lookups = screen.Columns.SelectMany(column => column.Properties).Concat(progressLookups)
                .Concat(relatedUserLookups).Concat(groupLookups).Concat(conditionLookups).ToArray();
            var projection = definition.GetProjection(lookups.Concat(definition.StopWhen?.Properties ?? []))
                .Where(entry => !ContextKeys.IsComputed(entry.Key)).ToDictionary();
            projection.TryAdd(ContextKeys.CurrentStep, definition.GetKey(ContextKeys.CurrentStep));
            projection.TryAdd("Events", "$Events");
            projection.TryAdd(ContextKeys.CreateDate, definition.GetKey(ContextKeys.CreateDate));

            var authorizationFilter =
                await instanceAuthorizationFilterService.BuildAuthorizationFilter(
                    definition.Name, RoleAction.View, ct);

            List<ObjectContext> rows;
            if (definition.HasImportedSteps)
            {
                var instances = (await repository.GetByWorkflowDefinition(definition.Name,
                    authorizationFilter == null
                        ? FilterDefinition<WorkflowInstance>.Empty
                        : new BsonDocumentFilterDefinition<WorkflowInstance>(authorizationFilter), ct)).ToArray();
                rows = (await instanceService.ResolveContexts(instances, ct)).Values.ToList();
            }
            else
            {
                var rawData = await repository.GetAllByType(definition.Name, projection, authorizationFilter, ct);
                rows = rawData.Select(row => modelService.CreateContext(definition.Name, row, projection.Keys))
                    .ToList();
            }

            // Add related properties as needed
            await instanceService.Enrich(definition,
                rows,
                lookups,
                ct,
                false);

            if (workflowDefinition.GroupChildScreens)
            {
                foreach (var row in rows)
                    row.Values["Type"] = definition.Name;
            }

            contexts.AddRange(rows);
        }

        return contexts;
    }

    /// <summary>
    /// Partitions instances by the first matching condition, then by current workflow step.
    /// All configured groups are included, even when empty. Unmatched instances are dropped.
    /// </summary>
    private ScreenGroupDto[] BuildGroups(
        WorkflowDefinition definition,
        ICollection<ObjectContext> contexts,
        Screen screen,
        ScreenColumnDto[] columns,
        IReadOnlySet<string> viewableSources)
    {
        var groups = screen.Grouping!.Groups;
        var conditionalGroups = groups.Where(group => group.Condition != null).ToArray();
        var stepGroupMapping = BuildStepGroupMapping(groups);

        var groupedContexts = new Dictionary<string, List<ObjectContext>>(StringComparer.OrdinalIgnoreCase);

        foreach (var context in contexts)
        {
            var groupName = conditionalGroups.FirstOrDefault(group => group.Condition.IsMet(context))?.Name;
            if (groupName == null)
            {
                var rowDefinition = definition.GroupChildScreens
                    ? modelService.WorkflowDefinitions[(string)context.Get("Type")!]
                    : definition;
                var stepValue = context.CurrentStep ?? EmptyStepId;
                while (!stepGroupMapping.TryGetValue(stepValue, out groupName))
                {
                    stepValue = rowDefinition.AllSteps.FirstOrDefault(step => step.Name == stepValue)?.ParentStep?.Name;
                    if (stepValue == null)
                        break;
                }
            }

            if (groupName == null)
                continue;

            if (!groupedContexts.TryGetValue(groupName, out var list))
            {
                list = [];
                groupedContexts[groupName] = list;
            }

            list.Add(context);
        }

        return groups
            .Where(group => group.Enabled != false)
            .Select(group =>
            {
                var groupColumns = columns.Where(column =>
                {
                    var columnGroups = screen.Columns[column.Id].Groups;
                    return columnGroups is not { Length: > 0 } || columnGroups.Contains(group.Name);
                }).ToArray();
                var rows = ProcessRows(definition, groupedContexts.GetValueOrDefault(group.Name) ?? [], screen,
                    groupColumns, viewableSources);
                return new ScreenGroupDto(group.Name, group.Title, groupColumns, rows);
            })
            .ToArray();
    }

    private static Dictionary<string, string> BuildStepGroupMapping(StepGroup[] groups)
    {
        var mapping = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var group in groups.Where(group => group.Condition == null))
        {
            foreach (var step in group.Steps)
            {
                mapping[step ?? EmptyStepId] = group.Name;
            }
        }

        return mapping;
    }

    private async Task<bool> CanCreateRelatedOnParent(string parentId, string childWorkflowDefinition,
        CancellationToken ct)
    {
        var parent = await repository.GetById(parentId, ct);
        if (parent == null)
            return false;

        var allowedCreates = await instanceService.GetAllowedActions(parent, ct);
        return allowedCreates.Any(action =>
            action.Action.Type == RoleAction.CreateRelatedInstance &&
            action.WorkflowDefinition?.Name == childWorkflowDefinition);
    }
}