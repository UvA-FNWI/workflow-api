using UvA.Workflow.Expressions;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.WorkflowInstances.ServiceCalls;

/// <summary>
/// Collects lookups for enrichment, then validates the evaluated service inputs.
/// </summary>
internal class ServiceCallInputs
{
    private readonly Dictionary<string, Expression> _inputs;

    public ServiceCallInputs(IReadOnlyDictionary<string, string> inputs)
    {
        _inputs = inputs.ToDictionary(input => input.Key, input =>
            ExpressionParser.Parse(input.Value) ??
            throw new InvalidOperationException($"Failed to parse service call input '{input.Key}'."));

        Lookups = [.. _inputs.Values.SelectMany(expression => expression.Properties).Distinct()];
    }

    public IReadOnlyCollection<Lookup> Lookups { get; }

    public (ObjectContext RequestContext, IReadOnlyCollection<string> MissingInputs) Resolve(ObjectContext context,
        User user)
    {
        // Keep the job creator local to service input expressions.
        var inputContext = context.WithValues([new("CurrentUser", InstanceUser.FromUser(user))]);
        var values = new Dictionary<Lookup, object?>();
        var missingInputs = new List<string>();
        foreach (var (name, expression) in _inputs)
        {
            var value = expression.Execute(inputContext);
            values.Add(name, value);
            if (value is null)
                missingInputs.Add(expression is Identifier(var source) ? $"{name}<-{source}" : name);
        }

        return (new ObjectContext(values), missingInputs);
    }
}