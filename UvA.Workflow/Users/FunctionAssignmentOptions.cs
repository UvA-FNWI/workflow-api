namespace UvA.Workflow.Users;

public class FunctionAssignmentOptions
{
    public const string Section = "FunctionAssignment";

    /// <summary>
    /// SurfConext uids granted SystemAdmin only when no SystemAdmin assignment exists yet
    /// (empty database / new PR). Not a live roster: adding a uid later does not grant.
    /// Comma-separated in env: FunctionAssignment__BootstrapSystemAdminUids
    /// </summary>
    public string? BootstrapSystemAdminUids { get; set; }

    public IReadOnlyList<string> ParseBootstrapUids()
    {
        if (string.IsNullOrWhiteSpace(BootstrapSystemAdminUids))
            return [];

        return BootstrapSystemAdminUids
            .Split([',', ';', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries)
            .Select(uid => uid.Trim().ToLowerInvariant())
            .Where(uid => uid.Length > 0)
            .Distinct()
            .ToArray();
    }
}