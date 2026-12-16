using UvA.Workflow.Events;
using UvA.Workflow.Infrastructure;
using UvA.Workflow.Jobs;
using UvA.Workflow.Journaling;
using UvA.Workflow.Messages;
using UvA.Workflow.Users;
using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel;
using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.Submissions;

public record SubmissionContext(
    WorkflowInstance Instance,
    FormSubmissionState SubmissionState,
    Form Form,
    string SubmissionId);

public record SubmissionResult(
    bool Success,
    InvalidQuestion[] Errors,
    FormSubmissionState SubmissionState,
    EffectResult? EffectResult = null);

public record InvalidQuestion(
    string QuestionName,
    BilingualString ValidationMessage);

public class SubmissionService(
    ModelService modelService,
    InstanceService instanceService,
    IInstanceJournalService instanceJournalService,
    JobService jobService,
    EffectService effectService,
    MessageThreadCountEnricher messageThreadCountEnricher,
    DocumentVersionRegisterService documentVersionRegisterService,
    IFunctionAssignmentPolicy? functionAssignmentPolicy = null
)
{
    public const string DocumentReleaseFormName = "DocumentRelease";

    public async Task<SubmissionResult> SubmitSubmission(SubmissionContext context, User user, CancellationToken ct)
    {
        var (instance, submissionState, form, submissionId) = context;
        var workflowDef = modelService.WorkflowDefinitions[instance.WorkflowDefinition];

        if (form.Name == DocumentReleaseFormName)
        {
            var openThreads = await messageThreadCountEnricher.CountOpenThreadsAsync(instance.Id, ct);
            if (openThreads > 0)
            {
                return new SubmissionResult(false,
                [
                    new InvalidQuestion("",
                        new BilingualString(
                            $"Close all open discussion threads before release ({openThreads} still open).",
                            $"Sluit alle open discussiedraden vóór vrijgave ({openThreads} nog open)."))
                ], submissionState);
            }
        }

        // Check if already submitted
        if (submissionState.IsSubmitted && !form.Repeatable)
            throw new InvalidWorkflowStateException(instance.Id, "SubmissionsAlreadySubmitted",
                "Submission already submitted");

        var objectContext = form.GetContext(await instanceService.CreateFormContext(instance, form, ct));

        var questionsToValidate = form.ActualForm.Pages
            .Where(p => form.TargetForm == null || p.Sources == null || p.Sources.Contains(form.PropertyName!))
            .Where(p => p.Condition.IsMet(objectContext))
            .SelectMany(p => p.Questions)
            .Where(q => q.Sources == null || q.Sources.Contains(form.PropertyName!))
            .Distinct()
            .ToArray();

        // Validate required fields
        var missing = questionsToValidate
            .Where(q => q.IsRequired
                        && (q.DataType == DataType.Check
                            ? instance.GetProperty(form.PropertyName, q.Name) != BsonBoolean.True
                            : !HasAnswer(instance, form.PropertyName, q.Name))
                        && q.Condition.IsMet(objectContext))
            .Select(q => new InvalidQuestion(q.Name, new BilingualString("Required field", "Verplicht veld")))
            .ToArray();

        // Validate field validation rules
        var invalid = questionsToValidate
            .Where(q => HasAnswer(instance, form.PropertyName, q.Name) && !q.Validation.IsMet(objectContext))
            .Select(q => new InvalidQuestion(
                q.Name,
                q.Validation!.Message ?? new BilingualString("Invalid value", "Ongeldige waarde")
            ));

        var validationErrors = missing.Concat(invalid).ToArray();

        if (validationErrors.Any())
        {
            return new SubmissionResult(false, validationErrors, submissionState);
        }

        string? pendingReleaseReason = null;
        if (workflowDef.IsDocumentVersionsEnabled &&
            string.Equals(form.Name, workflowDef.DocumentVersions!.ReleaseForm, StringComparison.Ordinal))
        {
            var reasonQuestion = workflowDef.DocumentVersions.ReleaseReasonQuestion;
            pendingReleaseReason = instance.GetProperty(form.PropertyName, reasonQuestion)?.ToString();
        }

        var previous = FunctionAssignmentNames.IsFunctionAssignment(instance.WorkflowDefinition)
            ? FunctionAssignmentParser.Parse(instance)
            : null;

        if (functionAssignmentPolicy != null &&
            FunctionAssignmentNames.IsFunctionAssignment(instance.WorkflowDefinition))
        {
            var hadActiveBeforeSubmit = previous?.IsActive ?? false;
            instance.Properties.TryGetValue(FunctionAssignmentNames.Status, out var statusBeforePreview);
            instance.Properties[FunctionAssignmentNames.Status] = FunctionAssignmentNames.Active;
            try
            {
                await functionAssignmentPolicy.ValidateAsync(instance, requireCompleteScope: true, ct);
            }
            catch (InvalidWorkflowStateException ex) when (ex.Code is "DuplicateAssignment"
                                                               or "DuplicateAssignmentReactivate")
            {
                if (statusBeforePreview != null)
                    instance.Properties[FunctionAssignmentNames.Status] = statusBeforePreview;
                else
                    instance.Properties.Remove(FunctionAssignmentNames.Status);

                if (!hadActiveBeforeSubmit)
                    await instanceService.UnsetValue(instance, null, FunctionAssignmentNames.Status, ct);
                throw;
            }

            await instanceService.SaveValue(instance, null, FunctionAssignmentNames.Status, ct);
        }

        var operation = OperationMetadata.CreateForSubmission(form, workflowDef);

        if (form.EmitFormSubmitEvent)
            await effectService.AddEvent(instance, submissionId, user, ct, operation?.Id, operation);

        var result = await jobService.CreateAndRunJob(instance, JobSource.Submit,
            form.Name, form.OnSubmit, user, null, ct, operation);

        if (workflowDef.IsDocumentVersionsEnabled &&
            string.Equals(form.Name, workflowDef.DocumentVersions!.ReleaseForm, StringComparison.Ordinal))
            await documentVersionRegisterService.TryAppendReleaseAsync(
                instance, form, pendingReleaseReason, user, ct);

        var finalSubmissionState = FormSubmissionState.Resolve(instance, form, workflowDef);
        if (!finalSubmissionState.IsSubmitted)
        {
            throw new InvalidWorkflowStateException(instance.Id, "SubmissionStateNotResolved",
                $"Submitting form {form.Name} did not activate any submission event. " +
                $"Expected one of: {string.Join(", ", finalSubmissionState.SubmissionEventIds)}");
        }

        // Save the updated instance
        await instanceService.UpdateCurrentStep(instance, ct);
        await instanceJournalService.IncrementVersion(instance.Id, ct);

        if (functionAssignmentPolicy != null &&
            FunctionAssignmentNames.IsFunctionAssignment(instance.WorkflowDefinition))
            await functionAssignmentPolicy.AfterSaveAsync(instance, previous, ct);

        return new SubmissionResult(true, [], finalSubmissionState, result);
    }

    private static bool HasAnswer(WorkflowInstance instance, string? propertyName, string questionName) =>
        instance.GetProperty(propertyName, questionName) is { IsBsonNull: false };
}