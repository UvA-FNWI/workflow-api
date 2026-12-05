using MongoDB.Bson;
using UvA.Workflow.Tools;
using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel;
using ModelLookup = UvA.Workflow.Tools.Lookup;

namespace UvA.Workflow.Pdf;

public static class PdfLogoResolver
{
    private const string JointLogoUrl = "https://content.datanose.nl/hvauvalogo.jpg";

    public static string? GetLogoUrl(ObjectContext context) =>
        ResolveLogoUrl(context.Get("Institution"))
        ?? ResolveLogoUrl(context.Get("OrgUnit"));

    public static async Task<string?> GetLogoUrlAsync(
        WorkflowInstance instance,
        ObjectContext context,
        IWorkflowInstanceRepository repository,
        CancellationToken ct)
    {
        var url = GetLogoUrl(context);
        if (url != null)
            return url;

        foreach (var propertyName in new[] { "Institution", "OrgUnit" })
        {
            if (!instance.Properties.TryGetValue(propertyName, out var raw))
                continue;

            url = await ResolveLogoUrlFromReferencesAsync(raw, repository, ct);
            if (url != null)
                return url;
        }

        return null;
    }

    private static async Task<string?> ResolveLogoUrlFromReferencesAsync(
        BsonValue raw,
        IWorkflowInstanceRepository repository,
        CancellationToken ct)
    {
        var ids = ExtractReferenceIds(raw);
        if (ids.Length == 0)
            return null;

        if (ids.Length == 2)
            return JointLogoUrl;

        var departments = await repository.GetByIds(ids, ct);
        var codes = departments
            .Select(GetDepartmentInstitutionCode)
            .Select(NormalizeInstitutionCode)
            .Where(code => code != null)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (codes.Length == 2)
            return JointLogoUrl;

        return codes.Length > 0 ? LogoForInstitutionCode(codes[0]) : null;
    }

    private static string? ResolveLogoUrl(object? value) => value switch
    {
        Dictionary<ModelLookup, object> dict => LogoForInstitutionCode(GetInstitutionCode(dict)),
        Dictionary<ModelLookup, object>[] { Length: 2 } => JointLogoUrl,
        Dictionary<ModelLookup, object>[] dicts when dicts.Length > 0 =>
            LogoForInstitutionCode(GetInstitutionCode(dicts[0])),
        string code => LogoForInstitutionCode(NormalizeInstitutionCode(code)),
        string[] { Length: 2 } => JointLogoUrl,
        string[] codes when codes.Length > 0 => LogoForInstitutionCode(NormalizeInstitutionCode(codes[0])),
        _ => null
    };

    private static string[] ExtractReferenceIds(BsonValue raw) => raw switch
    {
        BsonArray array => array.Where(v => !v.IsBsonNull).Select(v => v.ToString()!).ToArray(),
        _ when !raw.IsBsonNull => [raw.ToString()!],
        _ => []
    };

    private static string? GetDepartmentInstitutionCode(WorkflowInstance department)
    {
        var institution = department.Properties.GetValueOrDefault("Institution") is { } institutionValue
                          && !institutionValue.IsBsonNull
            ? institutionValue.AsString
            : null;
        if (institution is "UvA" or "HvA")
            return institution;

        return department.Properties.GetValueOrDefault("ExternalId") is { } externalIdValue
               && !externalIdValue.IsBsonNull
            ? externalIdValue.AsString
            : institution;
    }

    /// <summary>
    /// Top-level departments use <c>Institution: Top</c>; logo codes live on <c>ExternalId</c> (UvA/HvA).
    /// Org units use <c>Institution: UvA|HvA</c> directly.
    /// </summary>
    private static string? GetInstitutionCode(Dictionary<ModelLookup, object> department)
    {
        var institution = department.GetValueOrDefault("Institution")?.ToString();
        if (institution is "UvA" or "HvA")
            return institution;

        return department.GetValueOrDefault("ExternalId")?.ToString()
               ?? NormalizeInstitutionCode(institution);
    }

    private static string? NormalizeInstitutionCode(string? code) =>
        code is "UvA" or "HvA" ? code : null;

    private static string? LogoForInstitutionCode(string? code) => code switch
    {
        "UvA" => "https://content.datanose.nl/uvalogo_regular_p_nl.jpg",
        "HvA" => "https://content.datanose.nl/hvalogo.png",
        _ => null
    };
}