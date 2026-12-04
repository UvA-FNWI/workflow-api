using UvA.Workflow.Expressions;
using UvA.Workflow.WorkflowModel.Conditions;

namespace UvA.Workflow.WorkflowModel;

public partial class ModelParser
{
    private void BindRelatedCountExpressions(WorkflowDefinition workflowDefinition)
    {
        BindCondition(workflowDefinition, workflowDefinition.StopWhen);
        foreach (var role in workflowDefinition.Roles)
        foreach (var action in role.Actions)
            BindCondition(workflowDefinition, action.Condition);

        foreach (var step in workflowDefinition.AllSteps)
        {
            BindCondition(workflowDefinition, step.Condition);
            BindCondition(workflowDefinition, step.Ends);
            foreach (var progress in step.Progress)
                BindCondition(workflowDefinition, progress.EffectiveCondition);
        }

        foreach (var property in workflowDefinition.Properties)
        {
            BindCondition(workflowDefinition, property.Condition);
            BindPropertyExpression(workflowDefinition, property);
            foreach (var effect in property.OnSave)
                BindCondition(workflowDefinition, effect.Condition);
        }

        foreach (var form in workflowDefinition.Forms)
        {
            foreach (var page in form.Pages)
                BindCondition(workflowDefinition, page.Condition);
            foreach (var effect in form.OnSave.Concat(form.OnSubmit))
                BindCondition(workflowDefinition, effect.Condition);
        }

        foreach (var screen in workflowDefinition.Screens)
        foreach (var group in screen.Grouping?.Groups ?? [])
            BindCondition(workflowDefinition, group.Condition);

        foreach (var role in workflowDefinition.Roles)
        foreach (var action in role.Actions)
        foreach (var effect in action.OnAction)
            BindCondition(workflowDefinition, effect.Condition);
    }

    private void BindCondition(WorkflowDefinition evaluationContext, Condition? condition)
    {
        if (condition == null)
            return;

        if (condition.NamedCondition != null && !ReferenceEquals(condition, condition.NamedCondition))
            BindCondition(evaluationContext, condition.NamedCondition);

        if (condition.Value != null)
            BindValueExpressions(evaluationContext, condition.Value);

        if (condition.Exists != null)
        {
            var relatedDefinition = condition.Exists.ReferenceProperty!.WorkflowDefinition!;
            BindCondition(relatedDefinition, condition.Exists.Where);
        }

        condition.Composite?.ForEach(child => BindCondition(evaluationContext, child));
    }

    private void BindValueExpressions(WorkflowDefinition workflowDefinition, Value value)
    {
        value.BoundPropertyExpression = BindRelatedCountExpression(workflowDefinition, value.Property);
        if (value.Equal != null)
            value.BoundEqualExpression = BindRelatedCountExpression(workflowDefinition, value.Equal);
        if (value.LessThan != null)
            value.BoundLessThanExpression = BindRelatedCountExpression(workflowDefinition, value.LessThan);
        if (value.LessThanOrEqual != null)
            value.BoundLessThanOrEqualExpression =
                BindRelatedCountExpression(workflowDefinition, value.LessThanOrEqual);
        if (value.GreaterThan != null)
            value.BoundGreaterThanExpression = BindRelatedCountExpression(workflowDefinition, value.GreaterThan);
        if (value.GreaterThanOrEqual != null)
            value.BoundGreaterThanOrEqualExpression =
                BindRelatedCountExpression(workflowDefinition, value.GreaterThanOrEqual);
        if (value.In != null)
            value.BoundInExpression = BindRelatedCountExpression(workflowDefinition, value.In);
    }

    private void BindPropertyExpression(WorkflowDefinition workflowDefinition, PropertyDefinition property)
    {
        if (!property.IsComputed || string.IsNullOrWhiteSpace(property.Expression))
            return;
        try
        {
            property.BoundComputedExpression = BindRelatedCountExpression(workflowDefinition, property.Expression);
        }
        catch (Exception exception)
        {
            throw new Exception($"Invalid expression for computed property '{property.Name}': {exception.Message}",
                exception);
        }
    }

    private Expression BindRelatedCountExpression(WorkflowDefinition workflowDefinition, string expressionText)
        => BindRelatedCountExpression(workflowDefinition, ExpressionParser.Parse(expressionText));

    private Expression BindRelatedCountExpression(WorkflowDefinition workflowDefinition, Expression expression)
        => expression switch
        {
            Call(Identifier("countRelated"), [Identifier referenceProperty, Identifier conditionName]) =>
                CreateRelatedCount(workflowDefinition, referenceProperty.Text, conditionName.Text),
            Call(var function, var arguments) => function switch
            {
                Identifier => new Call(function,
                    arguments.Select(argument => BindRelatedCountExpression(workflowDefinition, argument)).ToArray()),
                _ => expression
            },
            Operator(var type, var left, var right) => new Operator(type,
                BindRelatedCountExpression(workflowDefinition, left),
                BindRelatedCountExpression(workflowDefinition, right)),
            Expressions.Index(var inner, var index) => new Expressions.Index(
                BindRelatedCountExpression(workflowDefinition, inner), index),
            _ => expression
        };

    private RelatedCountExpression CreateRelatedCount(WorkflowDefinition workflowDefinition, string referenceProperty,
        string conditionName)
    {
        if (workflowDefinition.Properties.GetOrDefault(referenceProperty) is not ReferencePropertyDefinition)
            throw new Exception(
                $"countRelated reference '{referenceProperty}' must be a reference property in workflow '{workflowDefinition.Name}'");
        var named = NamedConditions.FirstOrDefault(c => c.Name == conditionName)
                    ?? throw new Exception(
                        $"countRelated condition '{conditionName}' not found for workflow '{workflowDefinition.Name}'");
        return new RelatedCountExpression(referenceProperty, new Condition
        {
            Name = conditionName,
            NamedCondition = named
        });
    }
}