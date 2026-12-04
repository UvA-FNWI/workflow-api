using YamlDotNet.Serialization.BufferedDeserialization;

namespace UvA.Workflow.WorkflowModel;

public partial class ModelParser
{
    public ModelParser(IContentProvider contentProvider, IEnumerable<UserSourceYamlType> userSourceYamlTypes)
        : this(contentProvider, userSourceYamlTypes.ToDictionary(type => type.ServiceName, type => type.DefinitionType))
    {
    }

    private static void AddUserSourceDiscriminators(ITypeDiscriminatingNodeDeserializerOptions options,
        Dictionary<string, Type> serviceUserSourceTypes)
    {
        options.AddKeyValueTypeDiscriminator<UserSourceDefinition>("type", new Dictionary<string, Type>
        {
            [PropertyUserSourceDefinition.TypeName] = typeof(PropertyUserSourceDefinition)
        });
        options.AddKeyValueTypeDiscriminator<UserSourceDefinition>("name", serviceUserSourceTypes);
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
            if (source is ServiceUserSourceDefinition service && service.Type != ServiceUserSourceDefinition.TypeName)
                throw new Exception(
                    $"User source '{service.Name}' on '{definition.Name}.{property.Name}' must have type '{ServiceUserSourceDefinition.TypeName}'.");
            if (source is not PropertyUserSourceDefinition propertySource)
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