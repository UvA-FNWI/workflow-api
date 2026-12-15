using UvA.Workflow.Infrastructure;
using UvA.Workflow.WorkflowModel;
using UvA.Workflow.WorkflowModel.Conditions;
using Domain_Action = UvA.Workflow.WorkflowModel.Action;

namespace UvA.Workflow.Users;

public enum RightsEvaluationMode
{
    /// <summary>Applies the role-impersonation header, if present.</summary>
    RequestContext,

    /// <summary>The user's own roles, ignoring role impersonation. User impersonation still applies.</summary>
    RealUser
}

public record WorkflowImpersonationRole(string Name, BilingualString Title);

public record RoleAllowedActions(WorkflowImpersonationRole Role, Domain_Action[] Actions);

public class RightsService(
    ModelService modelService,
    IUserService userService,
    IWorkflowInstanceRepository workflowInstanceRepository,
    WorkflowStateResolver stateResolver,
    IImpersonationContextService? impersonationContextService = null,
    FunctionAssignmentCatalogueAccess? catalogueAccess = null,
    FunctionAssignmentStaffResolver? staffResolver = null)
{
    private static readonly HashSet<string> InvolvedStaffFunctions =
        new(FunctionAssignmentNames.DepartmentMappedFunctions.Where(function => !string.Equals(function,
                FunctionAssignmentNames.IM,
                StringComparison.OrdinalIgnoreCase)),
            StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<RoleAction> AllowedByDefaultWhenStopped =
    [
        RoleAction.View,
        RoleAction.ViewHidden,
        RoleAction.ViewUsers,
        RoleAction.ViewStates,
        RoleAction.ViewResults,
        RoleAction.ViewCorrespondence,
        RoleAction.ViewMessages,
        RoleAction.ViewAdminTools,
        RoleAction.ImpersonateRoles
    ];

    private static readonly HashSet<RoleAction> CatalogueViewOnlyActions =
    [
        RoleAction.View,
        RoleAction.ViewHidden,
        RoleAction.ViewUsers,
        RoleAction.ViewStates,
        RoleAction.ViewResults,
        RoleAction.ViewCorrespondence,
        RoleAction.ViewMessages,
        RoleAction.ViewHistory,
        RoleAction.ExportInstancePdf,
        RoleAction.Preview
    ];

    private readonly IImpersonationContextService _impersonationContextService =
        impersonationContextService ?? new NoImpersonationContextService();

    /// <summary>
    /// Returns the roles of the current user, plus "Registered" which is the default role for all users.
    /// </summary>
    public async Task<IEnumerable<string>> GetGlobalUserRoles() =>
        (await userService.GetRolesOfCurrentUser()).ToList()
        .Append("Registered");

    private WorkflowImpersonationRole[] GetImpersonationCandidateRoles(string workflowDefinition)
    {
        if (!modelService.WorkflowDefinitions.TryGetValue(workflowDefinition, out var definition))
            return [];

        var roles = definition.Roles;

        var actionRoles = roles
            .Where(r => r.Actions.Count > 0).Select(r => r.Name);

        var definitionRoles = definition.Properties
            .Where(p => p.DataType == DataType.User)
            .Select(p => p.Name);

        return actionRoles
            .Concat(definitionRoles)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(r => roles.GetOrDefault(r))
            .Where(r => r != null)
            .Select(r => new WorkflowImpersonationRole(r!.Name, r.DisplayTitle))
            .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    // View rights keep a role eligible for impersonation even after a hard deadline.
    public async Task<WorkflowImpersonationRole[]> GetImpersonationTargetRoles(
        WorkflowInstance instance, CancellationToken ct = default)
        => GetImpersonationTargetRoles(instance, await stateResolver.Resolve(instance, ct));

    private WorkflowImpersonationRole[] GetImpersonationTargetRoles(WorkflowInstance instance, ObjectContext context)
    {
        var definition = modelService.WorkflowDefinitions[instance.WorkflowDefinition];
        var activeSteps = modelService.GetActiveSteps(instance, context);
        return GetImpersonationCandidateRoles(instance.WorkflowDefinition)
            .Where(r => definition.Roles.GetOrDefault(r.Name) is { } role &&
                        GetAllowedActions(instance, context, activeSteps, [role], RoleAction.View).Any())
            .ToArray();
    }

    public async Task<WorkflowImpersonationRole?> NormalizeImpersonationTargetRole(
        WorkflowInstance instance, string roleName, CancellationToken ct = default)
        => (await GetImpersonationTargetRoles(instance, ct))
            .FirstOrDefault(r => string.Equals(r.Name, roleName, StringComparison.OrdinalIgnoreCase));

    public async Task<RoleAllowedActions[]> GetAllowedActionsPerTargetRole(WorkflowInstance instance,
        params RoleAction[] actions)
    {
        var definition = modelService.WorkflowDefinitions[instance.WorkflowDefinition];
        var context = await stateResolver.Resolve(instance, CancellationToken.None);
        var activeSteps = modelService.GetActiveSteps(instance, context);
        return GetImpersonationTargetRoles(instance, context)
            .Select(r =>
            {
                var roleActions = GetAllowedActions(instance, context, activeSteps,
                    [definition.Roles.GetOrDefault(r.Name)], actions);
                return new RoleAllowedActions(r, GetAllowedActions(instance, context, roleActions));
            }).ToArray();
    }

    public async Task<Domain_Action[]> GetAllowedActions(string workflowDefinition, params RoleAction[] actions)
    {
        if (!modelService.WorkflowDefinitions.TryGetValue(workflowDefinition, out var definition))
            return [];

        return (await GetGlobalUserRoles())
            .Select(r => definition.Roles.GetOrDefault(r))
            .Where(r => r != null)
            .SelectMany(r => r!.Actions
                .Where(a => (a.Condition == null || a.Condition.IsMet(new ObjectContext(new())))
                            && actions.Contains(a.Type)
                            && (a.WorkflowDefinition == null ||
                                a.WorkflowDefinition == workflowDefinition.Split('/')[0])
                ))
            .ToArray();
    }

    public async Task<string[]> GetViewerRoles(WorkflowInstance instance, CancellationToken ct = default)
    {
        var impersonatedRoleName = await _impersonationContextService.GetImpersonatedRole(instance, ct);
        if (!string.IsNullOrWhiteSpace(impersonatedRoleName))
        {
            var normalized = await NormalizeImpersonationTargetRole(instance, impersonatedRoleName);
            return normalized != null ? [normalized.Name] : [];
        }

        var globalUserRoles = await GetGlobalUserRoles();
        var instanceRoles = await GetInstanceRoles(instance, ct);
        var viewerRoles = globalUserRoles
            .Concat(instanceRoles.Where(r => r != null).Select(r => r!.Name));

        if (catalogueAccess != null)
        {
            var catalogueRoles = await catalogueAccess.GetRegisterViewAllRoleNames(ct);
            viewerRoles = viewerRoles.Concat(catalogueRoles);
        }

        return viewerRoles
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private async Task<Role?[]> GetInstanceRoles(WorkflowInstance instance, CancellationToken ct = default)
    {
        var user = await userService.GetCurrentUser(ct);
        if (user == null) return [];

        var definition = modelService.WorkflowDefinitions[instance.WorkflowDefinition];

        var inheritedProperties = await GetInheritedRoles(definition, instance, ct);

        var roles = definition.Properties
            .Where(p => p.DataType == DataType.User)
            .Select(p => new RoleValue(p.Name, instance.GetProperty(p.Name)))
            .Concat(inheritedProperties)
            .Where(p => p.Value != null)
            .Where(p => p.Value switch
            {
                BsonDocument d => BsonSerializer.Deserialize<InstanceUser>(d).Id == user.Id,
                BsonArray a => a.Any(v =>
                    v is BsonDocument d && BsonSerializer.Deserialize<InstanceUser>(d).Id == user.Id),
                _ => false
            })
            .Select(p => definition.Roles.GetOrDefault(p.Name))
            .Where(p => p != null)
            .ToList();

        if (staffResolver != null)
        {
            var context = await stateResolver.Resolve(instance, ct);
            roles.AddRange(await GetInvolvedStaffRolesFromAssignments(definition, context, user, ct));
        }

        return roles
            .DistinctBy(role => role!.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>
    /// Matches involved-staff paths (OrgUnit.ISO, Institution.PO, …) using active function assignments,
    /// same source as the Staff info card in the API DTO.
    /// </summary>
    private async Task<IEnumerable<Role?>> GetInvolvedStaffRolesFromAssignments(
        WorkflowDefinition definition,
        ObjectContext context,
        User user,
        CancellationToken ct)
    {
        var roles = new List<Role?>();
        foreach (var reference in definition.Properties.OfType<ReferencePropertyDefinition>())
        {
            foreach (var function in reference.InheritedRoles.Where(InvolvedStaffFunctions.Contains))
            {
                var path = $"{reference.Name}.{function}";
                var holders = await staffResolver!.ResolveAsync(path, context, ct);
                if (holders.Any(holder =>
                        string.Equals(holder.Id, user.Id, StringComparison.OrdinalIgnoreCase)))
                    roles.Add(definition.Roles.GetOrDefault(function));
            }
        }

        return roles;
    }

    private sealed record RoleValue(string Name, BsonValue? Value);

    /// <summary>
    /// Resolves inheritable user-role assignments from referenced instances.
    /// Permissions remain defined by the consuming workflow.
    /// </summary>
    private Task<IEnumerable<RoleValue>> GetInheritedRoles(
        WorkflowDefinition definition,
        WorkflowInstance instance,
        CancellationToken ct = default)
        => ResolveInheritableRoles(
            definition, instance, new HashSet<string>(), false, ct);

    private async Task<IEnumerable<RoleValue>> ResolveInheritableRoles(
        WorkflowDefinition definition,
        WorkflowInstance instance,
        HashSet<string> visited,
        bool includeOwnRoles,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        // A reference cycle must not cause infinite role resolution.
        if (!visited.Add(instance.Id))
            return [];

        var roles = new List<RoleValue>();

        if (includeOwnRoles)
        {
            roles.AddRange(
                definition.Properties.OfType<UserPropertyDefinition>()
                    .Where(p => p.InheritRole == true)
                    .Select(p => new RoleValue(
                        p.Name, instance.GetProperty(p.Name))));
        }

        var references = definition.Properties.OfType<ReferencePropertyDefinition>()
            .Where(p => p.WorkflowDefinition != null)
            .SelectMany(p =>
            {
                var ids = instance.GetProperty(p.Name) switch
                {
                    BsonArray a => a.Select(v => v.AsString).ToArray(),
                    BsonString s => [s.AsString],
                    _ => Array.Empty<string>()
                };

                return ids.Select(id => (
                    Id: id,
                    Definition: p.WorkflowDefinition!));
            })
            .Distinct()
            .ToArray();

        if (references.Length == 0)
            return roles;

        var referencedInstances = await workflowInstanceRepository.GetByIds(
            references.Select(r => r.Id).Distinct().ToArray(), ct);

        foreach (var referencedInstance in referencedInstances)
        {
            var reference = references.FirstOrDefault(r =>
                r.Id == referencedInstance.Id
                && r.Definition.Name == referencedInstance.WorkflowDefinition);

            // Only follow instances of the reference property's declared type.
            if (reference.Definition == null)
                continue;

            roles.AddRange(await ResolveInheritableRoles(
                reference.Definition,
                referencedInstance,
                visited,
                true,
                ct));
        }

        return roles;
    }

    private Domain_Action[] GetAllowedActions(WorkflowInstance instance, ObjectContext context,
        IEnumerable<Role?> roles,
        params RoleAction[] actions)
        => GetAllowedActions(instance, context, roles, actions, null, null);

    private Domain_Action[] GetAllowedActions(WorkflowInstance instance, ObjectContext context,
        IEnumerable<Role?> roles, RoleAction[] actions,
        HashSet<string>? instanceRoleNames, HashSet<string>? catalogueIsoPoRoleNames)
        => GetAllowedActions(instance, context,
            modelService.GetActiveSteps(instance, context), roles, actions, instanceRoleNames, catalogueIsoPoRoleNames);

    private Domain_Action[] GetAllowedActions(WorkflowInstance instance, ObjectContext context,
        string[] activeSteps, IEnumerable<Role?> roles, params RoleAction[] actions)
        => GetAllowedActions(instance, context, activeSteps, roles, actions, null, null);

    private Domain_Action[] GetAllowedActions(WorkflowInstance instance, ObjectContext context,
        string[] activeSteps, IEnumerable<Role?> roles, RoleAction[] actions,
        HashSet<string>? instanceRoleNames, HashSet<string>? catalogueIsoPoRoleNames)
    {
        return roles
            .Where(r => r != null)
            .SelectMany(r => FilterRoleActions(
                r!,
                actions,
                context,
                instance,
                activeSteps,
                instanceRoleNames,
                catalogueIsoPoRoleNames))
            .Distinct()
            .ToArray();
    }

    private IEnumerable<Domain_Action> FilterRoleActions(
        Role role,
        RoleAction[] actions,
        ObjectContext context,
        WorkflowInstance instance,
        string[] activeSteps,
        HashSet<string>? instanceRoleNames,
        HashSet<string>? catalogueIsoPoRoleNames)
    {
        var roleActions = role.Actions.Where(a => actions.Contains(a.Type)
                                                  && (!context.WorkflowStopped || a.AllowWhenStopped ||
                                                      AllowedByDefaultWhenStopped.Contains(a.Type))
                                                  && (a.Condition == null || a.Condition.IsMet(context))
                                                  && (a.Steps.Length == 0 || modelService
                                                      .GetAvailableStepsForAction(instance, a, activeSteps, context)
                                                      .Length > 0)
                                                  && (a.WorkflowDefinition == null ||
                                                      a.WorkflowDefinition == instance.WorkflowDefinition));

        if (instanceRoleNames == null || catalogueIsoPoRoleNames == null ||
            !FunctionAssignmentCatalogueAccess.RegisterViewAllFunctions.Contains(role.Name) ||
            instanceRoleNames.Contains(role.Name) ||
            !catalogueIsoPoRoleNames.Contains(role.Name))
            return roleActions;

        return roleActions.Where(action => CatalogueViewOnlyActions.Contains(action.Type));
    }

    public async Task<Domain_Action[]> GetAllowedActionsForStep(
        WorkflowInstance instance,
        string stepName,
        params RoleAction[] actions)
    {
        var context = await stateResolver.Resolve(instance, CancellationToken.None);
        var roles = await GetRequestContextRoles(instance, context);
        var instanceRoleNames = (await GetInstanceRoles(instance)).Select(role => role!.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        HashSet<string>? catalogueIsoPo = catalogueAccess != null
            ? await catalogueAccess.GetRegisterViewAllRoleNames()
            : null;
        // Scoped to operation step only — do not re-filter by current active steps (breaks Undo on earlier steps).
        return GetAllowedActions(instance, context, [stepName], roles, actions, instanceRoleNames,
            catalogueIsoPo);
    }

    private async Task<Role?[]> GetRealUserRoles(WorkflowInstance instance)
    {
        var definition = modelService.WorkflowDefinitions[instance.WorkflowDefinition];
        var roles = (await GetGlobalUserRoles())
            .Select(role => definition.Roles.GetOrDefault(role))
            .Concat(await GetInstanceRoles(instance))
            .ToList();

        if (catalogueAccess != null)
        {
            foreach (var function in await catalogueAccess.GetRegisterViewAllRoleNames())
                roles.Add(definition.Roles.GetOrDefault(function));
        }

        return roles.ToArray();
    }

    private async Task<Role?[]> GetRequestContextRoles(WorkflowInstance instance, ObjectContext context)
    {
        var impersonatedRoleName = await _impersonationContextService.GetImpersonatedRole(instance);
        if (string.IsNullOrWhiteSpace(impersonatedRoleName))
            return await GetRealUserRoles(instance);

        var normalizedRoleName = GetImpersonationTargetRoles(instance, context)
            .FirstOrDefault(role => string.Equals(role.Name, impersonatedRoleName, StringComparison.OrdinalIgnoreCase));
        return normalizedRoleName == null
            ? []
            :
            [
                modelService.WorkflowDefinitions[instance.WorkflowDefinition].Roles
                    .GetOrDefault(normalizedRoleName.Name)
            ];
    }

    public async Task<Domain_Action[]> GetAllowedActionsForForm(WorkflowInstance instance, Form form,
        params RoleAction[] actions)
    {
        var allActions = await GetAllowedActions(instance, RightsEvaluationMode.RequestContext, actions);
        return allActions.Where(p => p.MatchesForm(form.Name)).ToArray();
    }

    public Task<Domain_Action[]> GetAllowedActions(WorkflowInstance instance, params RoleAction[] actions)
        => GetAllowedActions(instance, RightsEvaluationMode.RequestContext, actions);

    public async Task<(Form Form, BilingualString? Label)[]> GetPreviewableForms(
        WorkflowInstance instance, CancellationToken ct = default)
    {
        var definition = modelService.WorkflowDefinitions[instance.WorkflowDefinition];
        if (!definition.GlobalActions.Any(action => action.Type == RoleAction.Preview))
            return [];
        var context = await ContextLoader.CreateContext(modelService, workflowInstanceRepository, instance,
            definition.PermissionAndStepLookups, ct);
        var actions = await GetAllowedActions(instance, context, RightsEvaluationMode.RequestContext,
            RoleAction.Preview);
        var forms = new List<(Form Form, BilingualString? Label)>();
        foreach (var form in definition.Forms)
        {
            var labels = actions.Where(action => action.MatchesForm(form.Name))
                .Select(action => action.Label)
                .DistinctBy(label => (label?.En, label?.Nl))
                .Take(2).ToArray();
            if (labels.Length > 0)
                forms.Add((form, labels.Length == 1 ? labels[0] : null));
        }

        return forms.ToArray();
    }

    public async Task<Domain_Action[]> GetAllowedHistoricalActions(
        WorkflowInstance currentInstance, WorkflowInstance snapshot, params RoleAction[] actions)
    {
        var definition = modelService.WorkflowDefinitions[currentInstance.WorkflowDefinition];
        var currentContext = await stateResolver.Resolve(currentInstance, CancellationToken.None);
        var roles = await GetRequestContextRoles(currentInstance, currentContext);
        var snapshotContext = await stateResolver.Resolve(snapshot, CancellationToken.None);
        return GetAllowedActions(snapshot, snapshotContext,
            GetAllowedActions(snapshot, snapshotContext, roles, actions));
    }

    /// <summary>
    /// Resolves current roles and impersonation once, with view conditions evaluated per historical snapshot.
    /// </summary>
    public async Task<Dictionary<WorkflowInstance, Domain_Action[]>> GetAllowedHistoricalViewActions(
        WorkflowInstance currentInstance, WorkflowInstance[] snapshots)
    {
        if (snapshots.Length == 0)
            return [];

        var roles = await GetRequestContextRoles(currentInstance,
            await stateResolver.Resolve(currentInstance, CancellationToken.None));
        var result = new Dictionary<WorkflowInstance, Domain_Action[]>();
        foreach (var snapshot in snapshots.Distinct())
        {
            var context = await stateResolver.Resolve(snapshot, CancellationToken.None);
            result[snapshot] = GetAllowedActions(snapshot, context,
                GetAllowedActions(snapshot, context, roles, RoleAction.View, RoleAction.ViewHidden));
        }

        return result;
    }

    public async Task<Domain_Action[]> GetAllowedActions(
        WorkflowInstance instance,
        RightsEvaluationMode evaluationMode,
        params RoleAction[] actions)
    {
        var context = await stateResolver.Resolve(instance, CancellationToken.None);
        return await GetAllowedActions(instance, context, evaluationMode, actions);
    }

    public async Task<Domain_Action[]> GetAllowedActions(WorkflowInstance instance, ObjectContext context,
        RightsEvaluationMode evaluationMode, params RoleAction[] actions)
    {
        var roles = evaluationMode switch
        {
            RightsEvaluationMode.RealUser => await GetRealUserRoles(instance),
            _ => await GetRequestContextRoles(instance, context)
        };
        var instanceRoleNames = (await GetInstanceRoles(instance)).Select(role => role!.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        HashSet<string>? catalogueIsoPo = null;
        if (catalogueAccess != null)
            catalogueIsoPo = await catalogueAccess.GetRegisterViewAllRoleNames();
        var roleActions = GetAllowedActions(instance, context, roles, actions, instanceRoleNames, catalogueIsoPo);
        return GetAllowedActions(instance, context, roleActions);
    }

    private Domain_Action[] GetAllowedActions(WorkflowInstance instance, ObjectContext context,
        Domain_Action[] actions)
    {
        var definition = modelService.WorkflowDefinitions[instance.WorkflowDefinition];
        var activeSteps = modelService.GetActiveSteps(instance, context);
        // Check deadlines after resolving persistent steps so parent deadlines also apply to completed children.
        return actions.Where(a => a.Type == RoleAction.View || a.Steps.Length == 0 || modelService
            .GetAvailableStepsForAction(instance, a, activeSteps, context)
            .Any(name => !definition.AllSteps.Get(name).HasPassedHardDeadline(context))).ToArray();
    }

    public async Task<bool> CanAny(string workflowDefinition, params RoleAction[] actions)
        => (await GetAllowedActions(workflowDefinition, actions)).Any();

    public Task<Domain_Action[]> GetAllowedFormActions(
        WorkflowInstance instance,
        string form,
        params RoleAction[] actions)
        => GetAllowedFormActions(instance, form, RightsEvaluationMode.RequestContext, actions);

    public async Task<Domain_Action[]> GetAllowedFormActions(
        WorkflowInstance instance,
        string form,
        RightsEvaluationMode evaluationMode,
        params RoleAction[] actions)
    {
        var allowed = await GetAllowedActions(instance, evaluationMode, actions);
        return allowed.Where(f => f.MatchesForm(form)).ToArray();
    }

    public Task<bool> Can(WorkflowInstance instance, RoleAction action, string? form = null)
        => Can(instance, [action], RightsEvaluationMode.RequestContext, form);

    public async Task<Dictionary<string, QuestionStatus>> GetQuestionStatus(WorkflowInstance instance, Form form,
        IEnumerable<PropertyDefinition>? questions = null, ObjectContext? context = null)
        => modelService.GetQuestionStatus(instance, form,
            await GetAllowedActions(instance, RoleAction.ViewHidden), questions, context);

    public async Task<bool> Can(
        WorkflowInstance instance,
        RoleAction[] actions,
        RightsEvaluationMode evaluationMode,
        string? form = null)
    {
        var allowedActions = await GetAllowedActions(instance, evaluationMode, actions);
        return allowedActions.Any(f => form == null || f.MatchesForm(form));
    }

    public async Task<bool> Can(RoleAction action, CancellationToken ct = default)
    {
        if (action is RoleAction.AccessGlobalAdminTools or RoleAction.ImpersonateUsers)
            return await RealUserHasBaselineGlobalAction(action, ct);

        var globalUserRoles = (await GetGlobalUserRoles())
            .Select(role => modelService.Roles.GetValueOrDefault(role)).OfType<Role>();
        return GetRoleActionTypes(globalUserRoles).Contains(action);
    }

    private async Task<bool> RealUserHasBaselineGlobalAction(RoleAction action, CancellationToken ct)
    {
        var realUser = await userService.GetRealUser(ct);
        if (realUser == null)
            return false;

        var assignedRoles = (await userService.GetRoles(realUser, ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var baselineRoles = modelService.BaselineGlobalRoles.Where(role => assignedRoles.Contains(role.Name));
        return GetRoleActionTypes(baselineRoles).Contains(action);
    }

    private static IEnumerable<RoleAction> GetRoleActionTypes(IEnumerable<Role> roles) =>
        roles.SelectMany(role => role.Actions).Select(action => action.Type);

    public Task EnsureAuthorizedForAction(WorkflowInstance instance, RoleAction action, string? form = null)
        => EnsureAuthorizedForAction(instance, [action], RightsEvaluationMode.RequestContext, form);

    public Task EnsureAuthorizedForAction(WorkflowInstance instance, RoleAction[] actions)
        => EnsureAuthorizedForAction(instance, actions, RightsEvaluationMode.RequestContext);

    public async Task EnsureAuthorizedForAction(
        WorkflowInstance instance,
        RoleAction[] actions,
        RightsEvaluationMode evaluationMode,
        string? form = null)
    {
        if (!await Can(instance, actions, evaluationMode, form))
            throw new ForbiddenWorkflowActionException(instance.Id, actions[0], form);
    }

    public async Task EnsureAuthorizedForAction(RoleAction action)
    {
        if (!await Can(action))
            throw new UnauthorizedAccessException();
    }

    public async Task<bool> CanEditProperty(WorkflowInstance instance, string propertyName)
        => (await GetEditablePropertyPaths(instance, [propertyName])).Length > 0;

    public async Task<string[]> GetEditablePropertyPaths(WorkflowInstance instance, IEnumerable<string> propertyNames)
    {
        var definition = modelService.WorkflowDefinitions[instance.WorkflowDefinition];
        var paths = propertyNames.Where(path =>
        {
            var parts = path.Split('.', 2);
            return parts.Length == 1 || definition.Properties.GetOrDefault(parts[0])?.DataType == DataType.Object;
        }).ToArray();
        if (paths.Length == 0)
            return [];

        var realUserEditActions =
            await GetAllowedActions(instance, RightsEvaluationMode.RealUser, RoleAction.Edit);
        if (realUserEditActions.Any(a => a.AllForms.Length == 0 && a.PropertyDefinition == null))
            return paths;

        var allowedEditActions =
            await GetAllowedActions(instance, RightsEvaluationMode.RequestContext, RoleAction.Edit);
        return allowedEditActions.Length == 0
            ? []
            : CanEditProperties(instance, paths, allowedEditActions).Where(p => p.Value).Select(p => p.Key).ToArray();
    }

    public Dictionary<string, bool> CanEditProperties(WorkflowInstance instance,
        IEnumerable<string> propertyNames, Domain_Action[] allowedEditActions)
    {
        var definition = modelService.WorkflowDefinitions[instance.WorkflowDefinition];

        return propertyNames.ToDictionary(
            propertyName => propertyName,
            propertyName =>
            {
                var propertyDefinition = definition.Properties.GetOrDefault(propertyName);
                if (propertyDefinition == null)
                    return false; // Property does not exist in the workflow definition (e.g. a reference)

                if (allowedEditActions.Any(a => a.AllForms.Length == 0 && a.PropertyDefinition == null))
                    return true;

                var formsContainingProperty = definition.Forms
                    .Where(f => f.PropertyDefinitions.Any(p => p.Name == propertyName))
                    .Select(f => f.Name).ToArray();

                if (allowedEditActions.Any(a => formsContainingProperty.Any(f => a.MatchesForm(f))))
                    return true;

                return allowedEditActions.Any(a => a.PropertyDefinition == propertyName);
            });
    }
}