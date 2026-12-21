using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.WorkflowModel;

public partial class ModelParser
{
    private void ValidateInstancePages(WorkflowDefinition definition)
    {
        if (definition.InstancePages.Count == 0) return;

        var knownSources = definition.Properties.Select(property => property.Name)
            .Concat(ContextKeys.Reserved)
            .Concat(definition.Events.SelectMany(ev => new[] { ev.Name + "Event", ev.Name + "EventActive" }))
            .ToHashSet();
        if (definition.AssessmentConfiguration != null) knownSources.Add("Assessment");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var page in definition.InstancePages)
        {
            try
            {
                if (!names.Add(page.Name))
                    throw new Exception("Duplicate page name.");

                ValidateInstancePage(page, definition);
                definition.ValidateReadLookups(page.Lookups);
                foreach (var lookup in page.Lookups.OfType<PropertyLookup>())
                    if (!knownSources.Contains(lookup.Parts[0]))
                        throw new Exception($"Unknown property '{lookup.Property}'.");
            }
            catch (Exception ex)
            {
                throw new Exception($"Invalid instance page '{page.Name}' in '{definition.Name}': {ex.Message}", ex);
            }
        }
    }

    private void ValidateInstancePage(InstancePage page, WorkflowDefinition definition)
    {
        if (string.IsNullOrEmpty(page.Name) ||
            page.Name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_'))
            throw new Exception("Use letters, numbers, hyphens or underscores for the page name.");
        if (page.Roles is not { Length: > 0 } || page.Roles.Any(role => !definition.Roles.Contains(role)))
            throw new Exception("Specify at least one role and use only known roles.");
        if (Empty(page.Title))
            throw new Exception("A title is required.");
        if (!Enum.IsDefined(page.Layout))
            throw new Exception("Page layout must be Normal or FullScreen.");

        CheckCondition(page.Condition);
        if (page.Button != null && page.Buttons != null)
            throw new Exception("Cannot specify both button and buttons.");
        foreach (var button in page.ConfiguredButtons)
        {
            if (button == null || Empty(button.Label))
                throw new Exception("Each button requires a label.");
            if (!ValidButtonUrl(button.Url))
                throw new Exception(
                    "Each button url must be an app path starting with / or an HTTPS URL with a fixed host.");
            if (button.Intent is { } intent && !Enum.IsDefined(intent))
                throw new Exception("Button intent must be Primary or Secondary.");
            CheckCondition(button.Condition);
        }

        if (page.Variants is not { Length: > 0 })
            throw new Exception("At least one variant is required.");
        foreach (var variant in page.Variants)
        {
            if (variant == null || Empty(variant.Message))
                throw new Exception("Each variant requires a message.");
            if (variant.Condition == null && variant != page.Variants[^1])
                throw new Exception("An unconditional variant must be last.");
            CheckCondition(variant.Condition);
        }

        var types = new HashSet<PageAnimationType>();
        foreach (var animation in page.Animations)
        {
            if (animation == null || !Enum.IsDefined(animation.Type) || !types.Add(animation.Type))
                throw new Exception("Each animation must specify a unique, supported type.");
            CheckCondition(animation.Condition);
        }

        void CheckCondition(Condition? condition)
        {
            if (condition == null) return;
            PreProcess(condition);
            ValidatePageCondition(condition.Part, definition);
        }

        static bool Empty(BilingualString? value) =>
            string.IsNullOrWhiteSpace(value?.En) && string.IsNullOrWhiteSpace(value?.Nl);
    }

    private static void ValidatePageCondition(IConditionPart? part, WorkflowDefinition definition)
    {
        switch (part)
        {
            case null or CompositeCondition { Count: 0 }:
                throw new Exception("Expected a non-empty condition.");
            case CompositeCondition composite:
                foreach (var child in composite) ValidatePageCondition(child?.Part, definition);
                break;
            case Value value:
                object?[] comparisons =
                [
                    value.Equal, value.LessThan, value.LessThanOrEqual, value.GreaterThan, value.GreaterThanOrEqual,
                    value.In, value.IsEmpty, value.MaxLength, value.MinLength
                ];
                if (string.IsNullOrWhiteSpace(value.Property) || comparisons.Count(item => item != null) != 1)
                    throw new Exception("A value condition requires a property and exactly one comparison.");
                break;
            case EventCondition ev when !definition.Events.Contains(ev.Id):
                throw new Exception($"Unknown event '{ev.Id}'.");
        }
    }

    private static bool ValidButtonUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Contains('\\') || url.Any(char.IsControl)) return false;
        if (url.StartsWith('/')) return !url.StartsWith("//", StringComparison.Ordinal);
        return url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
               Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.UserInfo.Length == 0;
    }
}