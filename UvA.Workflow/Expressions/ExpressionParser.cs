using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace UvA.Workflow.Expressions;

public class ExpressionParser
{
    private static Expression Parse(Queue<string> tokens)
    {
        var current = ParseSingle(tokens);
        while (tokens.TryPeek(out var next) && next is not ("," or ")" or "]"))
        {
            tokens.Dequeue();
            current = next switch
            {
                "(" when current is Identifier("template") =>
                    new Template(ReadValue(tokens).Trim('"').Replace("\\n", "\n")),
                "(" => new Call(current, ParseArguments(tokens)),
                "[" => new Index(current, Parse(tokens)),
                "==" => new Operator(OperatorType.Equal, current, ParseSingle(tokens)),
                "<=" => new Operator(OperatorType.LessThanOrEqual, current, ParseSingle(tokens)),
                ">=" => new Operator(OperatorType.GreaterThanOrEqual, current, ParseSingle(tokens)),
                _ => throw new ArgumentException($"Unexpected token '{next}'")
            };
            if (next == "(") Expect(tokens, ")");
            if (next == "[") Expect(tokens, "]");
        }

        return current;
    }

    private static string ReadValue(Queue<string> tokens)
    {
        if (!tokens.TryDequeue(out var token) || token is "," or "(" or ")" or "[" or "]")
            throw new ArgumentException("Expected a value");
        return token;
    }

    private static void Expect(Queue<string> tokens, string expected)
    {
        if (!tokens.TryDequeue(out var token) || token != expected)
            throw new ArgumentException($"Expected '{expected}'");
    }

    private static Expression[] ParseArguments(Queue<string> tokens)
    {
        if (tokens.TryPeek(out var next) && next == ")") return [];
        var args = new List<Expression> { Parse(tokens) };
        while (tokens.TryPeek(out next) && next == ",")
        {
            tokens.Dequeue();
            args.Add(Parse(tokens));
        }

        return args.ToArray();
    }

    private static Expression ParseSingle(Queue<string> tokens)
    {
        var token = ReadValue(tokens);
        if (token.StartsWith("="))
            return new Text(token.Substring(1));
        if (bool.TryParse(token, out var b))
            return new Boolean(b);
        if (int.TryParse(token, out var x))
            return new Int(x);
        if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
            return new Double(d);
        return new Identifier(token);
    }

    private static List<string> Tokenize(string exp)
    {
        var chars = new List<char> { ',', '(', ')', '[', ']' };
        var operatorChars = new List<char> { '<', '>', '=' };
        var quotes = new List<char> { '"', '\'' };
        var tokens = new List<string>();
        int start = 0;
        char? quote = null;
        for (var i = 0; i < exp.Length; i++)
        {
            if (quotes.Contains(exp[i]))
            {
                if (quote == exp[i])
                    quote = null;
                else if (quote == null && exp[start..i].Trim() is "" or "=")
                    quote = exp[i];
            }

            if (quote != null)
                continue;

            var isOperator = i + 1 < exp.Length && operatorChars.Contains(exp[i]) && operatorChars.Contains(exp[i + 1]);
            if (chars.Contains(exp[i]) || isOperator)
            {
                if (i > start && exp[start..i].Trim() is { Length: > 0 } token)
                    tokens.Add(token);
                var length = isOperator ? 2 : 1;
                tokens.Add(exp[i..(i + length)]);
                start = i + length;
                i += length - 1;
            }
        }

        if (start < exp.Length)
            tokens.Add(exp.Substring(start).Trim());

        if (quote != null)
            throw new ArgumentException("Unclosed quote");

        return tokens;
    }

    private static readonly ConcurrentDictionary<string, Expression> Cache = new();

    [return: NotNullIfNotNull(nameof(exp))]
    public static Expression? Parse(string? exp)
    {
        if (exp == null)
            return null;
        exp = exp.Trim();
        return Cache.GetOrAdd(exp, s =>
        {
            var tokens = new Queue<string>(Tokenize(s));
            var expression = Parse(tokens);
            if (tokens.Count > 0)
                throw new ArgumentException($"Unexpected token '{tokens.Peek()}'");
            return expression;
        });
    }
}