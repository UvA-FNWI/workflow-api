using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Serilog;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Expressions;

public sealed class TemplateException(string message, Exception? inner = null) : Exception(message, inner);

public record BilingualTemplate(Template En, Template Nl)
{
    [return: NotNullIfNotNull(nameof(source))]
    public static BilingualTemplate? Create(BilingualString? source)
        => source == null ? null : new BilingualTemplate(new Template(source.En ?? ""), new Template(source.Nl ?? ""));

    public BilingualString Apply(ObjectContext context)
        => new(En.Apply(context, CultureInfo.GetCultureInfo("en-GB")),
            Nl.Apply(context, CultureInfo.GetCultureInfo("nl-NL")));

    internal BilingualString Execute(ObjectContext context)
        => new(En.Execute(context, CultureInfo.GetCultureInfo("en-GB")),
            Nl.Execute(context, CultureInfo.GetCultureInfo("nl-NL")));

    public (BilingualString Value, BilingualString? Error) TryExecute(ObjectContext context)
    {
        var en = En.TryExecute(context, CultureInfo.GetCultureInfo("en-GB"));
        var nl = Nl.TryExecute(context, CultureInfo.GetCultureInfo("nl-NL"));
        var error = en.Error == null && nl.Error == null
            ? null
            : new BilingualString(en.Error ?? "", nl.Error ?? "");
        return (new BilingualString(en.Value ?? "", nl.Value ?? ""), error);
    }

    public IEnumerable<Lookup> Properties => [.. En.Properties, .. Nl.Properties];
}

public partial record Template : Expression
{
    internal const string ErrorText = "[TEMPLATE ERROR]";

    private abstract record Part;

    private record Value(string Source, Expression Content) : Part;

    private record Invalid(string Message) : Part;

    private record Text(string Content) : Part;

    public override Lookup[] Properties { get; }
    private readonly List<Part> _parts = [];
    internal override IEnumerable<string> TemplateErrors => _parts.OfType<Invalid>().Select(part => part.Message);

    [return: NotNullIfNotNull(nameof(source))]
    public static Template? Create(string? source)
        => source == null ? null : new(source);

    public Template(string template)
    {
        var i = 0;
        foreach (Match match in TemplateExpression().Matches(template))
        {
            AddText(template[i..match.Index]);
            _parts.Add(ParseValue(match.Value[2..^2].Trim()));
            i = match.Index + match.Length;
        }

        AddText(template[i..]);
        Properties = _parts.OfType<Value>().SelectMany(v => v.Content.Properties).ToArray();
    }

    private static Part ParseValue(string source)
    {
        try
        {
            var expression = ExpressionParser.Parse(source);
            expression.Validate();
            return new Value(source, expression);
        }
        catch (ArgumentException ex)
        {
            return new Invalid($"Invalid template expression '{source}': {ex.Message}");
        }
    }

    private void AddText(string text)
    {
        if (text.Length == 0) return;
        var opening = text.IndexOf("{{", StringComparison.Ordinal);
        if (opening < 0)
            _parts.Add(new Text(text));
        else
        {
            _parts.Add(new Text(text[..opening]));
            _parts.Add(new Invalid($"Unclosed template expression '{text[opening..]}'"));
        }
    }

    /// True when the source contains at least one expression (i.e. it is not a plain literal).
    public bool HasExpressions => _parts.Any(p => p is Value or Invalid);

    /// <summary>Evaluate as data. A failed expression must never become a stored value or a service input.</summary>
    public override string Execute(ObjectContext context, CultureInfo? culture = null)
        => Render(context, culture, forDisplay: false);

    /// <summary>Keep a failed value out of a link destination and return its display error separately.</summary>
    public (string? Value, string? Error) TryExecute(ObjectContext context, CultureInfo? culture = null)
    {
        try
        {
            return (Execute(context, culture), null);
        }
        catch (TemplateException ex)
        {
            Log.Warning(ex, "Failed to evaluate template");
            return (null, ErrorText);
        }
    }

    /// <summary>Render for display, keeping the surrounding text when an expression fails.</summary>
    public string Apply(ObjectContext context, CultureInfo? culture = null)
        => Render(context, culture, forDisplay: true);

    private string Render(ObjectContext context, CultureInfo? culture, bool forDisplay)
    {
        var builder = new StringBuilder();
        foreach (var part in _parts)
            builder.Append(part switch
            {
                Text text => text.Content,
                Invalid invalid => forDisplay ? ErrorText : throw new TemplateException(invalid.Message),
                Value value => RenderValue(value),
                _ => throw new InvalidOperationException("Unknown template part")
            });
        return builder.ToString();

        string? RenderValue(Value value)
        {
            try
            {
                var result = value.Content.Execute(context, culture);
                return result is IEnumerable list and not string
                    ? list.Cast<object?>().ToSeparatedString(Format)
                    : Format(result);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (!forDisplay)
                    throw new TemplateException($"Failed to evaluate template expression '{value.Source}'", ex);
                Log.Warning(ex, "Failed to render template expression {Expression}", value.Source);
                return ErrorText;
            }
        }

        string? Format(object? item) => culture != null && item is IFormattable formattable
            ? formattable.ToString(null, culture)
            : item?.ToString();
    }

    /// <summary>
    /// This incomprehensible thing ensures balanced curly braces
    /// </summary>
    [GeneratedRegex(@"\{\{(?:[^{}]|\{(?!\{)|\}(?!\})|(?<open>\{\{)|(?<-open>\}\}))*(?(open)(?!))\}\}")]
    private static partial Regex TemplateExpression();
}