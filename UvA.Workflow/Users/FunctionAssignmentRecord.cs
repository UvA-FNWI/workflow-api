namespace UvA.Workflow.Users;

public sealed record FunctionAssignmentRecord(
    string InstanceId,
    string? PersonUserName,
    string? PersonId,
    InstanceUser? Person,
    string? Function,
    string? InstitutionId,
    string? OrgUnitId,
    string Status)
{
    public bool IsActive =>
        string.Equals(Status, FunctionAssignmentNames.Active, StringComparison.OrdinalIgnoreCase);

    public bool IsRevoked =>
        string.Equals(Status, FunctionAssignmentNames.Revoked, StringComparison.OrdinalIgnoreCase);

    public string? ScopeDepartmentId =>
        string.IsNullOrWhiteSpace(OrgUnitId) ? InstitutionId : OrgUnitId;

    /// <summary>
    /// Grant identity: person + function + institution + org unit.
    /// Faculties have one parent institution. Cross-institution units (ICTS, AC, FS, UB)
    /// use two rows for UvA and HvA, same as DPO.UvA and DPO.HvA (ADR 0001, no Both).
    /// </summary>
    public string ScopeKey
    {
        get
        {
            if (string.Equals(Function, FunctionAssignmentNames.SystemAdmin, StringComparison.OrdinalIgnoreCase))
                return "";
            return $"{InstitutionId ?? ""}|{OrgUnitId ?? ""}";
        }
    }

    public bool SameGrantAs(FunctionAssignmentRecord other) =>
        string.Equals(PersonUserName, other.PersonUserName, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Function, other.Function, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(ScopeKey, other.ScopeKey, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Person, function, and scope are present — assignment form is complete but Status may still be unset.
    /// </summary>
    public bool HasCompleteScope
    {
        get
        {
            if (string.IsNullOrWhiteSpace(PersonUserName) || string.IsNullOrWhiteSpace(Function))
                return false;

            if (string.Equals(Function, FunctionAssignmentNames.SystemAdmin, StringComparison.OrdinalIgnoreCase))
                return true;

            if (string.Equals(Function, FunctionAssignmentNames.IM, StringComparison.OrdinalIgnoreCase))
                return !string.IsNullOrWhiteSpace(OrgUnitId);

            return !string.IsNullOrWhiteSpace(ScopeDepartmentId);
        }
    }
}