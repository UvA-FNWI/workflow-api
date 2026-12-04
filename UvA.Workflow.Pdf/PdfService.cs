using iText.Kernel.Pdf;
using iText.Kernel.Utils;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using UvA.Workflow.Infrastructure;
using UvA.Workflow.Persistence;
using UvA.Workflow.Tools;
using UvA.Workflow.Users;
using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Pdf;

public enum Language
{
    En,
    Nl
}

public class PdfService(
    ModelService modelService,
    InstanceService instanceService,
    IWorkflowInstanceRepository instanceRepository,
    RightsService rightsService,
    IArtifactService artifactService,
    IUserRepository userRepository,
    WorkflowInstanceService workflowInstanceService)
{
    private const int LogoFetchTimeoutSeconds = 10;
    private const int MaxMergedAttachmentBytes = 25 * 1024 * 1024;
    private const int MaxMergedAttachmentPages = 200;
    private const int MaxFormsPerExport = 100;

    static PdfService() => QuestPDF.Settings.License = LicenseType.Community;

    private static readonly HttpClient LogoHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(LogoFetchTimeoutSeconds),
        DefaultRequestHeaders = { { "User-Agent", "UvA-Workflow-Pdf" } }
    };

    public async Task<byte[]> GenerateInstancesPdf(string[] instanceIds, Language language, CancellationToken ct)
    {
        var insts = (await instanceRepository.GetByIds(instanceIds, ct)).ToArray();
        foreach (var inst in insts)
            await EnsureExportAuthorized(inst);

        var docs = new List<IDocument>();
        foreach (var inst in insts)
            docs.AddRange(await GetInstanceDocuments(inst, language, forms: null, ct));

        var doc = QuestPDF.Fluent.Document.Merge(docs);

        return doc.UseContinuousPageNumbers().GeneratePdf();
    }

    public async Task<byte[]> GenerateInstancePdf(string instanceId, string[] forms, Language language,
        CancellationToken ct)
    {
        var inst = await instanceRepository.GetById(instanceId, ct);
        if (inst == null) throw new ArgumentException("Invalid instance ID", nameof(instanceId));

        await EnsureExportAuthorized(inst);

        var doc = QuestPDF.Fluent.Document.Merge(await GetInstanceDocuments(inst, language, forms, ct));

        return doc.UseContinuousPageNumbers().GeneratePdf();
    }

    public async Task<byte[]> GenerateSubmissionPdf(string instanceId, string formName, Language language,
        CancellationToken ct)
    {
        var inst = await instanceRepository.GetById(instanceId, ct);
        if (inst == null) throw new ArgumentException("Invalid instance ID", nameof(instanceId));

        await EnsureExportAuthorized(inst);

        var workflowDefinition = modelService.WorkflowDefinitions[inst.WorkflowDefinition];
        if (!PdfFormFilter.IncludeForm(workflowDefinition, formName))
            throw new ArgumentException($"Form {formName} is excluded from PDF export", nameof(formName));

        var form = modelService.GetForm(inst, formName);
        var canViewHidden = await rightsService.Can(inst, RoleAction.ViewHidden, form.Name);
        if (!PdfFormSelector.ShouldInclude(inst, form, workflowDefinition, modelService, canViewHidden))
            throw new ArgumentException($"Form {formName} has no exportable content", nameof(formName));

        var context = modelService.CreateContext(inst);

        await instanceService.Enrich(workflowDefinition, [context], PdfEnrichmentLookups.ForForms([form]), ct);

        var usersById = await ResolveUsers(inst, [form], ct);
        var formatter = new PdfAnswerFormatter(usersById);
        var questions = PdfExportQuestions.ForForm(inst, form, workflowDefinition, modelService, canViewHidden);

        var doc = new FormDocument(inst, form, language, context, formatter, questions);
        var formBytes = doc.GeneratePdf();

        var fileProperties = form.PropertyDefinitions.Where(p => p.DataType == DataType.File);

        var files = fileProperties.SelectMany(p => context.Get(p.Name) switch
        {
            ArtifactInfo ai => [ai],
            ArtifactInfo[] ais => ais,
            _ => []
        }).Where(p => p.Name.ToLower().EndsWith(".pdf")).ToArray();
        if (files.Length == 0)
            return formBytes;

        var artifacts = await files.SelectAsync((f, t) => artifactService.GetArtifact(f.ArtifactId, t), ct);

        return MergePdfs([formBytes, .. artifacts.Where(f => f != null).Select(f => f!.Content)]);
    }

    private async Task EnsureExportAuthorized(WorkflowInstance instance)
    {
        var definition = modelService.WorkflowDefinitions[instance.WorkflowDefinition];
        if (!definition.IsPdfExportEnabled)
            throw new ForbiddenWorkflowActionException(instance.Id, RoleAction.ExportInstancePdf, null);

        await rightsService.EnsureAuthorizedForAction(instance, RoleAction.ExportInstancePdf);
    }

    private async Task<IEnumerable<IDocument>> GetInstanceDocuments(WorkflowInstance inst, Language language,
        string[]? forms = null, CancellationToken ct = default)
    {
        var allowed = await rightsService.GetAllowedActions(inst, RoleAction.View);

        forms ??= allowed.SelectMany(f => f.AllForms).Distinct().ToArray();

        var workflowDefinition = modelService.WorkflowDefinitions[inst.WorkflowDefinition];
        var candidateForms = forms
            .Where(name => PdfFormFilter.IncludeForm(workflowDefinition, name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => modelService.GetForm(inst, name));
        var includedForms = new List<Form>();
        foreach (var form in candidateForms)
        {
            var canViewHidden = await rightsService.Can(inst, RoleAction.ViewHidden, form.Name);
            if (PdfFormSelector.ShouldInclude(inst, form, workflowDefinition, modelService, canViewHidden))
                includedForms.Add(form);
        }

        if (includedForms.Count > MaxFormsPerExport)
            includedForms = includedForms.Take(MaxFormsPerExport).ToList();

        var formModels = PdfFormOrdering.OrderForms(workflowDefinition, includedForms);
        var context = modelService.CreateContext(inst);

        await instanceService.Enrich(
            workflowDefinition,
            [context],
            PdfEnrichmentLookups.ForForms(formModels),
            ct);

        var usersById = await ResolveUsers(inst, formModels, ct);
        var formatter = new PdfAnswerFormatter(usersById);

        byte[]? logo = null;
        var logoUrl = await PdfLogoResolver.GetLogoUrlAsync(inst, context, instanceRepository, ct);
        if (logoUrl != null)
        {
            try
            {
                logo = await LogoHttpClient.GetByteArrayAsync(logoUrl, ct);
            }
            catch
            {
                // Logo is optional for v0 export.
            }
        }

        ApplicationPdfMetadata? applicationMetadata = null;
        if (workflowDefinition.IsDocumentVersionsEnabled)
        {
            var history = await workflowInstanceService.GetInstanceHistory(inst.Id, ct);
            var releaseUserIds = history.EventLogs.Select(log => log.ExecutedBy).Distinct().ToList();
            var releaseUsers = (await userRepository.GetByIds(releaseUserIds, ct)).ToDictionary(u => u.Id);
            applicationMetadata = ApplicationPdfMetadataBuilder.Build(
                inst,
                context,
                workflowDefinition,
                history,
                releaseUsers);
        }

        var documents = new List<IDocument>
        {
            new InstanceDocument(modelService, inst, language, logo, context, applicationMetadata)
        };

        foreach (var form in formModels)
        {
            var canViewHidden = await rightsService.Can(inst, RoleAction.ViewHidden, form.Name);
            var questions = PdfExportQuestions.ForForm(inst, form, workflowDefinition, modelService, canViewHidden);
            documents.Add(new FormDocument(inst, form, language, context, formatter, questions));
        }

        return documents;
    }

    private async Task<IReadOnlyDictionary<string, User>> ResolveUsers(WorkflowInstance instance, Form[] forms,
        CancellationToken ct)
    {
        var userIds = forms
            .SelectMany(f => f.PropertyDefinitions)
            .Where(q => q.DataType == DataType.User)
            .SelectMany(q =>
            {
                if (!instance.Properties.TryGetValue(q.Name, out var raw))
                    return [];
                return ObjectContext.GetValue(raw, q) switch
                {
                    InstanceUser user => new[] { user.Id },
                    InstanceUser[] users => users.Select(u => u.Id),
                    _ => []
                };
            })
            .Distinct()
            .ToList();

        if (userIds.Count == 0)
            return new Dictionary<string, User>();

        return (await userRepository.GetByIds(userIds, ct)).ToDictionary(u => u.Id);
    }

    private static byte[] MergePdfs(IEnumerable<byte[]> pdfs)
    {
        using var targetStream = new MemoryStream();
        using (var target = new PdfDocument(new PdfWriter(targetStream)))
        {
            var merger = new PdfMerger(target);
            var mergedPages = 0;
            foreach (var pdf in pdfs)
            {
                if (pdf.Length > MaxMergedAttachmentBytes)
                    continue;

                using var sourceStream = new MemoryStream(pdf);
                try
                {
                    using var source = new PdfDocument(new PdfReader(sourceStream));
                    var pages = source.GetNumberOfPages();
                    if (mergedPages + pages > MaxMergedAttachmentPages)
                        continue;

                    merger.Merge(source, 1, pages);
                    mergedPages += pages;
                }
                catch
                {
                    // Skip invalid or unsupported attachment PDFs.
                }
            }
        }

        return targetStream.ToArray();
    }
}