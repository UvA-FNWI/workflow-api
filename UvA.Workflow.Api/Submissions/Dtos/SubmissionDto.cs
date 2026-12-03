using UvA.Workflow.Api.Infrastructure;
using UvA.Workflow.Journaling;
using UvA.Workflow.Submissions;
using UvA.Workflow.WorkflowInstances;
using WorkflowAction = UvA.Workflow.WorkflowModel.Action;

namespace UvA.Workflow.Api.Submissions.Dtos;

public record SubmissionDto(
    string Id,
    string FormName,
    string InstanceId,
    AnswerDto[] Answers,
    DateTime? DateSubmitted,
    FormDto Form,
    RoleAction[] Permissions);

public class SubmissionDtoFactory(
    ArtifactTokenService artifactTokenService,
    ModelService modelService,
    InstanceService instanceService,
    RightsService rightsService,
    IUserService? userService = null)
{
    private readonly AnswerDtoFactory _answerDtoFactory = new(artifactTokenService);

    public async Task<SubmissionDto> CreateAsync(WorkflowInstance inst, Form form,
        FormSubmissionState submissionState,
        Dictionary<string, QuestionStatus>? questionStatuses = null, RoleAction[]? permissions = null,
        WorkflowInstanceHistory? history = null, CancellationToken ct = default)
    {
        if (form.Repeatable)
            history = null;

        var displayNames = await ResolveDisplayNames(history?.Journal, ct);
        var context = await instanceService.CreateFormContext(inst, form, ct);
        questionStatuses ??= modelService.GetQuestionStatus(inst, form, true, context: context);
        var messageActions = form.WorkflowDefinition.MessagesEnabled
            ? await rightsService.GetAllowedActions(inst, RoleAction.ViewMessages, RoleAction.AddMessages)
            : null;

        var dto = Create(inst, form, submissionState, questionStatuses, permissions, history, displayNames, context,
            messageActions);
        return form.Repeatable ? dto with { DateSubmitted = null } : dto;
    }

    public SubmissionDto Create(WorkflowInstance inst, Form form, FormSubmissionState submissionState,
        Dictionary<string, QuestionStatus>? questionStatuses = null, RoleAction[]? permissions = null,
        WorkflowInstanceHistory? history = null, IReadOnlyDictionary<string, string>? displayNames = null,
        ObjectContext? context = null, WorkflowAction[]? messageActions = null)
    {
        context ??= modelService.CreateContext(inst);

        var localization = new WorkflowLocalization(modelService.WorkflowDefinitions[inst.WorkflowDefinition]);
        var answers = questionStatuses == null ? [] : Answer.Create(inst, form, questionStatuses);
        return new(form.Name,
            form.Name,
            inst.Id,
            answers.Select(a =>
                    _answerDtoFactory.Create(a,
                        a.IsVisible ? CreateChanges(inst, form, a, history, displayNames) : null))
                .Select(localization.Apply)
                .ToArray(),
            submissionState.DateSubmitted,
            localization.Apply(FormDto.Create(form, context, inst.Id, messageActions)),
            permissions ?? []
        );
    }

    public async Task<IReadOnlyDictionary<string, string>> ResolveDisplayNames(InstanceJournalEntry? journal,
        CancellationToken ct)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (userService == null || journal?.PropertyChanges is not { Length: > 0 })
            return names;

        var userNames = journal.PropertyChanges.Select(c => c.ModifiedBy)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var users = await userService.GetUsers(userNames, ct);
        foreach (var userName in userNames)
            names[userName] = users.TryGetValue(userName, out var user) && !string.IsNullOrWhiteSpace(user.DisplayName)
                ? user.DisplayName
                : userName;

        return names;
    }

    private AnswerChangeGroupDto[]? CreateChanges(WorkflowInstance inst, Form form, Answer answer,
        WorkflowInstanceHistory? history,
        IReadOnlyDictionary<string, string>? displayNames)
    {
        if (history?.Journal?.PropertyChanges is not { Length: > 0 })
            return null;

        var groupedHistory = AnswerChangeHistory.For(
            history.Journal.PropertyChanges,
            answer.QuestionName,
            form.PropertyName,
            FormSubmissionState.GetSubmissionEventIds(form),
            history.EventLogs,
            modelService.WorkflowDefinitions[inst.WorkflowDefinition],
            inst.GetProperty(form.PropertyName, answer.QuestionName));
        if (groupedHistory.Length == 0)
            return null;

        var question = modelService.GetProperty(inst, form.PropertyName, answer.QuestionName);
        return groupedHistory.Select(group => new AnswerChangeGroupDto(
            group.VersionNumber,
            group.Changes.Select(change => new AnswerChangeDto(
                question == null ? null : Answer.GetValue(question, change.Value),
                change.ChangedAt,
                change.ChangedBy == null
                    ? null
                    : displayNames?.GetValueOrDefault(change.ChangedBy) ?? change.ChangedBy)).ToArray())).ToArray();
    }
}