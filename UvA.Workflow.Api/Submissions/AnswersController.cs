using UvA.Workflow.Api.Infrastructure;
using UvA.Workflow.Api.Submissions.Dtos;
using UvA.Workflow.Api.Users.Dtos;
using UvA.Workflow.Api.WorkflowInstances.Dtos;
using UvA.Workflow.Infrastructure;
using UvA.Workflow.Users;
using UvA.Workflow.Submissions;
using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.Api.Submissions;

public class AnswersController(
    IAnswerService answerService,
    RightsService rightsService,
    SubmissionDtoFactory submissionDtoFactory,
    InstanceService instanceService,
    ModelService modelService,
    IWorkflowInstanceRepository workflowInstanceRepository,
    WorkflowInstanceService workflowInstanceService,
    WorkflowInstanceDtoFactory workflowInstanceDtoFactory) : ApiControllerBase
{
    [HttpDelete("{instanceId}/{submissionId}")]
    public async Task<ActionResult<SubmissionDto>> ClearAnswers(string instanceId, string submissionId,
        CancellationToken ct)
    {
        var context = await answerService.GetSubmissionContext(instanceId, submissionId, ct);
        await EnsureAuthorizedToEdit(context);

        await answerService.ClearAnswers(context, ct);
        var permissions = await rightsService.GetAllowedActionsForForm(context.Instance, context.Form,
            RoleAction.ViewAdminTools, RoleAction.Edit);
        var history = await workflowInstanceService.GetInstanceHistory(context.Instance.Id, ct);
        return Ok(await submissionDtoFactory.CreateAsync(context.Instance, context.Form, context.SubmissionState,
            await instanceService.GetQuestionStatus(context.Instance, context.Form, ct),
            permissions.Select(permission => permission.Type).ToArray(), history, ct));
    }

    [HttpPost("{instanceId}/{submissionId}/{questionName}")]
    public async Task<ActionResult<SaveAnswerResponse>> SaveAnswer(string instanceId, string submissionId,
        string questionName,
        [FromBody] SaveAnswerRequest input, CancellationToken ct)
    {
        var context = await answerService.GetQuestionContext(instanceId, submissionId, questionName, ct);
        await EnsureAuthorizedToEdit(context);

        var externalUserInput = input.ExternalUser is { } eu
            ? new ExternalUserInput(eu.DisplayName, eu.Email, eu.Organization, eu.UserId)
            : null;

        try
        {
            var (value, createdUser) = await answerService.ValidateAndResolveValue(
                context.PropertyDefinition, input.Value, externalUserInput, ct, context);
            var answers = await answerService.SaveAnswer(context, value, ct, createdUser?.UserName);
            var permissions =
                await rightsService.GetAllowedActionsForForm(context.Instance, context.Form, RoleAction.ViewAdminTools,
                    RoleAction.Edit);
            var history = await workflowInstanceService.GetInstanceHistory(context.Instance.Id, ct);
            var updatedSubmission = await submissionDtoFactory.CreateAsync(context.Instance, context.Form,
                context.SubmissionState,
                await instanceService.GetQuestionStatus(context.Instance, context.Form, ct),
                permissions.Select(p => p.Type).ToArray(), history, ct);
            WorkflowInstanceDto? updatedInstance = null;
            if (await rightsService.Can(context.Instance, RoleAction.View))
            {
                await instanceService.UpdateCurrentStep(context.Instance, ct);
                updatedInstance = await workflowInstanceDtoFactory.Create(context.Instance, ct);
            }

            var definition = modelService.WorkflowDefinitions[context.Instance.WorkflowDefinition];
            var localization = new WorkflowLocalization(definition);
            return Ok(new SaveAnswerResponse(true, answers.Select(localization.Apply).ToArray(),
                updatedSubmission, updatedInstance,
                User: createdUser != null ? UserSearchResultDto.Create(createdUser) : null));
        }
        catch (ExternalUserCreationException ex)
        {
            return MapExternalUserCreationError(ex);
        }
    }

    [HttpPost("{instanceId}/{submissionId}/{questionName}/Artifacts")]
    [Consumes("multipart/form-data")]
    [Produces("application/json")]
    public async Task<ActionResult<SaveAnswerResponse>> SaveAnswerFile(string instanceId, string submissionId,
        string questionName,
        [FromForm] SaveAnswerFileRequest request, CancellationToken ct)
    {
        var context = await answerService.GetQuestionContext(instanceId, submissionId, questionName, ct);
        await EnsureAuthorizedToEdit(context);

        await answerService.SaveArtifact(context, request.File, ct);
        return Ok(new SaveAnswerFileResponse(true));
    }

    [HttpDelete("{instanceId}/{submissionId}/{questionName}/Artifacts/{artifactId}")]
    public async Task<IActionResult> DeleteAnswerFile(string instanceId, string submissionId, string questionName,
        string artifactId, CancellationToken ct)
    {
        var context = await answerService.GetQuestionContext(instanceId, submissionId, questionName, ct);
        await EnsureAuthorizedToEdit(context);

        await answerService.DeleteArtifact(context, artifactId, ct);
        return Ok(new SaveAnswerFileResponse(true));
    }

    [HttpGet("{instanceId}/{submissionId}/{questionName}/Choices")]
    public async Task<ActionResult<IEnumerable<ChoiceDto>>> GetChoices(string instanceId, string submissionId,
        string questionName, CancellationToken ct)
    {
        var context = await answerService.GetQuestionContext(instanceId, submissionId, questionName, ct);
        await EnsureAuthorizedToView(context);

        if (context.PropertyDefinition is not ReferencePropertyDefinition reference)
            return NotFound();

        var insts = await instanceService.GetPossibleChoices(context.Instance, reference, ct);
        var definition = reference.WorkflowDefinition!;
        return Ok(insts.Select(i => new ChoiceDto(
            i.Id,
            definition.InstanceTitleTemplate?.Execute(modelService.CreateContext(i)) ?? "nameless",
            null,
            null))
        );
    }

    [HttpGet("{instanceId}/{submissionId}/{questionName}/UserSearch")]
    public async Task<ActionResult<UserSearchGroupDto[]>> SearchQuestionUsers(string instanceId,
        string submissionId, string questionName, [FromQuery] string? query,
        [FromServices] UserSourceResolver search, CancellationToken ct)
    {
        var context = await answerService.GetQuestionContext(instanceId, submissionId, questionName, ct);
        await EnsureAuthorizedToEdit(context);

        if (context.PropertyDefinition is not UserPropertyDefinition property)
            return NotFound();

        var formContext = await instanceService.CreateFormContext(context.Instance, context.Form, ct, [property]);
        var scopedContext = context.Form.GetContext(formContext);
        if (!context.Form.GetCurrentPages().Any(page =>
                page.Questions.Contains(property) && page.Condition.IsMet(scopedContext)))
            return NotFound();

        var statuses = await rightsService.GetQuestionStatus(context.Instance, context.Form, [property], formContext);
        if (!statuses[property.Name].IsVisible)
            return Forbidden();

        try
        {
            var groups = await search.Search(context.Instance, property, query, ct, context.Form.PropertyName);
            return Ok(groups.Select(UserSearchGroupDto.Create).ToArray());
        }
        catch (DirectoryUnavailableException)
        {
            return DirectoryUnavailable;
        }
    }

    [HttpGet("{instanceId}/{submissionId}/{questionName}/CurrentChoices")]
    public async Task<ActionResult<IEnumerable<ChoiceDto>>> GetCurrentChoices(string instanceId, string submissionId,
        string questionName, CancellationToken ct)
    {
        var context = await answerService.GetQuestionContext(instanceId, submissionId, questionName, ct);
        await EnsureAuthorizedToView(context);

        var value = modelService.CreateContext(context.Instance).Get(questionName);
        var ids = value switch
        {
            string s => [s],
            string[] ss => ss,
            _ => []
        };

        if (ids.Length == 0 || context.PropertyDefinition is not ReferencePropertyDefinition reference)
            return NotFound();

        var definition = reference.WorkflowDefinition!;
        var insts = await workflowInstanceRepository.GetByIds(ids, ct);
        return Ok(insts.Select(i => new ChoiceDto(
            i.Id,
            definition.InstanceTitleTemplate?.Execute(modelService.CreateContext(i)) ?? "",
            null,
            null)
        ));
    }

    private async Task EnsureAuthorizedToView(QuestionContext context)
    {
        await EnsureAuthorizedForAction(context, RoleAction.View);
        if (context.PropertyDefinition.Visibility == PropertyVisibility.Hidden &&
            !(await instanceService.GetQuestionStatus(context.Instance, context.Form, default,
                    [context.PropertyDefinition]))
                [context.PropertyDefinition.Name].IsVisible)
            throw new ForbiddenWorkflowActionException(context.Instance.Id, RoleAction.ViewHidden, context.Form.Name);
    }

    private async Task EnsureAuthorizedToEdit(QuestionContext context)
    {
        await EnsureAuthorizedForAction(context,
            context.Form.Repeatable || !context.SubmissionState.IsSubmitted ? RoleAction.Submit : RoleAction.Edit);

        modelService.EnsureWritable(context.Instance, context.PathParts);
        if (!context.Form.ActualForm.PropertyDefinitions.Contains(context.PropertyDefinition))
            throw new EntityNotFoundException("Question", context.PropertyDefinition.Name);
    }

    private async Task EnsureAuthorizedToEdit(SubmissionContext context) =>
        await rightsService.EnsureAuthorizedForAction(context.Instance,
            [context.Form.Repeatable || !context.SubmissionState.IsSubmitted ? RoleAction.Submit : RoleAction.Edit],
            RightsEvaluationMode.RequestContext, context.Form.Name);

    private async Task EnsureAuthorizedForAction(QuestionContext context, RoleAction action) =>
        await rightsService.EnsureAuthorizedForAction(context.Instance, [action], RightsEvaluationMode.RequestContext,
            context.Form.Name);
}