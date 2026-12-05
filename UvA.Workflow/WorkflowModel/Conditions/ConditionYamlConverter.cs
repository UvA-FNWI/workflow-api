using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace UvA.Workflow.WorkflowModel.Conditions;

/// <summary>
/// Allows <c>condition: SomeNamedCondition</c> shorthand in YAML (common in value sets).
/// </summary>
internal sealed class ConditionYamlConverter : IYamlTypeConverter
{
    /// <summary>Mapping/event deserializer without this converter (avoids recursion on <see cref="Condition"/>).</summary>
    private static readonly Lazy<IDeserializer> MappingDeserializer = new(() =>
        new DeserializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .WithDuplicateKeyChecking()
            .Build());

    public bool Accepts(Type type) =>
        type == typeof(Condition) || Nullable.GetUnderlyingType(type) == typeof(Condition);

    public object? ReadYaml(IParser parser, Type type, ObjectDeserializer rootDeserializer)
    {
        if (parser.Current is Scalar scalar)
        {
            parser.MoveNext();
            return new Condition { Name = scalar.Value };
        }

        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        return MappingDeserializer.Value.Deserialize(parser, underlying);
    }

    public void WriteYaml(IEmitter emitter, object? value, Type type, ObjectSerializer serializer) =>
        throw new NotSupportedException();
}