using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using UvA.Workflow.Api.Infrastructure;
using UvA.Workflow.Infrastructure;
using UvA.Workflow.Pdf;
using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Api.Pdf;

public partial class PdfController(
    IWorkflowInstanceRepository repository,
    PdfService pdfService,
    RightsService rightsService,
    ModelService modelService,
    ILogger<PdfController> logger) : ApiControllerBase
{
    [HttpGet("{instanceId}/Document")]
    public async Task<ActionResult> GetDocument(string instanceId,
        [FromQuery] Language language = Language.En,
        CancellationToken ct = default)
    {
        var instance = await repository.GetById(instanceId, ct)
                       ?? throw new EntityNotFoundException("WorkflowInstance", instanceId);

        await EnsurePdfExportAllowed(instance);

        var forms = (await rightsService.GetAllowedActions(instance, RoleAction.View))
            .SelectMany(a => a.AllForms)
            .Distinct()
            .ToArray();

        var content = await pdfService.GenerateInstancePdf(instanceId, forms, language, ct);

        logger.LogInformation(
            "Exported instance PDF for workflow instance {WorkflowInstanceId} ({FormCount} forms)",
            instanceId,
            forms.Length);

        var definition = modelService.WorkflowDefinitions[instance.WorkflowDefinition];
        var title = definition.InstanceTitleTemplate?.Execute(modelService.CreateContext(instance))
                    ?? instance.Id;
        var filename = $"{SanitizeFileName(title)}.pdf";

        return File(content, "application/pdf", filename);
    }

    [HttpGet("{instanceId}/Forms/{formName}")]
    public async Task<ActionResult> GetFormDocument(string instanceId, string formName,
        [FromQuery] Language language = Language.En,
        CancellationToken ct = default)
    {
        var instance = await repository.GetById(instanceId, ct)
                       ?? throw new EntityNotFoundException("WorkflowInstance", instanceId);

        await EnsurePdfExportAllowed(instance);
        await rightsService.EnsureAuthorizedForAction(instance, RoleAction.View, formName);

        var content = await pdfService.GenerateSubmissionPdf(instanceId, formName, language, ct);

        var form = modelService.GetForm(instance, formName);
        var filename = $"{SanitizeFileName(form.DisplayName.En)}.pdf";

        return File(content, "application/pdf", filename);
    }

    private async Task EnsurePdfExportAllowed(WorkflowInstance instance)
    {
        var definition = modelService.WorkflowDefinitions[instance.WorkflowDefinition];
        if (!definition.IsPdfExportEnabled)
            throw new ForbiddenWorkflowActionException(instance.Id, RoleAction.ExportInstancePdf, null);

        await rightsService.EnsureAuthorizedForAction(instance, RoleAction.ExportInstancePdf);
    }

    private static string SanitizeFileName(string title)
    {
        var sanitized = InvalidFileNameChars().Replace(title, "_").Trim();
        return string.IsNullOrWhiteSpace(sanitized) ? "export" : sanitized;
    }

    [GeneratedRegex(@"[\\/:*?""<>|]+")]
    private static partial Regex InvalidFileNameChars();
}