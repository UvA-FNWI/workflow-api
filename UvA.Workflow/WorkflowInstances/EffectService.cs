using System.Globalization;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.StaticFiles;
using UvA.Workflow.Events;
using UvA.Workflow.Expressions;
using UvA.Workflow.Infrastructure;
using UvA.Workflow.Jobs;
using UvA.Workflow.Notifications;
using UvA.Workflow.Persistence;
using UvA.Workflow.WorkflowInstances.ServiceCalls;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.WorkflowInstances;

public record ToastResult(ToastType Type, BilingualString Message);

public record EffectError(BilingualString Message, bool IsExternal, string? InstanceId = null);

public record EffectResult(
    string? RedirectUrl = null,
    bool? ShowConfetti = null,
    ToastResult? Toast = null)
{
    public EffectError? Error { get; set; }

    public static EffectResult operator +(EffectResult result, EffectResult other)
        => new(
            result.RedirectUrl ?? other.RedirectUrl,
            result.ShowConfetti ?? other.ShowConfetti,
            result.Toast ?? other.Toast)
        {
            Error = result.Error ?? other.Error
        };
}

public class EffectService(
    InstanceService instanceService,
    IInstanceEventService eventService,
    ModelService modelService,
    IMailService mailService,
    IExternalUserService externalUserService,
    IArtifactService artifactService,
    IMailLogRepository mailLogRepository,
    IConfiguration configuration,
    IInstanceEventRepository eventRepository,
    ILogger<EffectService> logger,
    IEnumerable<ILoginMethodClassifier>? loginMethodClassifiers = null)
{
    private static readonly FileExtensionContentTypeProvider ContentTypeProvider = new();
    private const string CompletedRecipientsOutput = "CompletedRecipients";

    public async Task<EffectResult> RunEffect(Job job, WorkflowInstance instance, Effect effect, User user,
        ObjectContext context, CancellationToken ct, OperationMetadata? operationMetadata = null,
        Func<Task>? checkpoint = null)
    {
        var input = job.Input;
        if (effect.Event != null)
            await AddEvent(instance, effect.Event, user, ct, job.OperationId, operationMetadata);
        if (effect.UndoEvent != null)
            await UndoEvent(instance, effect.UndoEvent, user, ct, job.OperationId, operationMetadata);
        if (effect.SendMail != null) await SendMail(instance, effect.SendMail, user, ct, input?.Mail, job.Id, context);
        if (effect.SendAccessMail != null)
            await SendAccessMail(job, instance, effect, user, context, ct, checkpoint);
        if (effect.SetProperty != null) await SetProperty(instance, context, effect.SetProperty, ct);
        if (effect.ServiceCall != null) await ServiceCall(instance, context, effect, ct);
        if (effect.CreateExternalUserAccount != null)
            await EnsureExternalAccounts(instance, effect.CreateExternalUserAccount, ct);
        var redirectUrl = effect.Redirect?.UrlTemplate.Execute(context);
        var toast = effect.Toast == null
            ? null
            : new ToastResult(effect.Toast.Type, effect.Toast.MessageTemplate.Apply(context));

        return new EffectResult(redirectUrl, effect.ShowConfetti, toast);
    }

    private async Task SendAccessMail(Job job, WorkflowInstance instance, Effect effect, User user,
        ObjectContext context, CancellationToken ct, Func<Task>? checkpoint)
    {
        var sendAccessMail = effect.SendAccessMail!;
        var workflowDefinition = modelService.WorkflowDefinitions[instance.WorkflowDefinition];
        await instanceService.Enrich(workflowDefinition, [context],
            MailBuilder.ResolveRecipientLookups(workflowDefinition, sendAccessMail), ct, replaceStep: false);

        var recipients = MailBuilder.ResolveUsers(sendAccessMail.To, context)
            .DistinctBy(r => r.Email.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (recipients.Length == 0)
            throw new InvalidOperationException("Access mail requires at least one User recipient in 'to'.");

        var step = job.Steps.SingleOrDefault(s => s.Identifier == effect.Identifier);
        var sentRecipients = GetCompletedRecipients(step);
        var failures = new List<Exception>();

        foreach (var recipient in recipients.Where(r =>
                     !sentRecipients.Contains(r.Email.Trim())))
        {
            try
            {
                var email = recipient.Email.Trim() ?? string.Empty;
                _ = new System.Net.Mail.MailAddress(email);
                string? classifiedLoginMethod = null;
                if (loginMethodClassifiers != null)
                {
                    foreach (var classifier in loginMethodClassifiers)
                    {
                        classifiedLoginMethod = await classifier.ClassifyAsync(recipient.UserName, ct);
                        if (classifiedLoginMethod != null)
                            break;
                    }
                }

                var loginMethod = classifiedLoginMethod;
                var accessRecipient = recipient;
                string? invitationUrl = null;

                // No classifier recognized the username, so provision as external.
                if (classifiedLoginMethod == null)
                {
                    var account = await externalUserService.PrepareAccess(email, recipient.DisplayName,
                        ExternalUserAccessMode.ReturnLoginSetupUrl, ct);
                    invitationUrl = account.LoginSetupUrl;
                    loginMethod = account.LoginMethod;
                    if (account.User != null)
                    {
                        accessRecipient = InstanceUser.FromUser(account.User);
                        await UpdateInstanceUsers(instance, workflowDefinition, accessRecipient, ct);
                    }
                }

                var recipientContext = context.WithValues([]);
                recipientContext.Values.Add("AccessRecipient", accessRecipient);
                recipientContext.Values.Add(effect.Name ?? "Access", new Dictionary<Lookup, object>
                {
                    ["InvitationUrl"] = invitationUrl ?? "",
                    ["LoginMethod"] = loginMethod ?? throw new InvalidOperationException("Login method missing")
                });
                var mail = await instanceService.BuildMail(instance, sendAccessMail, ct, recipientContext);
                mail.To = [MailRecipient.FromUser(accessRecipient)!];
                await SendMail(instance, sendAccessMail, user, ct, mail, job.Id);

                sentRecipients.Add(email);
                if (step != null)
                {
                    step.Outputs ??= new Dictionary<string, object>();
                    step.Outputs[CompletedRecipientsOutput] = sentRecipients.ToArray();
                }

                if (checkpoint != null)
                    await checkpoint();
            }
            catch (Exception ex)
            {
                failures.Add(new InvalidOperationException(
                    $"Failed to send access mail to '{recipient.Email}'.", ex));
            }
        }

        if (failures.Count > 0)
            throw new AggregateException(failures);
    }

    private static HashSet<string> GetCompletedRecipients(JobStep? step)
    {
        if (step?.Outputs?.GetValueOrDefault(CompletedRecipientsOutput) is not System.Collections.IEnumerable values)
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        return values.Cast<object>()
            .Select(value => value.ToString())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private async Task UpdateInstanceUsers(WorkflowInstance instance, WorkflowDefinition workflowDefinition,
        InstanceUser updatedUser, CancellationToken ct)
    {
        foreach (var property in workflowDefinition.Properties.Where(p => p.DataType == DataType.User))
        {
            if (!instance.Properties.TryGetValue(property.Name, out var rawValue) || rawValue is BsonNull)
                continue;
            if (!UpdateInstanceUserProperties(instance, property, rawValue,
                    new Dictionary<string, InstanceUser>(StringComparer.OrdinalIgnoreCase)
                    {
                        [updatedUser.Email.Trim()] = updatedUser
                    }))
                continue;
            await instanceService.SaveValue(instance, null, property.Name, ct);
        }
    }

    private async Task SendMail(WorkflowInstance instance, Email sendMail, User user, CancellationToken ct,
        MailMessage? mail = null, string? jobId = null, ObjectContext? context = null)
    {
        if (mail == null && !sendMail.SendAutomatically)
            throw new Exception("Mail message not provided");

        mail ??= await instanceService.BuildMail(instance, sendMail, ct, context);
        var dispatchResult = await mailService.Send(mail, ct);

        var attachments = new List<ArtifactInfo>();
        if (mail.Attachments is { Count: > 0 } mailAttachments)
        {
            foreach (var a in mailAttachments)
            {
                var artifactId = S3ArtifactService.ToArtifactId(instance.Id, "mailAttachment");
                var provider = new FileExtensionContentTypeProvider();
                if (!provider.TryGetContentType(a.FileName, out var contentType))
                    contentType = "application/octet-stream";
                var artifact =
                    await artifactService.SaveArtifact(artifactId, a.FileName, a.Content, contentType, ct);
                attachments.Add(artifact);
            }
        }

        await mailLogRepository.Log(new MailLogEntry
        {
            WorkflowInstanceId = instance.Id,
            WorkflowDefinition = instance.WorkflowDefinition,
            ExecutedBy = user.Id,
            JobId = jobId,
            OverrideRecipient = dispatchResult.AppliedRecipientOverride,
            Subject = mail.Subject,
            Body = mail.Body,
            AttachmentTemplate = mail.AttachmentTemplate,
            To = dispatchResult.To
                .Select(r => new MailLogRecipient(r.MailAddress, r.DisplayName))
                .ToArray(),
            Cc = dispatchResult.Cc
                .Select(r => new MailLogRecipient(r.MailAddress, r.DisplayName))
                .ToArray(),
            Bcc = dispatchResult.Bcc
                .Select(r => new MailLogRecipient(r.MailAddress, r.DisplayName))
                .ToArray(),
            Attachments = attachments.ToArray()
        }, ct);
    }

    private async Task UndoEvent(WorkflowInstance instance, string eventName, User user, CancellationToken ct,
        string? operationId = null, OperationMetadata? operationMetadata = null)
    {
        if (!instance.Events.TryGetValue(eventName, out var ev))
            return;
        ev.Date = null;
        await eventService.UpdateEvent(instance, ev.Id, user, ct, operationId, operationMetadata);
    }

    public async Task AddEvent(WorkflowInstance instance, string eventName, User user, CancellationToken ct,
        string? operationId = null, OperationMetadata? operationMetadata = null)
    {
        var ev = instance.Events.GetValueOrDefault(eventName);
        ev ??= instance.Events[eventName] = new InstanceEvent { Id = eventName };
        ev.Date = instance.NextEventDate();
        await eventRepository.AddOrUpdateEvent(instance, ev, user, ct, operationId, operationMetadata);
    }

    private async Task SetProperty(WorkflowInstance instance, ObjectContext context, SetProperty setProperty,
        CancellationToken ct)
    {
        var parts = setProperty.Property.Split('.');
        modelService.EnsureWritable(instance, parts);
        var value = setProperty.ValueExpression.Execute(context);
        if (value is string text &&
            modelService.GetProperty(instance, parts)?.DataType is DataType.Date or DataType.DateTime)
            value = DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        var storedValue = value is InstanceUser iu ? iu.ToBsonDocument() : BsonValue.Create(value);
        // Copied embedded objects include computed descendants that must not be persisted.
        if (modelService.GetProperty(instance, parts) is { } property)
            storedValue = BsonConversionTools.GetStoredValue(storedValue, property);
        instance.SetProperty(storedValue, parts);
        await instanceService.SaveValue(instance, parts.Reverse().Skip(1).FirstOrDefault(), parts.Last(), ct);
        SyncContextAfterPropertyWrite(instance, context, parts, storedValue);
    }

    private void SyncContextAfterPropertyWrite(
        WorkflowInstance instance,
        ObjectContext context,
        string[] parts,
        BsonValue storedValue)
    {
        var property = modelService.GetProperty(instance, parts);
        if (property is not { IsComputed: false })
            return;

        if (parts.Length == 1)
            context.Values[parts[0]] = ObjectContext.GetValue(storedValue, property);

        context.ComputeProperties(modelService.WorkflowDefinitions[instance.WorkflowDefinition]);
    }

    private async Task EnsureExternalAccounts(
        WorkflowInstance instance,
        CreateExternalUserAccount effect,
        CancellationToken ct)
    {
        var workflowDefinition = modelService.WorkflowDefinitions[instance.WorkflowDefinition];
        var property = workflowDefinition.Properties.GetOrDefault(effect.Role);
        if (property == null)
            throw new InvalidOperationException(
                $"External account effect role '{effect.Role}' does not match a property on workflow '{workflowDefinition.Name}'.");

        if (property.DataType != DataType.User)
        {
            throw new InvalidOperationException(
                $"External account effect role '{effect.Role}' must target a property of type User or [User].");
        }

        var rawValue = instance.GetProperty(property.Name);
        if (rawValue == null || rawValue is BsonNull)
            return;

        var recipients = ObjectContext.GetValue(rawValue, property) switch
        {
            InstanceUser single => [single],
            InstanceUser[] multiple => multiple,
            _ => throw new InvalidOperationException(
                $"External account effect role '{effect.Role}' could not be resolved to workflow users.")
        };

        var normalizedRecipients = recipients
            .Select(r => (Recipient: r, Email: r.Email?.Trim() ?? string.Empty))
            .DistinctBy(r => r.Email, StringComparer.OrdinalIgnoreCase);

        var updatedExternalUsers = new Dictionary<string, InstanceUser>(StringComparer.OrdinalIgnoreCase);
        foreach (var (recipient, email) in normalizedRecipients)
        {
            try
            {
                _ = new System.Net.Mail.MailAddress(email);
            }
            catch (FormatException ex)
            {
                throw new InvalidOperationException(
                    $"External account effect role '{effect.Role}' contains an invalid email address '{email}'.",
                    ex);
            }

            var result = await externalUserService.PrepareAccess(email, recipient.DisplayName,
                ExternalUserAccessMode.SendInstructions, ct);
            if (result.User != null)
                updatedExternalUsers[email] = InstanceUser.FromUser(result.User);
        }

        if (updatedExternalUsers.Count == 0)
            return;

        if (UpdateInstanceUserProperties(instance, property, rawValue, updatedExternalUsers))
            await instanceService.SaveValue(instance, null, property.Name, ct);
    }

    private static bool UpdateInstanceUserProperties(
        WorkflowInstance instance,
        PropertyDefinition property,
        BsonValue rawValue,
        IReadOnlyDictionary<string, InstanceUser> updatedRecipientsByEmail)
    {
        if (property.IsArray)
        {
            var users = ObjectContext.GetValue(rawValue, property) as InstanceUser[];
            if (users == null) return false;

            var updated = false;
            instance.SetProperty(new BsonArray(users.Select(user =>
            {
                if (!updatedRecipientsByEmail.TryGetValue(user.Email?.Trim() ?? string.Empty, out var replacement))
                    return user.ToBsonDocument();
                updated = true;
                return replacement.ToBsonDocument();
            })), property.Name);
            return updated;
        }

        var singleUser = ObjectContext.GetValue(rawValue, property) as InstanceUser;
        if (singleUser == null ||
            !updatedRecipientsByEmail.TryGetValue(singleUser.Email?.Trim() ?? string.Empty, out var updatedSingleUser))
            return false;

        instance.SetProperty(updatedSingleUser.ToBsonDocument(), property.Name);
        return true;
    }

    private async Task ServiceCall(WorkflowInstance instance, ObjectContext context, Effect effect,
        CancellationToken ct)
    {
        var serviceCall = effect.ServiceCall!;
        var service = modelService.Services.Get(serviceCall.Service);
        var operation = service.Operations.Get(serviceCall.Operation);
        var inputs = new ServiceCallInputs(serviceCall.Inputs);

        var workflowDefinition = modelService.WorkflowDefinitions[instance.WorkflowDefinition];
        await instanceService.Enrich(workflowDefinition, [context], inputs.Lookups, ct, replaceStep: false);

        var optionContext = new ObjectContext(
            configuration
                .GetSection("Services").GetSection(serviceCall.Service)
                .Get<Dictionary<string, string>>()?
                .ToDictionary(Lookup (l) => l.Key, object? (l) => l.Value) ?? new()
        );

        var isDisabled = service.Disabled != null
                         && bool.TryParse(Template.Create(service.Disabled).Apply(optionContext), out var d)
                         && d;
        if (isDisabled)
        {
            logger.LogWarning(
                "Service {Service} is disabled; skipping call to {Operation}.",
                serviceCall.Service, serviceCall.Operation);
            return;
        }

        var client = new HttpClient
        {
            BaseAddress = service.BaseUrl != null
                ? new Uri(Template.Create(service.BaseUrl).Apply(optionContext))
                : null
        };
        foreach (var header in service.Headers)
            client.DefaultRequestHeaders.Add(header.Key, Template.Create(header.Value).Apply(optionContext));

        var missingInputs = inputs.GetMissingInputs(context);

        if (missingInputs.Count > 0)
        {
            throw new InvalidOperationException(
                $"Service call {serviceCall.Service}.{serviceCall.Operation} has unresolved inputs: {string.Join(", ", missingInputs)}");
        }

        var requestContext = inputs.CreateRequestContext(context);
        var request = new HttpRequestMessage(new HttpMethod(operation.Method),
            Template.Create(operation.Url).Apply(requestContext));
        request.Content = await BuildRequestContent(operation, requestContext, ct);

        var result = await client.SendAsync(request, ct);
        try
        {
            result.EnsureSuccessStatusCode();
        }
        catch (HttpRequestException e)
        {
            string? responseBody = null;
            try
            {
                responseBody = result.Content == null ? null : await result.Content.ReadAsStringAsync(ct);
            }
            catch (Exception readError)
            {
                logger.LogWarning(readError,
                    "Failed to read error response body for service call {Service}.{Operation}",
                    serviceCall.Service, serviceCall.Operation);
            }

            var message = $"Service call {serviceCall.Service}.{serviceCall.Operation} failed. " +
                          $"Method: {request.Method.Method}, Url: {request.RequestUri}, " +
                          $"StatusCode: {(int?)result.StatusCode}, ReasonPhrase: {result.ReasonPhrase}, " +
                          $"ResponseBody: {responseBody}";

            logger.LogError(e, message);
            throw new HttpRequestException(message, e, result.StatusCode);
        }


        if (operation.Outputs.Any() || operation.SelectOne != null)
        {
            using var body = await result.Content.ReadFromJsonAsync<JsonDocument>(ct);
            var response = operation.SelectOne == null
                ? body!.RootElement
                : ServiceResponseSelector.Select(body!.RootElement, operation.SelectOne, requestContext);

            if (!operation.Outputs.Any()) return;

            ObjectContext? responseContext = null;
            if (operation.Outputs.Any(o => o.Template != null))
            {
                // Build a merged context for output template evaluation.
                // Priority (highest wins on key collision):
                //   JSON response root > service config (optionContext) > main workflow context
                // JSON response root has the highest priority as it is the direct subject of the output.
                // Service config values (base URLs, tokens, etc.) come next.
                // Workflow instance properties are available as a lower-priority fallback.

                responseContext = context.WithValues(optionContext.Values
                    .Concat(response.EnumerateObject()
                        .ToDictionary(Lookup (p) => p.Name, object? (p) => p.Value.ToString())));
            }

            context.Values.Add(effect.Name ?? operation.Name, operation.Outputs.ToDictionary(
                Lookup (o) => o.Name,
                object (o) => o.Template != null
                    ? Template.Create(o.Template).Apply(responseContext!)
                    : response.GetProperty(o.Path!).ToString())
            );
        }
    }

    private async Task<HttpContent?> BuildRequestContent(ServiceOperation operation, ObjectContext requestContext,
        CancellationToken ct)
    {
        if (operation.Body != null)
            return JsonContent.Create(Process(operation.Body, requestContext));

        var fileInput = operation.Inputs.FirstOrDefault(i =>
            i.Type.TrimEnd('!').Equals("File", StringComparison.OrdinalIgnoreCase));
        if (fileInput == null)
            return null;

        if (requestContext.Get(fileInput.Name) is not ArtifactInfo fileInfo)
            return null;

        var artifact = await artifactService.GetArtifact(fileInfo.ArtifactId, ct);
        if (artifact == null)
            throw new EntityNotFoundException("Artifact", fileInfo.ArtifactId);

        var content = new ByteArrayContent(artifact.Content);
        var contentType = ContentTypeProvider.TryGetContentType(fileInfo.Name, out var mimeType)
            ? mimeType
            : "application/octet-stream";
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        content.Headers.ContentDisposition = new ContentDispositionHeaderValue("inline")
        {
            FileName = Uri.EscapeDataString(fileInfo.Name)
        };
        return content;
    }

    private object Process(object source, ObjectContext context) => source switch
    {
        Dictionary<object, object> dict => dict.ToDictionary(o => o.Key.ToString()!, o => Process(o.Value, context)),
        List<object> list => list.Select(o => Process(o, context)).ToList(),
        string s => Template.Create(s).Apply(context),
        _ => source
    };
}