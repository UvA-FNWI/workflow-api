namespace UvA.Workflow.WorkflowModel.Conditions;

internal sealed class LegacyLogicalCondition : Condition
{
    [JsonIgnore] public Group? Logical { get; set; }

    protected override void ValidateParts()
    {
        if (Logical is { } logical)
        {
            if (Composite is not null)
                throw new InvalidOperationException("A condition can have at most one check.");
            var children = logical.Children ??
                           throw new InvalidOperationException("A logical condition requires children.");
            switch (logical.Operator)
            {
                case Operator.And:
                    And = [.. children];
                    break;
                case Operator.Or:
                    Or = [.. children];
                    break;
                default:
                    throw new InvalidOperationException($"Unsupported logical operator '{logical.Operator}'.");
            }
        }

        base.ValidateParts();
    }

    public sealed class Group
    {
        public Operator Operator { get; set; }
        public Condition[]? Children { get; set; }
    }

    public enum Operator
    {
        And,
        Or
    }
}