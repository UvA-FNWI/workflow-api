using UvA.Workflow.Expressions;
using UvA.Workflow.Tools;

namespace UvA.Workflow.WorkflowModel.Conditions;

/// <summary>
/// True when at least one related workflow instance linked via <see cref="Property"/> satisfies <see cref="Where"/>.
/// </summary>
public class ExistsCondition : IConditionPart
{
    public string Property { get; set; } = null!;

    public Condition Where { get; set; } = null!;

    [JsonIgnore] [YamlIgnore] internal ReferencePropertyDefinition? ReferenceProperty { get; set; }

    public IEnumerable<Lookup> Properties => CollectLookups(Property, Where);

    public bool IsMet(ObjectContext context) => RelatedInstanceEvaluator.AnyMatch(context, Property, Where);

    internal static IEnumerable<Lookup> CollectLookups(string referenceProperty, Condition? condition)
    {
        if (condition == null)
            yield break;

        if (condition.Name != null && condition.NamedCondition != null)
        {
            foreach (var lookup in CollectLookups(referenceProperty, condition.NamedCondition))
                yield return lookup;
            yield break;
        }

        foreach (var lookup in condition.Part.Properties)
            yield return PrefixLookup(lookup, referenceProperty);

        foreach (var eventId in condition.GetAllEventIds())
        {
            yield return $"{referenceProperty}.{eventId}Event";
            yield return $"{referenceProperty}.{eventId}EventActive";
        }
    }

    private static Lookup PrefixLookup(Lookup lookup, string referenceProperty) => lookup switch
    {
        PropertyLookup property => new PropertyLookup($"{referenceProperty}.{property.Property}"),
        ComplexLookup complex => new ComplexLookup(complex.Function,
            complex.Arguments.Select(argument => PrefixExpression(argument, referenceProperty)).ToArray()),
        _ => lookup
    };

    private static Expression PrefixExpression(Expression expression, string referenceProperty) => expression switch
    {
        Identifier(var text) when text.StartsWith(ContextKeys.ValueSets + ".", StringComparison.Ordinal) => expression,
        Identifier(var text) => new Identifier($"{referenceProperty}.{text}"),
        Call(var callee, var arguments) => new Call(callee,
            arguments.Select(argument => PrefixExpression(argument, referenceProperty)).ToArray()),
        Operator(var type, var left, var right) => new Operator(type,
            PrefixExpression(left, referenceProperty), PrefixExpression(right, referenceProperty)),
        Expressions.Index(var exp, var index) =>
            new Expressions.Index(PrefixExpression(exp, referenceProperty), index),
        _ => expression
    };
}