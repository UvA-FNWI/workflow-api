using UvA.Workflow.Tools;
using UvA.Workflow.WorkflowModel;
using ModelLookup = UvA.Workflow.Tools.Lookup;

namespace UvA.Workflow.Pdf;

internal static class PdfEnrichmentLookups
{
    private static readonly string[] ReferenceProjectionNames =
        ["NameDutch", "NameEnglish", "ExternalId", "Institution", "Name", "Title"];

    public static IEnumerable<ModelLookup> ForForms(IEnumerable<Form> forms)
    {
        var lookups = new HashSet<ModelLookup>();
        foreach (var property in forms.SelectMany(f => f.PropertyDefinitions))
        {
            foreach (var lookup in ForProperty(property))
                lookups.Add(lookup);
        }

        lookups.Add("Institution.ExternalId");
        lookups.Add("Institution.Institution");
        lookups.Add("Institution.NameDutch");
        lookups.Add("Institution.NameEnglish");

        return lookups;
    }

    private static IEnumerable<ModelLookup> ForProperty(PropertyDefinition property)
    {
        yield return property.Name;

        if (property is not ReferencePropertyDefinition reference ||
            reference.WorkflowDefinition == null)
            yield break;

        foreach (var name in ReferenceProjectionNames)
        {
            if (reference.WorkflowDefinition.Properties.Any(p => p.Name == name))
                yield return $"{property.Name}.{name}";
        }
    }
}