using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Expressions;

public record BilingualTemplate(Template En, Template Nl)
{
    [return: NotNullIfNotNull(nameof(source))]
    public static BilingualTemplate? Create(BilingualString? source)
        => source == null ? null : new BilingualTemplate(new Template(source.En), new Template(source.Nl));

    public BilingualString Apply(ObjectContext context)
        => new(En.Apply(context, CultureInfo.GetCultureInfo("en-GB")),
            Nl.Apply(context, CultureInfo.GetCultureInfo("nl-NL")));

    public IEnumerable<Lookup> Properties => [.. En.Properties, .. Nl.Properties];
}

public partial record Template : Expression
{
    private abstract record Part;

    private record Value(Expression Content) : Part;

    private record Text(string Content) : Part;

    public override Lookup[] Properties { get; }
    private readonly List<Part> _parts = [];

    [return: NotNullIfNotNull(nameof(source))]
    public static Template? Create(string? source)
        => source == null ? null : new(source);

    public Template(string template)
    {
        var matches = TemplateExpression().Matches(template);
        var i = 0;
        foreach (Match match in matches)
        {
            if (match.Index != i)
                _parts.Add(new Text(template[i..match.Index]));
            _parts.Add(new Value(ExpressionParser.Parse(match.Value[2..^2].Trim())));
            i = match.Index + match.Length;
        }

        _parts.Add(new Text(template[i..]));
        Properties = _parts.OfType<Value>().SelectMany(v => v.Content.Properties).ToArray();
    }

    /// True when the source contains at least one expression (i.e. it is not a plain literal).
    public bool HasExpressions => _parts.Any(p => p is Value);

    public override string Execute(ObjectContext context, CultureInfo? culture = null)
        => Apply(context, culture);

    private static string? RenderValue(Value v, ObjectContext context, CultureInfo? culture)
    {
        var result = v.Content.Execute(context, culture);

        string? Format(object? value) => culture != null && value is IFormattable formattable
            ? formattable.ToString(null, culture)
            : value?.ToString();

        return result is IEnumerable list && result is not string
            ? list.Cast<object?>().ToSeparatedString(Format)
            : Format(result);
    }

    public string Apply(ObjectContext context, CultureInfo? culture = null)
        => Render(context, culture, encodeUrlValues: false)!;

    /// <summary>Preserve the configured URL structure while treating each expression as a single value.</summary>
    public string? ApplyUrl(ObjectContext context)
        => Render(context, CultureInfo.InvariantCulture, encodeUrlValues: true);

    private string? Render(ObjectContext context, CultureInfo? culture, bool encodeUrlValues)
    {
        var builder = new StringBuilder();
        foreach (var part in _parts)
        {
            if (part is Text text)
                builder.Append(text.Content);
            else if (part is Value expression)
            {
                var value = RenderValue(expression, context, culture);
                if (encodeUrlValues)
                {
                    if (string.IsNullOrWhiteSpace(value) || value is "." or "..") return null;
                    value = Uri.EscapeDataString(value);
                }

                builder.Append(value);
            }
        }

        return builder.ToString();
    }

    // Match expressions with balanced pairs of double braces.
    [GeneratedRegex(@"\{\{(?:[^{}]|\{(?!\{)|\}(?!\})|(?<open>\{\{)|(?<-open>\}\}))*(?(open)(?!))\}\}")]
    private static partial Regex TemplateExpression();
}