namespace UvA.Workflow.WorkflowModel.Conditions;

public static class ConditionExtensions
{
    extension(Condition? condition)
    {
        public bool IsMet(ObjectContext context)
        {
            context.EnsureInputsAvailable(condition?.Properties ?? []);
            return condition?.Not == true
                ? !condition.Part.IsMet(context)
                : condition?.Part.IsMet(context) != false;
        }

        /// <summary>
        /// Recursively extracts all event IDs from a condition tree
        /// </summary>
        public IEnumerable<string> GetAllEventIds()
        {
            if (condition == null)
                return [];

            var part = condition.Part;

            return part switch
            {
                EventCondition eventCond => [eventCond.Id],
                CompositeCondition composite => composite.SelectMany(c => c.GetAllEventIds()),
                ExistsCondition exists => exists.Where.GetAllEventIds(),
                _ => []
            };
        }

        /// <summary>
        /// Recursively extracts all Value parts from a condition tree
        /// </summary>
        public IEnumerable<Value> GetAllValues()
        {
            if (condition == null)
                return [];

            var part = condition.Part;

            return part switch
            {
                Value value => [value],
                CompositeCondition composite => composite.SelectMany(c => c.GetAllValues()),
                _ => []
            };
        }
    }
}