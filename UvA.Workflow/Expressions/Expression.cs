using System.Collections;
using System.Globalization;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Expressions;

public record Expression
{
    private IEnumerable<Expression> Children => this switch
    {
        Call(_, var arguments) => arguments,
        Operator(_, var left, var right) => [left, right],
        Index(var target, var key) => [target, key],
        _ => []
    };

    internal virtual IEnumerable<string> TemplateErrors => Children.SelectMany(child => child.TemplateErrors);

    /// <summary>Checks executable expressions without needing instance data.</summary>
    public void Validate()
    {
        switch (this)
        {
            case Call(Identifier(var name), var arguments):
                if (!Functions.TryGetValue(name, out var function))
                    throw new ArgumentException($"Unknown function '{name}'");
                var expected = function.GetType().GetGenericArguments().Length - 1;
                if (arguments.Length != expected)
                    throw new ArgumentException(
                        $"Invalid number of arguments for '{name}' (expected {expected}, got {arguments.Length})");
                break;
            case Template template when template.TemplateErrors.FirstOrDefault() is { } error:
                throw new ArgumentException(error);
            case Operator(OperatorType.Equal, _, _):
            case Index(_, Int(>= 0)):
            case Boolean or Int or Double or Text or Identifier or Template:
                break;
            default:
                throw new ArgumentException("Unsupported expression");
        }

        foreach (var child in Children) child.Validate();
    }

    // Function types always declare TOut last, so the parser can check the return type without calling the function.
    internal Type? FunctionResultType =>
        this is Call(Identifier(var name), _) && Functions.TryGetValue(name, out var function)
            ? function.GetType().GetGenericArguments()[^1]
            : null;

    public virtual object? Execute(ObjectContext context, CultureInfo? culture = null)
    {
        return this switch
        {
            Boolean(var b) => b,
            Int(var n) => n,
            Double(var d) => d,
            Text(var s) => s,
            Identifier(var k) => context.Get(k),
            Index(var exp, Int(var n)) => (exp.Execute(context, culture) as IList)?[n],
            Call(Identifier("select"), [var collection, var field]) =>
                CallFunction(Functions["select"], culture,
                    context.ResolveReferenceItems(collection.Execute(context, culture), collection.Properties),
                    field.Execute(context, culture)),
            Call(Identifier exp, var args) when Functions.ContainsKey(exp.Text) =>
                CallFunction(Functions[exp.Text], culture,
                    args.Select(argument => argument.Execute(context, culture)).ToArray()),
            Call(Identifier(var text), var args) => context.Get(new ComplexLookup(text, args)),
            Operator(var type, var left, var right) => type switch
            {
                OperatorType.Equal => Equals(left.Execute(context, culture), right.Execute(context, culture)),
                _ => throw new NotImplementedException()
            },
            _ => throw new NotImplementedException()
        };
    }

    private static object? CallFunction(Function function, CultureInfo? culture, params object?[] args)
    {
        var types = function.GetType().GetGenericArguments();
        // TODO: this might need more structure, but just handling some basic cases for now
        var convertedArguments = args.Select((arg, i) =>
        {
            var target = types[i];
            if (target == typeof(bool) && arg is not bool)
                return arg != null;
            if (target == typeof(string))
                return arg?.ToString();
            if ((target == typeof(DateTime) || target == typeof(DateTime?)) && arg is string s)
                return DateTime.TryParse(s, culture, DateTimeStyles.None, out var val) ? val : null;
            return arg;
        }).ToArray();
        return function.Call(culture, convertedArguments);
    }

    private static Function<DateTime?, int?, DateTime?> DateOffset(Func<DateTime, int, DateTime> apply) =>
        new((date, offset) => date is DateTime d && offset is int i ? apply(d, i) : null);

