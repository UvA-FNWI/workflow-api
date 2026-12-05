using UvA.Workflow.Submissions;
using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Pdf;

public static class PdfFormSelector
{
    public static Form[] SelectForms(
        WorkflowInstance instance,
        WorkflowDefinition definition,
        ModelService modelService,
        IEnumerable<string> candidateFormNames)
        => PdfFormOrdering.OrderForms(
            definition,
            candidateFormNames
                .Where(name => PdfFormFilter.IncludeForm(definition, name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(name => modelService.GetForm(instance, name))
                .Where(form => ShouldInclude(instance, form, definition, modelService)));

    public static bool ShouldInclude(
        WorkflowInstance instance,
        Form form,
        WorkflowDefinition definition,
        ModelService modelService,
        bool canViewHidden = true)
    {
        if (FormSubmissionState.Resolve(instance, form, definition).IsSubmitted)
            return true;

        return PdfExportQuestions.ForForm(instance, form, definition, modelService, canViewHidden).Count > 0;
    }
}