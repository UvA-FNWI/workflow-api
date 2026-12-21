using UvA.Workflow.Api.Infrastructure;
using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.Api.WorkflowInstances.Dtos;

public record InstancePageButtonDto(BilingualString Label, string Url, PageButtonIntent Intent);

public record InstancePageDto(
    InstancePageLayout Layout,
    BilingualString Title,
    BilingualString? Highlight,
    BilingualString Message,
    BilingualString? Footer,
    InstancePageButtonDto[] Buttons,
    PageAnimationType[] Animations)
{
    public static InstancePageDto? Resolve(WorkflowDefinition definition, InstancePage page, ObjectContext context)
    {
        if (!page.Condition.IsMet(context)) return null;

        var variant = page.Variants.FirstOrDefault(candidate => candidate.Condition.IsMet(context));
        if (variant == null) return null;

        var language = new WorkflowLocalization(definition);
        var title = language.Resolve(page.TitleTemplate.Apply(context));
        var highlight = language.Resolve(page.HighlightTemplate?.Apply(context));
        var message = language.Resolve(variant.MessageTemplate.Apply(context));
        // Resolve fills in missing translations. A blank value here means the template has no data.
        if (string.IsNullOrWhiteSpace(title.En) || string.IsNullOrWhiteSpace(message.En) ||
            highlight != null && string.IsNullOrWhiteSpace(highlight.En))
            return null;

        return new InstancePageDto(page.Layout, title, highlight, message,
            language.Resolve(variant.FooterTemplate?.Apply(context)), ResolveButtons(page, context, language),
            page.Animations.Where(animation => animation.Condition.IsMet(context))
                .Select(animation => animation.Type).ToArray());
    }

    private static InstancePageButtonDto[] ResolveButtons(InstancePage page, ObjectContext context,
        WorkflowLocalization language)
    {
        var visible = new List<(BilingualString Label, string Url, PageButtonIntent? Intent)>();
        foreach (var button in page.ConfiguredButtons)
        {
            if (!button.Condition.IsMet(context)) continue;
            var label = language.Resolve(button.LabelTemplate.Apply(context));
            var url = button.UrlTemplate.ApplyUrl(context);
            if (!string.IsNullOrWhiteSpace(label.En) && url != null)
                visible.Add((label, url, button.Intent));
        }

        var hasPrimary = visible.Any(button => button.Intent == PageButtonIntent.Primary);
        return visible.Select((button, index) => new InstancePageButtonDto(
            button.Label, button.Url,
            button.Intent ?? (index == 0 && !hasPrimary ? PageButtonIntent.Primary : PageButtonIntent.Secondary)
        )).ToArray();
    }
}