    private static readonly Dictionary<string, Function> Functions = new()
    {
        ["addDays"] = DateOffset((d, i) => d.AddDays(i)),
        ["addMonths"] = DateOffset((d, i) => d.AddMonths(i)),
        ["addWeeks"] = DateOffset((d, i) => d.AddDays(7 * i)),
        ["addMinutes"] = DateOffset((d, i) => d.AddMinutes(i)),
        ["daysUntil"] = new Function<DateTime?, DateTime?, int?>((from, to) =>
            from == null || to == null ? null : (int)Math.Ceiling((to.Value.Date - from.Value.Date).TotalDays)),
        ["formatDate"] = new Function<DateTime?, string, string?>((culture, date, format) =>
            date?.ToString(format, culture ?? CultureInfo.InvariantCulture)),
        ["dateLong"] = new Function<DateTime?, string?>((culture, date) =>
            date?.ToString("dd/MM/yyyy", culture ?? CultureInfo.InvariantCulture)),
        ["dateShort"] = new Function<DateTime?, string?>((culture, date) =>
            date?.ToString("dd/MM", culture ?? CultureInfo.InvariantCulture)),
        ["latest"] = new Function<DateTime?, DateTime?, DateTime?>((a, b)
            => a == null ? b : b == null ? a : a > b ? a : b),
        ["toInt"] = new Function<object, int?>(value => value switch
        {
            int number => number,
            string text when int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture,
                                 out var number)
                             && text == number.ToString(CultureInfo.InvariantCulture) => number,
            _ => null
        }),
        ["capitalize"] = new Function<string, string?>(text =>
            string.IsNullOrEmpty(text) ? text : char.ToUpperInvariant(text[0]) + text[1..]),
        ["if"] = new Function<bool, object?, object?, object?>((b, t1, t2) => b ? t1 : t2),
        ["contains"] = new Function<IEnumerable<object>, object, bool>((a, o) => a?.Contains(o) == true),
        ["count"] = new Function<object, int>(value => value switch
        {
            null => 0,
            IEnumerable values when values is not string => values.Cast<object?>().Count(),
            _ => throw new ArgumentException("count expects a collection")
        }),
        ["except"] = new Function<IEnumerable, object, object?[]>((list, excluded) =>
        {
            HashSet<object?> remove = excluded is IEnumerable values && excluded is not string
                ? values.Cast<object?>().ToHashSet()
                : [excluded];
            return list?.Cast<object?>().Where(item => !remove.Contains(item)).ToArray() ?? [];
        }),
        ["select"] = new Function<IEnumerable, string, object?[]>((list, field) =>
        {
            if (string.IsNullOrWhiteSpace(field))
                throw new ArgumentException("select expects a field name, e.g. select(List, =Field)");
            return list?.Cast<object?>()
                .Select(row => row switch
                {
                    Dictionary<string, object> dict => dict.GetValueOrDefault(field),
                    Dictionary<Lookup, object> dict => dict.GetValueOrDefault(field),
                    _ => null
                })
                .Where(value => !DataExtensions.IsEffectivelyEmpty(value))
                .ToArray() ?? [];
        }),
        ["flatten"] = new Function<IEnumerable, object?[]>(list =>
            list?.Cast<object?>()
                .SelectMany(item => item is IEnumerable values && item is not string
                    ? values.Cast<object?>()
                    : [item])
                .ToArray() ?? []),
        ["unique"] = new Function<IEnumerable, object?[]>(list =>
            list?.Cast<object?>()
                .DistinctBy(item => item is string s ? s.ToUpperInvariant() : item)
                .ToArray() ?? []),
        ["min"] = new Function<IEnumerable, object?>(list => FindExtreme(list, "min", -1)),
        ["max"] = new Function<IEnumerable, object?>(list => FindExtreme(list, "max", 1)),
        ["and"] = new Function<bool, bool, bool>((a, b) => a && b),
        ["or"] = new Function<bool, bool, bool>((a, b) => a || b),
        ["not"] = new Function<bool, bool>(a => !a),
        ["coalesce"] = new Function<object, object, object?>((value, fallback) =>
            DataExtensions.IsEffectivelyEmpty(value) ? fallback : value),
        ["urlEncode"] = new Function<string, string>(value => Uri.EscapeDataString(value ?? "")),
    };

    /// <summary>
    /// Returns the smallest (direction -1) or largest (direction 1) number in the list, or null if it is empty.
    /// Compares as double when any value is floating point, as decimal otherwise (same as Value conditions).
    /// </summary>
    private static object? FindExtreme(IEnumerable? list, string name, int direction)
    {
        var values = list?.Cast<object?>().ToArray() ?? [];
        if (values.Any(v => v is not (int or long or float or double or decimal)))
            throw new ArgumentException($"{name} expects a list of numbers");
        if (values.Length == 0)
            return null;

        var useDouble = values.Any(v => v is float or double);

        int Compare(object? a, object? b) => useDouble
            ? Convert.ToDouble(a).CompareTo(Convert.ToDouble(b))
            : Convert.ToDecimal(a).CompareTo(Convert.ToDecimal(b));

        return values.Aggregate((best, value) => Compare(value, best) * direction > 0 ? value : best);
    }

    public virtual IEnumerable<Lookup> Properties => this switch
    {
        // Value sets come from the model, not from instance data, so there is nothing to load
        Identifier(var k) when k.StartsWith(ContextKeys.ValueSets + ".", StringComparison.Ordinal) => [],
        Identifier(var k) => [k],
        Call(Identifier("select"), [var collection, Text(var selectedField)]) =>
            collection.Properties.Select(lookup => lookup is PropertyLookup property
                ? new PropertyLookup(property.Property + "." + selectedField)
                : lookup),
        Call(Identifier(var text), var args) when Functions.ContainsKey(text) => args.SelectMany(a => a.Properties),
        Call(Identifier(var text) expr, var args) => [new ComplexLookup(text, args)],
        Index(var exp, _) => exp.Properties,
        Operator(_, var left, var right) => [.. left.Properties, .. right.Properties],
        _ => []
    };
}

