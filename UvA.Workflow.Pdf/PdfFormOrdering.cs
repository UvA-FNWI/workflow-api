using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Pdf;

public static class PdfFormOrdering
{
    public static Form[] OrderForms(WorkflowDefinition definition, IEnumerable<Form> forms)
    {
        var rank = BuildStepRank(definition);
        return forms
            .OrderBy(form => rank.GetValueOrDefault(form.Step ?? form.Name, int.MaxValue))
            .ThenBy(form =>
            {
                var index = definition.Forms.FindIndex(f => f.Name == form.Name);
                return index >= 0 ? index : int.MaxValue;
            })
            .ThenBy(form => form.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static Dictionary<string, int> BuildStepRank(WorkflowDefinition definition)
    {
        var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        foreach (var stepName in ExpandSteps(definition.Steps))
            rank.TryAdd(stepName, index++);
        return rank;
    }

    private static List<string> ExpandSteps(IEnumerable<Step> steps)
    {
        var result = new List<string>();
        foreach (var step in steps)
            ExpandStep(step, result);
        return result;
    }

    private static void ExpandStep(Step step, List<string> result)
    {
        if (step.Children is not { Length: > 0 })
        {
            result.Add(step.Name);
            return;
        }

        if (step.HierarchyMode is StepHierarchyMode.Parallel or StepHierarchyMode.Sequential)
        {
            foreach (var child in step.Children)
                ExpandStep(child, result);
            return;
        }

        result.Add(step.Name);
    }
}