namespace UvA.Workflow.Users;

public interface IFunctionAssignmentStore
{
    Task<IReadOnlyList<FunctionAssignmentRecord>> GetAll(CancellationToken ct = default);

    Task<IReadOnlyList<FunctionAssignmentRecord>> GetForPerson(string userName, CancellationToken ct = default);

    Task RebuildDepartmentHolders(string function, string departmentId, CancellationToken ct = default);

    /// <summary>
    /// Top Department instance (UvA/HvA) for this OrgUnit's <c>Department.Institution</c> string.
    /// FunctionAssignment.Institution is a Department reference; OrgUnit.Institution is not.
    /// </summary>
    Task<string?> FindInstitutionInstanceIdForOrgUnit(string orgUnitId, CancellationToken ct = default);

    Task SetAssignmentProperty(WorkflowInstance instance, string property, string value,
        CancellationToken ct = default);
}