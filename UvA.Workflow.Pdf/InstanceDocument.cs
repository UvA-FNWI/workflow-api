using System.Globalization;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Pdf;

public abstract class Document : IDocument
{
    protected Language Language { get; }

    protected Document(Language language) => Language = language;

    protected string Localize(string en, string nl) => Language == Language.En ? en : nl;
    protected string Localize(BilingualString str) => Language == Language.En ? str.En : str.Nl;

    public abstract void Compose(IDocumentContainer container);
}

public class InstanceDocument(
    ModelService modelService,
    WorkflowInstance instance,
    Language language,
    byte[]? logo,
    ObjectContext context,
    ApplicationPdfMetadata? applicationMetadata = null) : Document(language)
{
    public override void Compose(IDocumentContainer container)
    {
        var definition = modelService.WorkflowDefinitions[instance.WorkflowDefinition];
        var exportedOn = FormatExportDate(DateTime.UtcNow, Language);
        container.Page(page =>
        {
            page.Margin(50);
            page.MarginTop(50);

            page.Content().Element(container =>
            {
                container.Column(column =>
                {
                    if (logo != null)
                        column.Item().Width(200).Image(logo).FitWidth();

                    column.Item().Height(60);

                    column.Item().Text(Localize(definition.Title ?? definition.Name))
                        .Style(TextStyle.Default.FontSize(30));
                    column.Item().Height(10);
                    column.Item().Text(Localize(definition.InstanceTitleTemplate?.Execute(context) ?? ""))
                        .Style(TextStyle.Default.FontSize(20).Bold());

                    column.Item().Height(24);

                    column.Item().Text($"{Localize("Exported", "Geëxporteerd")}: {exportedOn}")
                        .Style(TextStyle.Default.FontSize(11));

                    if (applicationMetadata != null)
                        column.Item().Element(ComposeApplicationMetadata(applicationMetadata));
                });
            });
        });
    }

    private Action<QuestPDF.Infrastructure.IContainer> ComposeApplicationMetadata(ApplicationPdfMetadata metadata)
        => container =>
        {
            container.PaddingTop(20).Column(column =>
            {
                column.Item().Height(12);
                column.Item().Text(Localize("Document metadata", "Documentmetadata"))
                    .Style(TextStyle.Default.FontSize(14).Bold());

                if (!string.IsNullOrWhiteSpace(metadata.DocumentVersionLabel))
                {
                    column.Item().PaddingTop(8).Text(text =>
                    {
                        text.Span(Localize("Document version", "Documentversie") + ": ")
                            .Bold();
                        text.Span(metadata.DocumentVersionLabel);
                    });
                }

                var releaseStatus = FormatReleaseStatus(metadata.ReleaseStatusRaw, Language);
                if (!string.IsNullOrWhiteSpace(releaseStatus))
                {
                    column.Item().PaddingTop(4).Text(text =>
                    {
                        text.Span(Localize("Release status", "Vrijgavestatus") + ": ")
                            .Bold();
                        text.Span(releaseStatus);
                    });
                }

                if (metadata.ApprovalLines.Count > 0)
                {
                    column.Item().PaddingTop(12).Text(Localize("Assurance milestones", "Assurance-mijlpalen"))
                        .Style(TextStyle.Default.FontSize(12).Bold());
                    foreach (var line in metadata.ApprovalLines)
                    {
                        var title = Localize(line.Title);
                        var when = line.EventDate == null
                            ? ""
                            : FormatExportDate(line.EventDate.Value.ToUniversalTime(), Language);
                        var by = string.IsNullOrWhiteSpace(line.ApproverDisplayName)
                            ? ""
                            : $" ({Localize("by", "door")} {line.ApproverDisplayName})";
                        column.Item().PaddingTop(4).Text($"{title}: {when}{by}")
                            .Style(TextStyle.Default.FontSize(10));
                    }
                }

                if (metadata.VersionHistory.Count > 0)
                {
                    column.Item().PaddingTop(16).Text(Localize("Version history", "Versiegeschiedenis"))
                        .Style(TextStyle.Default.FontSize(12).Bold());

                    column.Item().PaddingTop(6).Table(table =>
                    {
                        table.ColumnsDefinition(columns =>
                        {
                            columns.RelativeColumn(2);
                            columns.RelativeColumn(4);
                            columns.RelativeColumn(2);
                            columns.RelativeColumn(3);
                        });

                        table.Header(header =>
                        {
                            header.Cell().Text(Localize("Version", "Versie")).Bold();
                            header.Cell().Text(Localize("Release note", "Vrijgavenotitie")).Bold();
                            header.Cell().Text(Localize("Date", "Datum")).Bold();
                            header.Cell().Text(Localize("Approver", "Goedkeurder")).Bold();
                        });

                        foreach (var row in metadata.VersionHistory)
                        {
                            table.Cell().Text(row.VersionLabel);
                            table.Cell().Text(row.ReleaseNote ?? "—");
                            table.Cell().Text(row.ReleasedAt == null
                                ? "—"
                                : FormatExportDate(row.ReleasedAt.Value.ToUniversalTime(), Language));
                            table.Cell().Text(row.Approver ?? "—");
                        }
                    });
                }
            });
        };

    private static readonly TimeZoneInfo ExportTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Amsterdam");

    /// <summary>
    /// Export date in Amsterdam time, written in the export language (e.g. "6 November 2026" / "6 november 2026").
    /// </summary>
    internal static string? FormatReleaseStatus(string? raw, Language language)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var normalized = raw.TrimStart('=');
        return normalized switch
        {
            "Approved" => language == Language.Nl ? "Goedgekeurd" : "Approved",
            "Concept" => language == Language.Nl ? "Concept" : "Concept",
            "InReview" => language == Language.Nl ? "In beoordeling" : "In review",
            "Restricted" => language == Language.Nl ? "Beperkt toegestaan" : "Restricted",
            "FacultySpecific" => language == Language.Nl ? "Faculteitsspecifiek" : "Faculty-specific",
            _ => normalized
        };
    }

    internal static string FormatExportDate(DateTime utcNow, Language language)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc), ExportTimeZone);
        var culture = CultureInfo.GetCultureInfo(language == Language.Nl ? "nl-NL" : "en-GB");
        return local.ToString("d MMMM yyyy", culture);
    }
}