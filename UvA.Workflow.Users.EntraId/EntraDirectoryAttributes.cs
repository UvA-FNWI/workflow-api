using System.Text.Json;

namespace UvA.Workflow.Users.EntraId;

/// <summary>
/// Short organisational labels from Entra / Exchange directory attributes (ADR 0042).
/// Prefer the Exchange custom attributes; fall back to on-premises extensionAttribute5–7.
/// </summary>
public static class EntraDirectoryAttributes
{
    public static string? ReadOrgHint(JsonElement user)
    {
        var faculty = FirstNonEmpty(
            ReadString(user, "msExchExtensionCustomAttribute1"),
            ReadOnPremisesExtension(user, 5));
        var org = FirstNonEmpty(
            ReadString(user, "msExchExtensionCustomAttribute2"),
            ReadOnPremisesExtension(user, 6));
        var unit = FirstNonEmpty(
            ReadString(user, "msExchExtensionCustomAttribute3"),
            ReadOnPremisesExtension(user, 7));

        var parts = new[] { faculty, org, unit }
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .Select(part => part!);
        var hint = string.Join(" · ", parts);
        return string.IsNullOrWhiteSpace(hint) ? null : hint;
    }

    private static string? ReadOnPremisesExtension(JsonElement user, int number)
    {
        if (!user.TryGetProperty("onPremisesExtensionAttributes", out var attributes) ||
            attributes.ValueKind != JsonValueKind.Object)
            return null;
        return ReadString(attributes, $"extensionAttribute{number}");
    }

    private static string? ReadString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            return null;
        var text = value.GetString()?.Trim().Trim(';').Trim();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
}