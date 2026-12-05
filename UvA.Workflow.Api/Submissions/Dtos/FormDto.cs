using System.Collections;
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
        WorkflowAction[]? messageActions = null)
    {
        context = form.GetContext(context);
        var allPages = form.ActualForm.Pages.ToArray();
        var currentFormPages = form.GetCurrentPages().ToArray();
        var activePages = currentFormPages.Where(p => p.Condition.IsMet(context)).ToArray();
        var pageWeights =
            AssessmentHelpers.GetPageWeights(allPages.Where(page => page.Condition.IsMet(context)), context);
        var totalWeight = pageWeights.Values.Sum() ?? 0;
        var originalForm = form;

        var displayPages = currentFormPages
            .Where(p =>
                activePages.Any(active => active.Name == p.Name) ||
                PageHasStoredValues(p, originalForm, context))
            .ToArray();

        var questions = displayPages
            .SelectMany(p => p.Questions)
            .Distinct()
            .ToDictionary(property => property, property =>
            {
                var question = QuestionDto.Create(property, totalWeight);
                if (instanceId == null || messageActions == null)
                    return question;

                var path = form.PropertyName == null ? property.Name : $"{form.PropertyName}.{property.Name}";
                return WithMessages(question, form.WorkflowDefinition, instanceId, path, messageActions);
            });
        // Prefer the overriding form's own title; fall back to the target form's title, then its name.
        var title = form.Title ?? form.ActualForm.Title ?? form.ActualForm.Name;
        form = form.ActualForm;
        return new FormDto(
            form.Name,
            title,
            allPages.Select((p, i) =>
            {
                var isInCurrentForm = currentFormPages.Any(page => page.Name == p.Name);
                var isActive = displayPages.Any(page => page.Name == p.Name);
                var pageElements = isActive
                    ? p.PageElements.Select(e => PageElementDto.Create(e, questions, context))
                        .OfType<PageElementDto>()
                    : [];
                decimal? percentage = isActive && totalWeight != 0 && pageWeights.GetValueOrDefault(p) is { } weight
                    ? Math.Round(weight / totalWeight * 100, 2, MidpointRounding.AwayFromZero)
                    : null;
                return PageDto.Create(i, p, pageElements, isInCurrentForm, isActive, percentage);
            }).ToArray(),
            form.Layout,
            originalForm.Step,
            FormConfirmationDto.Create(form.Confirmation, context)
        );
    }

    private static bool PageHasStoredValues(Page page, Form originalForm, ObjectContext context)
    {
        foreach (var question in page.Questions)
        {
            var path = originalForm.PropertyName == null
                ? question.Name
                : $"{originalForm.PropertyName}.{question.Name}";
            if (HasMeaningfulStoredValue(context.Get(path)))
                return true;
        }

        return false;
    }

    private static bool HasMeaningfulStoredValue(object? value)
    {
        switch (value)
        {
            case null:
                return false;
            case string s:
                return !string.IsNullOrWhiteSpace(s);
            case bool:
                return true;
            case IEnumerable enumerable when value is not string:
            {
                foreach (var item in enumerable)
                    if (HasMeaningfulStoredValue(item))
                        return true;
                return false;
            }
            default:
                return true;
        }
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