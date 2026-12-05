using UvA.Workflow.Persistence;
using UvA.Workflow.Tools;
using UvA.Workflow.Users;
using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel;
using ModelLookup = UvA.Workflow.Tools.Lookup;

namespace UvA.Workflow.Pdf;

public class PdfAnswerFormatter(IReadOnlyDictionary<string, User> usersById)
{
    public string Format(ObjectContext context, PropertyDefinition question, Language language,
        WorkflowInstance instance)
    {
        var value = context.Get(question.Name);

        return question.DataType switch
        {
            DataType.Choice when value is string choice =>
                LocalizeChoice(question, choice, language),
            DataType.Choice when value is string[] choices =>
                choices.Select(c => LocalizeChoice(question, c, language)).ToSeparatedString(),
            DataType.User when value is InstanceUser user =>
                FormatUser(user),
            DataType.User when value is InstanceUser[] users =>
                users.Select(FormatUser).ToSeparatedString(),
            DataType.Reference =>
                FormatReference(value, language),
            DataType.File when value is ArtifactInfo file =>
                file.Name,
            DataType.File when value is ArtifactInfo[] files =>
                files.Select(f => f.Name).ToSeparatedString(),
            DataType.Date or DataType.DateTime when value is DateTime date =>
                date.ToString("d MMM yyyy"),
            DataType.Check when value is bool boolean =>
                language == Language.Nl ? boolean ? "Ja" : "Nee" : boolean ? "Yes" : "No",
            _ => FormatFallback(value, question, instance)
        };
    }

    private string FormatFallback(object? value, PropertyDefinition question, WorkflowInstance instance)
    {
        if (value == null && instance.Properties.TryGetValue(question.Name, out var raw))
            value = ObjectContext.GetValue(raw, question);

        return value switch
        {
            DateTime d => d.ToString("d MMM yyyy"),
            InstanceUser u => FormatUser(u),
            InstanceUser[] us => us.Select(FormatUser).ToSeparatedString(),
            string[] ss => ss.ToSeparatedString(),
            Dictionary<string, object>[] docs => docs.ToSeparatedString(d => d.Values.ToSeparatedString(), "\n"),
            bool b => b ? "Yes" : "No",
            _ => value?.ToString() ?? ""
        };
    }

    private string FormatUser(InstanceUser user)
    {
        if (!string.IsNullOrWhiteSpace(user.DisplayName))
            return user.DisplayName;
        if (usersById.TryGetValue(user.Id, out var resolved) && !string.IsNullOrWhiteSpace(resolved.DisplayName))
            return resolved.DisplayName;
        return user.UserName ?? user.Email ?? user.Id;
    }

    private static string LocalizeChoice(PropertyDefinition question, string choice, Language language)
    {
        if (question is not ChoicePropertyDefinition choiceProperty)
            return choice;

        var text = choiceProperty.Values?.GetOrDefault(choice)?.Text;
        if (text == null) return choice;
        return language == Language.Nl ? text.Nl : text.En;
    }

    private static string FormatReference(object? value, Language language)
    {
        return value switch
        {
            Dictionary<ModelLookup, object> dict => FormatReferenceDictionary(dict, language),
            Dictionary<ModelLookup, object>[] dicts =>
                dicts.Select(d => FormatReferenceDictionary(d, language)).ToSeparatedString(),
            string id => id,
            string[] ids => ids.ToSeparatedString(),
            _ => value?.ToString() ?? ""
        };
    }

    private static string FormatReferenceDictionary(Dictionary<ModelLookup, object> values, Language language)
    {
        var dutch = values.GetValueOrDefault("NameDutch")?.ToString();
        var english = values.GetValueOrDefault("NameEnglish")?.ToString();
        var localized = language == Language.Nl
            ? dutch ?? english
            : english ?? dutch;
        if (!string.IsNullOrWhiteSpace(localized))
            return localized;

        return values.GetValueOrDefault("Name")?.ToString()
               ?? values.GetValueOrDefault("Title")?.ToString()
               ?? values.GetValueOrDefault("ExternalId")?.ToString()
               ?? "";
    }

    internal static bool UseMultilineLayout(PropertyDefinition question) =>
        question is StringPropertyDefinition { Control: StringControl.TextArea };
}