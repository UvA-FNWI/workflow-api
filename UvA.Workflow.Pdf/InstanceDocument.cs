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
    ObjectContext context) : Document(language)
{
    public override void Compose(IDocumentContainer container)
    {
        var definition = modelService.WorkflowDefinitions[instance.WorkflowDefinition];
        var exportedOn = FormatExportDate(DateTime.UtcNow, Language);
        container.Page(page =>
        {
            page.Margin(50);
            page.MarginTop(50);

            page.Header().Element(container =>
            {
                container.Column(column =>
                {
                    if (logo != null)
                        column.Item().Width(200).Image(logo).FitWidth();

                    column.Item().Height(100);

                    column.Item().Text(Localize(definition.Title ?? definition.Name))
                        .Style(TextStyle.Default.FontSize(30));
                    column.Item().Height(10);
                    column.Item().Text(Localize(definition.InstanceTitleTemplate?.Execute(context) ?? ""))
                        .Style(TextStyle.Default.FontSize(20).Bold());

                    column.Item().Height(30);

                    column.Item().Text($"{Localize("Exported", "Geëxporteerd")}: {exportedOn}");
                    column.Item().Height(5);
                });
            });
        });
    }

    private static readonly TimeZoneInfo ExportTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Amsterdam");

    /// <summary>
    /// Export date in Amsterdam time, written in the export language (e.g. "6 November 2026" / "6 november 2026").
    /// </summary>
    internal static string FormatExportDate(DateTime utcNow, Language language)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc), ExportTimeZone);
        var culture = CultureInfo.GetCultureInfo(language == Language.Nl ? "nl-NL" : "en-GB");
        return local.ToString("d MMMM yyyy", culture);
    }
}