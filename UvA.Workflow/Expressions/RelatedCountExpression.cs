using System.Globalization;
using UvA.Workflow.Tools;
using UvA.Workflow.WorkflowModel;
using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.Expressions;

/// <summary>
/// <c>countRelated(ReferenceProperty, NamedCondition)</c> counts related instances whose named condition is met.
/// </summary>
public sealed record RelatedCountExpression(string ReferenceProperty, Condition Where) : Expression
{
    public override object? Execute(ObjectContext context, CultureInfo? culture = null) =>
        RelatedInstanceEvaluator.CountMatches(context, ReferenceProperty, Where);

    public override IEnumerable<Lookup> Properties =>
        ExistsCondition.CollectLookups(ReferenceProperty, Where);
}