using System.Reflection.Metadata.Ecma335;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Serilog;
using UvA.Workflow.Events;
using UvA.Workflow.Infrastructure;
using UvA.Workflow.Journaling;
using UvA.Workflow.Persistence;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Submissions;

public record QuestionContext(
    WorkflowInstance Instance,
    FormSubmissionState SubmissionState,
    Form Form,
    PropertyDefinition PropertyDefinition)
{
    /// <summary>
    /// Path to the property; embedded forms include their parent property.
    /// </summary>
    public string[] PathParts =>
        Form.PropertyName == null ? [PropertyDefinition.Name] : [Form.PropertyName, PropertyDefinition.Name];

    /// <summary>Dotted path stored in the instance journal.</summary>
    public string Path => string.Join('.', PathParts);
}

public class AnswerService(
    ModelService modelService,
    InstanceService instanceService,
    RightsService rightsService,
    IArtifactService artifactService,
    AnswerConversionService answerConversionService,
    WorkflowInstanceService workflowInstanceService,
    IInstanceEventService instanceEventService,
    IInstanceJournalService instanceJournalService,
    IUserService userService,
    IExternalUserService externalUserService) : IAnswerService
{
    public Task<SubmissionContext> GetSubmissionContext(
        string instanceId, string submissionId, CancellationToken ct)
        => workflowInstanceService.GetSubmissionContext(instanceId, submissionId, null, ct);

    public async Task<QuestionContext> GetQuestionContext(
        string instanceId, string submissionId, string questionName, CancellationToken ct)
    {
        var (instance, submissionState, form, _) =
            await workflowInstanceService.GetSubmissionContext(instanceId, submissionId, null, ct);

        var pathParts = new List<string?>();
        if (form.PropertyName != null)
            pathParts.Add(form.PropertyName);
        pathParts.AddRange(questionName.Split('.', StringSplitOptions.RemoveEmptyEntries));

        var question = modelService.GetProperty(instance, pathParts.ToArray());
        if (question == null)
            throw new EntityNotFoundException("PropertyDefinition", questionName);

        return new QuestionContext(instance, submissionState, form, question);
    }

    /// <summary>Validates, converts, and saves a property input.</summary>
    public async Task SaveProperty(WorkflowInstance instance, string[] pathParts, JsonElement? value,
        bool shouldLog, CancellationToken ct)
    {
        var property = modelService.GetProperty(instance, pathParts)
                       ?? throw new EntityNotFoundException("PropertyDefinition", string.Join('.', pathParts));
        modelService.EnsureWritable(instance, pathParts);
        var newValue = await answerConversionService.ConvertToValue(value, property, instance, pathParts, ct);
        await SavePropertyValue(instance, pathParts, property, newValue, shouldLog, ct);
    }

    /// <summary>
    /// Persists a property change and optionally journals its previous value.
    /// </summary>
    public async Task SavePropertyValue(WorkflowInstance instance, string[] pathParts,
        PropertyDefinition propertyDefinition, BsonValue newValue, bool shouldLog, CancellationToken ct)
    {
        propertyDefinition.EnsureWritable();
        modelService.EnsureWritable(instance, pathParts);
        var currentValue = instance.GetProperty(pathParts);
        if (newValue == currentValue)
            return;

        var user = await userService.GetCurrentUser(ct);
        if (user == null)
            throw new Exception("User not logged in, should not get here");

        instance.SetProperty(newValue, pathParts);
        await instanceService.SaveValue(instance, pathParts.Length > 1 ? pathParts[0] : null, pathParts[^1], ct);

        var realUser = await userService.GetRealUser(ct);
        if (realUser == null)
            throw new Exception("Could not resolve real user");
        // If the old value is not retained in the journal, its file can be deleted.
        var isReplaced = !shouldLog || await instanceJournalService.LogPropertyChange(instance.Id,
            PropertyChangeEntry.Create(string.Join('.', pathParts), currentValue, realUser), ct);

        if (isReplaced && propertyDefinition.DataType == DataType.File)
        {
            var oldArtifacts = currentValue is BsonDocument ? new[] { ArtifactInfo.FromBson(currentValue) } : [];
            if (currentValue is BsonArray array)
            {
                var newArray = (newValue as BsonArray)?.Select(ArtifactInfo.FromBson) ?? [];
                oldArtifacts = array
                    .Select(ArtifactInfo.FromBson)
                    .Where(a => newArray.All(b => b?.ArtifactId != a?.ArtifactId)).ToArray();
            }

            foreach (var oldArtifact in oldArtifacts)
                if (oldArtifact != null)
                    await artifactService.TryDeleteArtifact(oldArtifact.ArtifactId, ct);
        }
    }

    private async Task SaveAndLogAnswer(QuestionContext context, BsonValue? currentAnswer, BsonValue newAnswer,
        CancellationToken ct)
    {
        var (instance, _, form, question) = context;
        // Avoid the submission lookup when nothing changed.
        if (newAnswer == currentAnswer)
            return;

        var wasSubmitted = await WasFormEverSubmitted(instance.Id, form, ct);

        await SavePropertyValue(instance, context.PathParts, question, newAnswer, wasSubmitted, ct);
    }

    public async Task<Answer[]> SaveAnswer(QuestionContext context, JsonElement? value, CancellationToken ct,
        string? addedExternalUserName = null)
    {
        var (instance, _, form, question) = context;
        modelService.EnsureWritable(instance, context.PathParts);

        // Get current answer
        var currentAnswer = instance.GetProperty(form.PropertyName, question.Name);

        // Convert new answer to BsonValue
        var newAnswer = await answerConversionService.ConvertToValue(value, question, instance, context.PathParts, ct,
            addedExternalUserName);

        // Save if value changed
        await SaveAndLogAnswer(context, currentAnswer, newAnswer, ct);

        // Get questions to update (including dependent questions)
        var questionsToUpdate = question.DependentQuestions.Append(question).Distinct().ToArray();

        // Check if user can view hidden fields
        var objectContext = await instanceService.CreateFormContext(instance, form, ct, questionsToUpdate);
        var updates = await rightsService.GetQuestionStatus(instance, form, questionsToUpdate, objectContext);

        // Build response
        return Answer.Create(instance, form, updates);
    }

    public async Task ClearAnswers(SubmissionContext context, CancellationToken ct)
    {
        var (instance, submissionState, form, _) = context;
        var shouldLog = await WasFormEverSubmitted(instance.Id, form, ct);

        foreach (var question in form.PropertyDefinitions)
        {
            var questionContext = new QuestionContext(instance, submissionState, form, question);
            var currentAnswer = instance.GetProperty(questionContext.PathParts);
            if (currentAnswer is null || currentAnswer.IsBsonNull)
                continue;

            await SavePropertyValue(instance, questionContext.PathParts, question, BsonNull.Value, shouldLog, ct);
        }
    }

    private async Task<bool> WasFormEverSubmitted(string instanceId, Form form, CancellationToken ct)
    {
        foreach (var eventId in FormSubmissionState.GetSubmissionEventIds(form))
            if (await instanceEventService.WasEventEverTriggered(instanceId, eventId, ct))
                return true;

        return false;
    }

    /// <summary>
    /// TODO: do we want to replace the existing logic based on WasFormEverSubmitted by something based on this?
    /// (See DN-3796)
    /// 
    /// When the form was last submitted, taken from its submission event(s). We read the event date
    /// ourselves rather than using FormSubmissionState.DateSubmitted because a rejection suppresses the
    /// submission event instead of removing it, and we still want to keep files from a rejected submission.
    /// Null if the form was never submitted.
    /// </summary>
    private static DateTime? GetLastSubmissionDate(WorkflowInstance instance, Form form)
        => FormSubmissionState.GetSubmissionEventIds(form).Select(instance.GetEventDate).Max();

    public async Task<Artifact?> GetArtifact(QuestionContext context, string artifactId, CancellationToken ct)
    {
        var (instance, _, form, question) = context;

        var value = instance.GetProperty(form.PropertyName, question.Name);

        static bool ContainsArtifact(BsonValue? candidate, string id) => candidate switch
        {
            BsonArray array => array.Any(item => ArtifactInfo.FromBson(item)?.ArtifactId == id),
            BsonDocument => ArtifactInfo.FromBson(candidate)?.ArtifactId == id,
            _ => false
        };

        if (!ContainsArtifact(value, artifactId))
        {
            var journal = await instanceJournalService.GetInstanceJournal(context.Instance.Id, false, ct);
            // Legacy entries contain only the property name.
            value = journal?.PropertyChanges.FirstOrDefault(p =>
                (p.Path == context.Path || p.Path == question.Name)
                && ContainsArtifact(p.OldValue, artifactId))?.OldValue;
        }

        if (value == null) return null;
        if (question.IsArray)
        {
            var array = value as BsonArray ?? [];
            if (array.All(a => ArtifactInfo.FromBson(a)?.ArtifactId != artifactId)) return null;
        }
        else
        {
            var info = ArtifactInfo.FromBson(value);
            if (info?.ArtifactId != artifactId) return null;
        }

        return await artifactService.GetArtifact(artifactId, ct);
    }

    public async Task SaveArtifact(QuestionContext context, IFormFile formFile, CancellationToken ct = default)
    {
        var (instance, _, _, propertyDefinition) = context;
        propertyDefinition.EnsureWritable();
        modelService.EnsureWritable(instance, context.PathParts);
        if (propertyDefinition is not FilePropertyDefinition file)
            throw new ArgumentException($"Property '{propertyDefinition.Name}' does not accept file uploads");
        ValidateFile(file, instance.GetProperty(context.PathParts), formFile.FileName, formFile.Length);
        var artifactId = S3ArtifactService.ToArtifactId(instance.Id, propertyDefinition.Name);

        var fileName = formFile.FileName;
        if (file.PrefixTemplate != null)
        {
            var templateContext = modelService.CreateContext(instance);
            fileName = $"{file.PrefixTemplate.Execute(templateContext)}{formFile.FileName}";
        }

        var artifactInfo = await artifactService.SaveArtifact(artifactId, fileName, formFile.OpenReadStream(),
            formFile.ContentType, ct);

        await SaveArtifact(context, artifactInfo, ct);
    }

    private static void ValidateFile(FilePropertyDefinition propertyDefinition, BsonValue? currentAnswer,
        string fileName, long fileSize)
    {
        if (propertyDefinition.AllowedTypes.All(fileType => fileType != "*" &&
                                                            !fileName.EndsWith($".{fileType}",
                                                                StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException(
                $"File '{fileName}' does not have an allowed file type for property '{propertyDefinition.Name}'");

        var existingSize = propertyDefinition.IsArray && currentAnswer is BsonArray array
            ? array.Sum(file => ArtifactInfo.FromBson(file)?.Length ?? 0)
            : 0;
        if (fileSize + existingSize > propertyDefinition.MaximumSize)
            throw new ArgumentException(
                $"File '{fileName}' exceeds the maximum file size for property '{propertyDefinition.Name}'");
    }

    public async Task SaveArtifact(QuestionContext context, ArtifactInfo artifactInfo, CancellationToken ct = default)
    {
        var (instance, _, form, question) = context;

        var currentAnswer = instance.GetProperty(form.PropertyName, question.Name);
        BsonValue newAnswer;

        if (question.IsArray)
        {
            var array = currentAnswer is BsonArray existing ? new BsonArray(existing) : [];
            array.Add(artifactInfo.ToBsonDocument());
            newAnswer = array;
        }
        else
            newAnswer = artifactInfo.ToBsonDocument();

        await SaveAndLogAnswer(context, currentAnswer, newAnswer, ct);
    }

    public async Task DeleteArtifact(QuestionContext context, string artifactId, CancellationToken ct)
    {
        var (instance, _, form, question) = context;

        var currentAnswer = instance.GetProperty(form.PropertyName, question.Name);
        if (currentAnswer == null)
            throw new EntityNotFoundException("Artifact", "Artifact not found");
        BsonValue newAnswer;

        // We always remove the reference below. The file itself stays in storage if it was part of a
        // submitted version.
        if (question.IsArray)
        {
            var array = currentAnswer is BsonArray existing ? new BsonArray(existing) : [];
            var artifactRef = array.FirstOrDefault(a => ArtifactInfo.FromBson(a)?.ArtifactId == artifactId);
            if (artifactRef == null)
            {
                Log.Error("Artifact {ArtifactId} not found in array", artifactId);
                throw new EntityNotFoundException("Artifact", "Artifact not found");
            }

            array.Remove(artifactRef);
            newAnswer = array.Count == 0 ? BsonNull.Value : array;
        }
        else
        {
            var info = ArtifactInfo.FromBson(currentAnswer);
            if (info?.ArtifactId != artifactId)
            {
                Log.Error("Artifact {ArtifactId} not found in object or data store", artifactId);
                throw new EntityNotFoundException("Artifact", "Artifact not found");
            }

            newAnswer = BsonNull.Value;
        }

        await SaveAndLogAnswer(context, currentAnswer, newAnswer, ct);
    }

    public async Task<(JsonElement? Value, UserSearchResult? CreatedUser)> ValidateAndResolveValue(
        PropertyDefinition propertyDefinition,
        JsonElement? value,
        ExternalUserInput? externalUser,
        CancellationToken ct,
        QuestionContext? context = null)
    {
        propertyDefinition.EnsureWritable();
        UserSearchResult? createdUser = null;

        if (externalUser != null)
        {
            if (propertyDefinition is not UserPropertyDefinition user)
                throw new ExternalUserCreationException(
                    ExternalUserCreationFailureReason.InvalidQuestionType, "InvalidQuestionType");

            if (user.AllowsExternalUsers != true)
                throw new ExternalUserCreationException(ExternalUserCreationFailureReason.ExternalUsersNotAllowed,
                    "ExternalUsersNotAllowed");

            if (context != null && user.IsArray && value is { ValueKind: JsonValueKind.Array })
                await answerConversionService.ValidateUserSources(value, user, context.Instance, context.PathParts, ct);

            createdUser = await externalUserService.CreateOrUpdateExternalUser(
                externalUser.DisplayName, externalUser.Email, externalUser.Organization, externalUser.UserId, ct);

            var createdUserValue = JsonSerializer.SerializeToElement(createdUser, AnswerConversionService.Options);
            if (propertyDefinition.IsArray && value is { ValueKind: JsonValueKind.Array } currentUsers)
            {
                var users = currentUsers.EnumerateArray().Select(user => user.Clone()).ToList();
                users.Add(createdUserValue);
                value = JsonSerializer.SerializeToElement(users, AnswerConversionService.Options);
            }
            else
            {
                value = createdUserValue;
            }
        }

        if (propertyDefinition is UserPropertyDefinition { AllowsExternalUsers: not true } &&
            value is JsonElement userValue &&
            await answerConversionService.ContainsExternalUserSelection(userValue, propertyDefinition.IsArray, ct))
            throw new ExternalUserCreationException(ExternalUserCreationFailureReason.ExternalUsersNotAllowed,
                "ExternalUsersNotAllowed");

        if (propertyDefinition is ChoicePropertyDefinition choice && value is JsonElement choiceValue &&
            AnswerConversionService.FindInvalidChoice(choiceValue, choice) is { } invalidChoice)
            throw new InvalidWorkflowStateException(propertyDefinition.Name, "InvalidChoiceValue",
                $"'{invalidChoice}' is not a valid value");

        return (value, createdUser);
    }
}