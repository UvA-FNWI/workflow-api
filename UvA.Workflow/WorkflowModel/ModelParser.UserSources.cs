using YamlDotNet.Serialization.BufferedDeserialization;

namespace UvA.Workflow.WorkflowModel;

public partial class ModelParser
{
    private static void AddUserSourceTypeDiscriminators(ITypeDiscriminatingNodeDeserializerOptions options,
        IEnumerable<UserSourceType> userSourceTypes)
    {
        options.AddKeyValueTypeDiscriminator<UserSourceDefinition>("type",
            UserSourceDefinition.KnownTypes.ToDictionary());
        options.AddKeyValueTypeDiscriminator<UserSourceDefinition>("name",
            userSourceTypes.ToDictionary(source => source.ServiceName, source => source.DefinitionType));
    }

    private void ValidateUserSources()
    {
        var model = new ModelService(this);
        foreach (var definition in WorkflowDefinitions.Values)
        foreach (var property in definition.Properties.OfType<UserPropertyDefinition>())
        foreach (var source in property.UserSources ?? [])
        {
            if (source == null)
                throw new Exception($"Empty user source on '{definition.Name}.{property.Name}'.");
            if (source is ServiceUserSource service && service.Type != ServiceUserSource.TypeName)
                throw new Exception(
                    $"User source '{service.Name}' on '{definition.Name}.{property.Name}' must have type '{ServiceUserSource.TypeName}'.");
            if (source is not PropertyUserSource propertySource)
                continue;

            var path = propertySource.Property;
            if (string.IsNullOrWhiteSpace(path) ||
                model.GetProperty(definition, path.Split('.')) is not UserPropertyDefinition)
                throw new Exception(
                    $"User source '{path}' on '{definition.Name}.{property.Name}' must reference a User or [User] property.");

            definition.ValidateReadLookups([new PropertyLookup(path)]);
        }
    }
}