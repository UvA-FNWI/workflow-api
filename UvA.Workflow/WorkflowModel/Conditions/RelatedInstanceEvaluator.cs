namespace UvA.Workflow.WorkflowModel.Conditions;

/// <summary>
/// Evaluates filters over workflow instances linked from a reference property on the parent context.
/// Uses the same loaded reference values as other reference conditions (see <see cref="ContextLoader"/>).
/// </summary>
internal static class RelatedInstanceEvaluator
{
    public static bool AnyMatch(ObjectContext parent, string referenceProperty, Condition where)
    {
        foreach (var child in EnumerateChildContexts(GetLoaded(parent, referenceProperty)))
        {
            if (where.IsMet(child))
                return true;
        }

        return false;
    }

    public static int CountMatches(ObjectContext parent, string referenceProperty, Condition where)
    {
        var count = 0;
        foreach (var child in EnumerateChildContexts(GetLoaded(parent, referenceProperty)))
        {
            if (where.IsMet(child))
                count++;
        }

        return count;
    }

    private static object? GetLoaded(ObjectContext parent, string referenceProperty)
        => parent.LoadedReferenceValues.TryGetValue(referenceProperty, out var referenceLoaded)
            ? referenceLoaded
            : parent.Get(referenceProperty);

    private static IEnumerable<ObjectContext> EnumerateChildContexts(object? loaded)
    {
        switch (loaded)
        {
            case Dictionary<Lookup, object?> single:
                yield return new ObjectContext(single);
                yield break;
            case Dictionary<Lookup, object?>[] many:
                foreach (var child in many)
                    yield return new ObjectContext(child);
                yield break;
        }
    }
}