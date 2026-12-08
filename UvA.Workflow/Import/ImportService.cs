using System.Text.Json;
using UvA.Workflow.Infrastructure;
using UvA.Workflow.Submissions;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Import;

public class ImportService(
    IEnumerable<IFileParserService> parsers,
    IWorkflowInstanceRepository workflowInstanceRepository,
    AnswerConversionService answerConversionService,
    IAnswerService answerService,
    ModelService modelService,
    IUserRepository userRepository,
    IUserService userService,
    RightsService rightsService) : IImportService
{
    public bool IsImportableType(DataType dt) => dt is
        DataType.String or DataType.Int or DataType.Double or
        DataType.Date or DataType.DateTime or DataType.User;

    public async Task<PropertyDefinition[]> GetEditableImportableProperties(
        string workflowDefinition, string[] bulkEditProperties)
    {
        var definition = modelService.WorkflowDefinitions[workflowDefinition];
        var stub = new WorkflowInstance { WorkflowDefinition = workflowDefinition };
        // Collect edit actions from all roles that apply to this workflow definition,
        var wfKey = workflowDefinition.Split('/')[0];
        var editActions = definition.Roles
            .SelectMany(r => r.Actions.Where(a =>
                a.Type == RoleAction.Edit &&
                (a.WorkflowDefinition == null || a.WorkflowDefinition == wfKey)))
            .Distinct()
            .ToArray();
        var editableMap = rightsService.CanEditProperties(stub, bulkEditProperties, editActions);

        return definition.Properties
            .Where(p => editableMap.GetValueOrDefault(p.Name) && IsImportableType(p.DataType))
            .ToArray();
    }

    public async Task<ImportPreview> PreviewAsync(
        string workflowDefinition,
        string screenName,
        Stream fileStream,
        string contentType,
        ColumnMapping[] mappings,
        CancellationToken ct)
    {
        var bulkEditConfig = modelService.WorkflowDefinitions[workflowDefinition]
                                 .Screens.FirstOrDefault(s => s.Name == screenName)?.BulkEdit
                             ?? throw new InvalidOperationException(
                                 $"Screen '{screenName}' does not support bulk edit.");

        var identifierMapping = mappings.FirstOrDefault(m => m.PropertyName == bulkEditConfig.Identifier.Property)
                                ?? throw new InvalidOperationException(
                                    $"No mapping provided for identifier property '{bulkEditConfig.Identifier.Property}'.");


        // Define the columns, consisting of the identifier column,
        // read only columns and data columns
        var stub = new WorkflowInstance { WorkflowDefinition = workflowDefinition };

        var identifierProperty = modelService.GetProperty(stub, bulkEditConfig.Identifier.Property.Split('.'))
                                 ?? throw new InvalidOperationException(
                                     $"Property '{bulkEditConfig.Identifier.Property}' defined as BulkEdit identifier was not found on workflow '{workflowDefinition}'.");

        var identifierColumn = ImportPreviewColumn.FromBulkEditProperty(bulkEditConfig.Identifier,
            identifierProperty);

        var readOnlyColumns = bulkEditConfig.ReadOnlyProperties != null
            ? bulkEditConfig.ReadOnlyProperties.Select(p =>
                ImportPreviewColumn.FromBulkEditProperty(p, modelService.GetProperty(stub, p.Property.Split('.'))!))
            : [];

        var dataMappings = mappings.Where(m => m.PropertyName != bulkEditConfig.Identifier.Property).ToArray();

        var dataColumns = dataMappings
            .Select(m =>
            {
                var prop = modelService.GetProperty(stub, m.PropertyName.Split('.'));
                return prop == null ? null : new ImportPreviewColumn(m.PropertyName, prop.DisplayName, prop.DataType);
            })
            .OfType<ImportPreviewColumn>()
            .ToArray();

        var columns = new ImportPreviewColumn[] { identifierColumn }.Concat(readOnlyColumns).Concat(dataColumns)
            .ToArray();

        // Get the rows from the file and get all related instances
        var rows = ParseFile(fileStream, contentType).ToList();

        var identifierValues = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var duplicates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            var sn = row.GetValueOrDefault(identifierMapping.ExcelColumn)?.Trim();
            if (string.IsNullOrEmpty(sn)) continue;
            if (!identifierValues.Add(sn)) duplicates.Add(sn);
        }

        var identifierFilter = Builders<WorkflowInstance>.Filter.In(
            $"Properties.{bulkEditConfig.Identifier.Property}",
            identifierValues);
        var instances =
            await workflowInstanceRepository.GetByWorkflowDefinition(workflowDefinition, identifierFilter, ct);
        var instanceByIdentifier = BuildIdentifierLookup(instances, bulkEditConfig);

        // Fill the rows for all instances
        var previewRows = new List<ImportPreviewRow>(rows.Count);
        foreach (var row in rows)
        {
            var errors = new List<ImportError>();
            var identifier = row.GetValueOrDefault(identifierMapping.ExcelColumn)?.Trim() ?? string.Empty;

            var values = new Dictionary<string, string>();
            foreach (var mapping in mappings)
            {
                if (!row.TryGetValue(mapping.ExcelColumn, out var rawValue)) continue;

                values[mapping.PropertyName] = rawValue;

                var prop = modelService.GetProperty(stub, mapping.PropertyName.Split('.'));

                if (prop == null || string.IsNullOrWhiteSpace(rawValue) || prop.DataType == DataType.String ||
                    prop is UserPropertyDefinition { UserSources: not null }) continue;


                var converted = await ConvertRawValueToBson(prop, rawValue, ct);
                if (converted == BsonNull.Value)
                    errors.Add(ImportError.From(
                        prop.DataType == DataType.User ? ImportErrorType.UserNotFound : ImportErrorType.InvalidDataType,
                        mapping.PropertyName));
            }

            if (string.IsNullOrEmpty(identifier))
            {
                errors.Add(ImportError.From(ImportErrorType.EntryNotFound, bulkEditConfig.Identifier.Property));
                previewRows.Add(new ImportPreviewRow(string.Empty, values, errors.ToArray()));
                continue;
            }

            if (duplicates.Contains(identifier))
                errors.Add(ImportError.From(ImportErrorType.DuplicateEntry, bulkEditConfig.Identifier.Property));

            if (!instanceByIdentifier.TryGetValue(identifier, out var instance))
            {
                errors.Add(ImportError.From(ImportErrorType.EntryNotFound, bulkEditConfig.Identifier.Property));
                previewRows.Add(new ImportPreviewRow(string.Empty, values, errors.ToArray()));
                continue;
            }

            var editActions =
                await rightsService.GetAllowedActions(instance, RightsEvaluationMode.RequestContext, RoleAction.Edit);
            var canEdit = rightsService.CanEditProperties(instance,
                dataMappings.Select(m => m.PropertyName).Distinct(), editActions);

            // Match missing rows so the preview cannot reveal inaccessible instances.
            if (editActions.Length == 0 || dataMappings.Any(m => !canEdit.GetValueOrDefault(m.PropertyName)))
            {
                errors.Add(ImportError.From(ImportErrorType.EntryNotFound, bulkEditConfig.Identifier.Property));
                previewRows.Add(new ImportPreviewRow(string.Empty, values, errors.ToArray()));
                continue;
            }

            foreach (var mapping in dataMappings)
            {
                if (!values.TryGetValue(mapping.PropertyName, out var rawValue) || string.IsNullOrWhiteSpace(rawValue))
                    continue;

                var parts = mapping.PropertyName.Split('.');
                if (modelService.GetProperty(instance, parts) is not UserPropertyDefinition
                    {
                        UserSources: not null
                    } property)
                    continue;

                try
                {
                    await PrepareImportValue(instance, parts, property, rawValue, ct);
                }
                catch (InvalidWorkflowStateException)
                {
                    errors.Add(ImportError.From(ImportErrorType.UserNotFound, mapping.PropertyName));
                }
            }

            values[bulkEditConfig.Identifier.Property] = identifier;


            foreach (var roProp in bulkEditConfig.ReadOnlyProperties ?? [])
            {
                var bson = instance.GetProperty(roProp.Property.Split('.'));
                if (bson != null && bson != BsonNull.Value)
                    values[roProp.Property] = bson.ToString() ?? "";
            }

            previewRows.Add(new ImportPreviewRow(instance.Id, values, errors.ToArray()));
        }


        return new ImportPreview(columns, previewRows);
    }

    public async Task ImportAsync(
        string workflowDefinition,
        string screenName,
        ImportConfirmRow[] rows,
        CancellationToken ct)
    {
        var bulkEditConfig = modelService.WorkflowDefinitions[workflowDefinition]
                                 .Screens.FirstOrDefault(s => s.Name == screenName)?.BulkEdit
                             ?? throw new InvalidOperationException(
                                 $"Screen '{screenName}' does not support bulk edit.");

        var stub = new WorkflowInstance { WorkflowDefinition = workflowDefinition };
        var readOnlyProperties = bulkEditConfig.ReadOnlyProperties?.Select(p => p.Property).ToArray()
                                 ?? [];
        foreach (var row in rows)
        {
            if (string.IsNullOrEmpty(row.InstanceId)) continue;

            var instance = await workflowInstanceRepository.GetById(row.InstanceId, ct);
            if (instance == null) continue;
            if (instance.WorkflowDefinition != workflowDefinition)
                throw new ForbiddenWorkflowActionException(row.InstanceId, RoleAction.Edit, null);

            var instanceEditActions =
                await rightsService.GetAllowedActions(instance, RightsEvaluationMode.RequestContext, RoleAction.Edit);
            if (instanceEditActions.Length == 0)
                throw new ForbiddenWorkflowActionException(instance.Id, RoleAction.Edit, null);

            var propertiesToWrite = row.Values.Keys
                .Where(p => p != bulkEditConfig.Identifier.Property && !readOnlyProperties.Contains(p))
                .ToArray();

            var canEditPropertiesDictionary =
                rightsService.CanEditProperties(instance, propertiesToWrite, instanceEditActions);

            foreach (var propertyName in propertiesToWrite)
            {
                if (!bulkEditConfig.EditableProperties.Contains(propertyName)
                    || !canEditPropertiesDictionary.GetValueOrDefault(propertyName))
                    throw new ForbiddenWorkflowActionException(instance.Id, RoleAction.Edit, propertyName);
            }

            var preparedValues = new List<(string[] Parts, PropertyDefinition Property, JsonElement? Element,
                IReadOnlyDictionary<string, UserSearchResult> VerifiedUsers)>();
            foreach (var propertyName in propertiesToWrite)
            {
                var parts = propertyName.Split('.');
                var prop = modelService.GetProperty(stub, parts);
                if (prop == null)
                    throw new InvalidOperationException(
                        $"Property '{propertyName}' does not exist on workflow definition '{workflowDefinition}'.");

                var (element, verifiedUsers) =
                    await PrepareImportValue(instance, parts, prop, row.Values[propertyName], ct);
                preparedValues.Add((parts, prop, element, verifiedUsers));
            }

            var changes = new List<(string[] Parts, PropertyDefinition Property, BsonValue Value)>();
            foreach (var prepared in preparedValues)
            {
                var value = await answerConversionService.ConvertToValue(prepared.Element, prepared.Property,
                    prepared.VerifiedUsers, ct);
                changes.Add((prepared.Parts, prepared.Property, value));
            }

            foreach (var change in changes)
                await answerService.SavePropertyValue(instance, change.Parts, change.Property, change.Value,
                    shouldLog: true, ct);
        }
    }

    /// <summary>
    /// Builds a case-insensitive lookup of Identifier → WorkflowInstance
    /// by reading the Identifier property from each instance.
    /// </summary>
    private static Dictionary<string, WorkflowInstance> BuildIdentifierLookup(
        IEnumerable<WorkflowInstance> instances, BulkEditConfig bulkEditConfig)
    {
        var lookup = new Dictionary<string, WorkflowInstance>(StringComparer.OrdinalIgnoreCase);
        var pathParts = bulkEditConfig.Identifier.Property.Split('.');

        foreach (var instance in instances)
        {
            var bson = instance.GetProperty(pathParts);
            var key = bson?.ToString()?.Trim();
            if (string.IsNullOrEmpty(key)) continue;
            lookup.TryAdd(key, instance);
        }

        return lookup;
    }

    private async Task<(JsonElement? Element, IReadOnlyDictionary<string, UserSearchResult> VerifiedUsers)>
        PrepareImportValue(WorkflowInstance instance, string[] parts, PropertyDefinition property, string rawValue,
            CancellationToken ct)
    {
        modelService.EnsureWritable(instance, parts);
        var element = await ResolveRawValue(property, rawValue, ct);
        if (property is UserPropertyDefinition { UserSources: not null } &&
            !string.IsNullOrWhiteSpace(rawValue) && (element == null || element.Value.ValueKind == JsonValueKind.Null))
            throw new InvalidWorkflowStateException(instance.Id, "UserNotFound",
                $"No user was found for '{string.Join('.', parts)}'.");

        var verifiedUsers = await answerConversionService.ValidateUserSources(element, property, instance, parts, ct);
        return (element, verifiedUsers);
    }

    private async Task<BsonValue> ConvertRawValueToBson(PropertyDefinition prop, string rawValue, CancellationToken ct)
    {
        var element = await ResolveRawValue(prop, rawValue, ct);
        return await answerConversionService.ConvertToValue(element, prop, ct);
    }

    private async Task<JsonElement?> ResolveRawValue(PropertyDefinition prop, string rawValue, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawValue)) return null;

        return prop.DataType switch
        {
            DataType.Int when int.TryParse(rawValue, out var i)
                => JsonSerializer.SerializeToElement(i),
            DataType.Double when double.TryParse(rawValue, System.Globalization.NumberStyles.Any,
                    System.Globalization.CultureInfo.InvariantCulture, out var d)
                => JsonSerializer.SerializeToElement(d),
            DataType.User => await ResolveUserElement(rawValue, prop as UserPropertyDefinition, ct),
            _
                => JsonSerializer.SerializeToElement(rawValue)
        };
    }

    private async Task<JsonElement?> ResolveUserElement(string email, UserPropertyDefinition? property,
        CancellationToken ct)
    {
        var trimmedEmail = email.Trim();

        // User already exist in the user repository
        var user = await userRepository.GetByEmail(trimmedEmail, ct);
        if (user != null)
        {
            var userInput = new
            {
                userName = user.UserName, displayName = user.DisplayName, email = user.Email,
                organization = user.Organization
            };
            return JsonSerializer.SerializeToElement(userInput, AnswerConversionService.Options);
        }

        IEnumerable<ServiceUserSource?>? sources = property?.UserSources?.OfType<ServiceUserSource>();
        var allowsExternalUsers = property is { UserSources: not null, AllowsExternalUsers: true };
        foreach (var source in sources ?? [null])
        {
            var candidates = source == null
                ? await userService.FindUsers(trimmedEmail, allowsExternalUsers, ct: ct)
                : await userService.FindUsersForSource(trimmedEmail, allowsExternalUsers, source, ct);
            var match = candidates.FirstOrDefault(u =>
                string.Equals(u.Email, trimmedEmail, StringComparison.OrdinalIgnoreCase));
            if (match != null)
                return JsonSerializer.SerializeToElement(match, AnswerConversionService.Options);
        }

        return null;
    }

    private IEnumerable<Dictionary<string, string>> ParseFile(Stream fileStream, string contentType)
    {
        var parser = parsers.FirstOrDefault(p => p.CanHandle(contentType))
                     ?? throw new NotSupportedException($"File type '{contentType}' is not supported for import.");
        return parser.ParseRows(fileStream);
    }
}