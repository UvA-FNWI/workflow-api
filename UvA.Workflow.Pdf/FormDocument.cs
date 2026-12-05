using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using UvA.Workflow.Submissions;
using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Pdf;

public class FormDocument(
    WorkflowInstance instance,
    Form form,
    Language language,
    ObjectContext context,
    PdfAnswerFormatter formatter,
    IReadOnlyList<PropertyDefinition> questions) : Document(language)
{
    public override void Compose(IDocumentContainer container)
    {
        container.Page(page =>
        {
            page.Margin(50);
            page.Header().Element(ComposeHeader);
            page.Content().Element(ComposeContent);
        });
    }

    private void ComposeHeader(IContainer container)
    {
        var submissionState = FormSubmissionState.Resolve(instance, form, form.WorkflowDefinition);
        container.Column(column =>
        {
            column.Item().Text(Localize(ResolveFormSectionTitle(form)))
                .Style(TextStyle.Default.FontSize(20).SemiBold());
            if (submissionState.IsSubmitted && submissionState.DateSubmitted != null)
            {
                column.Item().Text(
                    $"{Localize("Submitted", "Ingediend")}: {submissionState.DateSubmitted:d MMMM yyyy}");
            }
            else
            {
                column.Item().Text(Localize("In progress", "In behandeling"));
            }

            column.Item().Height(15);
        });
    }

    private static BilingualString ResolveFormSectionTitle(Form form)
    {
        if (!string.IsNullOrWhiteSpace(form.Step))
        {
            var step = form.WorkflowDefinition.AllSteps.FirstOrDefault(s => s.Name == form.Step);
            if (step?.Title != null)
                return step.DisplayTitle;
        }

        return form.DisplayName;
    }

    private void ComposeContent(IContainer container)
    {
        container.Table(table =>
        {
            table.ColumnsDefinition(columns =>
            {
                columns.RelativeColumn(1);
                columns.ConstantColumn(5);
                columns.RelativeColumn(3);
            });

            table.Header(header =>
            {
                header.Cell().Element(CellStyle).Text(Localize("Question", "Vraag"));
                header.Cell();
                header.Cell().Element(CellStyle).Text(Localize("Answer", "Antwoord"));

                static IContainer CellStyle(IContainer container)
                    => container.DefaultTextStyle(x => x.SemiBold()).PaddingVertical(5).BorderBottom(1)
                        .BorderColor(Colors.Black);
            });

            foreach (var question in questions)
            {
                table.Cell().Element(CellStyle).Column(c =>
                {
                    c.Item().Text(Localize(question.ShortDisplayName));
                    if (question.Description != null)
                    {
                        c.Item().Height(4);
                        c.Item().Text(Localize(question.Description)).FontSize(8);
                    }
                });
                table.Cell();

                var answerText = formatter.Format(context, question, Language, instance);
                table.Cell().Element(CellStyle).Text(answerText);

                static IContainer CellStyle(IContainer container)
                    => container.PaddingVertical(5).BorderBottom(1).BorderColor(Colors.Grey.Lighten2);
            }
        });
    }
}