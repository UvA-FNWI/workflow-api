using UvA.Workflow.Assessments;
using UvA.Workflow.WorkflowModel;
using UvA.Workflow.WorkflowModel.Conditions;
using WorkflowAction = UvA.Workflow.WorkflowModel.Action;

namespace UvA.Workflow.Api.Submissions.Dtos;

public record FormDto(
    string Name,
    BilingualString Title,
    PageDto[] Pages,
    FormLayout Layout,
    string? Step,
    FormConfirmationDto? Confirmation = null)
{
    public static FormDto Create(Form form, ObjectContext context, string? instanceId = null,
        WorkflowAction[]? messageActions = null, bool preview = false)
    {
        context = form.GetContext(context);
        var allPages = form.ActualForm.Pages.ToArray();
        var currentFormPages = form.GetCurrentPages().ToArray();
        var activePages =
            preview ? currentFormPages : currentFormPages.Where(p => p.Condition.IsMet(context)).ToArray();
        var weightedPages = preview ? allPages : allPages.Where(page => page.Condition.IsMet(context));
        var pageWeights =
            AssessmentHelpers.GetPageWeights(weightedPages, context, includeConditionalQuestions: preview);
        var totalWeight = pageWeights.Values.Sum() ?? 0;

        PageDto CreatePage(Page page, int index)
        {
            var isInCurrentForm = currentFormPages.Contains(page);
            if (!activePages.Contains(page))
                return PageDto.Create(index, page, [], isInCurrentForm, false, null);

            var weight = pageWeights[page];
            var basis = AssessmentHelpers.GetPercentageBasis(form, page, weight, totalWeight);
            var questions = page.Questions.Distinct().ToDictionary(property => property, property =>
            {
                var question = QuestionDto.Create(property, basis);
                if (instanceId == null || messageActions == null)
                    return question;

                var path = form.PropertyName == null ? property.Name : $"{form.PropertyName}.{property.Name}";
                return WithMessages(question, form.WorkflowDefinition, instanceId, path, messageActions);
            });
            var elements = page.PageElements.Select(e => PageElementDto.Create(e, questions, context, preview))
                .OfType<PageElementDto>();
            var percentage = basis.PercentageOf(weight);
            return PageDto.Create(index, page, elements, isInCurrentForm, true,
                percentage == null ? null : Math.Round(percentage.Value, 2, MidpointRounding.AwayFromZero));
        }

        // Prefer the overriding form's own title; fall back to the target form's title, then its name.
        var actual = form.ActualForm;
        return new FormDto(
            actual.Name,
            form.Title ?? actual.Title ?? actual.Name,
            allPages.Select(CreatePage).ToArray(),
            actual.Layout,
            form.Step,
            preview ? null : FormConfirmationDto.Create(actual.Confirmation, context)
        );
    }

    private static QuestionDto WithMessages(QuestionDto question, WorkflowDefinition definition, string instanceId,
        string path, WorkflowAction[] actions)
    {
        var messages = QuestionMessagesDto.Create(definition, instanceId, path, actions);
        if (messages == null)
            return question;

        question = question with { Messages = messages };
        return question is ObjectQuestionDto { SubProperties: { } children } embedded
            ? embedded with
            {
                SubProperties = children.Select(child =>
                    WithMessages(child, definition, instanceId, $"{path}.{child.Name}", actions)).ToArray()
            }
            : question;
    }
}

public record FormConfirmationDto(
    BilingualString Title,
    BilingualString Text)
{
    public static FormConfirmationDto? Create(FormConfirmation? confirmation, ObjectContext context)
        => confirmation == null
            ? null
            : new FormConfirmationDto(
                confirmation.TitleTemplate.Apply(context),
                confirmation.TextTemplate.Apply(context));
}