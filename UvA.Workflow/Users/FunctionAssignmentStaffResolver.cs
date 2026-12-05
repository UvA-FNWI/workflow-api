using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Users;

/// <summary>
/// Resolves involved-staff paths (e.g. <c>OrgUnit.ISO</c>) from active function assignments
/// when department holder lists are empty or stale.
/// </summary>
public class FunctionAssignmentStaffResolver(IFunctionAssignmentStore store)
{
    public async Task<InstanceUser[]> ResolveAsync(string propertyPath, ObjectContext context,
        CancellationToken ct = default)
    {
        var parts = propertyPath.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2)
            return [];

        var function = parts[1];
        if (!FunctionAssignmentNames.DepartmentMappedFunctions.Contains(function))
            return [];

        var departmentIds = ResolveDepartmentIds(parts[0], context).ToArray();
        if (departmentIds.Length == 0)
            return [];

        var assignments = await store.GetAll(ct);
        return departmentIds
            .SelectMany(departmentId => assignments
                .Where(a => a.IsActive)
                .Where(a => string.Equals(a.Function, function, StringComparison.OrdinalIgnoreCase))
                .Where(a => string.Equals(a.ScopeDepartmentId, departmentId, StringComparison.OrdinalIgnoreCase)))
            .Select(a => a.Person)
            .Where(p => p != null)
            .DistinctBy(p => p!.Id, StringComparer.OrdinalIgnoreCase)
            .Select(p => p!)
            .ToArray();
    }

    private static IEnumerable<string> ResolveDepartmentIds(string departmentProperty, ObjectContext context)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (context.LoadedReferenceValues.TryGetValue(departmentProperty, out var loaded))
        {
            foreach (var id in IdsFromReference(loaded))
            {
                if (seen.Add(id))
                    yield return id;
            }
        }

        foreach (var id in IdsFromReference(context.Get(departmentProperty)))
        {
            if (seen.Add(id))
                yield return id;
        }
    }

    private static IEnumerable<string> IdsFromReference(object? value)
    {
        switch (value)
        {
            case null:
                yield break;
            case string id when !string.IsNullOrWhiteSpace(id):
                yield return id;
                yield break;
            case Dictionary<string, object?> dict when dict.TryGetValue("Id", out var id) &&
                                                       id?.ToString() is { } text && !string.IsNullOrWhiteSpace(text):
                yield return text;
                yield break;
            case Dictionary<Lookup, object?> dict when dict.TryGetValue("Id", out var id) &&
                                                       id?.ToString() is { } lookupText &&
                                                       !string.IsNullOrWhiteSpace(lookupText):
                yield return lookupText;
                yield break;
            case System.Collections.IEnumerable enumerable when value is not string:
                foreach (var item in enumerable)
                foreach (var id in IdsFromReference(item))
                    yield return id;
                yield break;
            default:
            {
                var id = value.GetType().GetProperty("Id")?.GetValue(value)?.ToString();
                if (!string.IsNullOrWhiteSpace(id))
                    yield return id;
                break;
            }
        }
    }
}