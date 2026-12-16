using UvA.Workflow.Api.Submissions.Dtos;
using UvA.Workflow.Api.Users.Dtos;
using UvA.Workflow.Api.WorkflowDefinitions.Dtos;
using UvA.Workflow.Events;
using UvA.Workflow.Pdf;
using UvA.Workflow.Submissions;
using UvA.Workflow.Users;
using UvA.Workflow.Versioning;
using UvA.Workflow.WorkflowModel;
using UvA.Workflow.WorkflowModel.Conditions;
using WorkflowAction = UvA.Workflow.WorkflowModel.Action;

namespace UvA.Workflow.Api.WorkflowInstances.Dtos;

public class WorkflowInstanceDtoFactory(
    InstanceService instanceService,
    ModelService modelService,
    SubmissionDtoFactory submissionDtoFactory,
    RightsService rightsService,
    IStepVersionService stepVersionService,
    StepProgressResolver stepProgressResolver,
    WorkflowInstanceService workflowInstanceService,
    FunctionAssignmentStaffResolver functionAssignmentStaffResolver,
    ILogger<WorkflowInstanceDtoFactory> logger,
    UndoService undoService,
    IUserRepository userRepository)
{
    /// <summary>
    /// Creates a WorkflowInstanceDto from a WorkflowInstance domain entity
    /// </summary>
    public async Task<WorkflowInstanceDto> Create(WorkflowInstance instance, CancellationToken ct,
        bool includeFieldMessages = true)
    {
        var workflowDefinition = modelService.WorkflowDefinitions[instance.WorkflowDefinition];
        var viewerRoles = await rightsService.GetViewerRoles(instance, ct);
        var visibleCards = workflowDefinition.InfoCards
            .Where(card => card.IsVisibleToRoles(viewerRoles) &&
                           (card.Type != InfoCardType.Messages || workflowDefinition.MessagesEnabled))
            .ToArray();
        var context = await instanceService.CreateContext(instance,
            workflowDefinition.PermissionAndStepLookups
                .Concat(workflowDefinition.Steps.SelectMany(step => step.Lookups))
                .Concat(visibleCards.SelectMany(card => card.Properties))
                .Concat(workflowDefinition.InstanceTitleTemplate?.Properties ?? [])
                .Concat(workflowDefinition.Fields.SelectMany(field =>
                    field.Properties.Concat(field.Condition?.Properties ?? []))), ct);
        BilingualString? stopMessage = null;
        if (context.WorkflowStopped)
        {
            var stopContext = context.WithValues([]);
            await instanceService.Enrich(workflowDefinition, [stopContext],
                workflowDefinition.StopWhen?.MessageLookups ?? [], ct, replaceStep: false);
            stopMessage = StepProgressResolver.ResolveProgress(workflowDefinition, instance.CurrentStep, stopContext)
                .Text;
        }

        var actions = await instanceService.GetAllowedActions(instance, ct, context);
        var pinnedActions = actions.Where(action => action.Action.Steps.Length == 0 &&
                                                    action.Action.Type is RoleAction.Submit or RoleAction.Execute)
            .ToArray();
        var submissions = (await instanceService.GetAllowedSubmissions(instance, ct, context: context)).ToArray();
        var permissions = await rightsService.GetAllowedActions(instance, context, RightsEvaluationMode.RequestContext,
            RoleAction.ViewAdminTools, RoleAction.Edit, RoleAction.ViewCorrespondence, RoleAction.ViewHistory,
            RoleAction.AddMessages, RoleAction.ViewMessages, RoleAction.ExportInstancePdf);
        var messageActions = includeFieldMessages && workflowDefinition.MessagesEnabled ? permissions : null;
        // Both admin-tool and impersonation visibility are evaluated against the real user (ignoring any
        // active impersonation); resolve them in a single pass over the instance's roles.
        var realUserActions = await rightsService.GetAllowedActions(
            instance,
            context,
            RightsEvaluationMode.RealUser,
            RoleAction.ViewAdminTools,
            RoleAction.ImpersonateRoles);
        var canUseAdminTools = realUserActions.Any(a => a.Type == RoleAction.ViewAdminTools);
        var canImpersonate = realUserActions.Any(a => a.Type == RoleAction.ImpersonateRoles);
        var currentStep = modelService.GetCurrentStep(instance, context)?.Name;
        var activeSteps = modelService.GetActiveSteps(instance, context).ToHashSet();
        var displayContext = context.WithValues(new Dictionary<Lookup, object?> { ["CurrentStep"] = currentStep });
        displayContext.ComputeProperties(workflowDefinition);
        var current = modelService.GetCurrentStep(instance, context);
        if (current != null)
            displayContext.Values["CurrentStep"] = current.Import != null
                ? context.ImportedSteps.GetValueOrDefault(current.Name) is { } owner &&
                  await rightsService.Can(owner.Instance, RoleAction.View)
                    ? owner.Step.DisplayTitle
                    : new BilingualString("Shared step", "Gedeelde stap")
                : current.DisplayTitle;

        // Answer corrections need the full log to evaluate each edit before later undo operations.
        var answerHistory = await workflowInstanceService.GetInstanceHistory(instance.Id, ct);
        var effectiveHistory = answerHistory with
        {
            EventLogs = EventHistory.Project(answerHistory.EventLogs).ToList()
        };
        var displayNames = await submissionDtoFactory.ResolveDisplayNames(effectiveHistory.Journal, ct);
        Dictionary<string, StepVersions> stepVersionsMap;
        try
        {
            stepVersionsMap = stepVersionService.GetStepVersions(instance, effectiveHistory) ?? [];
        }
        catch (StepVersionHistoryUnavailableException ex)
        {
            logger.LogWarning(ex, "Omitting attempt history for instance {InstanceId}: {Reason}", instance.Id,
                ex.Message);
            stepVersionsMap = [];
        }

        var currentVersionPermissions = (await rightsService.GetAllowedActions(instance, context,
                RightsEvaluationMode.RequestContext, RoleAction.View, RoleAction.ViewHidden))
            .Concat(permissions.Where(action => action.Type == RoleAction.Edit)).ToArray();
        var versionContexts = stepVersionsMap.Values
            .SelectMany(versions => versions.Current == null
                ? versions.History
                : versions.History.Append(versions.Current))
            .ToDictionary(version => version, version =>
            {
                var snapshot = version.FrozenAt is { } frozenAt
                    ? effectiveHistory.GetInstanceAt(instance, frozenAt, modelService)
                    : instance;
                return (Snapshot: snapshot, Context: modelService.CreateContext(snapshot));
            });
        var versionPermissions = await rightsService.GetAllowedHistoricalViewActions(instance,
            versionContexts.Where(entry => entry.Key.FrozenAt != null)
                .Select(entry => entry.Value.Snapshot).ToArray());
        versionPermissions[instance] = currentVersionPermissions;

        var submissionContext = context.WithValues([]);
        await instanceService.Enrich(
            new[]
            {
                new EnrichmentBatch(workflowDefinition, [submissionContext],
                    submissions.SelectMany(s => InstanceService.GetFormLookups(s.Form)))
            }.Concat(versionContexts.Select(entry => new EnrichmentBatch(workflowDefinition,
                [entry.Value.Context], entry.Key.Submissions
                    .Select(member => modelService.GetForm(instance, member.FormName))
                    .Where(form => versionPermissions[entry.Value.Snapshot].Any(action =>
                        action.Type == RoleAction.View && action.MatchesForm(form.Name)))
                    .SelectMany(form => InstanceService.GetFormLookups(form))))),
            ct, replaceStep: false);
        var submissionDtos = submissions.Select(s =>
        {
            var dto = submissionDtoFactory.Create(instance, s.Form, s.SubmissionState, s.QuestionStatus,
                permissions.Where(p => p.MatchesForm(s.Form.Name)).Select(p => p.Type).ToArray(),
                answerHistory, displayNames, submissionContext, messageActions);
            return dto with
            {
                Form = dto.Form with { Step = StepVersionService.ResolveFormStep(workflowDefinition, s.Form)?.Name }
            };
        }).ToArray();
        var stepVersionDtos = new Dictionary<string, StepVersionsDto>();
        foreach (var (name, versions) in stepVersionsMap)
            stepVersionDtos[name] = new StepVersionsDto(
                versions.Current == null
                    ? null
                    : CreateStepVersionDto(versions.Current, versionContexts[versions.Current].Snapshot,
                        versionContexts[versions.Current].Context, answerHistory, displayNames,
                        versionPermissions[versionContexts[versions.Current].Snapshot], messageActions),
                versions.History.Select(version =>
                    CreateStepVersionDto(version, versionContexts[version].Snapshot, versionContexts[version].Context,
                        answerHistory, displayNames, versionPermissions[versionContexts[version].Snapshot])).ToList());
        var actionSteps = actions.SelectMany(action => action.DisplaySteps ?? []).ToHashSet();
        var steps = await Task.WhenAll(workflowDefinition.Steps
            .Where(s => s.IsVisible(context))
            .Select(s => CreateStepDto(s, instance, stepVersionDtos, context, activeSteps,
                effectiveHistory.EventLogs, submissionDtos, actionSteps, ct)));

        var editActions = permissions.Where(a => a.Type == RoleAction.Edit).ToArray();
        var canEditByProperty = rightsService.CanEditProperties(
            instance,
            workflowDefinition.EditableRelatedUsers.Select(r => r.Property),
            editActions);
        var infoCardCandidates = visibleCards.Where(card =>
            card.Type != InfoCardType.Messages || permissions.Any(action => action.Type == RoleAction.ViewMessages));
        var infoCards = (await Task.WhenAll(infoCardCandidates
                .Select(card => CreateInfoCard(workflowDefinition, card, displayContext, canEditByProperty, ct))))
            .OfType<InfoCardDto>()
            .ToArray();
        var fields = CreateFields(workflowDefinition, displayContext);
        var relatedScreens = GetRelatedScreens(instance, context);
        var showParentInChrome = await instanceService.ShouldShowParentInChrome(instance, ct);
        DocumentVersionReleaseDto[]? documentVersionReleases = null;
        if (workflowDefinition.IsDocumentVersionsEnabled)
        {
            var releasedEvent = workflowDefinition.DocumentVersions!.ReleasedEvent;
            var releaseUsers = await ResolveDocumentReleaseUsers(answerHistory, releasedEvent, ct);
            var rows = ApplicationPdfMetadataBuilder.BuildDocumentVersionHistory(
                instance,
                displayContext,
                workflowDefinition,
                answerHistory,
                releaseUsers);
            documentVersionReleases = rows
                .Select(row => new DocumentVersionReleaseDto(
                    ParseMajorVersion(row.VersionLabel),
                    row.VersionLabel,
                    row.ReleaseNote,
                    row.ReleasedAt,
                    row.Approver))
                .ToArray();
        }

        var ownedStepIds = GetOwnedStepIds(steps).ToHashSet();
        var previewableForms = (await rightsService.GetPreviewableForms(instance, ct)).Select(preview =>
        {
            var (form, label) = preview;
            var step = StepVersionService.ResolveFormStep(workflowDefinition, form)?.Name;
            return new PreviewableFormDto(form.Name, form.DisplayName,
                step != null && ownedStepIds.Contains(step) ? step : null, label);
        }).ToArray();
        return new WorkflowInstanceDto(
            instance.Id,
            workflowDefinition.InstanceTitleTemplate?.Apply(displayContext),
            WorkflowDefinitionDto.Create(modelService.WorkflowDefinitions[instance.WorkflowDefinition]),
            currentStep,
            instance.ParentId,
            actions.Except(pinnedActions).Select(ActionDto.Create).ToArray(),
            pinnedActions.Select(action => ActionDto.Create(action) with { Steps = [], AutoOpenForm = false })
                .ToArray(),
            fields,
            steps,
            submissionDtos,
            permissions.Where(a => a.AllForms.Length == 0 && a.PropertyDefinition == null).Select(a => a.Type)
                .Distinct().ToArray(),
            canUseAdminTools,
            canImpersonate,
            viewerRoles,
            infoCards,
            relatedScreens,
            previewableForms,
            showParentInChrome,
            context.WorkflowStopped,
            stopMessage,
            DocumentVersionReleases: documentVersionReleases
        );
    }

    private static int ParseMajorVersion(string versionLabel)
    {
        var major = versionLabel.Split('.', 2)[0];
        return int.TryParse(major, out var value) ? value : 0;
    }

    private async Task<IReadOnlyDictionary<string, User>> ResolveDocumentReleaseUsers(
        WorkflowInstanceHistory history,
        string releasedEvent,
        CancellationToken ct)
    {
        var ids = history.EventLogs
            .Where(log => log.EventId == releasedEvent &&
                          log.Operation is EventLogOperation.Create or EventLogOperation.Update)
            .Select(log => log.ExecutedBy)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (ids.Count == 0)
            return new Dictionary<string, User>();

        var users = await userRepository.GetByIds(ids, ct);
        return users.ToDictionary(user => user.Id);
    }

    private RelatedScreenDto[] GetRelatedScreens(WorkflowInstance instance, ObjectContext context)
        => modelService.WorkflowDefinitions.Values
            .SelectMany(definition => definition.Screens
                .Where(screen => screen.Relation == instance.WorkflowDefinition &&
                                 (screen.Condition == null || screen.Condition.IsMet(context)))
                .Select(screen => new RelatedScreenDto(
                    screen.WorkflowDefinition ?? definition.Name,
                    screen.Name,
                    screen.Title ?? definition.DisplayTitle,
                    screen.MatchProperty)))
            .ToArray();

    private static IEnumerable<string> GetOwnedStepIds(StepDto[] steps)
        => steps.Where(step => step.ImportStatus == null)
            .SelectMany(step => GetOwnedStepIds(step.Children ?? []).Prepend(step.Id));

    private static FieldDto[] CreateFields(WorkflowDefinition workflowDefinition, ObjectContext context)
    {
        var result = new List<FieldDto>();
        foreach (var field in workflowDefinition.Fields)
        {
            if (!field.Condition.IsMet(context))
                continue;

            var obj = field.GetValue(context);
            if (obj is object[] arr && arr.Length == 1)
                obj = arr[0];
            result.Add(new FieldDto(field.Property, field.DisplayTitle, obj, field.IsHighlighted ?? false,
                field.Order));
        }

        if (workflowDefinition.DocumentVersions is { } documentVersions)
            AppendDocumentVersionFields(result, workflowDefinition, context, documentVersions);

        return result.ToArray();
    }

    private static void AppendDocumentVersionFields(
        List<FieldDto> fields,
        WorkflowDefinition workflowDefinition,
        ObjectContext context,
        DocumentVersionsConfiguration settings)
    {
        foreach (var propertyName in new[]
                 {
                     settings.ReleaseLogProperty,
                     settings.VersionLabelProperty,
                     settings.ReleasedMajorProperty,
                     settings.WorkingMinorProperty,
                 })
        {
            if (fields.Any(field => field.Key == propertyName)) continue;
            if (!workflowDefinition.Properties.TryGetValue(propertyName, out var property)) continue;

            var value = context.Get(propertyName);
            fields.Add(new FieldDto(propertyName, property.DisplayName, value, false, null));
        }
    }

    /// <summary>
    /// Creates a StepDto with versions from the map, recursively handling child steps
    /// </summary>
    private async Task<StepDto> CreateStepDto(
        Step step,
        WorkflowInstance instance,
        Dictionary<string, StepVersionsDto> stepVersionsMap,
        ObjectContext context,
        HashSet<string> activeSteps,
        IReadOnlyList<InstanceEventLogEntry> effectiveEventLogs,
        SubmissionDto[] visibleSubmissions,
        HashSet<string> actionSteps,
        CancellationToken ct)
    {
        var isActive = activeSteps.Contains(step.Name);
        if (step.Import != null)
            return await CreateImportedStepDto(step, instance, context, isActive, ct);
        var workflowDef = modelService.WorkflowDefinitions[instance.WorkflowDefinition];
        var deadline = GetDeadline(step, context, activeSteps);
        var headerStatus = HasPassedDeadline(step, context, activeSteps)
            ? new StepHeaderStatusDto(StepHeaderPillType.Error, null)
            : stepProgressResolver.ResolveHeader(step, context);

        var versionDtos = stepVersionsMap.GetValueOrDefault(step.Name);

        var subtree = Descendants(step, context).Select(s => s.Name).ToHashSet();
        // The summary follows live view rules; attempt membership is kept separately in Versions.
        var displayedSubmissions = visibleSubmissions.Where(s =>
            s.Form.Step != null && subtree.Contains(s.Form.Step)).ToList();

        var children = step.Children.Length != 0
            ? await Task.WhenAll(step.Children
                .Where(s => s.IsVisible(context))
                .Select(s => CreateStepDto(s, instance, stepVersionsMap, context, activeSteps,
                    effectiveEventLogs, visibleSubmissions, actionSteps, ct)))
            : null;
        // Match the step where the UI displays the submission, which can differ from the action's step.
        // For older forms without an assigned step, keep using the step's submit actions.
        // Forms without questions, such as confirmation dialogs, leave no submission content to show.
        var submissionForms = workflowDef.Forms
            .Where(form => form.Step == step.Name ||
                           form.Step == null && step.Actions.Any(action =>
                               action.Type == RoleAction.Submit && action.AllForms.Contains(form.Name)))
            .Where(form => form.ActualForm.PropertyDefinitions.Any())
            .ToArray();
        var submissionEventIds = submissionForms
            .SelectMany(FormSubmissionState.GetSubmissionEventIds)
            .ToHashSet();
        var hasSubmission = submissionForms.Any(form =>
                                FormSubmissionState.Resolve(instance, form, workflowDef).IsSubmitted) ||
                            effectiveEventLogs.Any(log =>
                                submissionEventIds.Contains(log.EventId) &&
                                log.Operation is EventLogOperation.Create or EventLogOperation.Update);
        // Hard deadlines end the submission expectation, including inherited deadlines.
        var expectsSubmission = isActive && !step.HasPassedHardDeadline(context) && step.Actions
            .Where(action => action.Type == RoleAction.Submit && action.Condition.IsMet(context))
            .SelectMany(action => action.AllForms)
            .Distinct()
            .Select(formName => modelService.GetForm(instance, formName))
            .Any(form => !FormSubmissionState.Resolve(instance, form, workflowDef).IsSubmitted);
        UndoCandidateDto? undoCandidate = null;
        if (step.ParentStep == null &&
            await undoService.GetCandidate(instance, step.Name, effectiveEventLogs)
                is { OperationMetadata: { } operation } root)
        {
            var candidateStep = workflowDef.AllSteps.FirstOrDefault(s => s.Name == operation.Step);
            var form = operation.Type == OperationType.FormSubmission
                ? modelService.TryGetForm(instance, operation.Source)
                : null;
            var sourceTitle = operation.Type switch
            {
                OperationType.FormSubmission =>
                    form?.Title ?? form?.ActualForm.Title ?? form?.ActualForm.Name ?? operation.Source,
                OperationType.ExecuteAction => candidateStep?.Actions.FirstOrDefault(action =>
                    action.Type == RoleAction.Execute && action.Name == operation.Source)?.Label ?? operation.Source,
                _ => operation.Source
            };
            undoCandidate = new UndoCandidateDto(operation.Type,
                candidateStep?.DisplayTitle ?? operation.Step,
                sourceTitle,
                root.Timestamp,
                operation.Id);
        }

        var isAvailable =
            isActive || step.HasEnded(context) ||
            // Reached attempts remain inspectable while progression temporarily makes the step inactive.
            versionDtos?.Current != null || versionDtos?.History.Count > 0 ||
            // Submission history can exist even when this viewer cannot see its answers.
            displayedSubmissions.Count != 0 || hasSubmission || actionSteps.Contains(step.Name) ||
            // Expired steps must still show their deadline explanation.
            deadline is { IsPassed: true } or { Message: not null } ||
            // Grouping steps must open to expose available children.
            children?.Any(child => child.IsAvailable) == true;

        return new StepDto(
            step.Name,
            step.DisplayTitle,
            step.Icon,
            step.EndEvent,
            step.GetEndDate(instance, workflowDef, context),
            deadline,
            children,
            headerStatus,
            step.ResultsType,
            expectsSubmission,
            hasSubmission,
            step.HierarchyMode,
            step.ChildrenLayout,
            versionDtos,
            undoCandidate,
            displayedSubmissions,
            IsAvailable: isAvailable,
            IsActive: isActive,
            Group: SectionGroups.ResolveId(step.Group)
        );
    }

    private async Task<StepDto> CreateImportedStepDto(Step step, WorkflowInstance instance,
        ObjectContext context, bool isActive, CancellationToken ct)
    {
        var owner = context.ImportedSteps.GetValueOrDefault(step.Name);
        var canView = owner != null && await rightsService.Can(owner.Instance, RoleAction.View);
        if (!canView)
            return new StepDto(step.Name, new BilingualString("Shared step", "Gedeelde stap"), null, null,
                step.GetEndDate(instance, modelService.WorkflowDefinitions[instance.WorkflowDefinition], context),
                null, null, null, StepResultsType.Normal, false, false,
                IsActive: isActive,
                ImportStatus: owner == null ? StepImportStatus.Unavailable : StepImportStatus.Restricted,
                Group: SectionGroups.ResolveId(step.Group));

        var source = owner!;
        var active = modelService.GetActiveSteps(source.Instance, source.Context).ToHashSet();
        var descendants = Descendants(source.Step, source.Context).ToArray();
        var stepNames = descendants.Select(child => child.Name).ToHashSet();
        var forms = source.Definition.Forms.Where(form => form.Step != null && stepNames.Contains(form.Step) ||
                                                          form.Step == null && descendants.Any(child =>
                                                              child.Actions.Any(action =>
                                                                  action.Type == RoleAction.Submit &&
                                                                  action.AllForms.Contains(form.Name)))).ToArray();
        var hasSubmission = forms.Where(form => form.ActualForm.PropertyDefinitions.Any())
            .Any(form => FormSubmissionState.Resolve(source.Instance, form, source.Definition).IsSubmitted);
        var expectsSubmission = descendants.Where(child => active.Contains(child.Name) &&
                                                           !child.HasPassedHardDeadline(source.Context))
            .SelectMany(child => child.Actions).Where(action =>
                action.Type == RoleAction.Submit && action.Condition.IsMet(source.Context))
            .SelectMany(action => action.AllForms).Distinct()
            .Select(name => modelService.GetForm(source.Instance, name))
            .Any(form =>
                !FormSubmissionState.Resolve(source.Instance, form, source.Definition)
                    .IsSubmitted);
        var users = step.Import!.Participants
            .SelectMany(property => source.Context.Get(property) switch
            {
                InstanceUser user => [user],
                InstanceUser[] group => group,
                _ => []
            })
            .OfType<InstanceUser>()
            .DistinctBy(user => user.Id)
            .Select(user => new SharedParticipantDto(user.DisplayName)).ToArray();
        return new StepDto(step.Name, source.Step.DisplayTitle, source.Step.Icon, null,
            source.Step.GetEndDate(source.Instance, source.Definition, source.Context),
            GetDeadline(source.Step, source.Context, active), null,
            HasPassedDeadline(source.Step, source.Context, active)
                ? new StepHeaderStatusDto(StepHeaderPillType.Error, null)
                : stepProgressResolver.ResolveHeader(source.Step, source.Context),
            source.Step.ResultsType, expectsSubmission, hasSubmission,
            IsAvailable: true,
            IsActive: isActive,
            ImportedFrom: new ImportedStepSourceDto(source.Instance.Id, source.Step.Name, users),
            ImportStatus: StepImportStatus.Available,
            Group: SectionGroups.ResolveId(source.Step.Group));
    }

    private static DeadlineDto? GetDeadline(Step step, ObjectContext context, HashSet<string> activeSteps)
    {
        var deadline = step.Deadline;
        if (deadline == null)
            return null;

        var isPassed = activeSteps.Contains(step.Name) && !step.HasEnded(context) && deadline.HasPassed(context);
        var message = isPassed && deadline.Type == DeadlineType.Hard
            ? deadline.TextTemplate?.Apply(context)
            : null;

        return new DeadlineDto(step.Deadline?.Evaluate(context), deadline.Type, isPassed, message);
    }

    private static bool HasPassedDeadline(Step step, ObjectContext context, HashSet<string> activeSteps)
        => !step.HasEnded(context) && ((activeSteps.Contains(step.Name) && step.Deadline?.HasPassed(context) == true) ||
                                       step.Children.Where(child => child.Condition.IsMet(context))
                                           .Any(child => HasPassedDeadline(child, context, activeSteps)));

    private static IEnumerable<Step> Descendants(Step step, ObjectContext context)
        => new[] { step }.Concat(step.Children.Where(child => child.Condition.IsMet(context))
            .SelectMany(child => Descendants(child, context)));

    private StepVersionDto CreateStepVersionDto(
        StepVersion stepVersion,
        WorkflowInstance snapshot,
        ObjectContext context,
        WorkflowInstanceHistory answerHistory,
        IReadOnlyDictionary<string, string> displayNames,
        WorkflowAction[] permissions,
        WorkflowAction[]? messageActions = null)
    {
        var historical = stepVersion.FrozenAt != null;
        var editActions = historical ? [] : permissions.Where(action => action.Type == RoleAction.Edit).ToArray();
        var submissions = new List<SubmissionDto>();
        foreach (var member in stepVersion.Submissions)
        {
            var form = modelService.GetForm(snapshot, member.FormName);
            if (!permissions.Any(action => action.Type == RoleAction.View && action.MatchesForm(form.Name)))
                continue;
            // A reset can suppress the event while its submission still belongs to the preceding attempt.
            var submissionState = new FormSubmissionState(FormSubmissionState.GetSubmissionEventIds(form),
                [new InstanceEvent { Id = member.EventId, Date = member.DateSubmitted }],
                member.DateSubmitted);
            var dto = submissionDtoFactory.Create(snapshot, form, submissionState,
                modelService.GetQuestionStatus(snapshot, form, permissions, context: context),
                editActions.Where(a => a.MatchesForm(form.Name)).Select(a => a.Type).ToArray(),
                historical ? null : answerHistory, displayNames, context, historical ? null : messageActions);
            submissions.Add(dto with { Form = dto.Form with { Step = member.Step } });
        }

        return new StepVersionDto
        {
            VersionNumber = stepVersion.VersionNumber,
            CompletionTimestamp = stepVersion.CompletionTimestamp,
            Submissions = submissions
        };
    }

    private async Task<InfoCardDto?> CreateInfoCard(WorkflowDefinition workflowDefinition, InfoCard card,
        ObjectContext context, Dictionary<string, bool> canEditByProperty, CancellationToken ct)
    {
        var type = card.Type!.Value;
        if (type == InfoCardType.Messages)
            return new InfoCardDto(card.Name, card.Title, type);

        if (type == InfoCardType.User)
        {
            var user = context.Get(card.User!) switch
            {
                InstanceUser value => value,
                InstanceUser[] values => values.FirstOrDefault(),
                _ => null
            };
            return new InfoCardDto(
                card.Name,
                card.TitleTemplate!.Apply(context),
                type,
                user == null ? null : new InfoCardUserDto(user.DisplayName, user.Picture),
                card.Fields.Select(field => CreateInfoCardField(workflowDefinition, field, context))
                    .OfType<InfoCardFieldDto>().ToArray(),
                card.EmptyText);
        }

        if (type == InfoCardType.RelatedUsers)
        {
            var groups = new List<RelatedUserGroupDto>();
            foreach (var group in card.Groups)
            {
                var roles = new List<RelatedUserRolesDto>();
                foreach (var relatedUser in group.Users)
                {
                    var role = await CreateRelatedUser(
                        workflowDefinition, relatedUser, group.AllowEditing, context, canEditByProperty, ct);
                    if (role.Users.Length > 0 || role.AllowsAssignment || role.CanEdit)
                        roles.Add(role);
                }

                if (roles.Count > 0)
                    groups.Add(new RelatedUserGroupDto(group.Name, group.Title, roles.ToArray()));
            }

            var items = CreateInfoCardItems(card, context);
            return groups.Count == 0 && items.Length == 0
                ? null
                : new InfoCardDto(card.Name, card.TitleTemplate!.Apply(context), type, Groups: groups.ToArray(),
                    Items: items);
        }

        if (type == InfoCardType.Links)
        {
            var items = CreateInfoCardItems(card, context);
            return items.Length == 0
                ? null
                : new InfoCardDto(card.Name, card.TitleTemplate!.Apply(context), type, Items: items);
        }

        if (type == InfoCardType.Text)
        {
            return new InfoCardDto(card.Name, card.TitleTemplate!.Apply(context), type, Content: card.Content);
        }

        return new InfoCardDto(card.Name, card.TitleTemplate!.Apply(context), type);
    }

    private static InfoCardItemDto[] CreateInfoCardItems(InfoCard card, ObjectContext context) =>
        card.Items.Select(item => InfoCardItemDto.TryCreate(item, context))
            .OfType<InfoCardItemDto>()
            .ToArray();

    private static InfoCardFieldDto? CreateInfoCardField(WorkflowDefinition definition, InfoCardField field,
        ObjectContext context)
    {
        var value = field.GetValue(context);
        ;
        if (value is object[] values)
            value = values.Length == 1 ? values[0] : values;
        return value == null || value is string text && string.IsNullOrWhiteSpace(text) ||
               value is Array { Length: 0 }
            ? null
            : new InfoCardFieldDto(field.DisplayTitle, value, field.GetHref(context), field.Icon);
    }

    private async Task<RelatedUserRolesDto> CreateRelatedUser(WorkflowDefinition workflowDefinition,
        RelatedUser relatedUser, bool allowEditing,
        ObjectContext context, Dictionary<string, bool> canEditByProperty, CancellationToken ct)
    {
        var value = context.Get(relatedUser.Property);
        var users = value is InstanceUser user ? [user] : value as InstanceUser[] ?? [];
        var fromAssignments = await functionAssignmentStaffResolver.ResolveAsync(relatedUser.Property, context, ct);
        if (fromAssignments.Length > 0)
        {
            users = users
                .Concat(fromAssignments)
                .Where(u => u != null)
                .DistinctBy(u => u.Id, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        var genericEmail = workflowDefinition.Roles
            .GetOrDefault(relatedUser.PropertyDefinition?.Name ?? "")
            ?.GenericEmail;
        var usersDto = users.Select(instanceUser =>
        {
            var dto = UserDto.CreateFromInstanceUser(instanceUser);
            return string.IsNullOrWhiteSpace(genericEmail) ? dto : dto with { Email = genericEmail };
        }).ToArray();
        var userProperty = relatedUser.PropertyDefinition as UserPropertyDefinition;
        return new RelatedUserRolesDto(
            relatedUser.Property,
            relatedUser.DisplayTitle,
            usersDto,
            userProperty?.AllowsExternalUsers ?? false,
            !relatedUser.PropertyDefinition?.IsRequired ?? false,
            relatedUser.PropertyDefinition?.IsArray ?? false,
            allowEditing && canEditByProperty.GetValueOrDefault(relatedUser.Property));
    }
}