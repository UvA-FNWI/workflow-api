using System.Globalization;
using UvA.Workflow.Expressions;

namespace UvA.Workflow.WorkflowModel;

internal readonly record struct DateBounds(Expression? Minimum, Expression? Maximum)
{
    internal static DateBounds Parse(string? minDate, string? maxDate) =>
        new(ParseBound(minDate), ParseBound(maxDate));

    internal IEnumerable<Lookup> Lookups => (Minimum?.Properties ?? []).Concat(Maximum?.Properties ?? []);

    private static Expression? ParseBound(string? value) =>
        TryDate(value, out _) ? new Text(value!) : ExpressionParser.Parse(value);

    internal static bool TryDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    // Expressions depend on the current answers, including a source that has just been cleared.
    internal AnswerValidation ValidateAnswer(ObjectContext context, string propertyName, bool hasAnswer,
        BilingualString? error)
    {
        var min = Resolve(Minimum);
        var max = Resolve(Maximum);
        if (hasAnswer && error == null && context.Get(propertyName) is DateTime value)
        {
            var day = DateOnly.FromDateTime(value);
            if (min > max)
                error = new("No date is available in this range.", "Er is geen datum beschikbaar in deze periode.");
            else if (day < min)
                error = new($"Choose a date on or after {min:dd'/'MM'/'yyyy}.",
                    $"Kies een datum op of na {min:dd-MM-yyyy}.");
            else if (day > max)
                error = new($"Choose a date on or before {max:dd'/'MM'/'yyyy}.",
                    $"Kies een datum op of voor {max:dd-MM-yyyy}.");
        }

        return new(error, min, max);

        DateOnly? Resolve(Expression? expression)
        {
            if (expression == null) return null;
            context.EnsureInputsAvailable(expression.Properties);
            return expression.Execute(context) switch
            {
                null => null,
                DateTime date => DateOnly.FromDateTime(date),
                string text when TryDate(text, out var date) => date,
                _ => throw new ArgumentException($"Expected a date bound for '{propertyName}'")
            };
        }
    }
}