using UvA.Workflow.WorkflowInstances;
using UvA.Workflow.WorkflowModel;

namespace UvA.Workflow.Messages;

/// <summary>
/// Injects <c>OpenMessageThreadCount</c> into evaluation context when the workflow defines that property.
/// </summary>
public class MessageThreadCountEnricher(IMessageRepository repository)
{
    public const string OpenMessageThreadCountProperty = "OpenMessageThreadCount";

    public static bool TracksOpenThreads(WorkflowDefinition definition) =>
        definition.Properties.Any(property => property.Name == OpenMessageThreadCountProperty);

    public async Task<int> CountOpenThreadsAsync(string instanceId, CancellationToken ct)
    {
        var messages = await repository.GetMessages(instanceId, ct) ?? [];
        return messages.Count(message => !message.IsClosed);
    }

    public ObjectContext Enrich(WorkflowDefinition definition, ObjectContext context, int openThreadCount) =>
        TracksOpenThreads(definition)
            ? context.WithValues([
                new KeyValuePair<Lookup, object?>(new PropertyLookup(OpenMessageThreadCountProperty), openThreadCount)
            ])
            : context;

    public async Task<ObjectContext> EnrichAsync(WorkflowDefinition definition, WorkflowInstance instance,
        ObjectContext context, CancellationToken ct)
    {
        if (!TracksOpenThreads(definition))
            return context;
        var count = await CountOpenThreadsAsync(instance.Id, ct);
        return Enrich(definition, context, count);
    }
}