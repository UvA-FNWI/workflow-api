namespace UvA.Workflow.Users;

public static class FunctionAssignmentNames
{
    public const string WorkflowDefinition = "FunctionAssignment";
    public const string Person = "Person";
    public const string Function = "Function";
    public const string Institution = "Institution";
    public const string OrgUnit = "OrgUnit";
    public const string Status = "Status";
    public const string FurtherAssignments = "FurtherAssignments";

    public const string Active = "Active";
    public const string Revoked = "Revoked";
    public const string Reactivated = "Reactivated";
    public const string Deleted = "Deleted";

    public const string SystemAdmin = "SystemAdmin";
    public const string IM = "IM";

    // Catalogue names until role YAML can mark global vs department-mapped.
    // CISO/CPO/DPO/CERT are institution-scoped chiefs with unscoped View (see everything
    // in the catalogue). ISO/PO/Viewer stay on Department user lists, not GetRoles.
    public static readonly HashSet<string> GlobalRoleFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        SystemAdmin, IM, "CISO", "CPO", "DPO", "CERT"
    };

    public static readonly HashSet<string> DepartmentMappedFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        IM, "ISO", "PO", "Viewer", "CISO", "CPO", "DPO", "CERT"
    };

    public static readonly HashSet<string> UnitScopeFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        IM, "ISO", "PO", "Viewer"
    };

    public static bool IsFunctionAssignment(string? workflowDefinition) =>
        string.Equals(workflowDefinition, WorkflowDefinition, StringComparison.OrdinalIgnoreCase);
}