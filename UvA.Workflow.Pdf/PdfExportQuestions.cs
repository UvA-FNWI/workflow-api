using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Pdf;

internal static class PdfExportQuestions
{
    public static IReadOnlyList<PropertyDefinition> ForForm(
        WorkflowInstance instance,
        Form form,
        WorkflowDefinition definition,
        ModelService modelService,
        bool canViewHidden)
    {
        var status = modelService.GetQuestionStatus(instance, form, canViewHidden);
        return form.PropertyDefinitions
            .Where(q => !q.HideInResults)
            .Where(q => PdfFormFilter.IncludeProperty(definition, q.Name))
            .Where(q => status.TryGetValue(q.Name, out var s) && s.IsVisible)
            .Where(q => instance.HasAnswer(q.Name))
            .ToArray();
    }
}