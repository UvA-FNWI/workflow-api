using Microsoft.Extensions.Logging;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Users;

public class FunctionAssignmentStore(
    IWorkflowInstanceRepository repository,
    ModelService modelService,
    ILogger<FunctionAssignmentStore> logger) : IFunctionAssignmentStore
{
    public async Task<IReadOnlyList<FunctionAssignmentRecord>> GetAll(CancellationToken ct = default)
    {
        if (!modelService.WorkflowDefinitions.ContainsKey(FunctionAssignmentNames.WorkflowDefinition))
            return [];

        var instances = await repository.GetByWorkflowDefinition(
            FunctionAssignmentNames.WorkflowDefinition,
            Builders<WorkflowInstance>.Filter.Empty,
            ct);
        return instances.Select(FunctionAssignmentParser.Parse).ToList();
    }

    public async Task<IReadOnlyList<FunctionAssignmentRecord>> GetForPerson(string userName,
        CancellationToken ct = default)
    {
        if (!modelService.WorkflowDefinitions.ContainsKey(FunctionAssignmentNames.WorkflowDefinition))
            return [];
        if (string.IsNullOrWhiteSpace(userName))
            return [];

        var filter = Builders<WorkflowInstance>.Filter.Regex(
            $"Properties.{FunctionAssignmentNames.Person}.UserName",
            new BsonRegularExpression($"^{System.Text.RegularExpressions.Regex.Escape(userName)}$", "i"));
        var instances = await repository.GetByWorkflowDefinition(
            FunctionAssignmentNames.WorkflowDefinition, filter, ct);
        return instances.Select(FunctionAssignmentParser.Parse).ToList();
    }

    public async Task RebuildDepartmentHolders(string function, string departmentId, CancellationToken ct = default)
    {
        if (!FunctionAssignmentNames.DepartmentMappedFunctions.Contains(function))
            return;
        if (string.IsNullOrWhiteSpace(departmentId))
            return;
        if (!modelService.WorkflowDefinitions.ContainsKey("Department"))
            return;

        var department = await repository.GetById(departmentId, ct);
        if (department == null ||
            !string.Equals(department.WorkflowDefinition, "Department", StringComparison.OrdinalIgnoreCase))
        {
            logger.LogWarning("Function assignment scope {DepartmentId} is not a Department instance", departmentId);
            return;
        }

        var assignments = await GetAll(ct);
        var holders = assignments
            .Where(a => a.IsActive)
            .Where(a => string.Equals(a.Function, function, StringComparison.OrdinalIgnoreCase))
            .Where(a => string.Equals(a.ScopeDepartmentId, departmentId, StringComparison.OrdinalIgnoreCase))
            .Select(a => a.Person)
            .Where(p => p != null)
            .DistinctBy(p => p!.Id, StringComparer.OrdinalIgnoreCase)
            .Select(p => p!.ToBsonDocument())
            .ToArray();

        await repository.UpdateFields(department.Id,
            Builders<WorkflowInstance>.Update.Set(i => i.Properties[function], new BsonArray(holders)),
            ct);
    }

    public async Task<string?> FindInstitutionInstanceIdForOrgUnit(string orgUnitId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(orgUnitId))
            return null;

        var orgUnit = await GetDepartment(orgUnitId, ct);
        if (orgUnit == null)
        {
            logger.LogWarning("Function assignment OrgUnit {OrgUnitId} is not a Department instance", orgUnitId);
            return null;
        }

        var institutionExternalId = ReadString(orgUnit, "Institution");
        if (string.IsNullOrWhiteSpace(institutionExternalId) ||
            string.Equals(institutionExternalId, "Top", StringComparison.OrdinalIgnoreCase))
            return null;

        var institution = await GetDepartment(institutionExternalId, ct);
        if (institution == null)
        {
            logger.LogWarning(
                "Function assignment OrgUnit {OrgUnitId} Institution {Institution} has no Department instance",
                orgUnitId, institutionExternalId);
            return null;
        }

        return institution.Id;
    }

    public async Task SetAssignmentProperty(WorkflowInstance instance, string property, string value,
        CancellationToken ct = default)
    {
        instance.SetProperty(value, property);
        await repository.UpdateFields(instance.Id,
            Builders<WorkflowInstance>.Update.Set(i => i.Properties[property], value),
            ct);
    }

    private async Task<WorkflowInstance?> GetDepartment(string idOrExternalId, CancellationToken ct)
    {
        var byId = await repository.GetById(idOrExternalId, ct);
        if (byId != null &&
            string.Equals(byId.WorkflowDefinition, "Department", StringComparison.OrdinalIgnoreCase))
            return byId;

        var matches = (await repository.GetByWorkflowDefinition("Department",
            Builders<WorkflowInstance>.Filter.Eq("Properties.ExternalId", idOrExternalId), ct)).ToList();
        if (matches.Count == 0)
            return null;

        return matches.FirstOrDefault(department =>
                   string.Equals(ReadString(department, "Institution"), "Top",
                       StringComparison.OrdinalIgnoreCase))
               ?? matches[0];
    }

    private static string? ReadString(WorkflowInstance instance, string property)
    {
        var value = instance.Properties?.GetValueOrDefault(property);
        if (value == null || value.IsBsonNull)
            return null;
        return value.IsString ? value.AsString : value.ToString();
    }
}