abstract class Function
{
    public abstract object? Call(CultureInfo? culture, object?[] args);
}

class Function<T, TOut>(Func<CultureInfo?, T?, TOut> func) : Function
{
    public Function(Func<T?, TOut> func) : this((_, arg) => func(arg))
    {
    }

    public override object? Call(CultureInfo? culture, object?[] args)
    {
        if (args.Length != 1)
            throw new Exception("Invalid number of arguments");
        return func(culture, (T?)args[0]);
    }
}

class Function<T1, T2, TOut>(Func<CultureInfo?, T1?, T2?, TOut> func) : Function
{
    public Function(Func<T1?, T2?, TOut> func) : this((_, first, second) => func(first, second))
    {
    }

    public override object? Call(CultureInfo? culture, object?[] args)
    {
        if (args.Length != 2)
            throw new Exception("Invalid number of arguments");
        return func(culture, (T1?)args[0], (T2?)args[1]);
    }
}

class Function<T1, T2, T3, TOut>(Func<CultureInfo?, T1?, T2?, T3?, TOut> func) : Function
{
    public Function(Func<T1?, T2?, T3?, TOut> func) : this((_, first, second, third) => func(first, second, third))
    {
    }

    public override object? Call(CultureInfo? culture, object?[] args)
    {
        if (args.Length != 3)
            throw new Exception("Invalid number of arguments");
        return func(culture, (T1?)args[0], (T2?)args[1], (T3?)args[2]);
    }
}

public enum OperatorType
{
    Equal,
    LessThanOrEqual,
    GreaterThanOrEqual
};

public record Call(Expression Function, params Expression[] Arguments) : Expression;

public record Operator(OperatorType Type, Expression Left, Expression Right) : Expression;

public record Identifier(string Text) : Expression;

public record Int(int Value) : Expression;

public record Double(double Value) : Expression;

public record Boolean(bool Value) : Expression;

public record Text(string Value) : Expression;

public record Index(Expression Expression, Expression Key) : Expression;