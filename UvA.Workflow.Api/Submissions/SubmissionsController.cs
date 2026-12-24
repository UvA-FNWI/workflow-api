using System.Text.Json;
using UvA.Workflow.Api.Infrastructure;
using UvA.Workflow.Api.Submissions.Dtos;
using UvA.Workflow.Api.WorkflowInstances.Dtos;
using UvA.Workflow.Infrastructure;
using UvA.Workflow.Submissions;
using UvA.Workflow.WorkflowModel;
using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.Api.Submissions;

public class SubmissionsController(
    IUserService userService,
    ModelService modelService,
    RightsService rightsService,
    SubmissionService submissionService,
    WorkflowInstanceService workflowInstanceService,
    SubmissionDtoFactory submissionDtoFactory,
    WorkflowInstanceDtoFactory workflowInstanceDtoFactory,
    IAnswerService answerService,
    DummyAnswerGenerator dummyAnswerGenerator,
    InstanceService instanceService) : ApiControllerBase
{
    [HttpGet("{instanceId}/{submissionId}")]
    public async Task<ActionResult<SubmissionDto>> GetSubmission(string instanceId, string submissionId,
        [FromQuery] int? version = null,
        CancellationToken ct = default)
    {
        var (instance, submissionState, form, _) =
            await workflowInstanceService.GetSubmissionContext(instanceId, submissionId, version, ct);

        if (version is not null)
        {
            // Historical values use current roles and snapshot conditions, with no editing or live change history.
            var currentInstance = (await workflowInstanceService.GetSubmissionContext(instanceId, submissionId,
                ct: ct)).Instance;
            var historicalActions = await rightsService.GetAllowedHistoricalActions(currentInstance, instance,
                RoleAction.View, RoleAction.ViewHidden);
            if (!historicalActions.Any(a => a.Type == RoleAction.View && a.MatchesForm(form.Name)))
                throw new ForbiddenWorkflowActionException(instance.Id, RoleAction.View, form.Name);
            var context = await instanceService.CreateFormContext(instance, form, ct);
            return Ok(submissionDtoFactory.Create(instance, form, submissionState,
                modelService.GetQuestionStatus(instance, form, historicalActions, context: context), permissions: [],
                context: context));
        }

        // Unsubmitted and repeatable forms use the live submit permissions.
        await rightsService.EnsureAuthorizedForAction(instance,
            form.Repeatable || submissionState.DateSubmitted == null ? RoleAction.Submit : RoleAction.View, form.Name);
        var permissions =
            await rightsService.GetAllowedActionsForForm(instance, form, RoleAction.ViewAdminTools, RoleAction.Edit);
        var history = await workflowInstanceService.GetInstanceHistory(instanceId, ct);
        var dto = await submissionDtoFactory.CreateAsync(instance, form, submissionState,
            await instanceService.GetQuestionStatus(instance, form, ct), permissions.Select(p => p.Type).ToArray(),
            history, ct);
        return Ok(dto);
    }

    [HttpPost("{instanceId}/{submissionId}")]
    public async Task<ActionResult<SubmitSubmissionResult>> SubmitSubmission(string instanceId, string submissionId,
        CancellationToken ct)
    {
        var user = await userService.GetCurrentUser(ct);
        if (user == null)
            return Unauthorized();

        var context = await workflowInstanceService.GetSubmissionContext(instanceId, submissionId, null, ct);
        var (instance, _, form, _) = context;

        await rightsService.EnsureAuthorizedForAction(instance, RoleAction.Submit, form.Name);
        var permissions =
            await rightsService.GetAllowedActionsForForm(instance, form, RoleAction.ViewAdminTools, RoleAction.Edit);

        var realUser = await userService.GetRealUser(ct);
        if (realUser == null)
            throw new Exception("Could not resolve real user");

        var result = await submissionService.SubmitSubmission(context, realUser, ct);
        var history = await workflowInstanceService.GetInstanceHistory(instance.Id, ct);
        var submissionDto = await submissionDtoFactory.CreateAsync(instance, form, result.SubmissionState,
            await instanceService.GetQuestionStatus(instance, form, ct), permissions.Select(p => p.Type).ToArray(),
            history, ct);

        var localization = new WorkflowLocalization(modelService.WorkflowDefinitions[instance.WorkflowDefinition]);
        if (!result.Success)
            return UnprocessableEntity(new SubmitSubmissionResult(submissionDto, null,
                result.Errors.Select(localization.Apply).ToArray(), false));

        var updatedInstanceDto = await workflowInstanceDtoFactory.Create(instance, ct);

        return Ok(new SubmitSubmissionResult(submissionDto, updatedInstanceDto,
            EffectResult: localization.Apply(result.EffectResult)));
    }

    [HttpPost("{instanceId}/{submissionId}/DummyData")]
    public async Task<ActionResult<SubmissionDto>> GenerateDummyData(string instanceId, string submissionId,
        CancellationToken ct)
    {
        await rightsService.EnsureAuthorizedForAction(RoleAction.ImpersonateRoles);

        var (instance, submissionState, form, _) =
            await workflowInstanceService.GetSubmissionContext(instanceId, submissionId, null, ct);

        // Generated answers can make additional pages and questions visible.
        var filledQuestionIds = new HashSet<string>();
        bool anyNewVisibleQuestions;
        var lastGeneratedDate = DateTime.Now;

        do
        {
            anyNewVisibleQuestions = false;
            var context = await instanceService.CreateFormContext(instance, form, ct);
            var formContext = form.GetContext(context);
            var questions = form.GetCurrentPages()
                .Where(page => page.Condition.IsMet(formContext))
                .SelectMany(page => page.Questions)
                .Distinct();
            var questionStatus = await rightsService.GetQuestionStatus(instance, form, questions, context);

            foreach (var (questionName, status) in questionStatus.Where(q => q.Value.IsVisible))
            {
                if (filledQuestionIds.Contains(questionName)) continue;

                var question = modelService.GetProperty(instance, form.PropertyName, questionName);
                if (question == null) continue;

                var existingAnswer = instance.GetProperty(form.PropertyName, questionName);
                if (existingAnswer != null && !existingAnswer.IsBsonNull && existingAnswer != string.Empty) continue;

                if (question.DataType == DataType.User)
                {
                    var currentUser = await userService.GetCurrentUser(ct);
                    if (currentUser != null)
                    {
                        var userObject = new
                        {
                            userName = currentUser.UserName,
                            displayName = currentUser.DisplayName,
                            email = currentUser.Email
                        };
                        var userElement = question.IsArray
                            ? JsonSerializer.SerializeToElement(new[] { userObject })
                            : JsonSerializer.SerializeToElement(userObject);
                        await answerService.SaveAnswer(
                            new QuestionContext(instance, submissionState, form, question), userElement, ct);
                        filledQuestionIds.Add(questionName);
                        anyNewVisibleQuestions = true;
                    }

                    continue;
                }

                if (question is FilePropertyDefinition fileQuestion)
                {
                    if (!question.IsRequired) continue;

                    var dummyFile = dummyAnswerGenerator.GenerateFile(fileQuestion, instance.Id);
                    await answerService.SaveArtifact(
                        new QuestionContext(instance, submissionState, form, question), dummyFile, ct);
                    filledQuestionIds.Add(questionName);
                    anyNewVisibleQuestions = true;
                    continue;
                }

                if (question is ReferencePropertyDefinition referenceQuestion)
                {
                    if (!question.IsRequired || referenceQuestion.WorkflowDefinition == null) continue;

                    // Same choice source as the UI picker; skip when no instances match (like empty choice enums)
                    var choices = (await instanceService.GetPossibleChoices(instance, referenceQuestion, ct)).ToList();
                    if (choices.Count == 0) continue;

                    var referenceId = choices[Random.Shared.Next(choices.Count)].Id;
                    var referenceElement = question.IsArray
                        ? JsonSerializer.SerializeToElement(new[] { referenceId })
                        : JsonSerializer.SerializeToElement(referenceId);
                    await answerService.SaveAnswer(
                        new QuestionContext(instance, submissionState, form, question), referenceElement, ct);
                    filledQuestionIds.Add(questionName);
                    anyNewVisibleQuestions = true;
                    continue;
                }

                var dummyAnswer = dummyAnswerGenerator.Generate(question, status, lastGeneratedDate);

                if (dummyAnswer == null) continue;

                if (question.DataType is DataType.DateTime or DataType.Date
                    && dummyAnswer.Value.GetString() is { } dateStr
                    && DateTime.TryParse(dateStr, out var parsedDate))
                {
                    lastGeneratedDate = parsedDate;
                }

                await answerService.SaveAnswer(
                    new QuestionContext(instance, submissionState, form, question), dummyAnswer, ct);

                filledQuestionIds.Add(questionName);
                anyNewVisibleQuestions = true;
            }
        } while (anyNewVisibleQuestions);

        var permissions =
            await rightsService.GetAllowedActionsForForm(instance, form, RoleAction.ViewAdminTools, RoleAction.Edit);
        var history = await workflowInstanceService.GetInstanceHistory(instance.Id, ct);
        var updatedSubmission = await submissionDtoFactory.CreateAsync(instance, form, submissionState,
            await instanceService.GetQuestionStatus(instance, form, ct),
            permissions.Select(p => p.Type).ToArray(), history, ct);

        return Ok(updatedSubmission);
    }
}